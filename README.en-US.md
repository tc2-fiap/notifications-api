**English** · [Português](README.pt-BR.md)

# FIAP Games — Notifications API

The notifications service and the admin view of them. **Who processes** the welcome and purchase notifications is one setting, `Notifications__Processor` (the chart's `global.notifications.processor`):

- **`local`** (default) — this service consumes `UserCreatedEvent` / `PaymentProcessedEvent` from RabbitMQ, "sends" the e-mail (console log; Resend is opt-in) and stores the notification in its own PostgreSQL schema (`notifications`, idempotent on a dedupe key).
- **`lambda`** — [`notifications-function`](https://github.com/tc2-fiap/notifications-function) (an AWS Lambda triggered by SQS, fed by `sqs-bridge`) does it and records the outcome in DynamoDB; this service only reads that table.
- **`both`** — both process every event (two rows per event), to compare them.

Every notification has a **`source`** in the API response (`local`, `lambda` for the function on AWS, or `lambda-local` for the same function on the local stand-in), shown as a badge and filter in the admin screens. The admin endpoints read whichever stores are active (merged, newest first, when both are).

## Configuration

| Variable | Used in | Meaning |
|---|---|---|
| `Notifications__Processor` | all | who processes new notifications: `local` (default), `lambda` or `both` |
| `Notifications__LambdaTarget` | all | which Lambda variant receives the new ones: `aws` or `local` (empty: the one that is configured, AWS first) |
| `Postgres__Host`, `Postgres__Port`, `Postgres__Database`, `Postgres__Username`, `Postgres__Password`, `Postgres__SearchPath` | `local`, `both` to process; any mode to read | the service's own schema (the `local` source) |
| `Email__Provider` (`console` or `resend`), `Resend__ApiKey` | `local`, `both` | how the e-mail is "sent" |
| `Dynamo__NotificationsTable` | any mode | table `notifications-function` writes on AWS (the `lambda` source); empty leaves it unconfigured |
| `Dynamo__Region` | any mode | AWS region (`us-east-2` if unset) |
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | with `Dynamo__NotificationsTable` | the IAM user that may only `GetItem` / `Query` the table |
| `DynamoLocal__ServiceUrl`, `DynamoLocal__NotificationsTable` | any mode | DynamoDB Local, e.g. `http://dynamodb-local:8000` (the `lambda-local` source; fixed placeholder credentials are used) |

**Reading does not depend on the processor.** Every source that is configured can be listed: `local` (PostgreSQL), `lambda-local` (DynamoDB Local) and `lambda` (DynamoDB on AWS), and the local and AWS ones can coexist. In the chart that is `global.aws.local.enabled=true` for `lambda-local` and `global.aws.notificationsTable` plus `aws.reader.*` for `lambda`; Helm sets where new notifications go with `global.notifications.processor` and `global.notifications.lambdaTarget`.

## Run standalone

```bash
cp .env.example .env
docker compose up --build
```

Brings up this service in `lambda` mode (it only reads) plus RabbitMQ and DynamoDB Local (with the table created), no AWS account needed. The `local` flow needs PostgreSQL, which only the full system provides. API on `localhost:8082`, Swagger at `/swagger`.

## Run as part of the system

Deployed by the [`orchestration`](https://github.com/tc2-fiap/orchestration) Helm chart alongside the other services and the frontend — see [`../orchestration/README.en-US.md`](../orchestration/README.en-US.md). With `global.aws.local.enabled=true` (or `make local-aws` on Compose) the `lambda` mode reads a DynamoDB Local that the function runner fills, no AWS account needed. Reached through the Kong API Gateway (the single entry point) at `/api/notifications/*` (admin-only).

## What's here

- `Program.cs` picks the readers and consumers from `Notifications:Processor`; `CompositeNotificationReader` merges the two stores in `both` mode. `Infrastructure/Persistence/` (EF Core, the `notifications` schema, migrations), `Consumers/UserCreatedConsumer.cs` / `PaymentProcessedConsumer.cs` and `Infrastructure/Email/` are the local flow, restored from before Phase 3 (`../documentation/spec/notes.md` 106); they run only in `local`/`both`.
- `Infrastructure/Dynamo/DynamoNotificationReader.cs` — the Lambda path's data access: Queries the function's `by-created` / `by-order` indexes. Its item shape is a contract with `notifications-function`; the tests pin it.
- `TokenRevokedEvent` is consumed in every mode (so a logged-out admin token stops working here too, `../documentation/spec/notes.md` 84).
- Paging is cut from the matching set (DynamoDB has no OFFSET), read in full up to 2000 rows — plenty for an admin audit view.
- `GET /api/notifications?orderId=` — admin-only, one order's notifications.
- `GET /api/notifications/admin` — admin-only, paginated, filterable by `type`/`status`/`from`/`to`; every notification across every order, not just one (`../documentation/spec/notes.md` 43). With `?source=local|lambda-local|lambda` it lists one source only: 409 when that source is not configured, 503 when it cannot be read (ProblemDetails with `reason` and `detail`), 400 for an unknown source. Each notification has `source` and `origin` (`notifications-api` or `notifications-function`).
- `GET /api/notifications/admin/sources` — admin-only, the state of each source: `state` (`available`, `disabled`, `unreachable`), `reason` (`not-configured`, `unreachable`, `access-denied`, `table-missing`, `error`), `detail` and `processing` (whether it receives new notifications in the current mode). The admin screen builds its three tabs from it.

## Test

```bash
cd tests/FiapGames.Notifications.Tests && dotnet test
```

The integration tests start a real Postgres (plus MongoDB in the catalog and DynamoDB Local in notifications) through Testcontainers, so they need **Docker** with socket access; without it they are skipped with a message. The form that works on any machine and measures coverage is `scripts/test-all.sh` in the `orchestration` repository (see [`TEST_COVERAGE.md`](https://github.com/tc2-fiap/documentation/blob/main/test-coverage/TEST_COVERAGE.md)).

## Documentation

Full architecture, event contracts, and the project-wide decision record live in the `documentation` repo — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (or `../documentation/` if you have it cloned as a sibling) — see [`ARCHITECTURE.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.md) and [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.5.
