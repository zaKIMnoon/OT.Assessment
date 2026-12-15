# Historical architecture and submission notes

> These notes preserve earlier observations and may contain outdated setup instructions and test results. For current information, use the [README](README.md), [setup](SETUP.md), [design](DESIGN.md), and [monitoring](MONITORING.md) guides.

## Design

```
POST -> controller -> durable RabbitMQ queue -> consumer -> SQL Server
GET  -> controller --------------------------------------> SQL Server
API and consumer logs -> Logstash -> Elasticsearch -> Kibana
```

The API validates the fields needed for the queries and waits for RabbitMQ's
publisher confirmation before returning HTTP 202. Queue and messages are
durable. The consumer acknowledges a message only after the insert succeeds.
`WagerId` is unique, so a redelivery after a successful insert does not count
twice. Use the same ID only for retries of the same event. When processing
fails, the consumer logs the error and stops; the unacknowledged message remains
available for retry after the cause is fixed and the service is restarted.
Publishing errors return an HTTP error, not a successful acceptance. As with
any timeout, an HTTP failure can be ambiguous: retry with the same wager ID
and payload.

RabbitMQ blocked/unblocked notifications and their reasons are logged. Known
broker failures, an unroutable or unconfirmed publish, and publisher saturation
return `503` with `Retry-After: 5`. A single publish may run at a time; up to
256 requests wait at most five seconds. A timed-out operation keeps the
publisher occupied until it finishes, and its late result is logged. A
permanently stuck underlying call requires an API restart. The supplied tester
retries at most three times with jitter and the identical payload, honors
`Retry-After` up to 30 seconds, and has a 60-second overall HTTP timeout.
RabbitMQ resource alarms can indicate disk or memory pressure; a generic
timeout does not identify the cause. SQL outages after a confirmed publish are
handled separately by the consumer.

The single wager table stores only fields needed by the two GET endpoints.
The API uses Dapper to call `dbo.GetPlayerWagers` and `dbo.GetTopSpenders`;
the consumer calls `dbo.InsertCasinoWager`. The insert retains explicit
`decimal(29,16)` parameter precision and duplicate-key handling.
The clustered index supports recent wagers by account; top spenders are
calculated directly from the stored amounts. A player's username is taken from
their most recent wager, with wager ID as a deterministic tie breaker.
Amounts use `decimal(29,16)`; values must be nonnegative and fit that type.
Pages are one-based, page size and top count are limited to 1-1000, and an
empty result has zero total pages. Queries reflect messages already consumed,
not necessarily all messages just accepted; count and page can also change
while ingestion continues.

## Run with Aspire

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0),
[Aspire CLI](https://aspire.dev/get-started/install-cli/), and Docker Desktop
with Linux containers. From the extracted assessment directory:

```powershell
aspire run --apphost .\src\OT.Assessment.AppHost\OT.Assessment.AppHost.csproj
```

Aspire starts the API, consumer, SQL Server, RabbitMQ, Elasticsearch, Logstash,
and Kibana. It generates SQL Server and RabbitMQ passwords in the AppHost's
local user-secrets store, creates the database and applies
`DatabaseGenerate.sql`; check the SQL Server resource logs if initialization
fails. SQL Server, RabbitMQ and Elasticsearch use persistent data volumes.
The dashboard links to Kibana, RabbitMQ management, and other resources.
The API uses `http://localhost:5000`, matching the supplied tester. Stop the
AppHost with Ctrl+C. Do not start Compose and Aspire simultaneously: they are
alternative environments and do not share data.

## Run with Compose or existing services

Requirements: .NET 10 SDK, SQL Server and RabbitMQ; `sqlcmd` is needed for
manual setup against an existing local SQL Server. Commands below
run in PowerShell from the extracted assessment directory. The supplied
configuration uses SQL Server on `localhost` with Windows integrated security
and RabbitMQ on `localhost` with `guest/guest`. For SQL Express, set
`ConnectionStrings__Database` in **both** application terminals to a
connection string with `Server=localhost\SQLEXPRESS`.

With Docker Desktop running Linux containers, start the infrastructure
services (including ELK) using the included Compose file:

```powershell
$env:RABBITMQ_USER = 'assessment'
$env:RABBITMQ_PASSWORD = Read-Host 'Choose a RabbitMQ password'
$env:SQL_SA_PASSWORD = Read-Host 'Choose a SQL Server SA password'
docker compose up -d
if ($LASTEXITCODE -ne 0) { throw 'Compose failed to start.' }
docker compose wait sqlserver-init
if ($LASTEXITCODE -ne 0) { throw 'Database initialization failed; check docker compose logs sqlserver-init.' }
docker compose exec rabbitmq rabbitmq-diagnostics -q ping
if ($LASTEXITCODE -ne 0) { throw 'RabbitMQ is not ready; wait and retry the readiness check.' }
```

Choose a SQL Server password meeting its complexity requirements. The
`sqlserver-init` service waits for SQL Server and applies the database scripts;
inspect `docker compose logs sqlserver-init` and
`docker compose ps -a sqlserver-init` on failure. In **each** of
the two application terminals, set these values to the same ones chosen above
(use `Read-Host` rather than saving passwords in source control):

```powershell
$env:RabbitMQ__Username = 'assessment'
$env:RabbitMQ__Password = Read-Host 'RabbitMQ password'
$sqlPassword = Read-Host 'SQL Server SA password'
$env:ConnectionStrings__Database = "Server=localhost,1433;Database=OT_Assessment_DB;User ID=sa;Password=$sqlPassword;TrustServerCertificate=True"
$env:Logging__LogstashUrl = 'http://localhost:8080'
```

Compose initializes SQL automatically; use
`docker compose run --rm sqlserver-init` to reapply it. Aspire also applies the scripts on SQL resource
startup. The scripts create the database and table if absent and create or
update the stored procedures without erasing data. A persistent SQL Server
volume retains its SA password, even if a different environment value is
provided later. RabbitMQ's initial credentials likewise apply to a new volume.
Compose and Aspire have separate volumes; stopping the containers retains their
data, while removing the volumes deletes it. A volume is not a backup.

For an existing local SQL Server, run the sqlcmd entry point from the assessment
root. The login must have permission to create a database and create or alter
procedures:

```powershell
# Windows-integrated local SQL Server:
sqlcmd -S localhost -E -b -i .\DatabaseGenerate.sql
```

For SQL Express change `-S localhost` to `-S 'localhost\SQLEXPRESS'`.
`DatabaseGenerate.sql` includes the ordered files in `Database\Tables`,
`Database\Indexes`, and `Database\StoredProcedures`; no views are currently
needed. The `:r` paths are relative to the current working directory. Aspire
expands the same list because its SQL runner does not process sqlcmd `:r`
directives. Reapplying does not migrate existing table definitions or replace
indexes whose definitions have changed.

Start these in separate terminals, after setting any required environment
variables in each:

```powershell
dotnet run --project .\src\OT.Assessment.Consumer\OT.Assessment.Consumer.csproj
dotnet run --project .\src\OT.Assessment.App\OT.Assessment.App.csproj
```

The API listens on `http://localhost:5000`. The supplied tester has been
configured to use its required POST endpoint:

```powershell
dotnet run --project .\test\OT.Assessment.Tester\OT.Assessment.Tester.csproj
```

GET examples:

```powershell
Invoke-RestMethod 'http://localhost:5000/api/player/topSpenders?count=10'
Invoke-RestMethod 'http://localhost:5000/api/player/<accountId>/casino?page=1&pageSize=10'
```

Run the unit, controller and logging tests (no running SQL Server, RabbitMQ or
ELK stack is required):

```powershell
dotnet test .\test\OT.Assessment.Tests\OT.Assessment.Tests.csproj
```

Most API tests use an in-memory ASP.NET Core test server and replace the
publisher and SQL queries with test doubles. One also exercises a real
connection attempt to an unavailable local broker port. These tests do not
verify RabbitMQ alarm handling or SQL Server behavior. The SQL integration test
is skipped unless launched by the isolated database script below.
Unit tests cover wager validation, configuration and the assessment payload.
The logging test sends a structured event to an ephemeral local HTTP listener,
not to a real ELK stack.

For SQL-backed stored procedure, Dapper insert and GET integration checks with
Windows authentication, build the API and run the script below. It creates a
uniquely named temporary database, reapplies the schema to check upgrade
behavior, and drops only that database afterward. If cleanup fails, the script
reports its exact name. The login needs database creation and deletion
permissions; pass your SQL Server instance name as appropriate.

```powershell
dotnet build .\src\OT.Assessment.App\OT.Assessment.App.csproj
.\test\sql-get-tests.ps1 -Server 'localhost\SQLEXPRESS'
```

With the API, consumer and infrastructure running, run the end-to-end smoke
checks below. They submit two new wagers and a duplicate, check pagination and
top-spender ordering, and leave the two test records in the database. Use a
dedicated test database. Wait for the queue to drain and check the test account
again to confirm the duplicate was processed without creating a third row.

```powershell
.\test\smoke.ps1
```

Docker's RabbitMQ management UI is `http://localhost:15672`, using the chosen
RabbitMQ credentials. Compose volumes retain queue, database and Elasticsearch
data across restarts. Do not remove the volumes if the data is needed.

## View logs

Both services write structured Serilog events to the console and, when
`Logging:LogstashUrl` is configured, send batches to Logstash over HTTP.
Aspire configures this automatically; for Compose set the environment variable
shown above in **each** application terminal. Without the setting, logging
remains console-only. Logstash forwards events to Elasticsearch indices named
`assessment-logs-*`.

Open Kibana at `http://localhost:5601` for Compose or follow the Kibana link in
the Aspire dashboard. In Kibana, create a data view named
`assessment-logs-*`, choose `@timestamp` as its time field, then open Discover.
Generate a wager or trigger an invalid request to see API events; the consumer
logs startup and processing errors. Events include a `Service` property
identifying `api` or `consumer`. Logs are delivered on a best-effort basis:
the in-memory queue is bounded and logs can be lost when full or on process
termination. Sink errors are written to standard error. Do not rely on ELK
logging as an audit trail.

This ELK configuration is **local development only**: authentication and TLS
are disabled. Never expose it to an untrusted network. Elasticsearch and
Logstash require additional memory and may require Docker/WSL's
`vm.max_map_count` to meet Elasticsearch's documented minimum.

## Benchmark and reconciliation

The supplied tester is configured for 7,000 distinct wager iterations; retries
can send additional HTTP requests, and each iteration records its final result.
Before a clean test,
record the existing row count; do not clear someone else's database or queue.
Keep the consumer running after the tester finishes, until the management UI
shows zero ready and zero unacknowledged messages. Record tester successes and
failures, consumer errors, start time, and time when the queue drains. Compare
the increase in unique database rows with the number of successful, distinct
wager submissions. Investigate failed and timed-out submissions separately:
some may have been accepted despite the missing confirmation.

```sql
SELECT COUNT_BIG(*) AS Wagers FROM dbo.CasinoWager;
SELECT TOP (10) AccountId, SUM(Amount) AS TotalAmountSpend
FROM dbo.CasinoWager GROUP BY AccountId ORDER BY TotalAmountSpend DESC;
```

Exercise both GET endpoints during ingestion and compare their final results
against SQL after draining. Investigate any HTTP failures, duplicate IDs, or
consumer errors rather than assuming a zero queue implies success.

**Results:** API, unit and logging tests, the AppHost and consumer builds, and
the split SQL schema, Dapper and GET checks passed locally against an isolated
SQL Express database. The Aspire manifest was generated
without running containers; the AppHost build reported ASPIRE010 because the
Aspire CLI bundle was unavailable. Docker, RabbitMQ and the Aspire CLI were not
available in the development environment, so Compose initialization, full
Aspire/ELK startup and load-test reconciliation remain unverified. Record the actual success/failure
counts and drain time here after running the benchmark.

## Production improvements

Use managed secrets, restricted users, TLS, authentication and authorization.
Add monitoring for queue depth, retries and processing latency; isolate poison
messages with an operationally visible dead-letter process. Load-test and
consider batching or multiple consumers if throughput requires it. Add
integration tests against disposable SQL Server and RabbitMQ instances.
Publisher confirms provide at-least-once delivery, not exactly-once delivery;
stronger business-level duplicate detection would compare retried payloads.