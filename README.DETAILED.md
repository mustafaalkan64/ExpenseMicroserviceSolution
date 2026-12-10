# Kurumsal Harcama Yönetim Sistemi — Detaylı Mimari, Altyapı ve API Dokümantasyonu

Bu doküman, **.NET 10** üzerinde geliştirilen Multi-Tenant SaaS **Kurumsal Harcama Yönetim Sistemi** (`ExpenseMicroserviceSolution`) projesinin altyapısını, mikroservis mimarisini, kullanılan tasarım desenlerini, RabbitMQ + Transactional Outbox akışını, veritabanı tasarımını ve tüm HTTP endpoint'lerini uçtan uca ve ayrıntılı olarak açıklar.

> Mevcut özet kılavuz için [README.md](./README.md) dosyasına bakabilirsiniz.

---

## İçindekiler

1. [Teknoloji Yığını ve Paket Yönetimi](#1-teknoloji-yığını-ve-paket-yönetimi)
2. [Sistem Altyapısı ve Dağıtım Topolojisi](#2-sistem-altyapısı-ve-dağıtım-topolojisi)
3. [Çözüm Yapısı ve Clean Architecture Katmanları](#3-çözüm-yapısı-ve-clean-architecture-katmanları)
4. [Mimari Desenler ve Tasarım Kararları](#4-mimari-desenler-ve-tasarım-kararları)
   - [4.1 Domain-Driven Design (DDD)](#41-domain-driven-design-ddd)
   - [4.2 CQRS ve MediatR Pipeline](#42-cqrs-ve-mediatr-pipeline)
   - [4.3 Vertical Slice Architecture (VSA) ve Minimal API](#43-vertical-slice-architecture-vsa-ve-minimal-api)
   - [4.4 Multi-Tenancy (Fail-Closed İzolasyon)](#44-multi-tenancy-fail-closed-izolasyon)
   - [4.5 Soft Delete ve Audit Trail](#45-soft-delete-ve-audit-trail)
   - [4.6 Repository ve Unit of Work](#46-repository-ve-unit-of-work)
   - [4.7 Güvenlik, Kimlik Doğrulama ve Yetkilendirme](#47-güvenlik-kimlik-doğrulama-ve-yetkilendirme)
   - [4.8 Correlation ID ve Merkezi Hata Yönetimi](#48-correlation-id-ve-merkezi-hata-yönetimi)
   - [4.9 Sıralı Harcama Onay İş Akışı (State Machine)](#49-sıralı-harcama-onay-iş-akışı-state-machine)
5. [RabbitMQ ve Transactional Outbox Pattern](#5-rabbitmq-ve-transactional-outbox-pattern)
   - [5.1 Dual-Write Problemi ve Outbox Çözümü](#51-dual-write-problemi-ve-outbox-çözümü)
   - [5.2 Adım Adım Olay Yaşam Döngüsü](#52-adım-adım-olay-yaşam-döngüsü)
   - [5.3 RabbitMQ Topolojisi ve Mesajlaşma Ayarları](#53-rabbitmq-topolojisi-ve-mesajlaşma-ayarları)
   - [5.4 Integration Event Kontratları](#54-integration-event-kontratları)
   - [5.5 Idempotency ve Senkron HTTP Zenginleştirme (Polly)](#55-idempotency-ve-senkron-http-zenginleştirme-polly)
6. [Veritabanı Şeması ve İndeks Tasarımı](#6-veritabanı-şeması-ve-indeks-tasarımı)
7. [API Endpoint Referansı](#7-api-endpoint-referansı)
   - [7.1 Ortak Kurallar, Header'lar ve Hata Formatı](#71-ortak-kurallar-headerlar-ve-hata-formatı)
   - [7.2 Tüm Endpoint'lerin Özet Tablosu](#72-tüm-endpointlerin-özet-tablosu)
   - [7.3 ExpenseService Endpoint'leri (`:5001`)](#73-expenseservice-endpointleri-5001)
   - [7.4 NotificationService Endpoint'leri (`:5002`)](#74-notificationservice-endpointleri-5002)
8. [Seed Data ve Yapılandırma](#8-seed-data-ve-yapılandırma)
9. [Test Mimarisi](#9-test-mimarisi)

---

## 1. Teknoloji Yığını ve Paket Yönetimi

Çözüm genelinde **Central Package Management** (`Directory.Packages.props`) kullanılır; tüm projeler aynı sürüm paketleri paylaşır.

| Kategori | Teknoloji / Paket | Sürüm | Kullanım Amacı |
| --- | --- | --- | --- |
| **Platform** | .NET / ASP.NET Core Minimal APIs | `10.0` | Mikroservis host ve hafif HTTP uç noktaları |
| **CQRS & Mediator** | `MediatR` | `12.4.1` | Command/Query ayrımı ve cross-cutting pipeline behavior'ları |
| **Doğrulama** | `FluentValidation` | `11.11.0` | Declarative giriş doğrulama kuralları |
| **ORM & Veritabanı** | `EF Core` + `Npgsql.EntityFrameworkCore.PostgreSQL` | `10.0.3` | PostgreSQL 16 erişimi, migration, interceptor ve global filter'lar |
| **Mesajlaşma** | `RabbitMQ.Client` | `7.0.0` | Tamamen asenkron (`CreateConnectionAsync`, `CreateChannelAsync`) AMQP istemcisi |
| **Resilience** | `Microsoft.Extensions.Http.Resilience` | `9.0.0` | Polly tabanlı standart Retry + Circuit Breaker + Timeout politikası |
| **Kimlik & Güvenlik** | `JwtBearer` + `System.IdentityModel.Tokens.Jwt` | `10.0.14` / `8.19.2` | HS256 JWT doğrulama ve token üretimi |
| **API Dokümantasyonu** | `Swashbuckle.AspNetCore` | `10.3.1` | JWT Bearer destekli OpenAPI / Swagger UI |
| **Test** | `xUnit`, `Moq`, `FluentAssertions`, `EF Core InMemory` | `2.9.3` / `4.20.72` / `6.12.0` | Domain, handler, izolasyon, soft delete ve outbox testleri |

---

## 2. Sistem Altyapısı ve Dağıtım Topolojisi

Sistem **Database-per-Service** ve **Event-Driven Microservices** yaklaşımıyla tasarlanmıştır. Her mikroservis kendi veritabanına sahip olup birbirinin veritabanına doğrudan erişmez.

```mermaid
flowchart TB
    Client["İstemci / Swagger UI / Postman"]

    subgraph DockerNetwork["Docker Compose Ağı"]
        subgraph ExpenseMicroservice["izometri-expense-service (:5001 -> :8080)"]
            ExpApi["ExpenseService.Api<br/>Minimal API + Middleware"]
            OutboxWorker["OutboxProcessorService<br/>(BackgroundService, 2sn polling)"]
        end

        subgraph NotificationMicroservice["izometri-notification-service (:5002 -> :8080)"]
            NotifApi["NotificationService.Api<br/>Minimal API + Middleware"]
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

    ExpApi -->|"EF Core + Global Filters<br/>+ Audit/SoftDelete/Outbox Interceptors"| ExpDb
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
| `izometri-postgres` | `postgres:16-alpine` | `5432 -> 5432` | `pg_isready -U postgres` (5sn aralık, 10 deneme) | `./docker/postgres-init/init-databases.sql` ile ilk açılışta `expense_db` ve `notification_db` veritabanlarını otomatik oluşturur. Veriler `postgres_data` volume'unda kalıcı tutulur. |
| `izometri-rabbitmq` | `rabbitmq:3.13-management-alpine` | `5672 -> 5672` (AMQP)<br/>`15672 -> 15672` (UI) | `rabbitmq-diagnostics -q ping` (5sn aralık, 10 deneme) | Asenkron event broker ve yönetim arayüzü (`guest` / `guest`). |
| `izometri-expense-service` | Multi-stage Dockerfile (`sdk:10.0` -> `aspnet:10.0`) | `5001 -> 8080` | `postgres` (healthy) & `rabbitmq` (healthy) | Kimlik doğrulama, kullanıcı yönetimi, harcama CRUD/onay iş akışı ve Outbox yayını. |
| `izometri-notification-service` | Multi-stage Dockerfile (`sdk:10.0` -> `aspnet:10.0`) | `5002 -> 8080` | `postgres` (healthy), `rabbitmq` (healthy), `expense-service` (started) | RabbitMQ consumer, Polly HTTP detay zenginleştirme ve bildirim yönetimi. |

### Otomatik Başlatma ve Dayanıklılık
- **Veritabanı Bağlantı Dayanıklılığı:** Her iki servisin `DbContext` yapılandırmasında `npgsql.EnableRetryOnFailure(3)` etkindir.
- **Otomatik Migration & Seed:**
  - `ExpenseService`, `Database:AutoMigrateAndSeed=true` olduğunda açılışta `db.Database.MigrateAsync()` ve `ExpenseDbSeeder.SeedAsync()` çalıştırır (`Tenants` tablosunda kayıt varsa seed adımını idempotent olarak atlar).
  - `NotificationService`, `Database:AutoMigrate=true` olduğunda açılışta `db.Database.MigrateAsync()` çalıştırır.
- **Multi-Stage Docker Build:** Her iki Dockerfile yalnızca ilgili servis ve `BuildingBlocks` projelerini kopyalayarak `Release` publish alır; runtime aşamasında sadece hafif `mcr.microsoft.com/dotnet/aspnet:10.0` imajı kullanılır (`ASPNETCORE_URLS=http://+:8080`).

---

## 3. Çözüm Yapısı ve Clean Architecture Katmanları

Çözüm **Clean Architecture (Onion)** bağımlılık kuralına sıkı biçimde uyar: bağımlılıklar daima dış katmanlardan içe (`Domain`) doğru akar. Paylaşılan çapraz kesen (cross-cutting) yetenekler `BuildingBlocks` altında toplanmıştır.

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

### Proje Dizin Haritası

```text
src/
├── BuildingBlocks/
│   ├── BuildingBlocks.Domain/
│   │   ├── Abstractions/       # IAuditableEntity, ISoftDeletable, ITenantEntity, IGenericRepository, IUnitOfWork
│   │   ├── Exceptions/         # DomainException, NotFoundException, ForbiddenException, UnauthorizedException, ConflictException
│   │   └── Primitives/         # Entity, TenantEntity, AggregateRoot, GlobalAggregateRoot, ValueObject, IDomainEvent
│   ├── BuildingBlocks.Application/
│   │   ├── Abstractions/       # ITenantContext, ICurrentUserService, ICorrelationContext, IDateTimeProvider, IEndpoint
│   │   ├── Behaviors/          # LoggingBehavior<,>, ValidationBehavior<,>
│   │   ├── Common/             # PagedResult<T>, PaginationDefaults
│   │   ├── Extensions/         # AddEndpointsFromAssembly, MapEndpoints
│   │   └── Security/           # StaticRoles, CustomClaimTypes, AuthorizationPolicies
│   ├── BuildingBlocks.Contracts/
│   │   ├── Events/             # IIntegrationEvent, ExpenseCreated/Approved/RejectedIntegrationEvent
│   │   ├── Internal/           # InternalExpenseDetailDto
│   │   └── Messaging/          # RabbitMqConstants (Exchange, Queue, Routing Keys, Header adları)
│   └── BuildingBlocks.Infrastructure/
│       ├── Context/            # TenantContext, CurrentUserService, CorrelationContext, SystemDateTimeProvider
│       ├── Messaging/          # RabbitMqSettings, RabbitMqConnectionProvider
│       ├── Middleware/         # CorrelationIdMiddleware, GlobalExceptionMiddleware
│       ├── Persistence/        # BaseDbContext, GenericRepository, EfUnitOfWork, AuditAndSoftDeleteInterceptor, OutboxMessage
│       └── Security/           # JwtSettings, InternalServiceAuthSettings, AddBuildingBlocksCore, AddJwtAuthenticationAndPolicies, AddSwaggerWithJwt
└── Services/
    ├── ExpenseService/
    │   ├── ExpenseService.Domain/         # Tenant, Role, User, UserRole, ExpenseRequest, Money, EmailAddress, ExpenseDescription, RejectionReason, DomainEvents
    │   ├── ExpenseService.Application/    # Features/{Auth, Users, Expenses}/* Vertical Slices
    │   ├── ExpenseService.Infrastructure/ # ExpenseDbContext, Configurations, Repositories, OutboxDomainEventsInterceptor, RabbitMqOutboxPublisher, Seed, Pbkdf2/Jwt/Currency
    │   └── ExpenseService.Api/            # Program.cs, appsettings.json, Dockerfile
    └── NotificationService/
        ├── NotificationService.Domain/         # Notification Aggregate, NotificationType/Channel/Status, INotificationRepository
        ├── NotificationService.Application/    # Features/Events/ProcessExpenseEvents, Features/Notifications/ManageNotifications
        ├── NotificationService.Infrastructure/ # NotificationDbContext, NotificationRepository, ExpenseEventsConsumerService, ExpenseApiClient, MockNotificationSender
        └── NotificationService.Api/            # Program.cs, appsettings.json, Dockerfile
```

---

## 4. Mimari Desenler ve Tasarım Kararları

### 4.1 Domain-Driven Design (DDD)

- **Rich Domain Model & Encapsulation:** Tüm entity property'leri `private set` (veya `protected set`) olarak tanımlanmıştır. Nesne oluşturma `static Create(...)` factory metotlarıyla, durum geçişleri ise yalnızca domain metotlarıyla (`UpdateDraft`, `Submit`, `Approve`, `Reject`, `ReplaceRoles`, `MarkAsRead`, `MarkSent`, `MarkFailed`) gerçekleştirilir.
- **Aggregate Kökleri:**
  - `AggregateRoot` (`TenantEntity` + `IHasDomainEvents`): Tenant'a bağlı aggregate'ler (`User`, `ExpenseRequest`, `Notification`).
  - `GlobalAggregateRoot` (`Entity` + `IHasDomainEvents`): Tenant'lar arası paylaşılan veya üst seviye aggregate'ler (`Tenant`, `Role`).
- **Value Object'ler (`ValueObject` taban sınıfı, yapısal eşitlik):**
  - `Money(decimal Amount, Currency Currency)`: Tutar `> 0` ve 2 ondalık basamağa (`MidpointRounding.AwayFromZero`) yuvarlanır; `TRY`, `USD`, `EUR` dışında değer kabul etmez. EF Core'da `OwnsOne` ile `Amount` ve `Currency` kolonlarına eşlenir.
  - `EmailAddress(string Value)`: Trim + lowercase normalizasyon ve kaynak-üretimli (`[GeneratedRegex]`) e-posta doğrulaması içerir.
  - `ExpenseDescription(string Value)`: Minimum `20`, maksimum `1000` karakter kuralını domain seviyesinde zorunlu kılar.
  - `RejectionReason(string Value)`: Minimum `10`, maksimum `500` karakter kuralını zorunlu kılar.
- **Domain Events:** `ExpenseRequest` üzerindeki `Submit`, `Approve` (son onay) ve `Reject` işlemleri ilgili domain event'i (`ExpenseCreatedDomainEvent`, `ExpenseApprovedDomainEvent`, `ExpenseRejectedDomainEvent`) bellekteki `_domainEvents` listesine ekler; persistence aşamasında Outbox'a dönüştürülür.

### 4.2 CQRS ve MediatR Pipeline

Tüm uygulama işlemleri `IRequest<TResponse>` üzerinden **Command** (durum değiştiren) veya **Query** (salt okunur) olarak ayrılır. Her istek MediatR pipeline'ından sırasıyla geçer:

```mermaid
flowchart LR
    EP["Minimal API Endpoint"] --> LB["1. LoggingBehavior<br/>RequestName, CorrelationId,<br/>TenantId, UserId, ElapsedMs"]
    LB --> VB["2. ValidationBehavior<br/>FluentValidation (tüm validator'lar)<br/>Hata varsa ValidationException (400)"]
    VB --> HD["3. Command / Query Handler<br/>Domain + Repository + UnitOfWork"]
    HD --> RES["Response DTO / PagedResult"]
```

- `LoggingBehavior` her CQRS isteğinin başlangıcını, `CorrelationId`, `TenantId`, `UserId` bilgisini ve yürütme süresini (`ElapsedMs`) loglar.
- `ValidationBehavior` ilgili request için kayıtlı tüm `IValidator<TRequest>` sınıflarını paralel (`Task.WhenAll`) çalıştırır; hata varsa `FluentValidation.ValidationException` fırlatır ve `GlobalExceptionMiddleware` bunu `400 Bad Request` + alan bazlı `errors` sözlüğüyle döner.

### 4.3 Vertical Slice Architecture (VSA) ve Minimal API

Geleneksel Controller + Service katmanları yerine, her kullanım senaryosu (use-case) `Features/<Modül>/<Özellik>/` altında tek bir **Vertical Slice** olarak gruplanır. Örneğin `CreateExpenseSlice.cs` dosyası:
1. `CreateExpenseCommand` (Request kontratı)
2. `CreateExpenseCommandValidator` (FluentValidation kuralları)
3. `CreateExpenseCommandHandler` (İş akışı koordinasyonu)
4. `CreateExpenseEndpoint : IEndpoint` (Minimal API route tanımı ve Swagger metadata'sı)

**Otomatik Endpoint Keşfi:** `AddEndpointsFromAssembly(assembly)` reflection ile tüm `IEndpoint` sınıflarını DI konteynerine kaydeder, `app.MapEndpoints()` ise `Program.cs` dosyasını sade tutarak tüm route'ları otomatik haritalar.

### 4.4 Multi-Tenancy (Fail-Closed İzolasyon)

Sistem paylaşımlı veritabanı + `TenantId` ayrımı (Discriminator Column) stratejisini **fail-closed** güvenlik yaklaşımıyla uygular:

1. **Tenant Çözümleme (`TenantContext`):**
   - Öncelikle açıkça set edilmiş bir override değeri (`SetTenant(guid)`) varsa onu kullanır (örneğin `Login`, `GetInternalExpenseDetail` veya RabbitMQ consumer gibi JWT bulunmayan akışlarda).
   - Aksi halde HTTP bağlamındaki doğrulanan JWT token'ın `tenant_id` claim'inden `TenantId` değerini okur.
   - Hiçbiri yoksa `null` döner.
2. **Dinamik Global Query Filter (`BaseDbContext`):**
   - `OnModelCreating` aşamasında modeldeki tüm entity'ler taranır.
   - `ITenantEntity` uygulayan her entity için otomatik olarak `e.TenantId == this.CurrentTenantId` filtresi eklenir.
   - `CurrentTenantId => tenantContext.TenantId ?? Guid.Empty;` olarak değerlendirilir. Böylece tenant bağlamı yoksa sorgular **asla başka tenant verisi sızdırmaz (fail-closed)**, boş sonuç döner.
3. **Veritabanı Seviyesinde Tenant Bazlı Tekillik:**
   - `users` tablosunda `(TenantId, Email)` üzerinde partial unique index (`WHERE "IsDeleted" = false`) bulunur. Bu sayede aynı e-posta adresi (`ortak@izometri.com`) farklı tenant'larda bağımsız olarak bulunabilir.

### 4.5 Soft Delete ve Audit Trail

Sistemde **fiziksel silme (hard delete) kesinlikle engellenmiştir**:

- Tüm entity'ler `Entity` taban sınıfından türeyerek `IAuditableEntity` (`CreatedAt`, `CreatedBy`, `UpdatedAt`, `UpdatedBy`) ve `ISoftDeletable` (`IsDeleted`, `DeletedAt`, `DeletedBy`) alanlarına sahiptir.
- `AuditAndSoftDeleteInterceptor` (`SaveChangesInterceptor`), her `SaveChanges` / `SaveChangesAsync` çağrısında `ChangeTracker` girdilerini gezer:
  - `EntityState.Added` -> `CreatedAt` (UTC) ve `CreatedBy` doldurulur.
  - `EntityState.Modified` -> `UpdatedAt` (UTC) ve `UpdatedBy` doldurulur.
  - `EntityState.Deleted` (ve `ISoftDeletable` ise) -> Durum otomatik olarak `EntityState.Modified` yapılır ve `SoftDelete(userId, now)` çağrılır.
- `BaseDbContext` tüm `ISoftDeletable` entity'lere global `!e.IsDeleted` sorgu filtresi uygular. Silinmiş kayıtlar standart sorgularda görünmez ancak denetim (audit) amacıyla veritabanında korunur.

### 4.6 Repository ve Unit of Work

- `IGenericRepository<TEntity>` ortak okuma/yazma/soft-delete sözleşmesini sunar (`GenericRepository<TEntity, TDbContext>`).
- Domain'e özgü sorgular özelleştirilmiş repository'lerde soyutlanır (`ITenantRepository`, `IRoleRepository`, `IUserRepository`, `IExpenseRepository`, `INotificationRepository`).
- `IUnitOfWork` (`EfUnitOfWork<TDbContext>`) değişikliklerin atomik kaydedilmesini (`SaveChangesAsync`) ve gerektiğinde açık transaction yönetimini (`BeginTransactionAsync`, `CommitTransactionAsync`, `RollbackTransactionAsync`) sağlar.

### 4.7 Güvenlik, Kimlik Doğrulama ve Yetkilendirme

- **Şifre Hashleme (`Pbkdf2PasswordHasher`):**
  - Algoritma: `PBKDF2-HMAC-SHA256`, `100.000` iterasyon, `16 byte` rastgele salt, `32 byte` hash.
  - Saklama formatı: `{iterations}.{base64Salt}.{base64Hash}`.
  - Doğrulama: Zamanlama saldırılarına (timing attack) karşı `CryptographicOperations.FixedTimeEquals` kullanılır.
- **JWT Token (`JwtTokenGenerator`):**
  - İmzalama: `HMAC-SHA256` (`Jwt:SecretKey`), varsayılan geçerlilik süresi `120 dakika`, `ClockSkew = 30 saniye`.
  - Taşınan Claim'ler: `sub`, `jti`, `user_id`, `tenant_id`, `tenant_code`, `ClaimTypes.Name`, `ClaimTypes.Email` ve kullanıcının sahip olduğu her aktif rol için ayrı `ClaimTypes.Role` claim'i (çoklu rol desteği).
- **Statik Roller ve Politikalar:**
  - Roller: `Admin`, `HR`, `Personel`.
  - Politikalar:
    - `AuthenticatedUser`: Geçerli JWT sahibi herhangi bir kullanıcı.
    - `HrOrAdmin`: `HR` veya `Admin` rolüne sahip kullanıcılar.
    - `AdminOnly`: Yalnızca `Admin` rolüne sahip kullanıcılar.
- **Servisler Arası İç Güvenlik:**
  - `GET /api/internal/expenses/{id}` endpoint'i kullanıcı JWT'si yerine `X-Internal-Api-Key` (`InternalAuth:ApiKey`) ve `X-Tenant-Id` header doğrulaması ile korunur.

### 4.8 Correlation ID ve Merkezi Hata Yönetimi

HTTP pipeline sırası her iki serviste de şu şekildedir:
`CorrelationIdMiddleware` -> `GlobalExceptionMiddleware` -> `Swagger` -> `Authentication` -> `Authorization` -> `Minimal API Endpoints`.

- **`CorrelationIdMiddleware`:**
  - Gelen istekte `X-Correlation-Id` header'ı varsa kullanır, yoksa 32 karakterlik yeni bir GUID (`Guid.NewGuid().ToString("N")`) üretir.
  - `ICorrelationContext` içine yazar, HTTP response header'ına ekler ve `ILogger.BeginScope` ile tüm log kayıtlarına bağlar.
  - Aynı `CorrelationId` Outbox -> RabbitMQ -> NotificationService -> Senkron HTTP çağrısı boyunca uçtan uca taşınır.
- **`GlobalExceptionMiddleware`:**
  - Yakalanan istisnaları **RFC 7807 `ProblemDetails`** (`application/problem+json`) formatında döner ve gövdeye `correlationId` alanını ekler:

| Exception Türü | HTTP Durum Kodu | `title` | Log Seviyesi |
| --- | --- | --- | --- |
| `FluentValidation.ValidationException` | `400 Bad Request` | `Validation Error` | `Warning` (+ `errors` sözlüğü) |
| `DomainException` | `400 Bad Request` | `Domain Rule Violation` | `Warning` |
| `UnauthorizedException` | `401 Unauthorized` | `Unauthorized` | `Warning` |
| `ForbiddenException` | `403 Forbidden` | `Forbidden` | `Warning` |
| `NotFoundException` | `404 Not Found` | `Not Found` | `Warning` |
| `ConflictException` | `409 Conflict` | `Conflict` | `Warning` |
| Diğer yakalanmayan istisnalar (örn. bozuk JSON -> `BadHttpRequestException`) | `500 Internal Server Error` | `Internal Server Error` | `Error` |

### 4.9 Sıralı Harcama Onay İş Akışı (State Machine)

Harcamalar `TRY`, `USD` veya `EUR` cinsinden girilebilir. `ConfigurableCurrencyConverter`, yapılandırmadaki kurlarla (`CurrencyRates:USD=35.0`, `CurrencyRates:EUR=38.0`) tutarın `AmountInTry` karşılığını hesaplar. Çift onay eşiği **`5.000 TRY`** (`ExpenseRequest.DualApprovalThresholdTry`) olarak tanımlıdır.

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

**Kritik İş Kuralları:**
- `AmountInTry <= 5.000 TRY`: Yalnızca **HR** onaylayabilir; onaylandığında doğrudan `Approved` + `Completed` olur ve `expense.approved` eventi yayınlanır.
- `AmountInTry > 5.000 TRY`: **Önce HR** onaylar (`ApprovalStage: PendingAdmin` olur; bu ara adımda henüz nihai onay eventi atılmaz), **ardından Admin** onaylar (`Status: Approved`, `ApprovalStage: Completed`) ve `expense.approved` eventi yayınlanır.
- `HR` + `Admin` rollerinin ikisine de sahip bir kullanıcı (`hr.admin@acme.com`), `> 5.000 TRY` bir talebi sıralı olarak iki ayrı `approve` çağrısıyla (1. çağrı HR aşaması, 2. çağrı Admin aşaması) tamamlayabilir.
- Reddetme işleminde hangi aşamadaysa o aşamanın rolü (`PendingHr` -> HR, `PendingAdmin` -> Admin) reddedebilir ve red nedeni en az **10 karakter** olmalıdır.

---

## 5. RabbitMQ ve Transactional Outbox Pattern

### 5.1 Dual-Write Problemi ve Outbox Çözümü

Bir işlemde hem PostgreSQL veritabanını güncellemek hem de doğrudan RabbitMQ'ya mesaj göndermek **Dual-Write** riskine yol açar: veritabanı commit olup RabbitMQ'ya erişilemezse event kaybolur; ya da mesaj gidip veritabanı rollback olursa hayalet (phantom) event oluşur.

Bu projede **Transactional Outbox Pattern** kullanılarak veritabanı değişikliği ile olay kaydı **tek bir ACID veritabanı transaction'ı** içinde atomik hale getirilmiştir.

### 5.2 Adım Adım Olay Yaşam Döngüsü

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

    Client->>ExpApi: POST /api/expenses (veya approve / reject)
    ExpApi->>Domain: Submit() / Approve() / Reject()
    Domain-->>Domain: RaiseDomainEvent(...)
    ExpApi->>ExpDb: unitOfWork.SaveChangesAsync()
    Note over Interceptor,ExpDb: Aynı DB Transaction içinde atomik kayıt
    Interceptor->>Domain: DomainEvents oku & temizle
    Interceptor->>ExpDb: outbox_messages tablosuna IntegrationEvent JSON ekle
    ExpDb-->>ExpApi: Transaction Commit (Expense + OutboxMessage)
    ExpApi-->>Client: 201 Created / 200 OK

    loop Her 2 saniyede bir (BatchSize=20, MaxRetries=5)
        Worker->>ExpDb: SELECT * FROM outbox_messages WHERE ProcessedOnUtc IS NULL AND RetryCount < 5 ORDER BY OccurredOnUtc
        Worker->>RMQ: BasicPublishAsync(exchange, routingKey, payload, Persistent=true, Headers)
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
            ExpApi-->>Polly: InternalExpenseDetailDto (Zenginleştirilmiş veri)
        else HTTP Hata / Timeout
            Polly-->>Consumer: null (Fallback: Event payload kullanılır)
        end
        Consumer->>Consumer: MockNotificationSender.SendAsync()
        Consumer->>NotifDb: Notification kaydı (Status=Sent / Failed)
        Consumer-->>RMQ: BasicAck (Hata halinde BasicNack + requeue: true)
    end
```

### 5.3 RabbitMQ Topolojisi ve Mesajlaşma Ayarları

Tüm sabitler `BuildingBlocks.Contracts.Messaging.RabbitMqConstants` içinde merkezi olarak tanımlıdır:

| Bileşen | Değer | Özellikler |
| --- | --- | --- |
| **Exchange** | `izometri.expense.events` | Tip: `Topic`, `durable: true`, `autoDelete: false` |
| **Queue** | `notification.expense.events` | `durable: true`, `exclusive: false`, `autoDelete: false` |
| **Routing Keys (Bindings)** | `expense.created`<br/>`expense.approved`<br/>`expense.rejected` | Üç routing key de `notification.expense.events` kuyruğuna bağlıdır. |
| **Bağlantı Yönetimi** | `RabbitMqConnectionProvider` | Singleton, `SemaphoreSlim(1,1)` ile thread-safe lazy oluşturma, `AutomaticRecoveryEnabled = true`. |
| **Mesaj Özellikleri (Publisher)** | `BasicProperties` | `Persistent = true`, `ContentType = "application/json"`, `CorrelationId`, `Type` (event sınıf adı). |
| **AMQP Headers** | `X-Correlation-Id`, `X-Tenant-Id` | Dağıtık izleme ve tenant bağlamı için her mesaja eklenir. |
| **Outbox Polling** | `OutboxProcessorService` | Aralık: **2 saniye**, `BatchSize = 20`, `MaxRetries = 5`, `OccurredOnUtc` sıralı FIFO işleme. |
| **Consumer QoS & Ack** | `ExpenseEventsConsumerService` | `prefetchCount = 10`, `autoAck = false`. Başarılı işlemede `BasicAck`, exception durumunda `BasicNack(requeue: true)`. Bağlantı koptuğunda 5 saniye bekleyip yeniden bağlanır. |

### 5.4 Integration Event Kontratları

Tüm olaylar `IIntegrationEvent` (`EventId`, `OccurredOnUtc`, `TenantId`, `CorrelationId`) arayüzünü uygular:

1. **`ExpenseCreatedIntegrationEvent`** (`routingKey: expense.created`)
   - Alanlar: `EventId`, `OccurredOnUtc`, `TenantId`, `CorrelationId`, `ExpenseId`, `RequestedByUserId`, `RequestedByName`, `RequestedByEmail`, `Category`, `Amount`, `Currency`, `AmountInTry`, `Description`
   - Tetiklenme: Harcama `Submit` edildiğinde (veya `saveAsDraft: false` ile oluşturulduğunda).
   - Bildirim Hedefi: Tenant içindeki **`HR`** rolü (`Channel: InApp`, `RecipientRole: "HR"`, `RecipientUserId: null`).

2. **`ExpenseApprovedIntegrationEvent`** (`routingKey: expense.approved`)
   - Alanlar: `EventId`, `OccurredOnUtc`, `TenantId`, `CorrelationId`, `ExpenseId`, `RequestedByUserId`, `RequestedByName`, `RequestedByEmail`, `ApprovedByUserId`, `ApprovedByRole`, `Amount`, `Currency`, `ApprovedAtUtc`
   - Tetiklenme: Harcama nihai olarak onaylandığında (`<= 5.000 TRY` için HR onayı; `> 5.000 TRY` için Admin onayı).
   - Bildirim Hedefi: Talebi oluşturan **Personel** (`Channel: Email`, `RecipientUserId`, `RecipientEmail`).

3. **`ExpenseRejectedIntegrationEvent`** (`routingKey: expense.rejected`)
   - Alanlar: `EventId`, `OccurredOnUtc`, `TenantId`, `CorrelationId`, `ExpenseId`, `RequestedByUserId`, `RequestedByName`, `RequestedByEmail`, `RejectedByUserId`, `RejectedByRole`, `RejectionReason`, `RejectedAtUtc`
   - Tetiklenme: Harcama HR veya Admin tarafından reddedildiğinde.
   - Bildirim Hedefi: Talebi oluşturan **Personel** (`Channel: Email`, `RecipientUserId`, `RecipientEmail`).

### 5.5 Idempotency ve Senkron HTTP Zenginleştirme (Polly)

- **Idempotency (Çift Mesaj Koruması):** RabbitMQ **At-Least-Once** teslimat garantisi sunduğu için aynı mesaj ağ kesintisi veya `requeue` sonrası tekrar gelebilir. `NotificationService` bunu iki katmanda korur:
  1. Uygulama seviyesi: Handler başında `notificationRepository.ExistsBySourceEventIdAsync(evt.EventId)` kontrolü; varsa kayıt atlanır ve mesaj `Ack` edilir.
  2. Veritabanı seviyesi: `notifications` tablosunda `(TenantId, SourceEventId)` üzerinde `WHERE "IsDeleted" = false` partial unique index.
- **Senkron HTTP Zenginleştirme & Graceful Degradation:**
  - Consumer her olay işlerken `IExpenseApiClient` üzerinden `ExpenseService`'in `GET /api/internal/expenses/{expenseId}` endpoint'ini çağırarak güncel harcama detayını çeker ve `EnrichedMetadataJson` kolonunda saklar.
  - `HttpClient` üzerinde `.AddStandardResilienceHandler()` (Polly Retry + Circuit Breaker + Hedging/Timeout) ve `15 saniye` istemci zaman aşımı tanımlıdır.
  - `ExpenseService` geçici olarak ulaşılamazsa `ExpenseApiClient` exception fırlatmak yerine uyarı loglayıp `null` döner; `NotificationService` ise **Graceful Degradation** uygulayarak event payload içindeki verilerle bildirimi kesintisiz oluşturur.

---

## 6. Veritabanı Şeması ve İndeks Tasarımı

### `expense_db` (ExpenseService)

| Tablo | Açıklama | Önemli Kolonlar ve İndeksler |
| --- | --- | --- |
| `tenants` | Kiracı (şirket) kayıtları | `Id`, `Name(200)`, `Code(50)`, `IsActive`, Audit + SoftDelete.<br/>**Unique Index:** `(Code) WHERE "IsDeleted" = false` |
| `roles` | Statik sistem rolleri (`Admin`, `HR`, `Personel`) | `Id`, `Name(50)`, `Description(250)`, Audit + SoftDelete.<br/>**Unique Index:** `(Name) WHERE "IsDeleted" = false` |
| `users` | Tenant bazlı kullanıcılar | `Id`, `TenantId`, `FullName(150)`, `Email(256)`, `PasswordHash(512)`, `IsActive`, Audit + SoftDelete.<br/>**Unique Index:** `(TenantId, Email) WHERE "IsDeleted" = false` |
| `user_roles` | Kullanıcı-rol çoktan çoğa eşleşmesi | `Id`, `TenantId`, `UserId`, `RoleId`, Audit + SoftDelete (`DeleteBehavior.Restrict`).<br/>**Unique Index:** `(TenantId, UserId, RoleId) WHERE "IsDeleted" = false` |
| `expense_requests` | Harcama talepleri ve onay geçmişi | `Id`, `TenantId`, `RequestedByUserId`, `Category`, `Amount(18,2)`, `Currency`, `AmountInTry(18,2)`, `Description(1000)`, `Status`, `ApprovalStage`, `HrApprovedBy/At`, `AdminApprovedBy/At`, `RejectedBy/At`, `RejectionReason(500)`, Audit + SoftDelete.<br/>**Indexler:** `(TenantId, Status, Category, CreatedAt)`, `(TenantId, RequestedByUserId)` |
| `outbox_messages` | Transactional Outbox kuyruğu | `Id`, `TenantId`, `EventType(200)`, `RoutingKey(100)`, `Payload`, `CorrelationId(100)`, `OccurredOnUtc`, `ProcessedOnUtc`, `RetryCount`, `LastError`.<br/>**Index:** `(ProcessedOnUtc, OccurredOnUtc)` |

### `notification_db` (NotificationService)

| Tablo | Açıklama | Önemli Kolonlar ve İndeksler |
| --- | --- | --- |
| `notifications` | Bildirim kayıtları ve zenginleştirilmiş metadata | `Id`, `TenantId`, `SourceEventId`, `ExpenseId`, `RecipientUserId`, `RecipientRole(50)`, `RecipientEmail(256)`, `Type`, `Channel`, `Status`, `Title(250)`, `Message(2000)`, `EnrichedMetadataJson`, `IsRead`, `ReadAt`, `SentAt`, `FailureReason(1000)`, Audit + SoftDelete.<br/>**Unique Index (Idempotency):** `(TenantId, SourceEventId) WHERE "IsDeleted" = false`<br/>**Indexler:** `(TenantId, RecipientUserId, IsRead, CreatedAt)`, `(TenantId, RecipientRole, CreatedAt)` |

---

## 7. API Endpoint Referansı

### 7.1 Ortak Kurallar, Header'lar ve Hata Formatı

#### Enum Değerleri
Her iki serviste `JsonStringEnumConverter` aktiftir; enum alanları metin olarak gönderilip alınır:
- **`ExpenseCategory`:** `Travel`, `Supplies`, `Education`, `Other`
- **`Currency`:** `TRY`, `USD`, `EUR`
- **`ExpenseStatus`:** `Draft`, `Pending`, `Approved`, `Rejected`
- **`ApprovalStage`:** `None`, `PendingHr`, `PendingAdmin`, `Completed`, `Rejected`
- **`NotificationType`:** `ExpenseCreated`, `ExpenseApproved`, `ExpenseRejected`
- **`NotificationChannel`:** `InApp`, `Email`
- **`NotificationStatus`:** `Pending`, `Sent`, `Failed`

#### Ortak HTTP Header'ları
| Header | Zorunluluk | Açıklama |
| --- | --- | --- |
| `Authorization` | Korumalı endpoint'lerde zorunlu | `Bearer <JWT_TOKEN>` |
| `X-Correlation-Id` | İsteğe bağlı | Gönderilmezse sunucu otomatik üretir ve response header'da döner. |
| `X-Internal-Api-Key` | Sadece `/api/internal/*` | Servisler arası paylaşılan anahtar (`InternalAuth:ApiKey`). |
| `X-Tenant-Id` | Sadece `/api/internal/*` | Hedef tenant GUID değeri. |

#### Standart Sayfalama Yanıtı (`PagedResult<T>`)
Varsayılan değerler: `pageNumber = 1`, `pageSize = 10` (maksimum `100`).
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

#### Standart Hata Yanıtı (`application/problem+json`)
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

---

### 7.2 Tüm Endpoint'lerin Özet Tablosu

#### ExpenseService (`http://localhost:5001`)

| # | Metot | Route | Yetki Politikası | Özet Açıklama |
| --- | --- | --- | --- | --- |
| 1 | `GET` | `/health` | Anonymous | Servis sağlık kontrolü |
| 2 | `POST` | `/api/auth/login` | Anonymous | Tenant + e-posta + şifre ile JWT üretir |
| 3 | `GET` | `/api/auth/me` | `AuthenticatedUser` | Aktif oturum kullanıcı bilgilerini döner |
| 4 | `POST` | `/api/users` | `AdminOnly` | Tenant içinde yeni kullanıcı oluşturur |
| 5 | `GET` | `/api/users` | `AdminOnly` | Tenant içindeki aktif kullanıcıları listeler |
| 6 | `PUT` | `/api/users/{id}/roles` | `AdminOnly` | Kullanıcının rollerini günceller (çoklu rol) |
| 7 | `DELETE` | `/api/users/{id}` | `AdminOnly` | Kullanıcıyı soft-delete eder |
| 8 | `POST` | `/api/expenses` | `AuthenticatedUser` | Yeni harcama talebi oluşturur (taslak veya direkt onaya gönder) |
| 9 | `GET` | `/api/expenses` | `AuthenticatedUser` | Filtreli ve sayfalı harcama listesi (rol bazlı kapsam) |
| 10 | `GET` | `/api/expenses/{id}` | `AuthenticatedUser` | Tekil harcama detayı (rol bazlı kapsam) |
| 11 | `PUT` | `/api/expenses/{id}` | `AuthenticatedUser` | Taslak (`Draft`) durumundaki harcamayı günceller |
| 12 | `POST` | `/api/expenses/{id}/submit` | `AuthenticatedUser` | Taslak harcamayı onaya gönderir (`Draft -> Pending`) |
| 13 | `POST` | `/api/expenses/{id}/approve` | `HrOrAdmin` | Harcamayı onaylar (<=5.000 TL HR; >5.000 TL HR -> Admin) |
| 14 | `POST` | `/api/expenses/{id}/reject` | `HrOrAdmin` | Harcamayı zorunlu red nedeni ile reddeder |
| 15 | `DELETE` | `/api/expenses/{id}` | `AuthenticatedUser` | Harcamayı soft-delete eder (Admin her talep; sahip yalnız Draft) |
| 16 | `GET` | `/api/internal/expenses/{id}` | Internal API Key | `NotificationService` için senkron harcama detay zenginleştirme |

#### NotificationService (`http://localhost:5002`)

| # | Metot | Route | Yetki Politikası | Özet Açıklama |
| --- | --- | --- | --- | --- |
| 17 | `GET` | `/health` | Anonymous | Servis sağlık kontrolü |
| 18 | `GET` | `/api/notifications` | `AuthenticatedUser` | Kullanıcının erişebileceği bildirimleri sayfalı listeler |
| 19 | `PATCH` | `/api/notifications/{id}/read` | `AuthenticatedUser` | Bildirimi okundu olarak işaretler |
| 20 | `DELETE` | `/api/notifications/{id}` | `AuthenticatedUser` | Bildirimi soft-delete eder |

---

### 7.3 ExpenseService Endpoint'leri (`:5001`)

#### 1. Sağlık Kontrolü
- **`GET /health`** — Yetki: `AllowAnonymous`
- **Yanıt (`200 OK`):**
  ```json
  {
    "service": "ExpenseService",
    "status": "Healthy",
    "utcNow": "2026-12-10T08:30:00Z"
  }
  ```

---

#### 2. Giriş Yap (JWT Al)
- **`POST /api/auth/login`** — Yetki: `AllowAnonymous`
- **Açıklama:** Tenant kodu, e-posta ve şifre doğrular; geçerliyse kullanıcının tüm aktif rollerini ve `tenant_id` bilgisini içeren JWT token döner.
- **Doğrulama:** `tenantCode` zorunlu (max 50), `email` geçerli e-posta formatında, `password` zorunlu.
- **İstek Gövdesi:**
  ```json
  {
    "tenantCode": "ACME",
    "email": "hr@acme.com",
    "password": "Password123!"
  }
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
- **Hata Kodları:** `400 Bad Request` (validasyon), `401 Unauthorized` (geçersiz tenant/e-posta/şifre veya pasif hesap).

---

#### 3. Aktif Kullanıcı Bilgisi
- **`GET /api/auth/me`** — Yetki: `AuthenticatedUser`
- **Açıklama:** İstekle gelen JWT claim'lerinden çözümlenen kullanıcı kimliğini, tenant ID'sini ve rollerini döner.
- **Yanıt (`200 OK`):**
  ```json
  {
    "userId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
    "tenantId": "11111111-1111-1111-1111-111111111111",
    "fullName": "Ayşe Demir (ACME HR)",
    "email": "hr@acme.com",
    "roles": ["HR"]
  }
  ```

---

#### 4. Kullanıcı Oluştur
- **`POST /api/users`** — Yetki: `AdminOnly`
- **Açıklama:** Admin kullanıcının kendi tenant'ı içinde yeni kullanıcı oluşturur. Aynı e-posta farklı bir tenant'ta varsa izin verilir, aynı tenant'ta varsa `409 Conflict` döner.
- **Doğrulama:** `fullName` (2–150 karakter), `email` (geçerli e-posta), `password` (min. 6 karakter), `roles` (en az 1 rol; yalnızca `Admin`, `HR`, `Personel`).
- **İstek Gövdesi:**
  ```json
  {
    "fullName": "Deniz Karaca",
    "email": "deniz@acme.com",
    "password": "Password123!",
    "roles": ["HR", "Personel"]
  }
  ```
- **Yanıt (`201 Created`, `Location: /api/users/{id}`):**
  ```json
  {
    "id": "8a9c...",
    "tenantId": "11111111-1111-1111-1111-111111111111",
    "fullName": "Deniz Karaca",
    "email": "deniz@acme.com",
    "isActive": true,
    "roles": ["HR", "Personel"],
    "createdAt": "2026-12-10T08:30:00Z"
  }
  ```
- **Hata Kodları:** `400`, `401`, `403`, `409 Conflict` (aynı tenant'ta e-posta çakışması).

---

#### 5. Tenant Kullanıcılarını Listele
- **`GET /api/users`** — Yetki: `AdminOnly`
- **Açıklama:** Global Query Filter sayesinde yalnızca oturum açmış Admin'in kendi tenant'ındaki silinmemiş kullanıcıları rollerle birlikte ad sırasına (`FullName`) göre listeler.
- **Yanıt (`200 OK`):** `UserResponse[]` dizisi.

---

#### 6. Kullanıcı Rollerini Güncelle
- **`PUT /api/users/{id:guid}/roles`** — Yetki: `AdminOnly`
- **Açıklama:** Kullanıcının mevcut rollerini yeni liste ile değiştirir. Çıkarılan `UserRole` kayıtları hard-delete edilmez, soft-delete edilir; yeni eklenen roller için yeni `UserRole` satırı oluşturulur.
- **Doğrulama:** `roles` boş olamaz ve tüm elemanlar `Admin`, `HR`, `Personel` kümesinde olmalıdır.
- **İstek Gövdesi:**
  ```json
  {
    "roles": ["HR", "Admin"]
  }
  ```
- **Yanıt (`200 OK`):** Güncel `UserResponse`.
- **Hata Kodları:** `400`, `403`, `404 Not Found` (kullanıcı bu tenant'ta yoksa).

---

#### 7. Kullanıcı Sil (Soft Delete)
- **`DELETE /api/users/{id:guid}`** — Yetki: `AdminOnly`
- **Açıklama:** Hedef kullanıcıyı soft-delete eder (`IsDeleted = true`, `DeletedAt`, `DeletedBy`). Admin kendi hesabını silemez (`400 Domain Rule Violation`).
- **Yanıt:** `204 No Content`.
- **Hata Kodları:** `400` (kendi hesabını silme girişimi), `403`, `404 Not Found`.

---

#### 8. Harcama Talebi Oluştur
- **`POST /api/expenses`** — Yetki: `AuthenticatedUser`
- **Açıklama:** Yeni harcama talebi oluşturur.
  - `saveAsDraft: true` -> Talep `Status: Draft`, `ApprovalStage: None` olarak kaydedilir, event fırlatılmaz.
  - `saveAsDraft: false` (varsayılan) -> Talep anında onaya gönderilir (`Status: Pending`, `ApprovalStage: PendingHr`), `ExpenseCreatedDomainEvent` tetiklenir ve atomik olarak `outbox_messages` tablosuna yazılır.
- **Doğrulama:**
  - `category`: `Travel | Supplies | Education | Other`
  - `amount`: `> 0`
  - `currency`: `TRY | USD | EUR`
  - `description`: en az `20`, en fazla `1000` karakter.
- **İstek Gövdesi:**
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

---

#### 9. Harcama Taleplerini Listele (Filtreli & Sayfalı)
- **`GET /api/expenses`** — Yetki: `AuthenticatedUser`
- **Görünürlük Kuralı (BR-6):**
  - `Personel`: Yalnızca kendi oluşturduğu talepleri görür.
  - `HR` ve `Admin`: Kendi tenant'ındaki tüm talepleri görür.
  - Farklı tenant verileri Global Query Filter ile tamamen izoledir.
- **Query Parametreleri:**
  | Parametre | Tip | Varsayılan | Açıklama |
  | --- | --- | --- | --- |
  | `status` | `ExpenseStatus?` | `null` | `Draft`, `Pending`, `Approved`, `Rejected` |
  | `category` | `ExpenseCategory?` | `null` | `Travel`, `Supplies`, `Education`, `Other` |
  | `fromDate` | `DateTime?` | `null` | Başlangıç oluşturma tarihi (UTC'ye çevrilir) |
  | `toDate` | `DateTime?` | `null` | Bitiş oluşturma tarihi (`toDate >= fromDate` olmalı) |
  | `pageNumber` | `int?` | `1` | Minimum `1` |
  | `pageSize` | `int?` | `10` | `1` ile `100` arası |
- **Sıralama:** `CreatedAt` azalan (en yeni en üstte).
- **Yanıt (`200 OK`):** `PagedResult<ExpenseResponse>`.

---

#### 10. Tekil Harcama Detayı
- **`GET /api/expenses/{id:guid}`** — Yetki: `AuthenticatedUser`
- **Açıklama:** ID'ye göre harcama detayını döner. `HR` veya `Admin` değilse kullanıcı yalnızca kendi oluşturduğu talebi görebilir; başkasının talebinde `403 Forbidden` döner. Farklı tenant'a ait talep Global Filter nedeniyle `404 Not Found` döner.
- **Yanıt (`200 OK`):** `ExpenseResponse`.

---

#### 11. Taslak Harcamayı Güncelle
- **`PUT /api/expenses/{id:guid}`** — Yetki: `AuthenticatedUser`
- **İş Kuralları:**
  - Yalnızca `Status == Draft` durumundaki talepler güncellenebilir (aksi halde `400 Domain Rule Violation`).
  - Yalnızca talebin sahibi (`RequestedByUserId`) güncelleyebilir (aksi halde `403 Forbidden`).
  - `AmountInTry` yeniden hesaplanır.
- **İstek Gövdesi:**
  ```json
  {
    "category": "Travel",
    "amount": 150,
    "currency": "EUR",
    "description": "İstanbul-İzmir müşteri toplantısı uçak bileti ve havalimanı transfer masrafı."
  }
  ```
- **Yanıt (`200 OK`):** Güncel `ExpenseResponse`.

---

#### 12. Taslak Harcamayı Onaya Gönder
- **`POST /api/expenses/{id:guid}/submit`** — Yetki: `AuthenticatedUser`
- **İş Kuralları:** Yalnızca `Draft` durumunda ve talep sahibi tarafından çağrılabilir. Talebi `Pending` + `PendingHr` durumuna geçirir ve Outbox üzerinden `expense.created` eventini üretir.
- **Yanıt (`200 OK`):** Güncel `ExpenseResponse`.
- **Hata Kodları:** `400` (taslak değilse), `403` (sahibi değilse), `404`.

---

#### 13. Harcama Talebini Onayla
- **`POST /api/expenses/{id:guid}/approve`** — Yetki: `HrOrAdmin`
- **İş Kuralları (BR-4):**
  - Talep `Status == Pending` olmalıdır (`400`).
  - `ApprovalStage == PendingHr` aşamasında yalnızca **`HR`** onaylayabilir:
    - `AmountInTry <= 5.000 TRY` ise talep `Approved` / `Completed` olur ve `expense.approved` eventi Outbox'a yazılır.
    - `AmountInTry > 5.000 TRY` ise talep `Pending` kalır ve `ApprovalStage: PendingAdmin` aşamasına geçer.
  - `ApprovalStage == PendingAdmin` aşamasında yalnızca **`Admin`** onaylayabilir:
    - Talep `Approved` / `Completed` olur ve `expense.approved` eventi Outbox'a yazılır.
- **Yanıt (`200 OK`):** Güncel `ExpenseResponse`.
- **Hata Kodları:** `400`, `403 Forbidden` (yanlış aşama/rol), `404`.

---

#### 14. Harcama Talebini Reddet
- **`POST /api/expenses/{id:guid}/reject`** — Yetki: `HrOrAdmin`
- **İş Kuralları:**
  - Talep `Status == Pending` olmalıdır.
  - `PendingHr` aşamasını yalnızca `HR`, `PendingAdmin` aşamasını yalnızca `Admin` reddedebilir.
  - `reason` zorunludur, `10`–`500` karakter arası olmalıdır.
  - Talep `Rejected` durumuna geçer ve `expense.rejected` eventi Outbox'a yazılır.
- **İstek Gövdesi:**
  ```json
  {
    "reason": "Fatura belgesi ve harcama kalem dökümü eksik olduğu için reddedildi."
  }
  ```
- **Yanıt (`200 OK`):** Güncel `ExpenseResponse`.
- **Hata Kodları:** `400`, `403`, `404`.

---

#### 15. Harcama Talebini Sil (Soft Delete)
- **`DELETE /api/expenses/{id:guid}`** — Yetki: `AuthenticatedUser`
- **İş Kuralları:**
  - `Admin` rolündeki kullanıcı tenant içindeki herhangi bir harcamayı silebilir.
  - Admin olmayan kullanıcılar yalnızca **kendi** oluşturdukları ve **`Draft`** durumundaki talepleri silebilir (`Pending`/`Approved`/`Rejected` için `400`, başkasının talebi için `403`).
  - Fiziksel silme yapılmaz, soft-delete uygulanır.
- **Yanıt:** `204 No Content`.

---

#### 16. İç Servis Harcama Detayı (Service-to-Service)
- **`GET /api/internal/expenses/{id:guid}`** — Yetki: `AllowAnonymous` + İç Header Doğrulaması
- **Zorunlu Header'lar:**
  - `X-Internal-Api-Key`: `InternalAuth:ApiKey` değeri ile eşleşmelidir (`401 Unauthorized`).
  - `X-Tenant-Id`: Geçerli bir tenant GUID olmalıdır (`400 Bad Request`).
- **Açıklama:** `NotificationService` tarafından RabbitMQ event'lerini işlerken harcama detayını zenginleştirmek için çağrılır. `InternalExpenseDetailDto` döner (`Id`, `TenantId`, `RequestedByUserId`, `RequestedByFullName`, `RequestedByEmail`, `Category`, `Amount`, `Currency`, `AmountInTry`, `Description`, `Status`, `ApprovalStage`, onay/red bilgileri ve `CreatedAt`).
- **Yanıt:** `200 OK` / `400` / `401` / `404`.

---

### 7.4 NotificationService Endpoint'leri (`:5002`)

#### 17. Sağlık Kontrolü
- **`GET /health`** — Yetki: `AllowAnonymous`
- **Yanıt (`200 OK`):**
  ```json
  {
    "service": "NotificationService",
    "status": "Healthy",
    "utcNow": "2026-12-10T08:30:00Z"
  }
  ```

---

#### 18. Bildirimleri Listele (Filtreli & Sayfalı)
- **`GET /api/notifications`** — Yetki: `AuthenticatedUser`
- **Görünürlük Kuralı:**
  - `Admin`: Kendi tenant'ındaki tüm bildirimleri görür.
  - Diğer roller (`HR`, `Personel`): Yalnızca doğrudan kendisine gönderilmiş (`RecipientUserId == currentUserId`) veya kendi rollerinden birine yayınlanmış rol bazlı (`RecipientUserId == null && RecipientRole in userRoles`) bildirimleri görür.
- **Query Parametreleri:**
  | Parametre | Tip | Varsayılan | Açıklama |
  | --- | --- | --- | --- |
  | `isRead` | `bool?` | `null` | Okunma durumu filtresi (`true` / `false`) |
  | `type` | `NotificationType?` | `null` | `ExpenseCreated`, `ExpenseApproved`, `ExpenseRejected` |
  | `pageNumber` | `int?` | `1` | Minimum `1` |
  | `pageSize` | `int?` | `10` | `1` ile `100` arası |
- **Yanıt (`200 OK`):** `PagedResult<NotificationResponse>`:
  ```json
  {
    "items": [
      {
        "id": "9b1a...",
        "tenantId": "11111111-1111-1111-1111-111111111111",
        "expenseId": "e1f2...",
        "recipientUserId": null,
        "recipientRole": "HR",
        "recipientEmail": null,
        "type": "ExpenseCreated",
        "channel": "InApp",
        "status": "Sent",
        "title": "Yeni Harcama Talebi (Education)",
        "message": "Mehmet Kaya (ACME Personel) tarafından 6.500,00 TRY tutarında yeni bir harcama talebi oluşturuldu...",
        "isRead": false,
        "readAt": null,
        "sentAt": "2026-12-10T08:30:02Z",
        "createdAt": "2026-12-10T08:30:02Z"
      }
    ],
    "pageNumber": 1,
    "pageSize": 10,
    "totalCount": 1,
    "totalPages": 1,
    "hasPreviousPage": false,
    "hasNextPage": false
  }
  ```

---

#### 19. Bildirimi Okundu İşaretle
- **`PATCH /api/notifications/{id:guid}/read`** — Yetki: `AuthenticatedUser`
- **İş Kuralları:** Kullanıcının bildirime erişim hakkı doğrulanır (`EnsureCanAccess`: Admin, `RecipientUserId` sahibi veya `RecipientRole` sahibi; aksi halde `403 Forbidden`). Zaten okunmuşsa idempotent olarak mevcut durumu korur; okunmamışsa `IsRead = true` ve `ReadAt = UtcNow` set eder.
- **Yanıt (`200 OK`):** Güncel `NotificationResponse`.
- **Hata Kodları:** `403 Forbidden`, `404 Not Found`.

---

#### 20. Bildirimi Sil (Soft Delete)
- **`DELETE /api/notifications/{id:guid}`** — Yetki: `AuthenticatedUser`
- **İş Kuralları:** Erişim kontrolünden (`EnsureCanAccess`) geçen bildirimi soft-delete eder.
- **Yanıt:** `204 No Content`.
- **Hata Kodları:** `403 Forbidden`, `404 Not Found`.

---

## 8. Seed Data ve Yapılandırma

### Otomatik Seed Verileri (`ExpenseDbSeeder`)
İlk açılışta `tenants` tablosu boşsa aşağıdaki veriler otomatik yüklenir (seed harcamalarında canlı RabbitMQ olayı tetiklenmemesi için `ClearDomainEvents()` çağrılır):

- **Tenant'lar:**
  - `ACME` (`11111111-1111-1111-1111-111111111111`) — *Acme Teknoloji A.Ş.*
  - `BETA` (`22222222-2222-2222-2222-222222222222`) — *Beta Lojistik A.Ş.*
- **Roller:** `Admin`, `HR`, `Personel`.
- **Kullanıcılar (Ortak Şifre: `Password123!`):**
  - ACME: `admin@acme.com` (`Admin`), `hr@acme.com` (`HR`), `personel@acme.com` (`Personel`), `hr.admin@acme.com` (`HR`, `Admin`), `ortak@izometri.com` (`Personel`).
  - BETA: `admin@beta.com` (`Admin`), `hr@beta.com` (`HR`), `personel@beta.com` (`Personel`), `ortak@izometri.com` (`Personel`).
- **Örnek Harcamalar:**
  - ACME: `2.500 TRY` (Travel, `PendingHr`), `8.500 TRY` (Education, `PendingHr` — çift onay), `1.200 TRY` (Supplies, `Draft`).
  - BETA: `200 EUR` = `7.600 TRY` (Other, `PendingHr` — multi-tenant izolasyon testi için).

### Kritik Yapılandırma Anahtarları
| Bölüm / Anahtar | Varsayılan Değer | Kullanıldığı Servis |
| --- | --- | --- |
| `ConnectionStrings:ExpenseDb` | `Host=localhost;Port=5432;Database=expense_db;...` | ExpenseService |
| `ConnectionStrings:NotificationDb` | `Host=localhost;Port=5432;Database=notification_db;...` | NotificationService |
| `Database:AutoMigrateAndSeed` / `AutoMigrate` | `true` | Expense / Notification |
| `Jwt:SecretKey` / `Issuer` / `Audience` / `ExpirationMinutes` | `120` dk, `Izometri.ExpensePlatform` | Her iki servis |
| `InternalAuth:ApiKey` | `izometri-internal-service-secret-key-2026` | Her iki servis |
| `Services:ExpenseServiceBaseUrl` | `http://localhost:5001` (Docker'da `http://expense-service:8080`) | NotificationService |
| `RabbitMq:HostName` / `Port` / `UserName` / `Password` | `localhost:5672` (`guest`/`guest`) | Her iki servis |
| `CurrencyRates:USD` / `EUR` | `35.0` / `38.0` | ExpenseService |

---

## 9. Test Mimarisi

Çözümde iki birim test projesi bulunur ve `dotnet test IzometriCase.sln` ile tek komutta çalıştırılabilir:

- **`tests/ExpenseService.UnitTests`**
  - `Domain/ExpenseRequestTests.cs`: Value Object doğrulamaları, 5.000 TL altı/üstü sıralı onay kuralları, yetkisiz onay/red engelleri ve domain event üretimi.
  - `Application/ExpenseHandlersTests.cs`: CQRS handler iş akışları ve yetkilendirme senaryoları.
  - `Infrastructure/MultiTenancyAndSoftDeleteTests.cs`: Tenant A / Tenant B veri izolasyonu, fiziksel `Remove()` çağrısının Soft Delete'e dönüşmesi ve `Submit()` işleminin atomik olarak `OutboxMessages` kaydı oluşturması.
- **`tests/NotificationService.UnitTests`**
  - `Application/ProcessExpenseEventsTests.cs`: Integration event işleme, senkron HTTP zenginleştirme, fallback davranışı ve `SourceEventId` tabanlı idempotency doğrulaması.
  - `Infrastructure/NotificationIsolationAndSoftDeleteTests.cs`: Bildirimlerde multi-tenant izolasyon ve soft-delete doğrulaması.
