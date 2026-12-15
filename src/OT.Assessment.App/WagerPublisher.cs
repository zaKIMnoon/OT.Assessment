using OT.Assessment.Shared;

namespace OT.Assessment.App;

public interface IWagerPublisher
{
    Task PublishAsync(CasinoWager wager, CancellationToken cancellationToken);
}

public sealed class BrokerUnavailableException(string message, Exception? innerException = null)
    : Exception(message, innerException);

public sealed class WagerPublisher(
    IRabbitWagerTransport transport,
    ILogger<WagerPublisher> logger,
    TimeSpan? timeout = null,
    int capacity = 256) : IWagerPublisher
{
    public const int RetryAfterSeconds = 5;

    private readonly TimeSpan timeout = timeout ?? TimeSpan.FromSeconds(5);
    private readonly SemaphoreSlim publisherGate = new(1, 1);
    private readonly SemaphoreSlim pendingSlots = new(capacity, capacity);

    public async Task PublishAsync(CasinoWager wager, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (transport.IsBlocked)
            throw new BrokerUnavailableException("RabbitMQ has blocked publishers.");
        if (!pendingSlots.Wait(0))
            throw new BrokerUnavailableException("The publisher is at capacity.");

        using var deadline = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        try
        {
            try
            {
                await publisherGate.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new BrokerUnavailableException("Timed out waiting for the publisher.");
            }

            if (linked.IsCancellationRequested)
            {
                publisherGate.Release();
                cancellationToken.ThrowIfCancellationRequested();
                throw new BrokerUnavailableException("Timed out waiting for the publisher.");
            }

            if (transport.IsBlocked)
            {
                publisherGate.Release();
                throw new BrokerUnavailableException("RabbitMQ has blocked publishers.");
            }

            var operation = Task.Run(() =>
            {
                try
                {
                    transport.Publish(wager);
                }
                finally
                {
                    publisherGate.Release();
                }
            });

            try
            {
                await operation.WaitAsync(linked.Token);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                ObserveLateOperation(operation, wager.WagerId);
                cancellationToken.ThrowIfCancellationRequested();
                throw new BrokerUnavailableException("The broker did not confirm the wager in time.");
            }
        }
        finally
        {
            pendingSlots.Release();
        }
    }

    private void ObserveLateOperation(Task operation, Guid wagerId)
    {
        _ = operation.ContinueWith(completed =>
        {
            if (completed.IsFaulted)
                logger.LogWarning(completed.Exception, "Publishing wager {WagerId} failed after the request ended.", wagerId);
            else
                logger.LogWarning("Wager {WagerId} was confirmed after the request ended; a retry may be a duplicate.", wagerId);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
