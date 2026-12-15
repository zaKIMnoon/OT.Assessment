using System.Net;

namespace OT.Assessment.Tester;

public sealed class WagerRetryHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    private const int MaxAttempts = 4;
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null
            ? null
            : await request.Content.ReadAsByteArrayAsync(cancellationToken);

        for (var attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            using var copy = new HttpRequestMessage(request.Method, request.RequestUri)
            {
                Version = request.Version,
                VersionPolicy = request.VersionPolicy
            };
            foreach (var header in request.Headers)
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            if (body is not null)
            {
                copy.Content = new ByteArrayContent(body);
                foreach (var header in request.Content.Headers)
                    copy.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            using var attemptDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptDeadline.CancelAfter(AttemptTimeout);
            HttpResponseMessage response;
            try
            {
                response = await base.SendAsync(copy, attemptDeadline.Token);
            }
            catch (Exception ex) when (attempt < MaxAttempts && !cancellationToken.IsCancellationRequested
                                       && ex is HttpRequestException or OperationCanceledException)
            {
                await Task.Delay(Backoff(attempt, TimeSpan.Zero), cancellationToken);
                continue;
            }

            if (response.StatusCode != HttpStatusCode.ServiceUnavailable || attempt == MaxAttempts)
                return response;

            var retryAfter = response.Headers.RetryAfter?.Delta
                ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow)
                ?? TimeSpan.Zero;
            if (retryAfter > MaxRetryAfter)
                return response;

            response.Dispose();
            await Task.Delay(Backoff(attempt, retryAfter), cancellationToken);
        }

        throw new InvalidOperationException("The retry loop ended unexpectedly.");
    }

    private static TimeSpan Backoff(int attempt, TimeSpan retryAfter)
    {
        var exponential = TimeSpan.FromMilliseconds(200 * (1 << (attempt - 1)));
        return (retryAfter > exponential ? retryAfter : exponential)
            + TimeSpan.FromMilliseconds(Random.Shared.Next(200));
    }
}
