# Kurumsal Harcama Yönetim Sistemi — İzometri Bilişim Case Study (.NET 10)

Multi-Tenant SaaS modelinde, **Clean (Onion) Architecture**, **Domain-Driven Design (DDD)**, **CQRS (MediatR)**, **Vertical Slice Architecture (VSA)** ve **Transactional Outbox Pattern** prensipleriyle **.NET 10** üzerinde geliştirilmiş mikroservis tabanlı **Kurumsal Harcama Yönetim Sistemi**.

---

## İçindekiler

1. [Sistem Altyapısı ve Topolojisi](#1-sistem-altyapısı-ve-topolojisi)
2. [Çalıştırma Kılavuzu](#2-çalıştırma-kılavuzu)
3. [Seed Data — Test Kullanıcıları, Roller ve Örnek Veriler](#3-seed-data--test-kullanıcıları-roller-ve-örnek-veriler)
4. [Gereksinim Karşılama Matrisi (BR / TR / TB)](#4-gereksinim-karşılama-matrisi-br--tr--tb)
5. [Çözüm Yapısı ve Clean / Onion Architecture Katmanları](#5-çözüm-yapısı-ve-clean--onion-architecture-katmanları)
6. [Mimari Desenler ve Tasarım Prensipleri](#6-mimari-desenler-ve-tasarım-prensipleri)
   - [6.1 Domain-Driven Design (DDD)](#61-domain-driven-design-ddd)
   - [6.2 CQRS ve MediatR Pipeline](#62-cqrs-ve-mediatr-pipeline)
   - [6.3 Vertical Slice Architecture (VSA) ve Minimal API](#63-vertical-slice-architecture-vsa-ve-minimal-api)
   - [6.4 Multi-Tenancy (Fail-Closed İzolasyon)](#64-multi-tenancy-fail-closed-izolasyon)
   - [6.5 Soft Delete ve Audit Trail](#65-soft-delete-ve-audit-trail)
   - [6.6 Repository ve Unit of Work Pattern](#66-repository-ve-unit-of-work-pattern)
   - [6.7 Güvenlik, Kimlik Doğrulama ve Yetkilendirme](#67-güvenlik-kimlik-doğrulama-ve-yetkilendirme)
   - [6.8 Correlation ID ve Merkezi Hata Yönetimi](#68-correlation-id-ve-merkezi-hata-yönetimi)
   - [6.9 Sıralı Harcama Onay İş Akışı (State Machine)](#69-sıralı-harcama-onay-iş-akışı-state-machine)
7. [RabbitMQ ve Transactional Outbox Pattern](#7-rabbitmq-ve-transactional-outbox-pattern)
   - [7.1 Dual-Write Problemi ve Outbox Çözümü](#71-dual-write-problemi-ve-outbox-çözümü)
   - [7.2 Adım Adım Olay Yaşam Döngüsü](#72-adım-adım-olay-yaşam-döngüsü)
   - [7.3 RabbitMQ Topolojisi ve Mesajlaşma Ayarları](#73-rabbitmq-topolojisi-ve-mesajlaşma-ayarları)
   - [7.4 Integration Event Kontratları](#74-integration-event-kontratları)
   - [7.5 Idempotency ve Senkron HTTP Zenginleştirme (Polly)](#75-idempotency-ve-senkron-http-zenginleştirme-polly)
8. [Veritabanı Şeması ve İndeks Tasarımı](#8-veritabanı-şeması-ve-indeks-tasarımı)
9. [API Endpoint Referansı](#9-api-endpoint-referansı)
   - [9.1 Ortak Kurallar, Header'lar ve Hata Formatı](#91-ortak-kurallar-headerlar-ve-hata-formatı)
   - [9.2 Tüm Endpoint'lerin Özet Tablosu](#92-tüm-endpointlerin-özet-tablosu)
   - [9.3 ExpenseService Endpoint'leri (`:5001`)](#93-expenseservice-endpointleri-5001)
   - [9.4 NotificationService Endpoint'leri (`:5002`)](#94-notificationservice-endpointleri-5002)
   - [9.5 Uçtan Uca Örnek API Akışı](#95-uçtan-uca-örnek-api-akışı)
10. [Teknoloji Yığını, Yapılandırma ve Test Mimarisi](#10-teknoloji-yığını-yapılandırma-ve-test-mimarisi)

---

## 1. Sistem Altyapısı ve Topolojisi

Sistem **Database-per-Service** ve **Event-Driven Microservices** yaklaşımıyla tasarlanmıştır. `ExpenseService` ve `NotificationService` bağımsız derlenen, kendi veritabanına sahip iki ayrı API'dir ve birbirlerinin veritabanına doğrudan erişmez.

```mermaid
flowchart TB
    Client["İstemci / Swagger UI / Postman"]

    subgraph DockerNetwork["Docker Compose Ağı"]
        subgraph ExpenseMicroservice["izometri-expense-service (:5001 -> :8080)"]
            ExpApi["ExpenseService.Api<br/>Auth, Users, Expenses, Internal API"]
            OutboxWorker["OutboxProcessorService<br/>(BackgroundService, 2sn polling)"]
        end

        subgraph NotificationMicroservice["izometri-notification-service (:5002 -> :8080)"]
            NotifApi["NotificationService.Api<br/>Notifications API"]
            ConsumerWorker["ExpenseEventsConsumerService<br/>(BackgroundService, prefetch=10)"]
            HttpClient["ExpenseApiClient<br/>(Polly Standard Resilience)"]
        end

        subgraph Postgres["izometri-postgres (PostgreSQL 16 Alpine :5432)"]
            ExpDb[("expense_db<br/>tenants, roles, users,<br/>user_roles, expense_requests,<br/>outbox_messages")]
            NotifDb[("notification_db<br/>notifications")]
        end

        Rabbit{{"izometri-rabbitmq<br/>(RabbitMQ 3.13 Management :5672 / :15672)<br/>Topic Exchange: izometri.expense.events<br/>Queue: notification.expense.events"}}
    end

    Client -->|"HTTP + JWT + X-Correlation-Id"| ExpApi
    Client -->|"HTTP + JWT + X-Correlation-Id"| NotifApi

    ExpApi -->|"EF Core + Global Filters<br/>+ Audit / SoftDelete / Outbox Interceptors"| ExpDb
    OutboxWorker -->|"Pending Outbox Sorgusu"| ExpDb
    OutboxWorker -->|"AMQP BasicPublish (Persistent)"| Rabbit

    Rabbit -->|"BasicConsume (Manual Ack)"| ConsumerWorker
    ConsumerWorker -->|"GET /api/internal/expenses/{id}<br/>X-Internal-Api-Key + X-Tenant-Id"| HttpClient
    HttpClient -->|"Sync HTTP Enrichment"| ExpApi
    ConsumerWorker -->|"Idempotent Insert"| NotifDb
    NotifApi -->|"EF Core + Global Filters"| NotifDb
```

### Container ve Altyapı Bileşenleri (`docker-compose.yml`)

| Container Adı | İmaj / Build | Host -> Container Port | Başlangıç Bağımlılığı & Healthcheck | Açıklama |
| --- | --- | --- | --- | --- |
| `izometri-postgres` | `postgres:16-alpine` | `5432 -> 5432` | `pg_isready -U postgres` (5sn aralık, 10 deneme) | `./docker/postgres-init/init-databases.sql` ile ilk açılışta `expense_db` ve `notification_db` veritabanlarını oluşturur. Veriler `postgres_data` volume'unda kalıcıdır. |
| `izometri-rabbitmq` | `rabbitmq:3.13-management-alpine` | `5672 -> 5672` (AMQP)<br/>`15672 -> 15672` (UI) | `rabbitmq-diagnostics -q ping` (5sn aralık, 10 deneme) | Event broker ve RabbitMQ Management UI (`guest` / `guest`). |
| `izometri-keycloak` | `quay.io/keycloak/keycloak:26.0` | `8090 -> 8080` (`KEYCLOAK_PORT`) | `/realms/izometri/.well-known/openid-configuration` | OAuth 2.0 / OIDC Identity Provider (`izometri` realm'ı, roller, protocol mapper'lar ve 9 seed kullanıcısı `docker/keycloak/izometri-realm.json` ile otomatik import edilir). Admin konsolu: `admin` / `admin`. |
| `izometri-expense-service` | Multi-stage Dockerfile (`sdk:10.0` -> `aspnet:10.0`) | `5001 -> 8080` | `postgres` (healthy), `rabbitmq` (healthy), `keycloak` (healthy) | Keycloak OAuth2 login + Admin API kullanıcı/rol senkronizasyonu, harcama CRUD/onay iş akışı ve Outbox yayını. |
| `izometri-notification-service` | Multi-stage Dockerfile (`sdk:10.0` -> `aspnet:10.0`) | `5002 -> 8080` | `postgres` (healthy), `rabbitmq` (healthy), `keycloak` (healthy), `expense-service` (started) | Keycloak RS256 JWT doğrulaması, RabbitMQ consumer, Polly HTTP detay zenginleştirme ve bildirim API'si. |

- **Veritabanı Dayanıklılığı:** Her iki servisin `DbContext` tanımında `npgsql.EnableRetryOnFailure(3)` etkindir.
- **Otomatik Migration & Seed:** Başlangıçta `ExpenseService` (`Database:AutoMigrateAndSeed=true`) migration + idempotent seed çalıştırır; `NotificationService` (`Database:AutoMigrate=true`) kendi migration'larını uygular.

---

## 2. Çalıştırma Kılavuzu

### 1. Docker Compose ile Çalıştırma (Önerilen)

```bash
docker compose up --build
```

Servis adresleri:
- **Keycloak Admin Console:** `http://localhost:8090` (`admin` / `admin`, Realm: `izometri`)
- **Expense Service Swagger UI (OAuth2 + Bearer):** `http://localhost:5001/swagger`
- **Notification Service Swagger UI (OAuth2 + Bearer):** `http://localhost:5002/swagger`
- **RabbitMQ Management UI:** `http://localhost:15674` (`guest` / `guest`)
- **PostgreSQL:** `localhost:5435` (`postgres` / `postgres`, veritabanları: `expense_db`, `notification_db`)

### 2. Lokal .NET 10 SDK ile Derleme, Çalıştırma ve Test

```bash
dotnet build IzometriCase.sln
dotnet test IzometriCase.sln
```

PostgreSQL ve RabbitMQ yerelde çalışırken servisleri ayrı ayrı başlatmak için:

```bash
dotnet run --project src/Services/ExpenseService/ExpenseService.Api
dotnet run --project src/Services/NotificationService/NotificationService.Api
```

---

## 3. Seed Data — Test Kullanıcıları, Roller ve Örnek Veriler

İlk açılışta `tenants` tablosu boşsa `ExpenseDbSeeder` aşağıdaki örnek verileri otomatik olarak yükler (seed harcamalarında canlı RabbitMQ olayı tetiklenmemesi için `ClearDomainEvents()` çağrılır).

### Tenant'lar
- **`ACME`** (`11111111-1111-1111-1111-111111111111`) — *Acme Teknoloji A.Ş.*
- **`BETA`** (`22222222-2222-2222-2222-222222222222`) — *Beta Lojistik A.Ş.*

### Test Kullanıcıları ve Roller

Tüm test kullanıcılarının ortak şifresi: **`Password123!`**

| Tenant Kodu | E-Posta | Roller | Açıklama |
| --- | --- | --- | --- |
| `ACME` | `admin@acme.com` | `Admin` | ACME tenant yöneticisi (kullanıcı yönetimi + >5.000 TL 2. onay) |
| `ACME` | `hr@acme.com` | `HR` | ACME İK yetkilisi (<=5.000 TL tek onay, >5.000 TL 1. onay) |
| `ACME` | `personel@acme.com` | `Personel` | ACME çalışanı (yalnızca kendi talepleri) |
| `ACME` | `hr.admin@acme.com` | `HR`, `Admin` | Çoklu rol (`BR-2`) örnek kullanıcısı |
| `ACME` | `ortak@izometri.com` | `Personel` | Tenant bazlı e-posta tekilliği testi (ACME) |
| `BETA` | `admin@beta.com` | `Admin` | BETA tenant yöneticisi (ACME verilerini göremez) |
| `BETA` | `hr@beta.com` | `HR` | BETA İK yetkilisi |
| `BETA` | `personel@beta.com` | `Personel` | BETA çalışanı |
| `BETA` | `ortak@izometri.com` | `Personel` | Tenant bazlı e-posta tekilliği testi (BETA — aynı e-posta!) |

### Başlangıç Harcama Kayıtları
- **ACME:** `2.500 TRY` (`Travel`, `PendingHr` — tek HR onayı), `8.500 TRY` (`Education`, `PendingHr` — HR + Admin sıralı onay), `1.200 TRY` (`Supplies`, `Draft`).
- **BETA:** `200 EUR` = `7.600 TRY` (`Other`, `PendingHr` — multi-tenant izolasyon testi için).

---

## 4. Gereksinim Karşılama Matrisi (BR / TR / TB)

| Kod | Gereksinim | Uygulama Detayı |
| --- | --- | --- |
| **BR-1 / TR-2** | Multi-Tenant İzolasyon | `ITenantEntity` + `BaseDbContext` dinamik fail-closed Global Query Filter (`CurrentTenantId => tenantContext.TenantId ?? Guid.Empty`) + JWT `tenant_id` claim çözümlemesi + `(TenantId, Email)` partial unique index |
| **BR-2 / TR-4** | Rol Tabanlı Yetkilendirme | Statik roller (`Admin`, `HR`, `Personel`), çoklu rol desteği (`UserRole`), JWT `ClaimTypes.Role` claim'leri ve Endpoint Authorization Policies (`AdminOnly`, `HrOrAdmin`, `AuthenticatedUser`) |
| **BR-3** | Harcama Talebi | Kategori (`Travel`, `Supplies`, `Education`, `Other`), `Money(Amount, Currency)` VO (`TRY`, `USD`, `EUR`), `ExpenseDescription` (20–1000 karakter), `Draft -> Pending -> Approved / Rejected` |
| **BR-4** | Sıralı Onay Süreci | `<= 5.000 TRY`: Yalnızca HR onayı. `> 5.000 TRY`: Önce HR (`PendingAdmin`), sonra Admin onayı. Red nedeni zorunlu (`RejectionReason`, 10–500 karakter) |
| **BR-5 / TR-7** | Asenkron + Senkron İletişim | RabbitMQ Topic Exchange (`expense.created`, `expense.approved`, `expense.rejected`) + `NotificationService -> ExpenseService` senkron HTTP detay zenginleştirme (`GET /api/internal/expenses/{id}`, Polly Standard Resilience + fallback) |
| **BR-6** | Sorgulama & Sayfalama | Personel yalnız kendi talepleri, HR/Admin tenant'taki tüm talepler; `status`, `category`, `fromDate`, `toDate` filtreleri ve `PagedResult<T>` |
| **TR-1** | Mikroservis Mimarisi | 2 bağımsız API (`ExpenseService.Api` + `NotificationService.Api`) ve Database-per-Service (`expense_db` + `notification_db`) |
| **TR-3** | Soft Delete | `ISoftDeletable` + `AuditAndSoftDeleteInterceptor` (fiziksel silmeyi otomatik Soft Delete'e çevirir, `IsDeleted`, `DeletedAt`, `DeletedBy`) + `!IsDeleted` Global Query Filter |
| **TR-5** | Onion / Clean Architecture | `Domain -> Application -> Infrastructure -> Api` bağımlılık yönü + `BuildingBlocks` + Vertical Slice Architecture |
| **TR-6** | Repository & Unit of Work | `IGenericRepository<T>`, özelleştirilmiş domain repository'leri ve `EfUnitOfWork<TDbContext>` |
| **TR-8** | Validasyon | MediatR `ValidationBehavior` (FluentValidation DTO doğrulamaları) + Rich Domain / Value Object iş kuralı doğrulamaları |
| **TR-9** | ORM & Database | EF Core 10 + Npgsql (PostgreSQL 16), Code-First Migrations, Global Query Filters (`TenantId` + `!IsDeleted`) |
| **TR-10 / TB-2** | Authentication & OAuth 2.0 (Keycloak) | Keycloak 26 OAuth 2.0 / OIDC (`izometri` realm'ı, RS256 JWKS doğrulama, `tenant_id`, `tenant_code`, `user_id`, `roles` protocol mapper'ları), `POST /api/auth/login` Keycloak token proxy, Swagger OAuth2 PKCE + Keycloak Admin API kullanıcı/rol senkronizasyonu |
| **TB-1** | Outbox Pattern | `OutboxDomainEventsInterceptor` (DB transaction içinde atomik `outbox_messages` kaydı) + `OutboxProcessorService` background worker |
| **TB-3** | Unit Testing | `ExpenseService.UnitTests` & `NotificationService.UnitTests` (xUnit + Moq + FluentAssertions + EF InMemory) |
| **TB-4** | Docker Support | `docker-compose.yml` (PostgreSQL + RabbitMQ + 2 API) + multi-stage Dockerfile'lar |
| **TB-5** | API Documentation | JWT Bearer destekli Swagger/OpenAPI UI (her iki serviste `/swagger`) |
| **TB-6** | Logging & Correlation ID | `CorrelationIdMiddleware` + `X-Correlation-Id` HTTP/RabbitMQ/Outbox uçtan uca taşıma + `LoggingBehavior` |

---

## 5. Çözüm Yapısı ve Clean / Onion Architecture Katmanları

Bağımlılıklar her zaman dış katmanlardan içe (`Domain`) doğru akar. Paylaşılan çapraz kesen (cross-cutting) yetenekler `BuildingBlocks` altında toplanmıştır.

```mermaid
flowchart BT
    subgraph Shared["BuildingBlocks (Ortak Çekirdek)"]
        BBD["BuildingBlocks.Domain<br/>Entity, AggregateRoot, ValueObject,<br/>DomainExceptions, IGenericRepository, IUnitOfWork"]
        BBA["BuildingBlocks.Application<br/>Behaviors, ITenantContext, ICurrentUserService,<br/>IEndpoint, PagedResult, SecurityConstants"]
        BBC["BuildingBlocks.Contracts<br/>Integration Events, InternalExpenseDetailDto,<br/>RabbitMqConstants"]
        BBI["BuildingBlocks.Infrastructure<br/>BaseDbContext, Interceptors, Middlewares,<br/>RabbitMqConnectionProvider, JWT/Swagger"]
    end

    subgraph Svc["Her Mikroservis (ExpenseService / NotificationService)"]
        Dom["*.Domain<br/>Aggregates, Entities, ValueObjects,<br/>Enums, Domain Events, Repo Interfaces"]
        App["*.Application<br/>Vertical Slices (Commands, Queries,<br/>Validators, Handlers, Minimal API Endpoints)"]
        Inf["*.Infrastructure<br/>DbContext, EF Configurations, Repositories,<br/>Migrations, RabbitMQ, Outbox, HTTP Clients"]
        Api["*.Api<br/>Program.cs (Thin Host), appsettings, Dockerfile"]
    end

    BBA --> BBD
    BBI --> BBA
    BBI --> BBC

    Dom --> BBD
    App --> Dom
    App --> BBA
    App --> BBC
    Inf --> App
    Inf --> BBI
    Api --> Inf
    Api --> App
```

### Dizin Haritası

```text
src/
├── BuildingBlocks/
│   ├── BuildingBlocks.Domain/          # Entity, TenantEntity, AggregateRoot, GlobalAggregateRoot, ValueObject, Exceptions, IGenericRepository, IUnitOfWork
│   ├── BuildingBlocks.Application/     # LoggingBehavior, ValidationBehavior, ITenantContext, ICurrentUserService, IEndpoint, PagedResult, SecurityConstants
│   ├── BuildingBlocks.Contracts/       # ExpenseCreated/Approved/RejectedIntegrationEvent, InternalExpenseDetailDto, RabbitMqConstants
│   └── BuildingBlocks.Infrastructure/  # BaseDbContext (Global Filters), AuditAndSoftDeleteInterceptor, OutboxMessage, CorrelationId & GlobalException Middleware, JWT & Swagger
└── Services/
    ├── ExpenseService/
    │   ├── ExpenseService.Domain/         # Tenant, Role, User, UserRole, ExpenseRequest, Money, EmailAddress, ExpenseDescription, RejectionReason, DomainEvents
    │   ├── ExpenseService.Application/    # Features/{Auth, Users, Expenses}/* Vertical Slices
    │   ├── ExpenseService.Infrastructure/ # ExpenseDbContext, EntityConfigurations, Repositories, OutboxDomainEventsInterceptor, RabbitMqOutboxPublisher, Seed, Pbkdf2/Jwt/Currency
    │   └── ExpenseService.Api/            # Program.cs, appsettings.json, Dockerfile
    └── NotificationService/
        ├── NotificationService.Domain/         # Notification Aggregate, NotificationType/Channel/Status, INotificationRepository
        ├── NotificationService.Application/    # Features/Events/ProcessExpenseEvents, Features/Notifications/ManageNotifications
        ├── NotificationService.Infrastructure/ # NotificationDbContext, NotificationRepository, ExpenseEventsConsumerService, ExpenseApiClient (Polly), MockNotificationSender
        └── NotificationService.Api/            # Program.cs, appsettings.json, Dockerfile
tests/
├── ExpenseService.UnitTests/           # Domain, CQRS Handlers, Multi-Tenancy, Soft Delete, Outbox testleri
└── NotificationService.UnitTests/      # Event Processing, Idempotency, Enrichment/Fallback, Isolation, Soft Delete testleri
```

---

## 6. Mimari Desenler ve Tasarım Prensipleri

- **Domain-Driven Design (DDD), CQRS, VSA ve Result Pattern:** Tüm CQRS handler'ları (`IRequest<Result<T>>` / `IRequest<Result>`) ve domain durum geçiş metotları (`UpdateDraft`, `Submit`, `Approve`, `Reject`, `EnsureCanSoftDelete`, `ReplaceRoles`, `MarkAsRead`) exception fırlatmak yerine `BuildingBlocks.Domain.Results.Result` / `Error` döner. `ValidationBehavior` doğrulama hatalarını doğrudan `Error.Validation` sonucuna çevirir; Minimal API uç noktaları `result.ToHttpResult(httpContext, ...)` ile RFC 7807 `ProblemDetails` (`correlationId`, `errorCode`, `errors`) üretir.
- **Bozuk JSON Koruması:** `GlobalExceptionMiddleware`, beklenmeyen hatalar için güvenlik ağı görevi görür ve bozuk JSON (`BadHttpRequestException` / `JsonException`) gövdelerini `400 Bad Request` olarak döner.

### 6.1 Domain-Driven Design (DDD)

- **Rich Domain Model & Encapsulation:** Tüm entity property'leri `private set` / `protected set` olarak korunur. Nesne üretimi `static Create(...)` factory metotlarıyla, durum geçişleri ise yalnızca iş kuralı içeren domain metotlarıyla (`UpdateDraft`, `Submit`, `Approve`, `Reject`, `ReplaceRoles`, `MarkAsRead`, `MarkSent`, `MarkFailed`) yapılır.
- **Aggregate Kökleri:**
  - `AggregateRoot` (`TenantEntity` + `IHasDomainEvents`): Tenant kapsamlı aggregate'ler (`User`, `ExpenseRequest`, `Notification`).
  - `GlobalAggregateRoot` (`Entity` + `IHasDomainEvents`): Sistem/global seviye aggregate'ler (`Tenant`, `Role`).
- **Value Object'ler (`ValueObject` taban sınıfı, yapısal eşitlik):**
  - `Money(Amount, Currency)`: Tutar `> 0`, 2 ondalığa (`MidpointRounding.AwayFromZero`) yuvarlanır; `TRY`, `USD`, `EUR` destekler. EF Core'da `OwnsOne` ile `Amount` ve `Currency` kolonlarına eşlenir.
  - `EmailAddress(Value)`: Trim + lowercase normalizasyonu ve `[GeneratedRegex]` ile format kontrolü yapar.
  - `ExpenseDescription(Value)`: `20`–`1000` karakter kuralını domain seviyesinde zorlar.
  - `RejectionReason(Value)`: `10`–`500` karakter kuralını domain seviyesinde zorlar.
- **Domain Events:** `ExpenseRequest` üzerinde `Submit`, `Approve` (nihai onay) ve `Reject` işlemleri ilgili domain event'i (`ExpenseCreatedDomainEvent`, `ExpenseApprovedDomainEvent`, `ExpenseRejectedDomainEvent`) belleğe kaydeder; persistence aşamasında Outbox kaydına dönüşür.

### 6.2 CQRS ve MediatR Pipeline

Tüm uygulama işlemleri `IRequest<TResponse>` üzerinden **Command** (yazma) veya **Query** (okuma) olarak ayrılır. Her istek sırasıyla şu pipeline'dan geçer:

```mermaid
flowchart LR
    EP["Minimal API Endpoint"] --> LB["1. LoggingBehavior<br/>RequestName, CorrelationId,<br/>TenantId, UserId, ElapsedMs"]
    LB --> VB["2. ValidationBehavior<br/>FluentValidation (Task.WhenAll)<br/>Hata varsa ValidationException (400)"]
    VB --> HD["3. Command / Query Handler<br/>Domain + Repository + UnitOfWork"]
    HD --> RES["Response DTO / PagedResult"]
```

### 6.3 Vertical Slice Architecture (VSA) ve Minimal API

Her iş özelliği `Features/<Modül>/<Özellik>/` altında tek bir dikey dilimde toplanır (`Command/Query` + `Validator` + `Handler` + `IEndpoint`).
- `AddEndpointsFromAssembly(assembly)` tüm `IEndpoint` implementasyonlarını reflection ile DI konteynerine kaydeder.
- `app.MapEndpoints()` tüm Minimal API route'larını otomatik haritalar; böylece `Program.cs` ince bir host (Thin Host) olarak kalır.

### 6.4 Multi-Tenancy (Fail-Closed İzolasyon)

Sistem paylaşımlı şema + `TenantId` ayrımı stratejisini **fail-closed** güvenlik modeliyle uygular:

1. **`TenantContext`:** Öncelikli olarak açık override (`SetTenant(guid)`) varsa onu kullanır (Login, Internal API, RabbitMQ Consumer gibi JWT'siz akışlarda); aksi halde HTTP isteğindeki JWT'nin `tenant_id` claim'inden tenant bilgisini çözer.
2. **`BaseDbContext` Dinamik Global Query Filter:** `OnModelCreating` içinde `ITenantEntity` uygulayan tüm entity'ler için otomatik olarak `e.TenantId == this.CurrentTenantId` filtresi üretilir. `CurrentTenantId => tenantContext.TenantId ?? Guid.Empty;` olduğundan tenant bağlamı bulunmayan hiçbir sorgu başka tenant verisi döndüremez.
3. **Tenant Bazlı Tekillik:** `users` tablosunda `(TenantId, Email)` üzerinde partial unique index (`WHERE "IsDeleted" = false`) bulunur; aynı e-posta farklı tenant'larda bağımsız olarak yer alabilir.

### 6.5 Soft Delete ve Audit Trail

- Tüm entity'ler `Entity` taban sınıfı üzerinden `IAuditableEntity` (`CreatedAt`, `CreatedBy`, `UpdatedAt`, `UpdatedBy`) ve `ISoftDeletable` (`IsDeleted`, `DeletedAt`, `DeletedBy`) alanlarını taşır.
- `AuditAndSoftDeleteInterceptor` (`SaveChangesInterceptor`):
  - `Added` -> `CreatedAt` (UTC) ve `CreatedBy` otomatik set edilir.
  - `Modified` -> `UpdatedAt` (UTC) ve `UpdatedBy` otomatik set edilir.
  - `Deleted` (`ISoftDeletable` ise) -> `EntityState.Modified` durumuna çevrilir ve `SoftDelete(userId, now)` çağrılır; **fiziksel silme hiçbir koşulda gerçekleşmez**.
- `BaseDbContext`, tüm `ISoftDeletable` entity'lere global `!e.IsDeleted` filtresi ekler.

### 6.6 Repository ve Unit of Work Pattern

- `IGenericRepository<TEntity>` (`GenericRepository<TEntity, TDbContext>`) ortak CRUD, sorgu ve soft-delete metotlarını sağlar.
- Özelleştirilmiş domain repository'leri (`ITenantRepository`, `IRoleRepository`, `IUserRepository`, `IExpenseRepository`, `INotificationRepository`) domain sorgularını kapsüller.
- `IUnitOfWork` (`EfUnitOfWork<TDbContext>`) atomik `SaveChangesAsync` ve açık transaction (`BeginTransactionAsync`, `CommitTransactionAsync`, `RollbackTransactionAsync`) desteği sunar.

### 6.7 Güvenlik, Kimlik Doğrulama ve Yetkilendirme

- **Şifre Hashleme (`Pbkdf2PasswordHasher`):** `PBKDF2-HMAC-SHA256`, `100.000` iterasyon, `16 byte` salt, `32 byte` hash (`{iterations}.{salt}.{hash}`); doğrulamada `CryptographicOperations.FixedTimeEquals`.
- **JWT (`JwtTokenGenerator`):** `HMAC-SHA256`, varsayılan `120 dk` süre, `30 sn` `ClockSkew`. Claim'ler: `sub`, `jti`, `user_id`, `tenant_id`, `tenant_code`, `ClaimTypes.Name`, `ClaimTypes.Email` ve her aktif rol için `ClaimTypes.Role`.
- **Yetki Politikaları:** `AuthenticatedUser`, `HrOrAdmin` (`HR` veya `Admin`), `AdminOnly` (`Admin`).
- **İç Servis Güvenliği:** `/api/internal/expenses/{id}` endpoint'i `X-Internal-Api-Key` ve `X-Tenant-Id` header kontrolü ile korunur.

### 6.8 Correlation ID ve Merkezi Hata Yönetimi

HTTP middleware sırası: `CorrelationIdMiddleware` -> `GlobalExceptionMiddleware` -> `Swagger` -> `Authentication` -> `Authorization` -> `Minimal API Endpoints`.

- **`CorrelationIdMiddleware`:** Gelen `X-Correlation-Id` header'ını alır (yoksa yeni 32 karakter GUID üretir), `ICorrelationContext`'e yazar, response header'a ekler ve `ILogger.BeginScope` ile loglara bağlar.
- **`GlobalExceptionMiddleware`:** İstisnaları **RFC 7807 `ProblemDetails`** (`application/problem+json`) formatında ve `correlationId` alanıyla döner:

| Exception Türü | HTTP Durum Kodu | `title` | Not |
| --- | --- | --- | --- |
| `FluentValidation.ValidationException` | `400 Bad Request` | `Validation Error` | Alan bazlı `errors` sözlüğü içerir |
| `DomainException` | `400 Bad Request` | `Domain Rule Violation` | İş kuralı ihlali |
| `UnauthorizedException` | `401 Unauthorized` | `Unauthorized` | Kimlik doğrulama hatası |
| `ForbiddenException` | `403 Forbidden` | `Forbidden` | Rol / sahiplik yetkisi yetersiz |
| `NotFoundException` | `404 Not Found` | `Not Found` | Kayıt yok veya başka tenant'ta |
| `ConflictException` | `409 Conflict` | `Conflict` | Çakışan kayıt (örn. tenant içi mükerrer e-posta) |
| Diğer yakalanmayan istisnalar | `500 Internal Server Error` | `Internal Server Error` | Hata detayları loga yazılır |

### 6.9 Sıralı Harcama Onay İş Akışı (State Machine)

`ConfigurableCurrencyConverter`, harcamayı `AmountInTry` değerine çevirir (`USD=35.0`, `EUR=38.0`). Çift onay eşiği **`5.000 TRY`** (`ExpenseRequest.DualApprovalThresholdTry`) olarak belirlenmiştir.

```mermaid
stateDiagram-v2
    [*] --> Draft : POST /api/expenses (saveAsDraft=true)
    [*] --> PendingHr : POST /api/expenses (saveAsDraft=false)<br/>[Event: expense.created -> HR]

    Draft --> Draft : PUT /api/expenses/{id} (Sadece sahibi)
    Draft --> PendingHr : POST /api/expenses/{id}/submit<br/>[Event: expense.created -> HR]

    state Pending {
        PendingHr : Status=Pending, ApprovalStage=PendingHr
        PendingAdmin : Status=Pending, ApprovalStage=PendingAdmin
        PendingHr --> PendingAdmin : HR Onayı (AmountInTry > 5.000 TRY)
    }

    PendingHr --> Approved : HR Onayı (AmountInTry <= 5.000 TRY)<br/>[Event: expense.approved -> Personel]
    PendingAdmin --> Approved : Admin Onayı<br/>[Event: expense.approved -> Personel]

    PendingHr --> Rejected : HR Reddi (min. 10 karakter neden)<br/>[Event: expense.rejected -> Personel]
    PendingAdmin --> Rejected : Admin Reddi (min. 10 karakter neden)<br/>[Event: expense.rejected -> Personel]

    Approved --> [*]
    Rejected --> [*]
```

---

## 7. RabbitMQ ve Transactional Outbox Pattern

### 7.1 Dual-Write Problemi ve Outbox Çözümü

Veritabanına yazma ve RabbitMQ'ya mesaj basma işlemlerini ayrı adımlarda yapmak **Dual-Write** tutarsızlığına yol açar (DB commit olup broker'a erişilemezse event kaybolur; mesaj gidip DB rollback olursa hayalet event oluşur).

Bu projede **Transactional Outbox Pattern** ile domain değişikliği ve ilgili integration event **aynı ACID PostgreSQL transaction'ı** içinde atomik olarak kaydedilir; mesajın RabbitMQ'ya teslimi ise arka plan işçisi (`OutboxProcessorService`) tarafından güvenilir biçimde yürütülür.

### 7.2 Adım Adım Olay Yaşam Döngüsü

```mermaid
sequenceDiagram
    autonumber
    participant Client as İstemci
    participant ExpApi as ExpenseService API
    participant Domain as ExpenseRequest Aggregate
    participant Interceptor as OutboxDomainEventsInterceptor
    participant ExpDb as PostgreSQL (expense_db)
    participant Worker as OutboxProcessorService (2sn)
    participant RMQ as RabbitMQ (izometri.expense.events)
    participant Consumer as ExpenseEventsConsumerService
    participant Polly as ExpenseApiClient (Polly)
    participant NotifDb as PostgreSQL (notification_db)

    Client->>ExpApi: POST /api/expenses (veya submit / approve / reject)
    ExpApi->>Domain: Submit() / Approve() / Reject()
    Domain-->>Domain: RaiseDomainEvent(...)
    ExpApi->>ExpDb: unitOfWork.SaveChangesAsync()
    Note over Interceptor,ExpDb: Aynı DB Transaction içinde atomik kayıt
    Interceptor->>Domain: DomainEvents oku & temizle
    Interceptor->>ExpDb: outbox_messages tablosuna IntegrationEvent JSON ekle
    ExpDb-->>ExpApi: Transaction Commit (Expense + OutboxMessage)
    ExpApi-->>Client: 201 Created / 200 OK

    loop Her 2 saniyede bir (BatchSize=20, MaxRetries=5)
        Worker->>ExpDb: ProcessedOnUtc IS NULL AND RetryCount < 5 (OccurredOnUtc sırası)
        Worker->>RMQ: BasicPublishAsync(exchange, routingKey, payload, Persistent=true)
        alt Yayın Başarılı
            Worker->>ExpDb: ProcessedOnUtc = UtcNow, LastError = null
        else Yayın Hatası
            Worker->>ExpDb: RetryCount++, LastError = ex.Message
        end
    end

    RMQ->>Consumer: Deliver (notification.expense.events, Manual Ack)
    Consumer->>NotifDb: ExistsBySourceEventIdAsync(EventId)? (Idempotency)
    alt Duplicate Event
        Consumer-->>RMQ: BasicAck (Atlandı)
    else Yeni Event
        Consumer->>Polly: GET /api/internal/expenses/{expenseId}
        Polly->>ExpApi: X-Internal-Api-Key + X-Tenant-Id + X-Correlation-Id
        alt HTTP 200 OK
            ExpApi-->>Polly: InternalExpenseDetailDto
        else HTTP Hata / Timeout
            Polly-->>Consumer: null (Fallback: Event payload kullanılır)
        end
        Consumer->>Consumer: MockNotificationSender.SendAsync()
        Consumer->>NotifDb: Notification kaydı (Status=Sent / Failed)
        Consumer-->>RMQ: BasicAck (Hata halinde BasicNack + requeue: true)
    end
```

### 7.3 RabbitMQ Topolojisi ve Mesajlaşma Ayarları

| Bileşen | Değer | Özellikler |
| --- | --- | --- |
| **Exchange (Ana)** | `izometri.expense.events` | Tip: `Topic`, `durable: true`, `autoDelete: false` |
| **Queue (Ana)** | `notification.expense.events` | `durable: true`, `x-dead-letter-exchange: izometri.expense.events.dlx`, `x-dead-letter-routing-key: notification.expense.events.dlq` |
| **Retry Exchange & Queue** | `izometri.expense.events.retry`<br/>`notification.expense.events.retry` | Tip: `Topic` (`#` binding), `x-message-ttl: 2000` (2 sn gecikmeli tekrar deneme), TTL dolunca orijinal routing key ile ana exchange'e döner |
| **Dead Letter Exchange & DLQ** | `izometri.expense.events.dlx`<br/>`notification.expense.events.dlq` | Tip: `Direct`, `durable: true`; 3 başarısız deneme sonrası `BasicNack(requeue: false)` ile kalıcı hatalı (*poison*) mesajlar buraya düşer |
| **Routing Keys** | `expense.created`, `expense.approved`, `expense.rejected` | Üç routing key de `notification.expense.events` kuyruğuna bağlıdır |
| **Bağlantı Yönetimi** | `RabbitMqConnectionProvider` | Singleton, `SemaphoreSlim(1,1)` thread-safe lazy oluşturma, `AutomaticRecoveryEnabled = true` |
| **Mesaj Özellikleri** | `BasicProperties` | `Persistent = true`, `ContentType = "application/json"`, `CorrelationId`, `Type` |
| **AMQP Headers** | `X-Correlation-Id`, `X-Tenant-Id`, `x-retry-count`, `x-last-error` | Dağıtık izleme, tenant bağlamı ve consumer retry takibi için kullanılır |
| **Outbox Polling** | `OutboxProcessorService` | 2 saniye periyot, `BatchSize = 20`, `MaxRetries = 5`, `OccurredOnUtc` sıralı FIFO |
| **Consumer QoS, Retry & DLQ** | `ExpenseEventsConsumerService` | `prefetchCount = 10`, `autoAck = false`; başarıda `BasicAck`; 1. ve 2. hatada `x-retry-count` artırılarak 2 sn TTL'li retry kuyruğuna gönderilir; **3. deneme de başarısız olursa `BasicNack(requeue: false)` ile DLQ'ya düşürülür** |

### 7.4 Integration Event Kontratları

Tüm olaylar `IIntegrationEvent` (`EventId`, `OccurredOnUtc`, `TenantId`, `CorrelationId`) arayüzünü uygular:

| Event Sınıfı | Routing Key | Tetiklenme Anı | Bildirim Hedefi & Kanalı |
| --- | --- | --- | --- |
| `ExpenseCreatedIntegrationEvent` | `expense.created` | Harcama onaya gönderildiğinde (`Submit` / `saveAsDraft: false`) | Tenant içindeki `HR` rolü (`Channel: InApp`, `RecipientRole: "HR"`) |
| `ExpenseApprovedIntegrationEvent` | `expense.approved` | Nihai onay tamamlandığında (`<=5.000 TRY` HR; `>5.000 TRY` Admin) | Talebi açan Personel (`Channel: Email`, `RecipientUserId`, `RecipientEmail`) |
| `ExpenseRejectedIntegrationEvent` | `expense.rejected` | HR veya Admin tarafından reddedildiğinde | Talebi açan Personel (`Channel: Email`, `RecipientUserId`, `RecipientEmail`) |

### 7.5 Idempotency ve Senkron HTTP Zenginleştirme (Polly)

- **Idempotency (At-Least-Once Koruması):**
  1. Uygulama seviyesi: Handler başında `ExistsBySourceEventIdAsync(evt.EventId)` kontrolü; tekrar eden olay atlanır ve `Ack` edilir.
  2. Veritabanı seviyesi: `notifications` tablosunda `(TenantId, SourceEventId)` üzerinde partial unique index (`WHERE "IsDeleted" = false`).
- **Senkron HTTP Zenginleştirme & Graceful Degradation:**
  - `ExpenseApiClient`, `AddStandardResilienceHandler()` (Polly Retry + Circuit Breaker + Timeout `15 sn`) ile `GET /api/internal/expenses/{expenseId}` uç noktasını çağırır ve dönen detayı `EnrichedMetadataJson` alanında saklar.
  - `ExpenseService` geçici olarak ulaşılamazsa hata yutularak uyarı loglanır ve `null` dönülür; `NotificationService` **Graceful Degradation** ile event payload'ındaki bilgileri kullanarak bildirimi kesintisiz oluşturur.

---

## 8. Veritabanı Şeması ve İndeks Tasarımı

### `expense_db` (ExpenseService)

| Tablo | Açıklama | Önemli Kolonlar ve İndeksler |
| --- | --- | --- |
| `tenants` | Şirket (tenant) kayıtları | `Id`, `Name(200)`, `Code(50)`, `IsActive`, Audit + SoftDelete<br/>**Unique Index:** `(Code) WHERE "IsDeleted" = false` |
| `roles` | Statik roller (`Admin`, `HR`, `Personel`) | `Id`, `Name(50)`, `Description(250)`, Audit + SoftDelete<br/>**Unique Index:** `(Name) WHERE "IsDeleted" = false` |
| `users` | Tenant bazlı kullanıcılar | `Id`, `TenantId`, `FullName(150)`, `Email(256)`, `PasswordHash(512)`, `IsActive`, Audit + SoftDelete<br/>**Unique Index:** `(TenantId, Email) WHERE "IsDeleted" = false` |
| `user_roles` | Kullanıcı-rol eşleşmeleri | `Id`, `TenantId`, `UserId`, `RoleId`, Audit + SoftDelete (`Restrict`)<br/>**Unique Index:** `(TenantId, UserId, RoleId) WHERE "IsDeleted" = false` |
| `expense_requests` | Harcama talepleri ve onay geçmişi | `Id`, `TenantId`, `RequestedByUserId`, `Category`, `Amount(18,2)`, `Currency`, `AmountInTry(18,2)`, `Description(1000)`, `Status`, `ApprovalStage`, `HrApprovedBy/At`, `AdminApprovedBy/At`, `RejectedBy/At`, `RejectionReason(500)`, Audit + SoftDelete<br/>**Indexler:** `(TenantId, Status, Category, CreatedAt)`, `(TenantId, RequestedByUserId)` |
| `outbox_messages` | Transactional Outbox tablosu | `Id`, `TenantId`, `EventType(200)`, `RoutingKey(100)`, `Payload`, `CorrelationId(100)`, `OccurredOnUtc`, `ProcessedOnUtc`, `RetryCount`, `LastError`<br/>**Index:** `(ProcessedOnUtc, OccurredOnUtc)` |

### `notification_db` (NotificationService)

| Tablo | Açıklama | Önemli Kolonlar ve İndeksler |
| --- | --- | --- |
| `notifications` | Bildirim kayıtları ve zenginleştirme verisi | `Id`, `TenantId`, `SourceEventId`, `ExpenseId`, `RecipientUserId`, `RecipientRole(50)`, `RecipientEmail(256)`, `Type`, `Channel`, `Status`, `Title(250)`, `Message(2000)`, `EnrichedMetadataJson`, `IsRead`, `ReadAt`, `SentAt`, `FailureReason(1000)`, Audit + SoftDelete<br/>**Unique Index (Idempotency):** `(TenantId, SourceEventId) WHERE "IsDeleted" = false`<br/>**Indexler:** `(TenantId, RecipientUserId, IsRead, CreatedAt)`, `(TenantId, RecipientRole, CreatedAt)` |

---

## 9. API Endpoint Referansı

### 9.1 Ortak Kurallar, Header'lar ve Hata Formatı

- **Enum Serileştirme (`JsonStringEnumConverter`):** Tüm enum'lar string olarak kullanılır:
  - `ExpenseCategory`: `Travel`, `Supplies`, `Education`, `Other`
  - `Currency`: `TRY`, `USD`, `EUR`
  - `ExpenseStatus`: `Draft`, `Pending`, `Approved`, `Rejected`
  - `ApprovalStage`: `None`, `PendingHr`, `PendingAdmin`, `Completed`, `Rejected`
  - `NotificationType`: `ExpenseCreated`, `ExpenseApproved`, `ExpenseRejected`
  - `NotificationChannel`: `InApp`, `Email`
  - `NotificationStatus`: `Pending`, `Sent`, `Failed`
- **Ortak Header'lar:**
  - `Authorization: Bearer <JWT_TOKEN>` (korumalı tüm uç noktalarda)
  - `X-Correlation-Id: <id>` (opsiyonel; gönderilmezse otomatik üretilir ve response header'da döner)
  - `X-Internal-Api-Key` ve `X-Tenant-Id` (yalnızca `/api/internal/expenses/{id}` için)
- **Standart Sayfalama (`PagedResult<T>`):** Varsayılan `pageNumber=1`, `pageSize=10` (maksimum `100`):
  ```json
  {
    "items": [],
    "pageNumber": 1,
    "pageSize": 10,
    "totalCount": 25,
    "totalPages": 3,
    "hasPreviousPage": false,
    "hasNextPage": true
  }
  ```
- **Standart Hata Formatı (`application/problem+json`):**
  ```json
  {
    "title": "Validation Error",
    "status": 400,
    "detail": "Bir veya daha fazla doğrulama hatası oluştu.",
    "instance": "/api/expenses",
    "correlationId": "a1b2c3d4e5f64789a0b1c2d3e4f56789",
    "errors": {
      "Description": ["Açıklama en az 20 karakter olmalıdır."]
    }
  }
  ```

### 9.2 Tüm Endpoint'lerin Özet Tablosu

#### ExpenseService (`http://localhost:5001`)

| # | Metot | Route | Yetki Politikası | Açıklama |
| --- | --- | --- | --- | --- |
| 1 | `GET` | `/health` | Anonymous | Servis sağlık durumu |
| 2 | `POST` | `/api/auth/login` | Anonymous | Tenant + e-posta + şifre ile Keycloak RS256 JWT üretir |
| 3 | `POST` | `/api/users` | `AdminOnly` | Tenant içinde yeni kullanıcı oluşturur (Keycloak senkron) |
| 4 | `GET` | `/api/users` | `AdminOnly` | Tenant'taki aktif kullanıcıları listeler |
| 5 | `PUT` | `/api/users/{id}/roles` | `AdminOnly` | Kullanıcının rollerini günceller (çoklu rol, Keycloak senkron) |
| 6 | `DELETE` | `/api/users/{id}` | `AdminOnly` | Kullanıcıyı soft-delete eder (Keycloak'ta pasife alır) |
| 7 | `POST` | `/api/expenses` | `PersonelOrAdmin` | Yeni harcama talebi oluşturur (`Draft` veya `Pending`) |
| 8 | `GET` | `/api/expenses` | `AuthenticatedUser` | Filtreli ve sayfalı harcama listesi (rol bazlı kapsam) |
| 9 | `GET` | `/api/expenses/{id}` | `AuthenticatedUser` | Tekil harcama detayı (rol bazlı kapsam) |
| 10 | `PUT` | `/api/expenses/{id}` | `PersonelOrAdmin` | Taslak (`Draft`) harcamayı günceller |
| 11 | `POST` | `/api/expenses/{id}/submit` | `PersonelOrAdmin` | Taslak harcamayı onaya gönderir (`Draft -> Pending`) |
| 12 | `POST` | `/api/expenses/{id}/approve` | `HrOrAdmin` | Harcamayı onaylar (`<=5.000 TL` HR; `>5.000 TL` HR -> Admin) |
| 13 | `POST` | `/api/expenses/{id}/reject` | `HrOrAdmin` | Harcamayı zorunlu red nedeni ile reddeder |
| 14 | `DELETE` | `/api/expenses/{id}` | `PersonelOrAdmin` | Harcamayı soft-delete eder (Admin her talep; Personel yalnız kendi `Draft` talebi) |
| 15 | `GET` | `/api/internal/expenses/{id}` | Internal API Key | `NotificationService` için senkron harcama detay zenginleştirme |

#### NotificationService (`http://localhost:5002`)

| # | Metot | Route | Yetki Politikası | Açıklama |
| --- | --- | --- | --- | --- |
| 16 | `GET` | `/health` | Anonymous | Servis sağlık durumu |
| 17 | `GET` | `/api/notifications` | `AuthenticatedUser` | Kullanıcının erişebileceği bildirimleri sayfalı listeler |
| 18 | `PATCH` | `/api/notifications/{id}/read` | `AuthenticatedUser` | Bildirimi okundu olarak işaretler |
| 19 | `DELETE` | `/api/notifications/{id}` | `AuthenticatedUser` | Bildirimi soft-delete eder |

---

### 9.3 ExpenseService Endpoint'leri (`:5001`)

#### 1. `GET /health` *(Anonymous)*
Servisin ayakta olduğunu doğrular. Yanıt (`200 OK`): `{ "service": "ExpenseService", "status": "Healthy", "utcNow": "..." }`.

#### 2. `POST /api/auth/login` *(Anonymous)*
Tenant kodu, e-posta ve şifre ile kimlik doğrulaması yaparak JWT üretir.
- **Doğrulama:** `tenantCode` zorunlu (max 50), `email` geçerli e-posta, `password` zorunlu.
- **İstek:**
  ```json
  { "tenantCode": "ACME", "email": "hr@acme.com", "password": "Password123!" }
  ```
- **Yanıt (`200 OK`):**
  ```json
  {
    "accessToken": "eyJhbGciOiJIUzI1NiIs...",
    "userId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
    "tenantId": "11111111-1111-1111-1111-111111111111",
    "tenantCode": "ACME",
    "fullName": "Ayşe Demir (ACME HR)",
    "email": "hr@acme.com",
    "roles": ["HR"]
  }
  ```
- **Hatalar:** `400 Bad Request` (validasyon), `401 Unauthorized` (hatalı kimlik bilgisi veya pasif kullanıcı/tenant).

#### 3. `POST /api/users` *(`AdminOnly`)*
Admin'in kendi tenant'ında yeni kullanıcı oluşturur. Aynı e-posta farklı tenant'ta bulunabilir; aynı tenant'ta varsa `409 Conflict` döner.
- **Doğrulama:** `fullName` (2–150 karakter), `email` (geçerli format), `password` (min. 6 karakter), `roles` (boş olamaz; `Admin`, `HR`, `Personel`).
- **İstek:**
  ```json
  {
    "fullName": "Deniz Karaca",
    "email": "deniz@acme.com",
    "password": "Password123!",
    "roles": ["HR", "Personel"]
  }
  ```
- **Yanıt (`201 Created`, `Location: /api/users/{id}`):** `UserResponse` (`id`, `tenantId`, `fullName`, `email`, `isActive`, `roles`, `createdAt`).

#### 5. `GET /api/users` *(`AdminOnly`)*
Yalnızca aktif tenant'taki silinmemiş kullanıcıları rollerle birlikte `FullName` sırasına göre döner (`200 OK`, `UserResponse[]`).

#### 6. `PUT /api/users/{id:guid}/roles` *(`AdminOnly`)*
Kullanıcının rollerini günceller. Kaldırılan `UserRole` kayıtları hard-delete değil soft-delete edilir.
- **İstek:** `{ "roles": ["HR", "Admin"] }`
- **Yanıt:** `200 OK` (`UserResponse`) | `400` | `404 Not Found`.

#### 7. `DELETE /api/users/{id:guid}` *(`AdminOnly`)*
Kullanıcıyı soft-delete eder (`IsDeleted = true`). Admin kendi hesabını silemez (`400 Domain Rule Violation`).
- **Yanıt:** `204 No Content` | `400` | `404 Not Found`.

#### 8. `POST /api/expenses` *(`AuthenticatedUser`)*
Yeni harcama talebi oluşturur.
- `saveAsDraft: true` -> `Status: Draft`, `ApprovalStage: None` (event üretilmez).
- `saveAsDraft: false` (varsayılan) -> Anında `Status: Pending`, `ApprovalStage: PendingHr` olur ve Outbox'a `expense.created` eventi yazılır.
- **Doğrulama:** `category` (`Travel|Supplies|Education|Other`), `amount > 0`, `currency` (`TRY|USD|EUR`), `description` (20–1000 karakter).
- **İstek:**
  ```json
  {
    "category": "Education",
    "amount": 6500,
    "currency": "TRY",
    "description": "Cloud Native .NET 10 ve Distributed Systems mimari eğitim programı katılım ücreti.",
    "saveAsDraft": false
  }
  ```
- **Yanıt (`201 Created`, `Location: /api/expenses/{id}`):**
  ```json
  {
    "id": "e1f2...",
    "tenantId": "11111111-1111-1111-1111-111111111111",
    "requestedByUserId": "fa92...",
    "category": "Education",
    "amount": 6500,
    "currency": "TRY",
    "amountInTry": 6500,
    "requiresAdminApproval": true,
    "description": "Cloud Native .NET 10 ve Distributed Systems mimari eğitim programı katılım ücreti.",
    "status": "Pending",
    "approvalStage": "PendingHr",
    "hrApprovedBy": null,
    "hrApprovedAt": null,
    "adminApprovedBy": null,
    "adminApprovedAt": null,
    "rejectedBy": null,
    "rejectedAt": null,
    "rejectionReason": null,
    "createdAt": "2026-12-10T08:30:00Z",
    "updatedAt": null
  }
  ```

#### 9. `GET /api/expenses` *(`AuthenticatedUser`)*
Harcama taleplerini `CreatedAt` azalan sırada sayfalı listeler.
- **Rol Kapsamı:** `Personel` yalnız kendi taleplerini; `HR` ve `Admin` tenant'taki tüm talepleri görür.
- **Query Parametreleri:** `status`, `category`, `fromDate`, `toDate` (`toDate >= fromDate`), `pageNumber` (varsayılan `1`), `pageSize` (varsayılan `10`, max `100`).
- **Yanıt (`200 OK`):** `PagedResult<ExpenseResponse>`.

#### 10. `GET /api/expenses/{id:guid}` *(`AuthenticatedUser`)*
Tekil harcama detayını döner. `HR` veya `Admin` olmayan kullanıcı başkasının talebine erişirse `403 Forbidden`, başka tenant'taki kayıt için `404 Not Found` döner.

#### 11. `PUT /api/expenses/{id:guid}` *(`AuthenticatedUser`)*
Yalnızca `Status == Draft` durumundaki harcamayı **sahibi** tarafından günceller; `AmountInTry` yeniden hesaplanır.
- **İstek:** `{ "category": "Travel", "amount": 150, "currency": "EUR", "description": "İstanbul-İzmir müşteri toplantısı uçak bileti ve transfer masrafı." }`
- **Yanıt:** `200 OK` (`ExpenseResponse`) | `400` (taslak değilse) | `403` (sahibi değilse) | `404`.

#### 12. `POST /api/expenses/{id:guid}/submit` *(`AuthenticatedUser`)*
Taslak harcamayı (`Draft`) yalnızca sahibi tarafından onaya gönderir (`Pending` / `PendingHr`) ve Outbox'a `expense.created` yazar.
- **Yanıt:** `200 OK` (`ExpenseResponse`) | `400` | `403` | `404`.

#### 13. `POST /api/expenses/{id:guid}/approve` *(`HrOrAdmin`)*
Onay bekleyen (`Pending`) harcamayı sıralı onay kurallarına göre onaylar:
- `PendingHr` aşaması: Sadece `HR` onaylayabilir. `AmountInTry <= 5.000 TRY` ise `Approved` + `Completed` + `expense.approved` eventi; `> 5.000 TRY` ise `PendingAdmin` aşamasına geçer.
- `PendingAdmin` aşaması: Sadece `Admin` onaylayabilir; `Approved` + `Completed` + `expense.approved` eventi üretilir.
- **Yanıt:** `200 OK` (`ExpenseResponse`) | `400` | `403 Forbidden` (yanlış aşama/rol) | `404`.

#### 14. `POST /api/expenses/{id:guid}/reject` *(`HrOrAdmin`)*
Onay bekleyen (`Pending`) harcamayı aşamanın yetkili rolü (`PendingHr` -> HR, `PendingAdmin` -> Admin) ile reddeder ve Outbox'a `expense.rejected` yazar.
- **İstek:** `{ "reason": "Fatura belgesi ve harcama kalem dökümü eksik olduğu için reddedildi." }` *(min. 10, max. 500 karakter)*
- **Yanıt:** `200 OK` (`ExpenseResponse`) | `400` | `403` | `404`.

#### 15. `DELETE /api/expenses/{id:guid}` *(`AuthenticatedUser`)*
Harcamayı soft-delete eder. `Admin` tenant içindeki her harcamayı silebilir; diğer roller yalnızca **kendi** **`Draft`** taleplerini silebilir.
- **Yanıt:** `204 No Content` | `400` | `403` | `404`.

#### 16. `GET /api/internal/expenses/{id:guid}` *(Internal API Key)*
`NotificationService`'in senkron HTTP zenginleştirme çağrısı için kullanılır.
- **Zorunlu Header'lar:** `X-Internal-Api-Key` ve `X-Tenant-Id`.
- **Yanıt:** `200 OK` (`InternalExpenseDetailDto`) | `400` | `401` | `404`.

---

### 9.4 NotificationService Endpoint'leri (`:5002`)

#### 17. `GET /health` *(Anonymous)*
Servis sağlık kontrolü (`200 OK`: `{ "service": "NotificationService", "status": "Healthy", "utcNow": "..." }`).

#### 18. `GET /api/notifications` *(`AuthenticatedUser`)*
Tenant içindeki erişilebilir bildirimleri `CreatedAt` azalan sırada sayfalı listeler.
- **Görünürlük:** `Admin` tenant'taki tüm bildirimleri; diğer kullanıcılar kendilerine (`RecipientUserId == userId`) veya rollerine (`RecipientUserId == null && RecipientRole in roles`) gelen bildirimleri görür.
- **Query Parametreleri:** `isRead` (`bool?`), `type` (`ExpenseCreated|ExpenseApproved|ExpenseRejected`), `pageNumber` (`1`), `pageSize` (`10`, max `100`).
- **Yanıt (`200 OK`):** `PagedResult<NotificationResponse>`.

#### 19. `PATCH /api/notifications/{id:guid}/read` *(`AuthenticatedUser`)*
Erişim yetkisi doğrulanan (`EnsureCanAccess`) bildirimi idempotent olarak okundu işaretler (`IsRead = true`, `ReadAt = UtcNow`).
- **Yanıt:** `200 OK` (`NotificationResponse`) | `403` | `404`.

#### 20. `DELETE /api/notifications/{id:guid}` *(`AuthenticatedUser`)*
Erişim yetkisi doğrulanan bildirimi soft-delete eder.
- **Yanıt:** `204 No Content` | `403` | `404`.

---

### 9.5 Uçtan Uca Örnek API Akışı

1. **Giriş Yap (JWT Al):**
   `POST http://localhost:5001/api/auth/login`
   ```json
   {
     "tenantCode": "ACME",
     "email": "personel@acme.com",
     "password": "Password123!"
   }
   ```
2. **Harcama Talebi Oluştur (6.500 TRY — HR + Admin sıralı onayı gerektirir):**
   `POST http://localhost:5001/api/expenses`
   ```json
   {
     "category": "Education",
     "amount": 6500,
     "currency": "TRY",
     "description": "Cloud Native .NET 10 ve Distributed Systems mimari eğitim programı katılım ücreti.",
     "saveAsDraft": false
   }
   ```
   -> Atomik olarak `outbox_messages` tablosuna `expense.created` eventi yazılır, `OutboxProcessorService` ile RabbitMQ'ya yayınlanır ve `NotificationService` HR için `InApp` bildirim oluşturur.
3. **HR Onayı (`hr@acme.com` token ile):**
   `POST http://localhost:5001/api/expenses/{id}/approve`
   -> Tutar > 5.000 TRY olduğu için `Status: Pending`, `ApprovalStage: PendingAdmin` olur.
4. **Admin Onayı (`admin@acme.com` token ile):**
   `POST http://localhost:5001/api/expenses/{id}/approve`
   -> `Status: Approved`, `ApprovalStage: Completed` olur ve `expense.approved` eventi ile Personele `Email` bildirimi gider.
5. **Bildirimleri Sorgula:**
   `GET http://localhost:5002/api/notifications`

---

## 10. Teknoloji Yığını, Yapılandırma ve Test Mimarisi

### Paket Sürümleri (`Directory.Packages.props` — Central Package Management)

| Kategori | Paket | Sürüm |
| --- | --- | --- |
| **CQRS & Validation** | `MediatR` / `FluentValidation` | `12.4.1` / `11.11.0` |
| **ORM & DB** | `Microsoft.EntityFrameworkCore` / `Npgsql.EntityFrameworkCore.PostgreSQL` | `10.0.3` |
| **Auth & Docs** | `Microsoft.AspNetCore.Authentication.JwtBearer` / `Swashbuckle.AspNetCore` | `10.0.14` / `10.3.1` |
| **Messaging & Resilience** | `RabbitMQ.Client` / `Microsoft.Extensions.Http.Resilience` | `7.0.0` / `9.0.0` |
| **Test** | `xUnit` / `Moq` / `FluentAssertions` / `EF Core InMemory` / `AspNetCore.Mvc.Testing` | `2.9.3` / `4.20.72` / `6.12.0` / `10.0.7` / `10.0.14` |

### Kritik Yapılandırma Anahtarları
- `ConnectionStrings:ExpenseDb` / `ConnectionStrings:NotificationDb`
- `Database:AutoMigrateAndSeed` / `Database:AutoMigrate`
- `Jwt:SecretKey`, `Jwt:Issuer`, `Jwt:Audience`, `Jwt:ExpirationMinutes` (`120`)
- `InternalAuth:ApiKey` (`izometri-internal-service-secret-key-2026`)
- `Services:ExpenseServiceBaseUrl` (lokalde `http://localhost:5001`, Docker'da `http://expense-service:8080`)
- `RabbitMq:HostName`, `Port`, `UserName`, `Password`, `VirtualHost`
- `CurrencyRates:USD` (`35.0`), `CurrencyRates:EUR` (`38.0`)

### Birim ve Entegrasyon Testleri (`dotnet test IzometriCase.sln`)
Toplam **115 test** (**98 birim testi** + **17 HTTP entegrasyon testi** — Docker/DB/RabbitMQ/Keycloak bağımlılığı olmadan tamamen izole çalışır):
- **`tests/ExpenseService.UnitTests` (80 birim testi):** Result Pattern ve `ValidationBehavior`, Value Object sınır değerleri (19/20/1001 karakter açıklama, 9/10/501 karakter red nedeni, 0/negatif tutar, e-posta normalizasyonu), 5.000 TL altı/üstü ve USD/EUR dönüşümlü sıralı onay iş akışı, çoklu rol onayı, tüm CQRS handler senaryoları, fail-closed Multi-Tenancy (`TenantId == null` dahil), tenant bazlı e-posta tekilliği, Soft Delete, Outbox atomikliği ve PBKDF2 şifre doğrulama.
- **`tests/NotificationService.UnitTests` (18 birim testi):** RabbitMQ event handler'ları, 3 denemeli retry + DLQ politikası (`ConsumerRetryPolicy`), senkron HTTP zenginleştirme ve Graceful Degradation fallback, sender hata durumu (`Failed`), `SourceEventId` idempotency, okundu işaretleme idempotency, rol/kullanıcı görünürlük filtreleri, fail-closed multi-tenant izolasyon ve soft delete testleri.
- **`tests/ExpenseService.IntegrationTests` (13 HTTP entegrasyon testi):** `WebApplicationFactory<Program>` ile tam ASP.NET Core HTTP pipeline testleri — `/health` ve `X-Correlation-Id` yayılımı, bozuk JSON -> `400 ProblemDetails`, FluentValidation alan hataları, `401 Unauthorized`, `/api/auth/login` + `/api/users` Admin CRUD/çoklu rol/soft-delete ve `409 Conflict`, `POST/PUT/submit/DELETE /api/expenses` üzerinde `PersonelOrAdmin` politikası (HR -> `403`, Admin & Personel -> `201`), `<= 5.000 TRY` HR tek aşamalı onay ve `> 5.000 TRY` HR -> Admin sıralı onay + atomik `OutboxMessages` kaydı, reddetme (`rejectionReason`), rol/tenant izolasyonu (`ACME` vs `BETA`) ve `GET /api/internal/expenses/{id}` API Key doğrulaması.
- **`tests/NotificationService.IntegrationTests` (4 HTTP entegrasyon testi):** `WebApplicationFactory<Program>` ile `/health` & `X-Correlation-Id`, `401 Unauthorized`, pagination validasyon (`400`), event işleme + `SourceEventId` idempotency + zenginleştirme & fallback, rol bazlı (HR broadcast) ve kullanıcı bazlı (`Personel` yalnız kendi bildirimi) görünürlük/erişim kısıtları (`403`), cross-tenant `404` izolasyonu, `PATCH /api/notifications/{id}/read` ve `DELETE /api/notifications/{id}` soft delete doğrulaması.

### AI Agent Harness ve Skill Dosyaları
- `AGENTS.md`: Proje haritası, mimari değişmezler (Multi-Tenancy, Soft Delete, Result Pattern, Outbox, Onion katman kuralları) ve doğrulama komutları.
- `.agents/skills/`: `architect/SKILL.md`, `tests/SKILL.md`, `vertical-slice/SKILL.md`, `messaging-outbox/SKILL.md`.
