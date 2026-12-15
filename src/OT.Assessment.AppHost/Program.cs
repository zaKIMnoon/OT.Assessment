var builder = DistributedApplication.CreateBuilder(args);

Console.WriteLine("[Aspire] Starting resources: sqlserver, rabbitmq, elasticsearch, logstash, kibana, api, consumer...");
Console.WriteLine("[Aspire] API Swagger UI will be available at: http://localhost:5000/swagger");

var schema = string.Join(Environment.NewLine,
    File.ReadLines(Path.Combine(AppContext.BaseDirectory, "DatabaseGenerate.sql"))
        .Select(line => line.StartsWith(":r ", StringComparison.OrdinalIgnoreCase)
            ? File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
                line[3..].Trim().Replace('/', Path.DirectorySeparatorChar)))
            : line));

var database = builder.AddSqlServer("sqlserver")
    .WithDataVolume()
    .AddDatabase("Database", "OT_Assessment_DB")
    .WithCreationScript(schema);

var rabbitUser = builder.AddParameter("rabbit-user", "assessment");
var rabbit = builder.AddRabbitMQ("RabbitMQ", userName: rabbitUser)
    .WithManagementPlugin()
    .WithImageTag("3.13-management")
    .WithDataVolume();

var elasticsearch = builder.AddContainer("elasticsearch", "elasticsearch/elasticsearch", "8.17.10")
    .WithImageRegistry("docker.elastic.co")
    .WithEnvironment("discovery.type", "single-node")
    .WithEnvironment("xpack.security.enabled", "false")
    .WithEnvironment("ES_JAVA_OPTS", "-Xms512m -Xmx512m")
    .WithVolume("ot-assessment-aspire-elasticsearch", "/usr/share/elasticsearch/data")
    .WithHttpEndpoint(targetPort: 9200, name: "http")
    .WithHttpHealthCheck("/");

var pipeline = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "infra", "logstash", "pipeline"));
var logstash = builder.AddContainer("logstash", "logstash/logstash", "8.17.10")
    .WithImageRegistry("docker.elastic.co")
    .WithBindMount(pipeline, "/usr/share/logstash/pipeline", isReadOnly: true)
    .WithEnvironment("ELASTICSEARCH_HOSTS", elasticsearch.GetEndpoint("http"))
    .WithEnvironment("LS_JAVA_OPTS", "-Xms512m -Xmx512m")
    .WithHttpEndpoint(targetPort: 8080, name: "http")
    .WaitFor(elasticsearch);

builder.AddContainer("kibana", "kibana/kibana", "8.17.10")
    .WithImageRegistry("docker.elastic.co")
    .WithEnvironment("ELASTICSEARCH_HOSTS", elasticsearch.GetEndpoint("http"))
    .WithHttpEndpoint(targetPort: 5601, name: "http")
    .WaitFor(elasticsearch);

builder.AddProject<Projects.OT_Assessment_App>("api")
    .WithReference(database)
    .WithReference(rabbit)
    .WithEnvironment("Logging__LogstashUrl", logstash.GetEndpoint("http"))
    .WithHttpEndpoint(port: 5000, isProxied: false)
    .WithUrlForEndpoint("http", endpoint => new() { Url = "/swagger", DisplayText = "Swagger UI" })
    .WithHttpHealthCheck("/swagger/index.html")
    .WaitFor(database)
    .WaitFor(rabbit);

builder.AddProject<Projects.OT_Assessment_Consumer>("consumer")
    .WithReference(database)
    .WithReference(rabbit)
    .WithEnvironment("Logging__LogstashUrl", logstash.GetEndpoint("http"))
    .WaitFor(database)
    .WaitFor(rabbit);

builder.Build().Run();
