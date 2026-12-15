using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OT.Assessment.App;
using OT.Assessment.Shared;
using OT.Assessment.Tester;
using Xunit;

namespace OT.Assessment.Tests;

public class WagerRetryTests
{
    private static readonly CasinoWager Wager = new(
        Guid.NewGuid(), Guid.NewGuid(), "player", "game", "provider", 1, DateTimeOffset.UtcNow);

    [Fact]
    public async Task BlockedPublisherRejectsAndRecoversAfterUnblock()
    {
        var transport = new FakeTransport { IsBlocked = true };
        var publisher = new WagerPublisher(transport, NullLogger<WagerPublisher>.Instance);

        await Assert.ThrowsAsync<BrokerUnavailableException>(() => publisher.PublishAsync(Wager, default));
        Assert.Equal(0, transport.Calls);

        transport.IsBlocked = false;
        await publisher.PublishAsync(Wager, default);
        Assert.Equal(1, transport.Calls);
    }

    [Fact]
    public async Task TimeoutKeepsOneActivePublishUntilItFinishesThenRecovers()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var transport = new FakeTransport
        {
            OnPublish = () =>
            {
                entered.TrySetResult();
                release.Wait();
            }
        };
        var publisher = new WagerPublisher(transport, NullLogger<WagerPublisher>.Instance,
            TimeSpan.FromMilliseconds(150), capacity: 4);
        try
        {
            var first = publisher.PublishAsync(Wager, default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<BrokerUnavailableException>(() => first);

            var concurrent = Enumerable.Range(0, 8).Select(async _ =>
                await Assert.ThrowsAsync<BrokerUnavailableException>(() => publisher.PublishAsync(Wager, default)));
            await Task.WhenAll(concurrent);
            Assert.Equal(1, transport.Calls);
        }
        finally
        {
            transport.OnPublish = null;
            release.Set();
        }

        await publisher.PublishAsync(Wager, default).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, transport.Calls);
    }

    [Fact]
    public async Task CancelledRequestDoesNotBecomeBrokerFailure()
    {
        var publisher = new WagerPublisher(new FakeTransport(), NullLogger<WagerPublisher>.Instance);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publisher.PublishAsync(Wager, cancelled.Token));
    }

    [Fact]
    public async Task CancellationDuringPublishObservesTheLateCompletion()
    {
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RecordingLogger<WagerPublisher>();
        var transport = new FakeTransport
        {
            OnPublish = () =>
            {
                entered.TrySetResult();
                release.Wait();
            }
        };
        var publisher = new WagerPublisher(transport, logger, TimeSpan.FromSeconds(5));
        try
        {
            var publishing = publisher.PublishAsync(Wager, cancellation.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publishing);
        }
        finally
        {
            release.Set();
        }

        var logged = await logger.Warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("confirmed after the request ended", logged);
    }

    [Fact]
    public async Task LatePublishingFailureIsLoggedAndNextPublishCanProceed()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var logger = new RecordingLogger<WagerPublisher>();
        var transport = new FakeTransport
        {
            OnPublish = () =>
            {
                entered.TrySetResult();
                release.Wait();
                throw new BrokerUnavailableException("Late broker failure.");
            }
        };
        var publisher = new WagerPublisher(transport, logger, TimeSpan.FromMilliseconds(150));
        try
        {
            var first = publisher.PublishAsync(Wager, default);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Assert.ThrowsAsync<BrokerUnavailableException>(() => first);
        }
        finally
        {
            transport.OnPublish = null;
            release.Set();
        }

        var logged = await logger.Warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("failed after the request ended", logged);
        await publisher.PublishAsync(Wager, default);
        Assert.Equal(2, transport.Calls);
    }

    [Fact]
    public async Task BrokerFailureDoesNotPreventLaterPublish()
    {
        var transport = new FakeTransport { OnPublish = () => throw new BrokerUnavailableException("Broker down.") };
        var publisher = new WagerPublisher(transport, NullLogger<WagerPublisher>.Instance);

        await Assert.ThrowsAsync<BrokerUnavailableException>(() => publisher.PublishAsync(Wager, default));
        transport.OnPublish = null;
        await publisher.PublishAsync(Wager, default);

        Assert.Equal(2, transport.Calls);
    }

    [Fact]
    public async Task UnavailableBrokerReturns503ThroughRealTransport()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)socket.LocalEndPoint!).Port;
        using var app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["ConnectionStrings:RabbitMQ"] = $"amqp://guest:guest@127.0.0.1:{port}/" }));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPlayerQueries>();
            });
        });
        using var client = app.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/player/casinowager", Wager);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(5), response.Headers.RetryAfter?.Delta);
    }

    [Fact]
    public async Task TesterRetries503WithIdenticalBodyAndHonorsRetryAfter()
    {
        var handler = new RecordingHandler((attempt, _) =>
        {
            var response = new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Accepted);
            if (attempt == 1)
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return response;
        });
        using var client = new HttpClient(new WagerRetryHandler(handler));
        const string body = "{\"wagerId\":\"aa6700eb-1a06-483e-9739-d293dc7a9383\",\"amount\":1}";
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/wager")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        var watch = Stopwatch.StartNew();

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(new[] { body, body }, handler.Bodies);
        Assert.True(watch.Elapsed >= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task TesterStopsRetryingAndDoesNotRetryClientErrors()
    {
        var handler = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = new HttpClient(new WagerRetryHandler(handler));
        using var response = await client.PostAsync("http://localhost/wager", new StringContent("same"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal(4, handler.Bodies.Count);
        Assert.All(handler.Bodies, body => Assert.Equal("same", body));

        var badRequest = new RecordingHandler((_, _) => new HttpResponseMessage(HttpStatusCode.BadRequest));
        using var secondClient = new HttpClient(new WagerRetryHandler(badRequest));
        using var secondResponse = await secondClient.PostAsync("http://localhost/wager", new StringContent("bad"));
        Assert.Equal(HttpStatusCode.BadRequest, secondResponse.StatusCode);
        Assert.Single(badRequest.Bodies);
    }

    [Fact]
    public async Task TesterRetriesNetworkFailureWithSameBody()
    {
        var handler = new RecordingHandler((attempt, _) => attempt == 1
            ? throw new HttpRequestException("Simulated connection failure.")
            : new HttpResponseMessage(HttpStatusCode.Accepted));
        using var client = new HttpClient(new WagerRetryHandler(handler));

        using var response = await client.PostAsync("http://localhost/wager", new StringContent("same wager"));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(new[] { "same wager", "same wager" }, handler.Bodies);
    }

    [Fact]
    public async Task NBomberSeesTheFinalRetryResult()
    {
        var handler = new RecordingHandler((attempt, _) =>
            new HttpResponseMessage(attempt == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Accepted));
        using var client = new HttpClient(new WagerRetryHandler(handler));
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/wager")
        {
            Content = new StringContent("same wager")
        };

        var result = await NBomber.Http.CSharp.Http.Send(client, request);

        Assert.False(result.IsError);
        Assert.Equal(2, handler.Bodies.Count);
    }

    [Fact]
    public async Task TesterDoesNotRetryBeforeAnExcessiveRetryAfter()
    {
        var handler = new RecordingHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
            return response;
        });
        using var client = new HttpClient(new WagerRetryHandler(handler));

        using var response = await client.PostAsync("http://localhost/wager", new StringContent("same wager"));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Single(handler.Bodies);
    }

    private sealed class FakeTransport : IRabbitWagerTransport
    {
        private int calls;
        public bool IsBlocked { get; set; }
        public Action? OnPublish { get; set; }
        public int Calls => Volatile.Read(ref calls);
        public void Publish(CasinoWager wager)
        {
            Interlocked.Increment(ref calls);
            OnPublish?.Invoke();
        }
    }

    private sealed class RecordingHandler(Func<int, string, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Bodies.Add(body);
            return respond(Bodies.Count, body);
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public TaskCompletionSource<string> Warning { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
                Warning.TrySetResult(formatter(state, exception));
        }
    }
}
