# Setup and testing

Run commands in PowerShell from the repository root. Install the .NET 10 SDK and Docker Desktop with Linux containers. Aspire requires the Aspire CLI; the SQL integration script additionally requires `sqlcmd` and a SQL Server login with database creation and deletion permissions.

The Elasticsearch, Logstash and Kibana configuration is for local development only: authentication and TLS are disabled. Do not expose it to untrusted networks.

## Option 1: Aspire

```powershell
aspire run --apphost .\src\OT.Assessment.AppHost\OT.Assessment.AppHost.csproj
```

Aspire starts the API, consumer, SQL Server, RabbitMQ and ELK resources, provides resource links in its dashboard, and applies the database creation script. Passwords are stored in the AppHost's local user secrets. Check the SQL Server resource logs for successful initialization before sending wagers. The API is at `http://localhost:5000`; its Swagger UI is at `http://localhost:5000/swagger` and is also linked from the API resource in the dashboard. Stop the AppHost with Ctrl+C.

## Option 2: Docker Compose and local .NET processes

Compose runs the infrastructure only. Choose a SQL Server password meeting its complexity requirements and start the services:

```powershell
$env:RABBITMQ_USER = 'assessment'
$env:RABBITMQ_PASSWORD = Read-Host 'Choose a RabbitMQ password'
$env:SQL_SA_PASSWORD = Read-Host 'Choose a SQL Server SA password'
docker compose up -d
if ($LASTEXITCODE -ne 0) { throw 'Compose failed to start.' }
docker compose wait sqlserver-init
if ($LASTEXITCODE -ne 0) { throw 'Could not wait for database initialization.' }
$init = docker compose ps -a --format json sqlserver-init | ConvertFrom-Json
if ($LASTEXITCODE -ne 0 -or -not $init -or $init.State -ne 'exited' -or $init.ExitCode -ne 0) { throw 'Database initialization failed; check docker compose logs sqlserver-init.' }
docker compose exec rabbitmq rabbitmq-diagnostics -q ping
if ($LASTEXITCODE -ne 0) { throw 'RabbitMQ is not ready; wait and retry the readiness check.' }
```

The initializer waits for SQL Server and applies the schema. On failure inspect `docker compose logs sqlserver-init` and `docker compose ps -a sqlserver-init`. To reapply the scripts, retain the same environment variables and run `docker compose run --rm sqlserver-init`, checking its exit status.

In **each** of two separate application terminals, set the same RabbitMQ and SQL credentials and the Logstash URL:

```powershell
$env:RabbitMQ__Username = 'assessment'
$env:RabbitMQ__Password = Read-Host 'RabbitMQ password'
$sqlPassword = Read-Host 'SQL Server SA password'
$connection = New-Object System.Data.Common.DbConnectionStringBuilder
$connection['Server'] = 'localhost,1433'
$connection['Database'] = 'OT_Assessment_DB'
$connection['User ID'] = 'sa'
$connection['Password'] = $sqlPassword
$connection['TrustServerCertificate'] = 'True'
$env:ConnectionStrings__Database = $connection.ConnectionString
$env:Logging__LogstashUrl = 'http://localhost:8080'
```

Start one process in each terminal:

```powershell
dotnet run --project .\src\OT.Assessment.Consumer\OT.Assessment.Consumer.csproj
```

```powershell
dotnet run --project .\src\OT.Assessment.App\OT.Assessment.App.csproj --no-launch-profile
```

The last command uses the API's configured `http://localhost:5000` URL. With the API launch profile instead, the application uses `https://localhost:18062` and `http://localhost:18063` and opens Swagger in the browser. Adjust the HTTP request file, smoke test or tester URL if using a different port.

Compose exposes RabbitMQ management at `http://localhost:15672` and Kibana at `http://localhost:5601`; see [Monitoring](MONITORING.md). Stop the application processes with Ctrl+C and use `docker compose stop` to stop the infrastructure without removing its data.

## Database and persistence

`DatabaseGenerate.sql` creates the database if absent and includes table, index and stored-procedure scripts in order. Aspire expands the `:r` includes; Compose runs them through its initializer. To apply the script manually to an existing SQL Server, run from the repository root with a suitably privileged login:

```powershell
sqlcmd -S 'localhost\SQLEXPRESS' -E -b -i .\DatabaseGenerate.sql
```

The `:r` paths are relative to the current directory. Reapplying preserves existing rows but does not migrate existing table definitions or replace an existing index when its definition changes.

Aspire and Compose use separate persistent volumes. Do not run both environments simultaneously: they can compete for ports and do not share data. Stopping containers retains volumes; removing volumes deletes their data. Existing SQL and RabbitMQ volumes retain their initial credentials. Back up needed data separately; volumes are not backups.

## Verify and test

1. Open [the request file](src/OT.Assessment.App/OT.Assessment.App.http) in Visual Studio and send the POST and GET requests. Change the wager ID for a new wager and reuse it for a retry. The consumer processes messages asynchronously, so a new wager might not appear immediately.
2. Run unit and API tests without external services:

   ```powershell
   dotnet test .\test\OT.Assessment.Tests\OT.Assessment.Tests.csproj
   ```

   The SQL integration test is skipped unless configured separately. Most API tests use an in-memory server and test doubles; they do not prove live broker behavior.
3. For SQL-backed checks, use an isolated SQL Server instance with Windows authentication, `sqlcmd`, and permission to create and drop a test database:

   ```powershell
   dotnet build .\src\OT.Assessment.App\OT.Assessment.App.csproj
   .\test\sql-get-tests.ps1 -Server 'localhost\SQLEXPRESS'
   ```

   The script creates and then drops its uniquely named test database; it reports cleanup failures.
4. With the complete application running against a dedicated test database, run:

   ```powershell
   .\test\smoke.ps1
   ```

   It posts two distinct wagers and a duplicate and checks the query endpoints. It leaves the two test records in the database. Once the queue drains, check the account again to confirm the duplicate did not create an extra row. Use `-BaseUrl` if needed.
5. For a load test, ensure `Api:EndpointUri` in `test\OT.Assessment.Tester\appsettings.json` is the full POST URL; its default is `http://localhost:5000/api/player/casinowager`. Then run:

   ```powershell
   dotnet run --project .\test\OT.Assessment.Tester\OT.Assessment.Tester.csproj
   ```

   The tester schedules 7,000 wager iterations at 500 every two seconds; retries can create additional requests. Keep the consumer running until the queue drains and follow the [reconciliation steps](MONITORING.md#load-test-and-reconciliation). A test run is not proof of success until the outcomes and stored records are checked.
