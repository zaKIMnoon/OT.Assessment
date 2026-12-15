# Online Betting Data Capture and Analytics

This .NET 10 solution receives casino wager events, queues them for asynchronous persistence, and exposes player wager and spending queries. It includes local orchestration, API documentation, test tools and structured logging.

## What is implemented

- **API:** validates wagers and publishes them to RabbitMQ, returning `202 Accepted` after a routed publisher confirmation. Provides player wager pagination and top-spender queries backed by SQL Server.
- **Consumer:** reads the durable `casino-wagers` queue, stores wagers in SQL Server and acknowledges deliveries after successful processing. Duplicate wager IDs do not create duplicate rows.
- **Database:** a wager table, query index and stored procedures, initialized by `DatabaseGenerate.sql`; Dapper is used for database access.
- **Local infrastructure:** Aspire runs the API, consumer, SQL Server, RabbitMQ and the ELK stack. Docker Compose provides an alternative infrastructure-only setup.
- **Observability:** console logs and optional structured logs through Logstash to Elasticsearch and Kibana, plus the Aspire and RabbitMQ dashboards.
- **Testing:** unit and API tests, optional SQL integration and end-to-end smoke tests, a request file and an NBomber load tester.

```mermaid
flowchart LR
	Client -->|POST| API
	API -->|Persistent message| RabbitMQ
	RabbitMQ --> Consumer
	Consumer -->|Insert| SQLServer
	Consumer -->|Acknowledge| RabbitMQ
	Client -->|GET| API
	API -->|Query| SQLServer
	API -.-> Logstash
	Consumer -.-> Logstash
	Logstash --> Elasticsearch --> Kibana
```

## API at a glance

| Method | Route | Description |
| --- | --- | --- |
| POST | `/api/player/casinowager` | Submit a wager. Returns `202` after broker confirmation; `400` for invalid input; `503` with `Retry-After` for known broker/publisher failures. |
| GET | `/api/player/{playerId}/casino?page=1&pageSize=10` | Get a player's wager page. `playerId` is the wager's `accountId`. |
| GET | `/api/player/topSpenders?count=10` | Get players ranked by total amount spent. |

Pagination is one-based; page size and count default to 10 and are limited to 1-1000. Query results include only processed wagers, so a `202` does not mean the row is immediately available. Retry the same wager with the same `wagerId`; a different payload with an existing ID is not treated as an update or reported as a conflict. See [Design](DESIGN.md) for failure and duplicate behavior.

Swagger is available at [http://localhost:5000/swagger](http://localhost:5000/swagger) when using Aspire, including a dashboard link. The API launch profile opens Swagger automatically. Use [the HTTP request file](src/OT.Assessment.App/OT.Assessment.App.http) for example POST and GET requests.

## Getting started

From the repository root, with the .NET 10 SDK, Aspire CLI and Docker Desktop (Linux containers) installed:

```powershell
aspire run --apphost .\src\OT.Assessment.AppHost\OT.Assessment.AppHost.csproj
```

Wait for the database initialization and resources to become ready before submitting wagers. For credentials, Compose, alternate ports, testing and troubleshooting, follow the [setup guide](SETUP.md). The ELK configuration is for local development only and must not be exposed to untrusted networks.

## Documentation

- [Setup and testing](SETUP.md) - prerequisites, Aspire, Compose, database initialization and test commands.
- [Design](DESIGN.md) - data flow, validation, retries, duplicates and limitations.
- [Monitoring](MONITORING.md) - dashboards, queue and log checks, troubleshooting and load-test reconciliation.
- [Historical assessment brief and previous README](ASSESSMENT-ORIGINAL.md) - retained for context; its setup instructions may be outdated.
- [Historical submission notes](Notes.md) - prior observations; use the guides above for current instructions.
