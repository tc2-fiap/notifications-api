[English](README.en-US.md) · **Português**

# FIAP Games — Notifications API

A visão administrativa **somente leitura** das notificações. O envio não é mais feito aqui: os e-mails de boas-vindas e de compra são enviados pela [`notifications-function`](https://github.com/tc2-fiap/notifications-function) (uma AWS Lambda acionada por SQS), que registra cada resultado no DynamoDB — este serviço apenas lê essa tabela, para que as telas de auditoria do admin continuem funcionando. Não é dono de banco nem de schema.

## Rodar de forma independente

```bash
cp .env.example .env
docker compose up --build
```

Sobe este serviço mais RabbitMQ e DynamoDB Local (com a tabela criada), sem precisar de conta AWS. API em `localhost:8082`, Swagger em `/swagger`.

## Rodar como parte do sistema

Implantado pelo chart Helm [`orchestration`](https://github.com/tc2-fiap/orchestration) junto com os outros quatro serviços de backend e o frontend — ver [`../orchestration/README.pt-BR.md`](../orchestration/README.pt-BR.md). Acessado pelo Ingress compartilhado em `/api/notifications/*` (somente admin).

## O que tem aqui

- `Infrastructure/Dynamo/DynamoNotificationReader.cs` — o único acesso a dados: faz Query nos índices `by-created` / `by-order` da função. O formato do item é um contrato com a `notifications-function`; os testes o fixam.
- O único consumer de RabbitMQ que sobrou é o de `TokenRevokedEvent` (para que um token de admin que fez logout deixe de funcionar aqui também, `../documentation/spec/notes.md` 84). Ele não consome mais `UserCreatedEvent` nem `PaymentProcessedEvent`.
- A paginação é recortada do conjunto que casa com o filtro (o DynamoDB não tem OFFSET), lido por inteiro até 2000 linhas — de sobra para uma tela de auditoria.
- `GET /api/notifications?orderId=` — somente admin, notificações de um pedido.
- `GET /api/notifications/admin` — somente admin, paginado, filtrável por `type`/`status`/`from`/`to`; toda notificação entre todos os pedidos, não só um (`../documentation/spec/notes.md` 43).

## Testar

```bash
cd tests/FiapGames.Notifications.Tests && dotnet test   # os testes do leitor DynamoDB são pulados sem DYNAMODB_ENDPOINT
# com o DynamoDB Local rodando:  DYNAMODB_ENDPOINT=http://localhost:8000 dotnet test
```

## Documentação

A arquitetura completa, os contratos de eventos e o registro de decisões do projeto vivem no repositório `documentation` — [`github.com/tc2-fiap/documentation`](https://github.com/tc2-fiap/documentation) (ou `../documentation/` se você o tiver clonado como irmão) — ver [`ARCHITECTURE.pt-BR.md`](https://github.com/tc2-fiap/documentation/blob/main/architecture/ARCHITECTURE.pt-BR.md) e [`instructions.md`](https://github.com/tc2-fiap/documentation/blob/main/spec/instructions.md) §4.5 (em inglês).
