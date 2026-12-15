using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OT.Assessment.Shared;
using Xunit;

namespace OT.Assessment.Tests;

public class InfrastructureTests
{
    [Fact]
    public void RabbitMqConnectionStringConfiguresAspireEndpoint()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:RabbitMQ"] = "amqp://test:test%40value@localhost:5678/%2F"
        }).Build();

        var factory = WagerQueue.CreateFactory(configuration);

        Assert.Equal("localhost", factory.HostName);
        Assert.Equal(5678, factory.Port);
        Assert.Equal("test", factory.UserName);
        Assert.Equal("test@value", factory.Password);
        Assert.Equal("/", factory.VirtualHost);
        Assert.True(factory.DispatchConsumersAsync);
    }

    [Fact]
    public void RabbitMqUsesExistingConfigurationWhenConnectionStringIsAbsent()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RabbitMQ:Host"] = "broker",
            ["RabbitMQ:Username"] = "test",
            ["RabbitMQ:Password"] = "test"
        }).Build();

        var factory = WagerQueue.CreateFactory(configuration);

        Assert.Equal("broker", factory.HostName);
        Assert.Equal("test", factory.UserName);
        Assert.Equal("test", factory.Password);
        Assert.True(factory.DispatchConsumersAsync);
    }

    [Theory]
    [InlineData("not-a-url")]
    [InlineData("ftp://localhost:8080")]
    public void InvalidLogstashUrlsFailAtStartup(string url)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Logging:LogstashUrl"] = url });

        Assert.Throws<InvalidOperationException>(() => builder.AddAssessmentLogging("test"));
    }

    [Fact]
    public async Task StructuredLogsAreSentToTheConfiguredHttpEndpoint()
    {
        var received = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var serverBuilder = WebApplication.CreateSlimBuilder();
        serverBuilder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var server = serverBuilder.Build();
        server.MapPost("/", async (HttpRequest request) =>
        {
            using var json = await JsonDocument.ParseAsync(request.Body);
            received.TrySetResult(json.RootElement.Clone());
            return Results.Ok();
        });
        await server.StartAsync();
        var address = Assert.Single(server.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses);
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Logging:LogstashUrl"] = address });
        builder.AddAssessmentLogging("api");
        using var host = builder.Build();
        await host.StartAsync();
        var wagerId = Guid.NewGuid();

        host.Services.GetRequiredService<ILogger<InfrastructureTests>>()
            .LogInformation("Accepted wager {WagerId}", wagerId);
        var batch = await received.Task.WaitAsync(TimeSpan.FromSeconds(15));

        var entry = Assert.Single(batch.EnumerateArray(),
            item => item.GetProperty("MessageTemplate").GetString() == "Accepted wager {WagerId}");
        Assert.Equal("api", entry.GetProperty("Properties").GetProperty("Service").GetString());
        Assert.Equal(wagerId.ToString(), entry.GetProperty("Properties").GetProperty("WagerId").GetString());
        await host.StopAsync();
        await server.StopAsync();
    }
}
