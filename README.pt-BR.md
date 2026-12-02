[English](README.en-US.md) · **Português**

# FIAP Games — Notifications API

O serviço de notificações e a visão administrativa delas. **Quem processa** as notificações de boas-vindas e de compra é uma única configuração, `Notifications__Processor` (o `global.notifications.processor` do chart):

- **`local`** (padrão) — este serviço consome `UserCreatedEvent` / `PaymentProcessedEvent` do RabbitMQ, "envia" o e-mail (log no console; Resend é opcional) e guarda a notificação no próprio schema do PostgreSQL (`notifications`, idempotente por uma chave de deduplicação).
- **`lambda`** — a [`notifications-function`](https://github.com/tc2-fiap/notifications-function) (uma AWS Lambda acionada por SQS, alimentada pelo `sqs-bridge`) faz isso e registra o resultado no DynamoDB; este serviço só lê essa tabela.
- **`both`** — os dois processam cada evento (duas linhas por evento), para compará-los.

Toda notificação tem um **`source`** na resposta da API (`local`, `lambda` para a função na AWS ou `lambda-local` para a mesma função no runner local), mostrado como selo e filtro nas telas do admin. Os endpoints de admin leem os armazenamentos ativos (mesclados, do mais novo ao mais antigo, quando são os dois).

## Configuração

| Variável | Usada em | Significado |
|---|---|---|
| `Notifications__Processor` | todos | `local` (padrão), `lambda` ou `both` |
| `Postgres__Host`, `Postgres__Port`, `Postgres__Database`, `Postgres__Username`, `Postgres__Password`, `Postgres__SearchPath` | `local`, `both` | o schema próprio do serviço |
| `Email__Provider` (`console` ou `resend`), `Resend__ApiKey` | `local`, `both` | como o e-mail é "enviado" |
| `Dynamo__NotificationsTable` | `lambda`, `both` | tabela que a `notifications-function` grava (obrigatória nesses modos) |
| `Dynamo__ServiceUrl` | `lambda`, `both` | substitui o endpoint do DynamoDB. **Defina para o DynamoDB Local**, por exemplo `http://dynamodb-local:8000`; deixe vazia na AWS. Quando definida, usa credenciais fixas de mentira |
| `Dynamo__Region` | `lambda`, `both` | região da AWS (`us-east-2` se ausente) |
| `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY` | `lambda`, `both` na AWS | o usuário IAM que só pode fazer `GetItem` / `Query` na tabela |

O caminho `lambda` lê um DynamoDB local (com `Dynamo__ServiceUrl`) ou o real; no chart isso é `global.aws.local.enabled=true` contra `global.aws.notificationsTable` mais `aws.reader.*`.

## Rodar de forma independente

```bash
cp .env.example .env
docker compose up --build
```

Sobe este serviço em modo `lambda` (só lê) mais RabbitMQ e DynamoDB Local (com a tabela criada), sem precisar de conta AWS (`Dynamo__ServiceUrl` aponta para ele). O fluxo `local` precisa de PostgreSQL, que só o sistema completo traz. API em `localhost:8082`, Swagger em `/swagger`.

## Rodar como parte do sistema

Implantado pelo chart Helm [`orchestration`](https://github.com/tc2-fiap/orchestration) junto com os outros serviços e o frontend — ver [`../orchestration/README.pt-BR.md`](../orchestration/README.pt-BR.md). Com `global.aws.local.enabled=true` (ou `make local-aws` no Compose) o modo `lambda` lê um DynamoDB Local que o runner da função preenche, sem conta AWS. Acessado pelo API Gateway Kong (a entrada única) em `/api/notifications/*` (somente admin).

## O que tem aqui

- `Infrastructure/Dynamo/DynamoNotificationReader.cs` — o único acesso a dados: faz Query nos índices `by-created` / `by-order` da função. O formato do item é um contrato com a `notifications-function`; os testes o fixam.
- O único consumer de RabbitMQ que sobrou é o de `TokenRevokedEvent` (para que um token de admin que fez logout deixe de funcionar aqui também, `../documentation/spec/notes.md` 84). Ele não consome mais `UserCreatedEvent` nem `PaymentProcessedEvent`.
- A paginação é recortada do conjunto que casa com o filtro (o DynamoDB não tem OFFSET), lido por inteiro até 2000 linhas — de sobra para uma tela de auditoria.
- `GET /api/notifications?orderId=` — somente admin, notificações de um pedido.
- `GET /api/notifications/admin` — somente admin, paginado, filtrável por `type`/`status`/`from`/`to`; toda notificação entre todos os pedidos, não só um (`../documentation/spec/notes.md` 43).

## Testar

```bash
cd tests/FiapGames.Notifications.Tests && dotnet test
```

Os testes de integração sobem Postgres (e, no catálogo, MongoDB; nas notificações, DynamoDB Local) de verdade por Testcontainers, então precisam de **Docker** com acesso ao socket; sem ele são pulados com uma mensagem. A forma que roda em qualquer máquina, e mede a cobertura, é `scripts/test-all.sh` no repositório `orchestration` (ver [`TEST_COVERAGE.md`](https://github.com/tc2-fiap/documentation/blob/main/test-coverage/TEST_COVERAGE.md)).

## Documentação

A arquitetura completa, os contratos de eventos e o registro de decisões do projeto vivem no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (ou `../documentation/` se você o tiver clonado como irmão) — ver [`ARCHITECTURE.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.md) e [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.5 (em inglês).
