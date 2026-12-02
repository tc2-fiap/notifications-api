[English](README.en-US.md) · **Português**

# FIAP Games — Notifications API

O serviço de notificações e a visão administrativa delas. **Quem processa** as notificações de boas-vindas e de compra é uma única configuração, `Notifications__Processor` (o `global.notifications.processor` do chart):

- **`local`** (padrão) — este serviço consome `UserCreatedEvent` / `PaymentProcessedEvent` do RabbitMQ, "envia" o e-mail (log no console; Resend é opcional) e guarda a notificação no próprio schema do PostgreSQL (`notifications`, idempotente por uma chave de deduplicação).
- **`lambda`** — a [`notifications-function`](https://github.com/tc2-fiap/notifications-function) (uma AWS Lambda acionada por SQS, alimentada pelo `sqs-bridge`) faz isso e registra o resultado no DynamoDB; este serviço só lê essa tabela.
- **`both`** — os dois processam cada evento (duas linhas por evento), para compará-los.

Toda notificação tem um **`source`** (`local` ou `lambda`) na resposta da API, mostrado como selo e filtro nas telas do admin. Os endpoints de admin leem os armazenamentos ativos (mesclados, do mais novo ao mais antigo, quando são os dois).

(Texto anterior, ainda válido para o modo `lambda`:) A visão administrativa **somente leitura** das notificações. O envio não é mais feito aqui: os e-mails de boas-vindas e de compra são enviados pela [`notifications-function`](https://github.com/tc2-fiap/notifications-function) (uma AWS Lambda acionada por SQS), que registra cada resultado no DynamoDB — este serviço apenas lê essa tabela, para que as telas de auditoria do admin continuem funcionando. Não é dono de banco nem de schema.

## Rodar de forma independente

```bash
cp .env.example .env
docker compose up --build
```

Sobe este serviço mais RabbitMQ e DynamoDB Local (com a tabela criada), sem precisar de conta AWS. API em `localhost:8082`, Swagger em `/swagger`.

## Rodar como parte do sistema

Implantado pelo chart Helm [`orchestration`](https://github.com/tc2-fiap/orchestration) junto com os outros serviços e o frontend — ver [`../orchestration/README.pt-BR.md`](../orchestration/README.pt-BR.md). Acessado pelo API Gateway Kong (a entrada única) em `/api/notifications/*` (somente admin).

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

A arquitetura completa, os contratos de eventos e o registro de decisões do projeto vivem no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (ou `../documentation/` se você o tiver clonado como irmão) — ver [`ARCHITECTURE.pt-BR.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.pt-BR.md) e [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.5 (em inglês).
