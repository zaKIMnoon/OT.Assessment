using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Debugging;
using Serilog.Events;

namespace OT.Assessment.Shared;

public static class AssessmentLogging
{
    public static void AddAssessmentLogging(this IHostApplicationBuilder builder, string serviceName)
    {
        var logstashUrl = builder.Configuration["Logging:LogstashUrl"];
        if (!string.IsNullOrEmpty(logstashUrl) &&
            (!Uri.TryCreate(logstashUrl, UriKind.Absolute, out var uri) ||
             (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
            throw new InvalidOperationException("Logging:LogstashUrl must be an absolute HTTP or HTTPS URL.");

        SelfLog.Enable(TextWriter.Synchronized(Console.Error));
        builder.Logging.ClearProviders();
        builder.Services.AddSerilog((_, logger) =>
        {
            logger.MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Service", serviceName)
                .WriteTo.Console();

            if (!string.IsNullOrEmpty(logstashUrl))
                logger.WriteTo.Http(requestUri: logstashUrl, queueLimitBytes: 5_000_000);
        });
    }
}
