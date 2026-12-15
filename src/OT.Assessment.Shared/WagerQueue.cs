using Microsoft.Extensions.Configuration;
using RabbitMQ.Client;

namespace OT.Assessment.Shared;

public static class WagerQueue
{
    public const string Name = "casino-wagers";

    public static ConnectionFactory CreateFactory(IConfiguration configuration)
    {
        var factory = new ConnectionFactory { DispatchConsumersAsync = true };
        var connectionString = configuration.GetConnectionString("RabbitMQ");
        if (!string.IsNullOrEmpty(connectionString))
            factory.Uri = new Uri(connectionString, UriKind.Absolute);
        else
        {
            factory.HostName = configuration["RabbitMQ:Host"] ?? "localhost";
            factory.UserName = configuration["RabbitMQ:Username"] ?? "guest";
            factory.Password = configuration["RabbitMQ:Password"] ?? "guest";
        }
        return factory;
    }

    public static void Declare(IModel channel) =>
        channel.QueueDeclare(Name, durable: true, exclusive: false, autoDelete: false);
}
