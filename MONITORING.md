# Monitoring and troubleshooting

These steps describe the included local-development setup, not a production monitoring or audit system. Elasticsearch and Kibana run without authentication or TLS; do not expose them to untrusted networks.

## Aspire dashboard and application logs

1. Start the stack using the [setup guide](SETUP.md). Open the Aspire dashboard using the URL provided by the AppHost/CLI.
2. In Resources, inspect the state and logs of `api`, `consumer`, SQL Server, RabbitMQ, Elasticsearch, Logstash and Kibana. Check SQL Server initialization logs if the database is not ready.
3. Follow the API's **Swagger UI** link to send a request, or use the [HTTP request file](src/OT.Assessment.App/OT.Assessment.App.http). Check API logs for acceptance, validation errors, broker warnings or a `503`. Check the consumer logs for startup and processing errors.
4. Open RabbitMQ management and Kibana using their dashboard links. Aspire assigns endpoint URLs; use the dashboard rather than assuming Compose ports.

With Compose, use `docker compose ps -a` and `docker compose logs <service>` for infrastructure, including `sqlserver-init`, `rabbitmq`, `elasticsearch`, `logstash` and `kibana`. The API and consumer run in separate terminals, where their console logs appear. `docker compose logs -f rabbitmq` follows broker logs; stop following with Ctrl+C.

## RabbitMQ queue

1. Open RabbitMQ management: `http://localhost:15672` for Compose, or the Aspire dashboard link. Sign in with the configured RabbitMQ credentials.
2. Open **Queues and Streams**, then `casino-wagers`. The queue is declared by the API or consumer, so it may not appear before either connects.
3. Observe **Ready** and **Unacked**, publishing and delivery rates, consumer count and the node's memory/disk alarms. A sustained increase in ready messages suggests that consumption or storage is not keeping up; unacknowledged deliveries indicate work in progress or stalled consumers.
4. After a load test, wait for both ready and unacknowledged counts to reach zero. This is necessary but not sufficient proof that all intended wagers were stored; reconcile with SQL and request results below.

If the consumer stopped, inspect its logs and SQL connectivity, correct the cause and restart it. An invalid or otherwise unprocessable message may stop it again: no dead-letter policy is implemented. If publishing returns `503`, inspect API and RabbitMQ logs, queue/broker resource alarms and network connectivity. Respect `Retry-After` and retry the same payload with the same wager ID. Do not purge queues or remove volumes to troubleshoot unless the data can safely be discarded.

## Kibana logs

The API and consumer log to console. Aspire configures their Logstash URL automatically; for Compose/local processes set `Logging__LogstashUrl=http://localhost:8080` in **both** application terminals before starting them. Without it, logs remain console-only.

1. Open Kibana at `http://localhost:5601` for Compose or from the Aspire dashboard and wait for it to be ready.
2. Generate a request and allow time for log batches to arrive. In Kibana, create a data view matching `assessment-logs-*`, selecting `@timestamp` as the time field. The index must exist before Kibana can match it.
3. Open **Discover**, select that data view and an appropriate time range. Inspect events and filter by the `Service` field (`api` or `consumer`) where available. Look for validation warnings, RabbitMQ blocked/unblocked messages, duplicate-wager warnings and consumer errors.
4. If events do not appear, verify the application logging URL, console/standard error for Serilog sink errors, and Logstash and Elasticsearch resource logs and readiness. Compose examples: `docker compose logs logstash` and `docker compose logs elasticsearch`.

Logging to Logstash is best-effort: the in-memory queue is bounded and events may be lost if full or if the process terminates. The pipeline writes daily `assessment-logs-*` indices. Do not use it as an audit trail. Elasticsearch and Logstash require additional memory; Elasticsearch may require a higher Docker/WSL `vm.max_map_count`.

## Load test and reconciliation

Use a dedicated test database where possible; do not clear a shared database or queue. Before running the tester, record the existing row count and time. See [Setup](SETUP.md#verify-and-test) for the tester command and endpoint configuration. Record the tester's successes and failures, API and consumer errors, start time, and time at which the queue drains. Exercise both GET endpoints while ingestion is in progress and again afterward.

Against `OT_Assessment_DB`, for example in SQL Server Management Studio or `sqlcmd`, check:

```sql
SELECT COUNT_BIG(*) AS Wagers FROM dbo.CasinoWager;
SELECT TOP (10) AccountId, SUM(Amount) AS TotalAmountSpend
FROM dbo.CasinoWager
GROUP BY AccountId
ORDER BY TotalAmountSpend DESC, AccountId;
```

Compare the increase in distinct stored wagers with distinct successful submissions, and compare the final GET results with SQL. Investigate failures and timeouts separately: an ambiguous attempt may still have been accepted. Account for preexisting data and other writers. The supplied tester reports aggregate outcomes but does not provide a complete per-wager reconciliation ledger; counts alone cannot prove which IDs were lost or duplicated. Capture or instrument distinct submitted IDs and outcomes if a complete reconciliation is required. Do not claim a throughput or loss-free result without recording the observed run.
