---
name: tests
description: >-
  Unit testing standards, happy-path and edge-case matrices, EF InMemory
  multi-tenancy/soft-delete/outbox testing patterns, and verification commands
  for ExpenseMicroserviceSolution. Activate whenever writing, updating, or
  reviewing tests in tests/ExpenseService.UnitTests or tests/NotificationService.UnitTests.
---

# Tests Skill — ExpenseMicroserviceSolution

Use this skill when authoring or expanding unit tests across `ExpenseService.UnitTests` and `NotificationService.UnitTests`.

## 1. Test Stack & Organization

- **Frameworks**: `xUnit`, `Moq`, `FluentAssertions`, `Microsoft.EntityFrameworkCore.InMemory`, `Microsoft.AspNetCore.Mvc.Testing` (`WebApplicationFactory<Program>`).
- **Layout**:
  - `tests/ExpenseService.UnitTests/Domain/` — Result pattern, Value Objects, Aggregate invariants, state transitions, domain events.
  - `tests/ExpenseService.UnitTests/Application/` — CQRS Command/Query handlers, FluentValidation validators, authorization scoping.
  - `tests/ExpenseService.UnitTests/Infrastructure/` — `BaseDbContext` global query filters, fail-closed multi-tenancy, `AuditAndSoftDeleteInterceptor`, `OutboxDomainEventsInterceptor`, `ConfigurableCurrencyConverter`, `Pbkdf2PasswordHasher`.
  - `tests/NotificationService.UnitTests/Application/` — Event consumer handlers (enrichment, fallback, idempotency, failure status), Notifications query/delete handlers & validators.
  - `tests/NotificationService.UnitTests/Infrastructure/` — Notification tenant isolation, fail-closed filter, soft delete, role-based visibility queries, `ConsumerRetryPolicy` 3-attempt DLQ rules.
  - `tests/ExpenseService.IntegrationTests/` — Full ASP.NET Core HTTP pipeline tests using `ExpenseServiceWebApplicationFactory` (`TestAuthHandler`, EF Core InMemory with real `AuditAndSoftDeleteInterceptor` & `OutboxDomainEventsInterceptor`, `FakeIdentityProviderService`, seeded `ACME`/`BETA` tenants).
  - `tests/NotificationService.IntegrationTests/` — Full ASP.NET Core HTTP pipeline tests using `NotificationServiceWebApplicationFactory` (`NotificationTestAuthHandler`, EF Core InMemory with real `AuditAndSoftDeleteInterceptor`, `FakeExpenseApiClient`).

## 2. Mandatory Happy-Path & Edge-Case Coverage Matrix

Every new feature or change MUST include both happy-path and edge-case tests covering:

### Domain & Result Pattern
- **Happy paths**: Valid transitions return `Result.IsSuccess == true`, mutate expected state, and raise expected domain events.
- **Boundary values**:
  - `ExpenseDescription`: 19 chars (fail), 20 chars (pass), 1000 chars (pass), 1001 chars (fail), whitespace-only (fail).
  - `RejectionReason`: 9 chars (fail), 10 chars (pass), 500 chars (pass), 501 chars (fail).
  - `Money`: `<= 0` (fail), invalid enum (fail), rounding to 2 decimal places (`MidpointRounding.AwayFromZero`).
  - `DualApprovalThresholdTry`: `4_999.99` & `5_000.00` (HR-only single step) vs `5_000.01` (HR -> Admin 2-step), plus USD/EUR converted boundary (`142 USD = 4_970 TRY` vs `143 USD = 5_005 TRY`).
- **Invalid transitions & roles**:
  - Approving/rejecting `Draft` or already-finalized expenses -> `Error.Failure("invalid_status", ...)`.
  - Admin approving/rejecting at `PendingHr`, HR approving/rejecting at `PendingAdmin`, `Personel` attempting approve/reject -> `ErrorType.Forbidden`.
  - Multi-role user (`["HR", "Admin"]`) completing `> 5.000 TRY` approval in two sequential calls.

### Application Handlers & ValidationBehavior
- **Result assertions**: Assert `result.IsSuccess` / `result.IsFailure`, `result.Error.Type`, and `result.Error.Code` — do NOT expect domain/business exceptions from handlers.
- **Missing context**: Missing `TenantId` or `UserId` -> `ErrorType.Unauthorized`.
- **Not Found / Conflict / Forbidden**: Assert `uow.Verify(x => x.SaveChangesAsync(...), Times.Never)` on failure paths.
- **Validators**: Verify `ValidationBehavior` returns `ErrorType.Validation` with grouped `ValidationErrors` without throwing for `Result` / `Result<T>` requests.
- **Role visibility (`BR-6`)**: `Personel` restricted to `RequestedByUserId == currentUserId`; `HR`/`Admin` unrestricted within tenant.

### Infrastructure (EF Core InMemory)
- Use a unique database name per test (`Guid.NewGuid().ToString()`) to prevent cross-test contamination.
- Always test **3 tenant states**: Tenant A sees only A, Tenant B sees only B, `TenantId == null` returns **empty** (fail-closed).
- Soft delete tests MUST verify: hidden from normal `ToListAsync()`, still present in `IgnoreQueryFilters()` with `IsDeleted == true`, `DeletedAt != null`, and `DeletedBy == actorId`.
- Outbox tests MUST verify `OutboxMessages` row is saved atomically with `RoutingKey`, `TenantId`, and `ProcessedOnUtc == null`.

### HTTP Integration Tests (`WebApplicationFactory<Program>`)
- Run completely self-contained (no Docker/PostgreSQL/RabbitMQ/Keycloak required) by removing `DbContextOptions<T>`, `IDbContextOptionsConfiguration<T>`, and `T`, registering `UseInMemoryDatabase` with real EF interceptors, removing background workers (`OutboxProcessorService`, `ExpenseEventsConsumerService`), and faking external HTTP clients (`IIdentityProviderService`, `IExpenseApiClient`).
- Verify real HTTP status codes (`200`, `201`, `204`, `400`, `401`, `403`, `404`, `409`), `application/problem+json` bodies, `X-Correlation-Id` header propagation, authorization policies (`AdminOnly`, `HrOrAdmin`, `PersonelOrAdmin`, `AuthenticatedUser`), and database side effects (`OutboxMessages`, `IsDeleted`, `DeletedBy`).

## 3. Naming & Execution Commands

Use `MethodOrFeature_Scenario_ShouldExpectedOutcome` naming.

```powershell
# Standard test run (all unit + integration tests)
dotnet test IzometriCase.sln

# Single-node / sandbox-safe test run
dotnet test IzometriCase.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false
```
