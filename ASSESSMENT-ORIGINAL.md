# Historical README and assessment brief

> This is a snapshot retained for context. Its setup instructions and links may be outdated. For current information, see the [README](README.md), [setup](SETUP.md), [design](DESIGN.md), and [monitoring](MONITORING.md) guides.

## Solution design

The API publishes casino wagers to RabbitMQ; the consumer stores them in SQL
Server. The API and consumer use Dapper to call SQL Server stored procedures;
GET requests read SQL Server directly. The API and consumer can send
structured logs through Logstash to Elasticsearch for viewing in Kibana.
Aspire orchestrates the application and its resources; Compose is an
alternative for running the infrastructure.

```mermaid
flowchart LR
    Client["Client or load tester"] -->|POST wager| API["API controller"]
    API -->|Persistent message| Rabbit["RabbitMQ queue"]
    Rabbit -->|Delivery| Consumer["Consumer"]
    Consumer -->|Insert wager| SQL["SQL Server"]
    Consumer -->|Acknowledge after insert| Rabbit
    Client -->|GET wagers or top spenders| API
    API -->|Read| SQL
    API -.->|Logs| Logstash["Logstash"]
    Consumer -.->|Logs| Logstash
    Logstash --> Elastic["Elasticsearch"]
    Elastic --> Kibana["Kibana"]
```

The API returns `202 Accepted` after a routed publisher confirmation. The consumer
acknowledges a delivery only after the database insert succeeds. Retried
deliveries with the same `wagerId` do not create a second row. Reads are
eventually consistent: a recently accepted wager may still be in the queue.

## Setup

Run the commands below in PowerShell from the extracted `ot-backend-assessment`
root, where `compose.yaml` and `DatabaseGenerate.sql` are located. The ELK
configuration is **for local development only**: authentication and TLS are
disabled. Do not expose it to untrusted networks.

### Option 1: Aspire

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0),
[Aspire CLI](https://aspire.dev/get-started/install-cli/), and Docker Desktop
with Linux containers. Start the entire application:

```powershell
aspire run --apphost .\src\OT.Assessment.AppHost\OT.Assessment.AppHost.csproj
```

Aspire starts the API, consumer, SQL Server, RabbitMQ and ELK resources. It
generates credentials in the AppHost's local user-secrets store and applies
the scripts listed in `DatabaseGenerate.sql`. Check the SQL Server resource
logs for successful completion of the custom creation script before submitting
wagers; inspect those logs if initialization fails. Use the dashboard links
for Kibana, RabbitMQ, and the API's Swagger UI. Swagger is also available at
`http://localhost:5000/swagger`. When launching the API project directly with
its launch profile, the browser opens Swagger automatically.

### Option 2: Docker Compose and local .NET processes

Install the .NET 10 SDK and Docker Desktop with Linux containers.
Start the infrastructure with development credentials:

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

Choose a SQL Server password that meets its complexity requirements. The
one-shot `sqlserver-init` service waits for SQL Server and initializes the
database. Check that `docker compose wait` succeeds before starting the API
and consumer. If setup fails, inspect the logs:

```powershell
docker compose logs sqlserver-init
docker compose ps -a sqlserver-init
```

To reapply the scripts to an existing Compose database, use the same environment
variables and run `docker compose run --rm sqlserver-init`. Check its exit
status and logs for errors.

In **each** of two application terminals, configure the same credentials and
the Logstash endpoint:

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

Start the consumer and API in separate terminals:

```powershell
dotnet run --project .\src\OT.Assessment.Consumer\OT.Assessment.Consumer.csproj
dotnet run --project .\src\OT.Assessment.App\OT.Assessment.App.csproj
```

Do not run Compose and Aspire simultaneously; they use separate data and can
compete for ports. For Compose, RabbitMQ management is at
`http://localhost:15672` and Kibana is at `http://localhost:5601`. In Kibana
create a data view for `assessment-logs-*` using `@timestamp`.

### Database scripts and persistent data

`DatabaseGenerate.sql` creates the database if absent and runs the scripts in
order:

1. `Database/Tables/` creates the wager table if absent.
2. `Database/Indexes/` creates its index if absent.
3. `Database/StoredProcedures/` creates or updates each stored procedure.

There are currently no views; if added, include their scripts in
`DatabaseGenerate.sql` before procedures that depend on them. Reapplying the scripts does not erase wager data,
but it does not migrate an existing table or replace an existing index with a
changed definition. For an existing local SQL Server, install `sqlcmd` and run
from the assessment root, for example:

```powershell
sqlcmd -S 'localhost\SQLEXPRESS' -E -b -i .\DatabaseGenerate.sql
```

The login needs permission to create the database and its objects. The `:r`
includes are relative to the current working directory. Aspire expands the
same include list when starting its SQL resource; Compose runs it in the
initializer container.

SQL Server, RabbitMQ and Elasticsearch use persistent named volumes in both
setups. Compose and Aspire use separate volumes, so they do not share data.
Stopping containers does not remove those volumes; removing volumes deletes
their data. A persistent SQL Server volume retains its original SA password,
even if a different password is supplied later. Likewise, RabbitMQ's initial
credentials apply to a new data volume. Keep the corresponding credentials
available and back up data separately if needed; a local volume is not a backup.

### Tests and load test

The API listens at `http://localhost:5000`. Use
[`OT.Assessment.App.http`](src/OT.Assessment.App/OT.Assessment.App.http) in
Visual Studio to submit a wager and query both GET endpoints. The file also
notes the URL for running the API directly with its launch profile.

Run the unit and API tests without external services:

```powershell
dotnet test .\test\OT.Assessment.Tests\OT.Assessment.Tests.csproj
```

With the API and consumer running, run the supplied tester:

```powershell
dotnet run --project .\test\OT.Assessment.Tester\OT.Assessment.Tester.csproj
```

The tester is configured for the wager POST endpoint and currently sends
7,000 distinct wager iterations; retries can generate additional HTTP requests.
Each iteration reports its final outcome. Keep the consumer running until the queue drains, then
reconcile successful submissions with database rows. See [Notes.md](Notes.md)
for SQL checks, logging details, and additional integration tests.

## Retry when RabbitMQ is unavailable

RabbitMQ can notify a publisher that its connection is blocked
when a memory or disk watermark is reached. A timeout alone does not establish
which resource caused the problem. SQL Server failures are separate: an
accepted message can remain queued while the consumer cannot write it.

```mermaid
sequenceDiagram
    participant Client
    participant API as API controller and publisher
    participant Broker as RabbitMQ

    Client->>API: POST wager with wagerId
    alt Publisher already blocked
        API-->>Client: 503 Service Unavailable and Retry-After
        Client->>Client: Wait with backoff and jitter
        Client->>API: Retry the same wager with the same wagerId
    else Publisher available
        API->>Broker: Publish persistent message with mandatory routing
        alt Broker confirms and message was routed
            Broker-->>API: Publisher confirmation
            API-->>Client: 202 Accepted
        else Blocked, unavailable, or confirmation times out
            Broker-->>API: Blocked notification or no confirmation
            API-->>Client: 503 Service Unavailable and Retry-After
            Client->>Client: Wait with backoff and jitter
            Client->>API: Retry the same wager with the same wagerId
        end
    end
```

Clients may also retry after an ambiguous client timeout. A timeout does **not**
prove the message was rejected: the
broker may have accepted it before the response was lost. Clients must reuse
the same `wagerId` for retries of the same payload. The current database
uniqueness constraint prevents duplicate rows, but it does not detect a
different payload incorrectly reusing an existing ID.

The API tracks connection-blocked and unblocked notifications and logs the
broker's reason. It returns `503` with `Retry-After: 5` for known broker
failures, unroutable messages, publisher saturation, or an unconfirmed publish.
At most 256 requests can wait for the single publisher; the API waits up to
five seconds per request, including time waiting for the publisher. A timed-out
publish can continue in the background, but retains exclusive access until it
finishes; late success or failure is logged. If the underlying RabbitMQ call
never finishes, further publishes cannot proceed until the API is restarted.
Connections are established lazily and recreated after expected broker errors.

The supplied tester retries a `503`, connection failure, or per-attempt timeout
up to three times, using the same serialized payload and exponential backoff
with jitter. It waits at least `Retry-After`; if the requested delay exceeds
30 seconds, it stops instead of retrying early. Each attempt has a ten-second
response-header deadline and the overall HTTP operation has a 60-second
timeout. Other clients must implement their own bounded retry behavior.
Retries may still fail; inspect final outcomes and reconcile distinct IDs,
including ambiguous failures, rather than assuming every failed request was
rejected.

The automated tests cover the API response, an unavailable local broker port,
publisher blocking and recovery using a test double, and client retries. Actual
RabbitMQ memory/disk alarms and end-to-end duplicate handling during retries
still need verification against a live broker and SQL Server.

## Original assessment requirements

## Scenario
In the dynamic world of online betting, capturing and analyzing data is paramount for business success. Every time a player initiates a spin in a casino game, it's essential to capture and store relevant data. This project aims to develop an API and service capable of receiving, storing, and retrieving player casino data.

## Purpose of the Assessment
Your solution should showcase your experience, standards, and passion for software development. Submit work that reflects the quality we can expect from you if you join our team.

The tester is provided. You must implement the API, consumer service, and database schema, including the database creation script and setup instructions.

Good luck and have fun.

## Pre-Requisites
- **Project Boilerplate:** Download and extract [ot-backend-assessment.zip](../ot-backend-assessment.zip). Open the extracted `ot-backend-assessment` folder containing `src`, `test`, and this README. Run the commands below from that folder.

- **Message Bus:** RabbitMQ, Kafka, Redis, etc.

    Document your message bus setup in the submission notes. For example, describe how to run a local RabbitMQ instance on `localhost` with credentials `guest/guest`.

    > [Run RabbitMQ Windows Service](https://www.rabbitmq.com/docs/install-windows#installer) or
 
    > [Docker Compose Rabbit Image](docker/RabbitMQ/docker-up.bat)
- **SQL Server:** Setup a local [SQL Server Developer Edition](https://www.microsoft.com/en-za/sql-server/sql-server-downloads) or docker compose with the connection string: `"SERVER=localhost; DATABASE=OT_Assessment_DB; Integrated Security=SSPI;"`.


## Requirements Tasks
### 1. .NET API
The API (OT.Assessment.App) must at least include the following endpoints:
- **POST** `api/player/casinowager`: Receives player casino wager events and publishes them to your chosen message bus (RabbitMQ, Kafka, Redis, etc.).
    ```json
    {
      "wagerId": "aa6700eb-1a06-483e-9739-d293dc7a9383",
      "theme": "adventure",
      "provider": "Ergonomic Soft Fish",
      "gameName": "Ergonomic Granite Cheese",
      "transactionId": "410b7161-3473-4d74-85c3-a533d050a9d3",
      "brandId": "8a2016f8-c4c4-471f-9a9c-337a54664650",
      "accountId": "5ac75fec-23e9-27d1-b660-179eee70003d",
      "Username": "Jay.Bernhard67",
      "externalReferenceId": "0267dbca-2760-4a9e-ab42-5ce766fa8ca0",
      "transactionTypeId": "8aaece0c-5d53-4225-a937-adb454c4da31",
      "amount": 38273.974454660885,
      "createdDateTime": "2024-05-04T02:25:05.9906387+02:00",
      "numberOfBets": 3,
      "countryCode": "BS",
      "sessionData": "Central Chile Awesome Cotton Gloves cross-platform Handmade Rubber Shoes portals leading-edge Coordinator Data Producer end-to-end encoding Gorgeous Clothing View Health, Outdoors & Music embrace Metrics Facilitator morph",
      "duration": 1827254
    }
    ```
- **GET** `api/player/{playerId}/casino?pageSize=10&page=1`: Returns a paginated list of the latest casino wagers for a specific player. The `{playerId}` route parameter is the `accountId` supplied in the wager payload.
    ```json
    {
      "data": [
        {
          "wagerId": "aa6700eb-1a06-483e-9739-d293dc7a9383",
          "game": "Ergonomic Granite Cheese",
          "provider": "Ergonomic Soft Fish",
          "amount": 500,
          "createdDate": "2024-09-10T07:25:13.577Z"
        },
        {
          "wagerId": "aa6700eb-1a06-483e-9739-d293dc7a9383",
          "game": "Test",
          "provider": "Test",
          "amount": 250,
          "createdDate": "2024-09-10T07:25:13.577Z"
        },
        //etc
      ],
      "page": 1,
      "pageSize": 10,
      "total": 35,
      "totalPages": 4
    }
    ```
- **GET** `api/player/topSpenders?count=10`: Returns the top {count} players based on total spending. Highest to Lowest.
    ```json
    [
      {
        "accountId": "3fa85f64-5717-4562-b3fc-2c963f66afa6",
        "username": "testUser1",
        "totalAmountSpend": 150
      },
      {
        "accountId": "aa6700eb-5717-4562-b3fc-2c963f66bev7",
        "username": "testUser21",
        "totalAmountSpend": 100
      },
      //etc
    ]
    ```

### 2. .NET Service
This service (OT.Assessment.Consumer) needs to consume messages published to the aforementioned queue and store consumed messages in the SQL database.

### 3. SQL Database
Design the tables, indexes, keys, stored procedures, etc. necessary to store and retrieve the data required above. Follow database best practices and minimise unnecessary duplication. Not all payload fields need to be stored; use your discretion to retain the data needed to meet the requirements.

**DatabaseGenerate.sql**: Populate the file in the root of the directory with the necessary statements to recreate the database.

### 4. Benchmark and Test
Test your application by running the <b>OT.Assessment.Tester</b>.

The tester requires the **.NET 10 SDK** and uses **Bogus** to generate casino wager data and **NBomber** to send it to your API.

1. First, run the API Application and the Consumer Service simultaneously.
2. Edit [test/OT.Assessment.Tester/appsettings.json](test/OT.Assessment.Tester/appsettings.json) and set `Api:EndpointUri` to the full URL of your running API's casino wager POST endpoint, including its scheme, port, and route. For the required assessment route, for example:
   ```json
   {
     "Api": {
       "EndpointUri": "http://localhost:5000/api/player/casinowager"
     }
   }
   ```
   The supplied setting is `http://localhost:5000/api`. Replace it with your actual wager endpoint before running the tester. The tester posts directly to `Api:EndpointUri` as configured; it does not append `/player/casinowager` or any other route. Use an absolute `http://` or `https://` URI without a fragment (`#...`); query strings are supported if needed. For local HTTPS, ensure your development certificate is trusted (`dotnet dev-certs https --trust`).
3. From the extracted assessment root directory (the folder containing `test`), run:
   ```powershell
   dotnet run --project .\test\OT.Assessment.Tester\OT.Assessment.Tester.csproj
   ```
   The settings file is copied to the build and publish output and read from alongside the tester executable. The tester validates `Api:EndpointUri` before starting the load test and prints the target endpoint.
4. The tester posts Bogus-generated casino wagers to your configured API, populating the queue with relevant data. Concurrently, your consumer application should process incoming messages from the queue and store them within your database.
5. Debug, optimise and ensure your application can handle the load by storing all the messages.
6. Ensure both GET endpoints return data during the load test and after the load test.

**Load-test success:** Every wager submitted by the tester must eventually be stored in the database. The queue may continue draining after the tester finishes; keep the consumer running until processing is complete. Check for failed submissions and processing errors, and reconcile the submitted wagers with the stored records to demonstrate that no wagers were lost. Both GET endpoints must remain usable during ingestion and return correct results once processing is complete. Record the test results, any failures, and the total time taken to store all wagers in your submission notes.

### 5. BONUS
Surprise us! Add some things to your project you think are valuable additions. This will help you stick out from the rest of the candidates so try be creative.

### 6. Notes
Document your design choices and reasoning in [Notes.md](Notes.md). Include setup instructions, challenges encountered, and suggested improvements for a production-ready solution.

## Scoring Criteria
- Completion of all requirement tasks as specified above.
- Architecture and project structure.
- Naming conventions for variables, projects, tables, and stored procedures.
- Adherence to SOLID principles.
- Readability and maintainability of the code.
- Efficient database design.
- Efficiently consuming all the data from the tester application as quickly as possible.
- Bonus features or additions that demonstrate passion, innovation, and quality.
- Proficiency and adherence to best practices for .NET projects, background services, message queues, RESTful APIs, Git, and SQL Server.

## FAQ
- Can I modify the suggested solutions, projects, and classes? <b> Yes, it is encouraged but ensure all pre-requisites and tasks are completed as stated above.</b>
- What technologies should I use? <b>Feel free to use any packages you're comfortable with in the .NET ecosystem.</b>
- How do I test my application? <b>Run the tester application to simulate sending casino game data to your API. Ensure both GET routes return the correct data</b>
- How is my application tested and assessed? <b>We'll generate the database from your schema script, start the API and consumer, run the tester application, and evaluate against the scoring criteria</b>
- Can I use AI? <b>We encourage you to complete the assessment yourself and limit AI assistance to routine boilerplate tasks. Your submission must demonstrate your own engineering judgement. You are responsible for the correctness and quality of all submitted code and must be able to explain your implementation and design decisions in a follow-up interview.</b>
- Need clarification? <b>Compile a list of questions and send them to your OT representative for prompt assistance</b>
- What's next after completing and testing the solution? <b>Ensure your database schema script and submission notes are complete. Commit your code to a public GitHub repository and share the link with your OT representative. Document any further enhancements needed for production readiness.</b>

Try to remember and briefly document the decisions you made and why you made them. We may ask you in a follow-up interview.