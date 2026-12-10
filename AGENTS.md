# AGENTS.md — ExpenseMicroserviceSolution Agent Harness

This file is the primary operational harness for AI coding agents working in `ExpenseMicroserviceSolution` (.NET 10 Multi-Tenant Microservices: `ExpenseService` + `NotificationService`).

---

## 1. Repository Map

| Path | Responsibility |
| --- | --- |
| `src/BuildingBlocks/BuildingBlocks.Domain` | `Entity`, `TenantEntity`, `AggregateRoot`, `GlobalAggregateRoot`, `ValueObject`, `Result` / `Result<T>` / `Error`, `IGenericRepository<T>`, `IUnitOfWork`, domain exceptions |
| `src/BuildingBlocks/BuildingBlocks.Application` | `LoggingBehavior`, `ValidationBehavior` (Result-aware), `ResultExtensions.ToHttpResult`, `IEndpoint`, `PagedResult<T>`, `ITenantContext`, `ICurrentUserService`, `StaticRoles`, `AuthorizationPolicies` |
| `src/BuildingBlocks/BuildingBlocks.Contracts` | `IIntegrationEvent`, `ExpenseCreated/Approved/RejectedIntegrationEvent`, `InternalExpenseDetailDto`, `RabbitMqConstants` |
| `src/BuildingBlocks/BuildingBlocks.Infrastructure` | `BaseDbContext` (fail-closed `TenantId` + `!IsDeleted` global filters), `AuditAndSoftDeleteInterceptor`, `OutboxMessage`, `CorrelationIdMiddleware`, `LogContextEnrichmentMiddleware`, `GlobalExceptionMiddleware`, `SerilogExtensions` (Serilog + Seq structured logging), `RabbitMqConnectionProvider`, Keycloak OIDC/RS256 JWT (`KeycloakSettings`, `KeycloakClaimsMapper`) & Swagger OAuth2 setup |
| `src/Services/ExpenseService/*` | Keycloak-only OAuth2/OIDC login & Admin API user/role management (`KeycloakIdentityProviderService`, no local `users`/`roles`/`user_roles` tables), Expense lifecycle & sequential approval workflow, Outbox interceptor/worker, Internal enrichment endpoint (`:5001`) |
| `src/Services/NotificationService/*` | RabbitMQ consumer (`ExpenseEventsConsumerService`), Polly HTTP enrichment client (`ExpenseApiClient`), Notification CRUD/read API (`:5002`) |
| `tests/ExpenseService.UnitTests` | xUnit + Moq + FluentAssertions + EF InMemory unit tests for Result pattern, Domain, Handlers, Multi-tenancy, Soft Delete, Outbox |
| `tests/NotificationService.UnitTests` | xUnit + Moq + FluentAssertions + EF InMemory unit tests for Event Processing, Idempotency, Fallback, Notifications API, Isolation, Soft Delete, RabbitMQ Retry/DLQ policy |
| `tests/ExpenseService.IntegrationTests` | `WebApplicationFactory<Program>` HTTP integration tests for middleware, auth/policies, users/roles, expense workflows, outbox persistence, multi-tenancy, soft delete, internal endpoint |
| `tests/NotificationService.IntegrationTests` | `WebApplicationFactory<Program>` HTTP integration tests for health/correlation, auth, event processing + idempotency + fallback, role/user visibility, mark-as-read, soft delete |

---

## 2. Non-Negotiable Architectural Invariants

Agents **MUST** enforce every invariant below on every change:

1. **Fail-Closed Multi-Tenancy (`BR-1`, `TR-2`):**
   - Every tenant-scoped entity MUST inherit `TenantEntity` or `AggregateRoot` (implements `ITenantEntity`).
   - NEVER call `.IgnoreQueryFilters()` unless explicitly required for system-level operations (seeding, internal service-to-service endpoint after explicit `tenantContext.SetTenant(tenantId)` and `TenantId` predicate check).
   - Never leak cross-tenant records; missing `TenantId` resolves to `Guid.Empty` (fail-closed).
2. **Soft Delete Only (`TR-3`):**
   - NEVER hard-delete domain entities. All entities inherit `Entity` (`ISoftDeletable` + `IAuditableEntity`).
   - Use `repository.SoftDelete(entity, userId, nowUtc)` (and `AuditAndSoftDeleteInterceptor` also converts any accidental `Remove()` to soft delete).
3. **Result Pattern Over Exceptions (`Result` / `Result<T>`):**
   - All CQRS commands/queries MUST return `Result` or `Result<T>` (from `BuildingBlocks.Domain.Results`).
   - Domain state transitions (`UpdateDraft`, `Submit`, `Approve`, `Reject`, `EnsureCanSoftDelete`, `ReplaceRoles`, `MarkAsRead`) return `Result`; Value Objects expose `TryCreate(...) : Result<T>` (keep `Create(...)` only for EF Core value converters and seed data).
   - Minimal API endpoints MUST convert results via `result.ToHttpResult(httpContext, ...)`.
   - Do NOT throw business exceptions (`NotFoundException`, `ForbiddenException`, `ConflictException`, `DomainException`) from handlers for expected error flows; return `Error.NotFound / Forbidden / Unauthorized / Conflict / Failure / Validation`.
4. **Transactional Outbox for Cross-Service Events (`TB-1`, `TR-7`):**
   - NEVER publish directly to RabbitMQ from a command handler.
   - Always raise a domain event on the aggregate (`RaiseDomainEvent(...)`) so `OutboxDomainEventsInterceptor` writes `OutboxMessage` atomically in the same DB transaction.
5. **Clean / Onion Dependency Direction (`TR-5`):**
   - `Domain` has zero infrastructure/framework dependencies.
   - `Application` depends only on `Domain`, `BuildingBlocks.Application`, `BuildingBlocks.Contracts`.
   - `Api` projects stay thin hosts (no business logic in `Program.cs`).
   - Package versions live exclusively in `Directory.Packages.props` (Central Package Management).
6. **Approval Workflow Integrity (`BR-4`):**
   - `AmountInTry <= 5_000m`: HR only -> immediate `Approved` + `ExpenseApprovedDomainEvent`.
   - `AmountInTry > 5_000m`: sequential `HR` (`PendingAdmin`, no approved event yet) -> `Admin` (`Approved` + `ExpenseApprovedDomainEvent`).
   - Rejection requires stage-matched role (`PendingHr` -> HR, `PendingAdmin` -> Admin) and `RejectionReason` (10–500 chars).

---

## 3. Project Skills (Progressive Disclosure)

Load the relevant skill before performing specialized tasks:

| Skill | File | When to Activate |
| --- | --- | --- |
| **Architect** | `.agents/skills/architect/SKILL.md` | Designing new features, modifying domain entities/aggregates, reviewing Clean/Onion boundaries, Multi-Tenancy, Soft Delete, Security, or Result Pattern design |
| **Vertical Slice** | `.agents/skills/vertical-slice/SKILL.md` | Adding or modifying HTTP endpoints, MediatR commands/queries, FluentValidation validators, or `ToHttpResult` mappings |
| **Messaging & Outbox** | `.agents/skills/messaging-outbox/SKILL.md` | Adding or debugging Domain Events, `OutboxMessage`, RabbitMQ exchanges/queues/routing keys, Consumer idempotency, or Polly HTTP enrichment |
| **Tests** | `.agents/skills/tests/SKILL.md` | Writing, updating, or running unit tests (happy paths, boundary conditions, edge cases, multi-tenancy & soft-delete tests) |

---

## 4. Verification & Build Commands

Always run build and tests before finishing any code change:

```powershell
# Full solution build & test
dotnet build IzometriCase.sln
dotnet test IzometriCase.sln

# Sandboxed / single-node mode (if MSBuild named pipes are restricted in environment)
dotnet test IzometriCase.sln --no-restore -m:1 -nr:false -p:UseSharedCompilation=false

# Full stack via Docker Compose
docker compose up --build
```

### Definition of Done Checklist
- [ ] All Clean/Onion layer boundaries respected; no `Domain -> Infrastructure` leaks.
- [ ] New/changed handlers and domain operations follow the **Result Pattern** (`Result` / `Result<T>`).
- [ ] Multi-tenancy (`ITenantEntity`), Soft Delete (`ISoftDeletable`), and Audit fields intact.
- [ ] EF Core migration added if any entity/configuration changed (`dotnet ef migrations add ...`).
- [ ] Both happy-path and edge-case unit + integration tests added and **100% passing**.
- [ ] `README.md` updated if endpoints, events, or configuration keys changed.
