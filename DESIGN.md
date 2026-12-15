# Design

## Data flow

The API validates a wager and publishes a persistent JSON message with mandatory routing to the durable `casino-wagers` RabbitMQ queue. It returns `202 Accepted` only after a routed publisher confirmation. The consumer reads the message, validates it again, executes `dbo.InsertCasinoWager` through Dapper and acknowledges the delivery after it is saved or recognized as a duplicate. The two GET endpoints query SQL Server directly through Dapper and stored procedures.

Acceptance means the broker confirmed the message, not that it has been stored. Reads are eventually consistent, and counts and pages can change during ingestion. If processing fails, the consumer logs the exception and stops; unacknowledged messages can be redelivered after the cause is resolved and the consumer restarts. A poison message can stop the consumer repeatedly: there is currently no dead-letter handling.

## Wager contract and queries

The API retains `wagerId`, `accountId`, `username`, `gameName`, `provider`, `amount` and `createdDateTime`; other assessment payload fields are not stored. IDs must be nonempty GUIDs; the three strings must be nonblank and at most 200 characters. Amount must be nonnegative, less than 10 trillion, and have at most 16 decimal places. The date must not be its default value. See [the HTTP request file](src/OT.Assessment.App/OT.Assessment.App.http) for a sample.

The `CasinoWager` table stores amounts as `decimal(29,16)` and dates as `datetimeoffset(7)`. Its nonclustered primary key is `WagerId`; the clustered account/date/ID index supports player history. `dbo.GetPlayerWagers` returns a count and a page ordered by creation time and wager ID descending. `dbo.GetTopSpenders` sums amounts by account, sorts descending by total, and uses the latest wager's username, with wager ID as a tie breaker. Page numbers start at 1, page size and count default to 10 and are each limited to 1-1000; an empty page has zero total pages.

## Duplicates and retries

`wagerId` is the database uniqueness key. The API does not check for duplicates before publishing and can return `202` for repeated submissions. The first successfully stored row wins; a duplicate-key error is logged and the delivery acknowledged without inserting or updating another row. The system does not compare the duplicate's other fields or report a conflicting payload. Use a new ID for a new wager and reuse both ID and payload for a retry.

Known broker failures, blocked or unroutable/unconfirmed publishes, and publisher saturation result in `503 Service Unavailable` with `Retry-After: 5`. A client timeout or `503` can be ambiguous: the broker may still accept a publish after the request ends. Retrying with the same ID avoids duplicate rows, but is not an exactly-once delivery guarantee.

The publisher serializes broker operations, allows up to 256 pending requests, and uses a five-second request deadline including time waiting for the publisher. A timed-out underlying operation retains exclusive access until it finishes; a permanently stuck operation requires an API restart. Broker blocked/unblocked notifications and late results are logged. A timeout does not itself identify a memory or disk alarm.

The supplied load tester retries a `503`, transport failure or attempt timeout up to three times using the same serialized payload and exponential backoff with jitter. It honors `Retry-After` up to 30 seconds; each attempt has a ten-second deadline and the overall HTTP operation has a 60-second timeout. Other clients need their own bounded retry policy.

## Local infrastructure and production considerations

Aspire orchestrates the API, consumer, SQL Server, RabbitMQ and Elasticsearch/Logstash/Kibana. Compose starts the infrastructure while the application processes run separately. Console logging is always enabled; Logstash logging is optional and best-effort, not an audit trail. See [Setup](SETUP.md) and [Monitoring](MONITORING.md).

The supplied infrastructure and credentials are for local development. Production work would include TLS, authentication and authorization, managed secrets and least-privilege accounts; durable monitoring and alerting; a poison-message/dead-letter strategy; payload conflict detection; and load and failure testing against real broker and database services. Automated tests with doubles do not establish end-to-end throughput, RabbitMQ alarm behavior or successful deployment.
