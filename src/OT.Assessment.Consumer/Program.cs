using OT.Assessment.Consumer;
using OT.Assessment.Shared;

var builder = Host.CreateApplicationBuilder(args);
builder.AddAssessmentLogging("consumer");
builder.Services.AddSingleton<WagerStore>();
builder.Services.AddHostedService<WagerConsumer>();
var host = builder.Build();
var startupLogger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStarted.Register(() => startupLogger.LogInformation("Consumer service is online."));

await host.RunAsync();
