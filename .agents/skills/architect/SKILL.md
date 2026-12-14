---
name: architect
description: >-
  Architecture, DDD, Clean/Onion boundaries, Multi-Tenancy, Soft Delete, Security,
  and Result Pattern guidelines for ExpenseMicroserviceSolution. Activate when
  designing features, changing domain models, reviewing architecture, or validating
  compliance with Case Study requirements (BR-1..BR-6, TR-1..TR-10, TB-1..TB-6).
---

# Architect Skill — ExpenseMicroserviceSolution

Use this skill to preserve Clean Architecture, DDD richness, fail-closed Multi-Tenancy, Soft Delete, and Result Pattern discipline across both microservices.

## 1. Layering & Dependency Rules (Onion / Clean Architecture)

```text
*.Api  --->  *.Infrastructure  --->  *.Application  --->  *.Domain
                    |                      |                   |
          BuildingBlocks.Infra   BuildingBlocks.App   BuildingBlocks.Domain
                    \                      /
                    BuildingBlocks.Contracts
```

- **Domain (`*.Domain`)**: Aggregates, Entities, Value Objects, Enums, Domain Events, Repository interfaces. Zero EF Core, ASP.NET, or RabbitMQ references.
- **Application (`*.Application`)**: Vertical Slices (`Features/<Module>/<Feature>/*Slice.cs`), MediatR Commands/Queries, FluentValidation validators, and Handlers (no HTTP/Minimal API endpoint classes).
- **Infrastructure (`*.Infrastructure`)**: `DbContext`, `IEntityTypeConfiguration<T>`, Repository implementations, Interceptors, RabbitMQ Publisher/Consumer, Polly HTTP clients, Seeders, Migrations.
- **Api (`*.Api`)**: Thin HTTP presentation host (`Program.cs`, `Endpoints/*Endpoints.cs`, `appsettings.json`, `Dockerfile`). DI registration (`AddEndpointsFromAssembly`), Minimal API `IEndpoint` mappings, middleware ordering, `/health`, `app.MapEndpoints()`, and startup migration/seeding.

## 2. DDD & Result Pattern Design Rules

- **Private Setters & Factory Methods**: Never expose public setters on entities or value objects.
- **Value Objects (`ValueObject` base)**:
  - Always expose `public static Result<TVo> TryCreate(...)` for application/domain code.
  - Keep `public static TVo Create(...)` delegating to `TryCreate` (throwing `DomainException` on failure) strictly for EF Core `HasConversion` lambdas and seed data.
- **Aggregate Methods**:
  - State transitions (`UpdateDraft`, `Submit`, `Approve`, `Reject`, `EnsureCanSoftDelete`, `ReplaceRoles`, `MarkAsRead`) return `Result` (or `Result<T>`).
  - Return specific `Error` factories matching HTTP semantics:
    - `Error.Failure(code, message)` -> `400 Bad Request` (Domain Rule Violation)
    - `Error.Validation(message, errors)` -> `400 Bad Request` (Validation Error)
    - `Error.Unauthorized(message)` -> `401 Unauthorized`
    - `Error.Forbidden(message)` -> `403 Forbidden`
    - `Error.NotFound(resource, key)` -> `404 Not Found`
    - `Error.Conflict(message)` -> `409 Conflict`
- **No Exception-Driven Control Flow**: Handlers return `Result` / `Result<T>`. `GlobalExceptionMiddleware` exists only as a safety net for unexpected infrastructure errors and malformed JSON (`BadHttpRequestException` / `JsonException` -> `400`).

## 3. Multi-Tenancy & Soft Delete Guardrails

- **Tenant Scoping**:
  - Tenant-bound tables (`expense_requests`, `notifications`) inherit `TenantEntity` or `AggregateRoot`.
  - Global tables (`tenants`) inherit `GlobalAggregateRoot` (soft-deletable, not tenant-filtered).
  - Users and static roles live exclusively in **Keycloak** (`izometri` realm); `expense_db` has no `users`, `roles`, or `user_roles` tables.
  - `BaseDbContext` automatically applies `e.TenantId == CurrentTenantId` (`tenantContext.TenantId ?? Guid.Empty`) and `!e.IsDeleted`.
- **No Hard Deletes**:
  - Never call raw SQL `DELETE` or bypass `AuditAndSoftDeleteInterceptor`.
  - Deleting a user via `/api/users/{id}` disables the user in Keycloak (`enabled = false`) and records `deleted_at` / `deleted_by` attributes.

## 4. Security, Keycloak OAuth2/OIDC & Middleware Ordering

- **Keycloak OIDC / RS256 Authentication (`TB-2`, `TR-10`):**
  - Both `ExpenseService` and `NotificationService` validate RS256 JWTs issued by Keycloak realm `izometri` (`docker/keycloak/izometri-realm.json`).
  - `ValidIssuers` accepts both internal (`Keycloak:Authority`, e.g., `http://keycloak:8080/realms/izometri`) and browser-facing (`Keycloak:PublicAuthority`, e.g., `http://localhost:8090/realms/izometri`) issuers.
  - Standard OIDC claims only (no duplicate `user_id` or root `roles` mappers): `sub` is the canonical `UserId`, and `KeycloakClaimsMapper.MapKeycloakClaims` maps only static app roles (`Admin`, `HR`, `Personel`) from `realm_access.roles` to `ClaimTypes.Role`.
  - Multi-tenant email uniqueness uses `duplicateEmailsAllowed: true` and tenant-prefixed Keycloak usernames (`{tenantCode}:{email}`, e.g., `acme:ortak@izometri.com`).
  - `POST /api/auth/login` delegates to Keycloak Token Endpoint; `GET/POST/PUT/DELETE /api/users` operate directly against Keycloak Admin REST API via `IIdentityProviderService` (`KeycloakIdentityProviderService`).

Maintain exact middleware order in both `Program.cs` files:
1. `CorrelationIdMiddleware` (must be first so every log and error carries `X-Correlation-Id` in Serilog `LogContext`)
2. `UseStructuredRequestLogging()` (Serilog HTTP request logging enriched with `CorrelationId`, `TenantId`, `UserId`, `EndpointName`)
3. `GlobalExceptionMiddleware` (structured error/warning logs + RFC 7807 `ProblemDetails`)
4. `UseSwagger()` / `UseSwaggerUI()`
5. `UseAuthentication()`
6. `LogContextEnrichmentMiddleware` (pushes authenticated `TenantId`, `UserId`, `UserEmail`, `UserRoles` into Serilog `LogContext`)
7. `UseAuthorization()`
8. `MapGet("/health", ...)` & `MapEndpoints()`

## 5. Architecture Review Checklist

Before approving any design or PR:
- [ ] Does every new tenant entity inherit `TenantEntity` or `AggregateRoot`?
- [ ] Does every new handler return `Result` or `Result<T>` and use `ToHttpResult`?
- [ ] Are business rules enforced inside the Domain Aggregate (not only in handlers/validators)?
- [ ] Are new package versions declared in `Directory.Packages.props` instead of `.csproj`?
- [ ] Does the design preserve Database-per-Service (no cross-DB queries between `expense_db` and `notification_db`)?
