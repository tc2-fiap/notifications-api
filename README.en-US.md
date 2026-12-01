**English** · [Português](README.pt-BR.md)

# FIAP Games — Notifications API

The **read-only** admin view of notifications. Sending is no longer done here: welcome and purchase emails are sent by [`notifications-function`](https://github.com/tc2-fiap/notifications-function) (an AWS Lambda triggered by SQS), which records every outcome in DynamoDB — this service only reads that table so the admin audit screens keep working. It owns no database and no schema.

## Run standalone

```bash
cp .env.example .env
docker compose up --build
```

Brings up this service plus RabbitMQ and DynamoDB Local (with the table created), no AWS account needed. API on `localhost:8082`, Swagger at `/swagger`.

## Run as part of the system

Deployed by the [`orchestration`](https://github.com/tc2-fiap/orchestration) Helm chart alongside the other services and the frontend — see [`../orchestration/README.en-US.md`](../orchestration/README.en-US.md). Reached through the Kong API Gateway (the single entry point) at `/api/notifications/*` (admin-only).

## What's here

- `Infrastructure/Dynamo/DynamoNotificationReader.cs` — the only data access: Queries the function's `by-created` / `by-order` indexes. Its item shape is a contract with `notifications-function`; the tests pin it.
- The one RabbitMQ consumer left is `TokenRevokedEvent` (so a logged-out admin token stops working here too, `../documentation/spec/notes.md` 84). It no longer consumes `UserCreatedEvent` or `PaymentProcessedEvent`.
- Paging is cut from the matching set (DynamoDB has no OFFSET), read in full up to 2000 rows — plenty for an admin audit view.
- `GET /api/notifications?orderId=` — admin-only, one order's notifications.
- `GET /api/notifications/admin` — admin-only, paginated, filterable by `type`/`status`/`from`/`to`; every notification across every order, not just one (`../documentation/spec/notes.md` 43).

## Test

```bash
cd tests/FiapGames.Notifications.Tests && dotnet test   # DynamoDB reader tests are skipped without DYNAMODB_ENDPOINT
# with DynamoDB Local running:  DYNAMODB_ENDPOINT=http://localhost:8000 dotnet test
```

## Documentation

Full architecture, event contracts, and the project-wide decision record live in the `documentation` repo — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (or `../documentation/` if you have it cloned as a sibling) — see [`ARCHITECTURE.en-US.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.en-US.md) and [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.5.
