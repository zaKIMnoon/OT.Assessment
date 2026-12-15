using System.Text.Json;
using OT.Assessment.Shared;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace OT.Assessment.Consumer;

public sealed class WagerConsumer(
    IConfiguration configuration,
    ILogger<WagerConsumer> logger,
    IHostApplicationLifetime lifetime,
    WagerStore store) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var connection = WagerQueue.CreateFactory(configuration).CreateConnection();
        using var channel = connection.CreateModel();
        WagerQueue.Declare(channel);
        channel.BasicQos(0, 32, false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, delivery) =>
        {
            try
            {
                var wager = JsonSerializer.Deserialize<CasinoWager>(delivery.Body.Span)
                    ?? throw new InvalidOperationException("Received an empty wager.");
                if (!wager.IsValid())
                    throw new InvalidOperationException("Received an invalid wager.");

                await store.SaveAsync(wager, stoppingToken);
                channel.BasicAck(delivery.DeliveryTag, false);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to process wager; stopping so the unacknowledged message can be retried.");
                lifetime.StopApplication();
            }
        };
        channel.BasicConsume(WagerQueue.Name, autoAck: false, consumer);
        logger.LogInformation("Listening for casino wagers.");
        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
