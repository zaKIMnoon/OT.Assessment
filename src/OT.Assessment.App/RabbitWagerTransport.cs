using System.Text.Json;
using OT.Assessment.Shared;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace OT.Assessment.App;

public interface IRabbitWagerTransport
{
    bool IsBlocked { get; }
    void Publish(CasinoWager wager);
}

public sealed class RabbitWagerTransport(IConfiguration configuration, ILogger<RabbitWagerTransport> logger)
    : IRabbitWagerTransport, IDisposable
{
    private ConnectionState? connection;
    private IModel? channel;
    private volatile string? returnReason;

    public bool IsBlocked
    {
        get
        {
            var current = Volatile.Read(ref connection);
            return current is not null && current.Connection.IsOpen && Volatile.Read(ref current.Blocked) != 0;
        }
    }

    public void Publish(CasinoWager wager)
    {
        try
        {
            EnsureChannel();
            if (IsBlocked)
                throw new BrokerUnavailableException("RabbitMQ has blocked publishers.");

            returnReason = null;
            var properties = channel!.CreateBasicProperties();
            properties.Persistent = true;
            channel.BasicPublish("", WagerQueue.Name, mandatory: true, basicProperties: properties,
                body: JsonSerializer.SerializeToUtf8Bytes(wager));
            channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
            if (returnReason is not null)
                throw new BrokerUnavailableException($"RabbitMQ could not route the wager: {returnReason}");
        }
        catch (Exception ex) when (ex is BrokerUnreachableException or OperationInterruptedException
                                   or TimeoutException or IOException or BrokerUnavailableException)
        {
            ResetConnection();
            if (ex is BrokerUnavailableException)
                throw;
            throw new BrokerUnavailableException("RabbitMQ could not confirm the wager.", ex);
        }
    }

    private void EnsureChannel()
    {
        if (connection?.Connection.IsOpen == true && channel is { IsOpen: true })
            return;

        ResetConnection();
        var factory = WagerQueue.CreateFactory(configuration);
        factory.AutomaticRecoveryEnabled = false;
        factory.RequestedConnectionTimeout = TimeSpan.FromSeconds(3);
        factory.HandshakeContinuationTimeout = TimeSpan.FromSeconds(3);
        factory.ContinuationTimeout = TimeSpan.FromSeconds(3);
        factory.SocketWriteTimeout = TimeSpan.FromSeconds(3);
        var current = new ConnectionState(factory.CreateConnection(), logger);
        Volatile.Write(ref connection, current);
        current.Connection.ConnectionBlocked += current.OnBlocked;
        current.Connection.ConnectionUnblocked += current.OnUnblocked;
        current.Connection.ConnectionShutdown += current.OnShutdown;
        channel = current.Connection.CreateModel();
        channel.BasicReturn += (_, returned) => returnReason = returned.ReplyText;
        WagerQueue.Declare(channel);
        channel.ConfirmSelect();
    }

    private void ResetConnection()
    {
        var oldConnection = Interlocked.Exchange(ref connection, null);
        var oldChannel = channel;
        channel = null;
        if (oldConnection is not null)
        {
            oldConnection.Connection.ConnectionBlocked -= oldConnection.OnBlocked;
            oldConnection.Connection.ConnectionUnblocked -= oldConnection.OnUnblocked;
            oldConnection.Connection.ConnectionShutdown -= oldConnection.OnShutdown;
            oldConnection.Connection.Abort(TimeSpan.FromMilliseconds(100));
            oldConnection.Connection.Dispose();
        }
        oldChannel?.Dispose();
    }

    public void Dispose() => ResetConnection();

    private sealed class ConnectionState(IConnection connection, ILogger logger)
    {
        public IConnection Connection { get; } = connection;
        public int Blocked;

        public void OnBlocked(object? sender, ConnectionBlockedEventArgs args)
        {
            Interlocked.Exchange(ref Blocked, 1);
            logger.LogWarning("RabbitMQ blocked publishing: {Reason}", args.Reason);
        }

        public void OnUnblocked(object? sender, EventArgs args)
        {
            Interlocked.Exchange(ref Blocked, 0);
            logger.LogInformation("RabbitMQ unblocked publishing.");
        }

        public void OnShutdown(object? sender, ShutdownEventArgs args)
        {
            Interlocked.Exchange(ref Blocked, 0);
            logger.LogWarning("RabbitMQ publisher connection closed: {Reason}", args.ReplyText);
        }
    }
}
