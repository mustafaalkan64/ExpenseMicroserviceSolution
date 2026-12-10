---
name: messaging-outbox
description: >-
  Guidelines and runbook for RabbitMQ messaging, Transactional Outbox Pattern,
  Integration Events, Idempotent Consumption, and Polly HTTP enrichment between
  ExpenseService and NotificationService. Activate when adding events, modifying
  OutboxProcessorService, ExpenseEventsConsumerService, or ExpenseApiClient.
---

# Messaging & Outbox Skill — ExpenseMicroserviceSolution

Use this skill whenever touching asynchronous events, RabbitMQ topology, the Outbox pipeline, or inter-service HTTP enrichment.

## 1. Event Flow Invariants

1. **Never bypass the Outbox**: Aggregate raises `IDomainEvent` via `RaiseDomainEvent(...)` -> `OutboxDomainEventsInterceptor` converts it inside `SaveChangesAsync` -> `outbox_messages` committed atomically with entity changes -> `OutboxProcessorService` publishes to RabbitMQ every 2 seconds (`BatchSize = 20`, `MaxRetries = 5`).
2. **Correlation & Tenant Propagation**: Every integration event implements `IIntegrationEvent` (`EventId`, `OccurredOnUtc`, `TenantId`, `CorrelationId`). Both RabbitMQ headers and internal HTTP calls MUST propagate `X-Correlation-Id` and `X-Tenant-Id`.
3. **Idempotent Consumers**: RabbitMQ guarantees At-Least-Once delivery. Every consumer handler in `NotificationService` MUST check `ExistsBySourceEventIdAsync(evt.EventId)` AND rely on the `(TenantId, SourceEventId)` partial unique index in `notification_db`.
4. **Graceful Degradation on Sync Enrichment**: `ExpenseApiClient` calls `GET /api/internal/expenses/{id}` with `X-Internal-Api-Key` and Polly `AddStandardResilienceHandler()`. If `ExpenseService` is unreachable, return `null` and fall back to event payload fields — never drop the notification.

## 2. RabbitMQ Topology (`BuildingBlocks.Contracts.Messaging.RabbitMqConstants`)

- **Main Exchange**: `izometri.expense.events` (`Topic`, `durable: true`, `autoDelete: false`)
- **Main Queue**: `notification.expense.events` (`durable: true`, `prefetchCount: 10`, `autoAck: false`, `x-dead-letter-exchange: izometri.expense.events.dlx`, `x-dead-letter-routing-key: notification.expense.events.dlq`)
- **Delayed Retry Exchange & Queue**: `izometri.expense.events.retry` (`Topic`, `#` binding) -> `notification.expense.events.retry` (`x-message-ttl: 2000`, `x-dead-letter-exchange: izometri.expense.events`)
- **Dead Letter Exchange & DLQ**: `izometri.expense.events.dlx` (`Direct`, `durable: true`) -> `notification.expense.events.dlq` (`durable: true`)
- **Routing Keys**: `expense.created`, `expense.approved`, `expense.rejected`
- **Delivery & Retry Semantics**: `Persistent = true`; `BasicAck` on success; on failure, `ConsumerRetryPolicy` retries up to 3 attempts total (`x-retry-count` 1 and 2 via 2s TTL retry queue), then routes to DLQ via `BasicNack(requeue: false)` after attempt 3 fails.

## 3. Adding a New Integration Event (Checklist)

1. Define the `IDomainEvent` record in `ExpenseService.Domain/Events/ExpenseDomainEvents.cs` and raise it inside the aggregate method.
2. Define the `IIntegrationEvent` contract in `BuildingBlocks.Contracts/Events/ExpenseIntegrationEvents.cs` and add its routing key constant to `RabbitMqConstants`.
3. Map the domain event -> `OutboxMessage` inside `OutboxDomainEventsInterceptor.MapToOutboxMessage`.
4. Bind the new routing key in `ExpenseEventsConsumerService` and dispatch its MediatR `IRequest<Result>` command.
5. Implement the idempotent handler in `NotificationService.Application/Features/Events/ProcessExpenseEvents/`.
6. Add unit tests covering: Outbox persistence, consumer happy path, HTTP enrichment fallback, duplicate event idempotency, and sender failure handling.
