using OT.Assessment.App;
using OT.Assessment.Shared;

var builder = WebApplication.CreateBuilder(args);
builder.AddAssessmentLogging("api");
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<IRabbitWagerTransport, RabbitWagerTransport>();
builder.Services.AddSingleton<IWagerPublisher, WagerPublisher>();
builder.Services.AddSingleton<IPlayerQueries, PlayerQueries>();
var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();

var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
app.Lifetime.ApplicationStarted.Register(() =>
{
    var swaggerUrls = app.Urls.Select(url => $"{url.TrimEnd('/')}/swagger");
    startupLogger.LogInformation("API service is online. Swagger UI endpoint(s): {SwaggerUrls}", string.Join(", ", swaggerUrls));
});

app.MapControllers();
app.Run();

public partial class Program;
