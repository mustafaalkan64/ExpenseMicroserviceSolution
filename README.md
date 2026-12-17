# Kurumsal Harcama Yönetim Sistemi

![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?style=flat-square&logo=dotnet)
![Keycloak 26](https://img.shields.io/badge/Keycloak-26.0%20OIDC-4D4D4D?style=flat-square&logo=keycloak)
![PostgreSQL 16](https://img.shields.io/badge/PostgreSQL-16-4169E1?style=flat-square&logo=postgresql&logoColor=white)
![RabbitMQ 3.13](https://img.shields.io/badge/RabbitMQ-3.13%20Topic%20%2B%20DLQ-FF6600?style=flat-square&logo=rabbitmq&logoColor=white)
![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED?style=flat-square&logo=docker&logoColor=white)
![Tests](https://img.shields.io/badge/Tests-131%20Passing-2EA44F?style=flat-square)
![Serilog + Seq](https://img.shields.io/badge/Logging-Serilog%20%2B%20Seq-00A8E8?style=flat-square)

Multi-Tenant SaaS modelinde, **Clean (Onion) Architecture**, **Domain-Driven Design (DDD)**, **CQRS (MediatR)**, **Vertical Slice Architecture (VSA)**, **Result Pattern** ve **Transactional Outbox Pattern** prensipleriyle **.NET 10** üzerinde geliştirilmiş mikroservis tabanlı kurumsal harcama ve asenkron bildirim platformu.

> [!NOTE]
> Kimlik doğrulama, kullanıcı yönetimi ve statik roller (`Admin`, `HR`, `Personel`) **%100 Keycloak 26 (OAuth 2.0 / OIDC)** üzerinden yönetilir; `expense_db` veritabanında yerel `users`, `roles` veya `user_roles` tablosu tutulmaz.

---

## Öne Çıkan Mimari Yetenekler

| Alan | Uygulanan Yaklaşım |
| --- | --- |
| **Mikroservis & Veri İzolasyonu** | 2 bağımsız .NET 10 API (`ExpenseService :5001`, `NotificationService :5002`) + **Database-per-Service** (`expense_db`, `notification_db`) |
| **Multi-Tenancy (`BR-1`, `TR-2`)** | Fail-closed EF Core Global Query Filter (`TenantId ?? Guid.Empty`) + JWT `tenant_id` claim + Keycloak `{tenantCode}:{email}` tekilliği |
| **Kimlik & Yetkilendirme (`TR-10`, `TB-2`)** | Keycloak 26 RS256 JWKS, standart OIDC `sub` & `realm_access.roles` (mükerrer claim yok), Swagger Bearer JWT, Polly korumalı Keycloak Admin API |
| **Onay İş Akışı (`BR-4`)** | `<= 5.000 TRY` tek adım (`HR`), `> 5.000 TRY` sıralı iki adım (`HR -> Admin`), döviz çevrimi (`TRY`, `USD`, `EUR`), zorunlu red nedeni |
| **Mesajlaşma & Dayanıklılık (`TR-7`, `TB-1`)** | Transactional Outbox Pattern + RabbitMQ Topic Exchange + **Exponential Backoff** (`2 sn -> 4 sn`, 3 deneme) + DLX/DLQ + Idempotent Consumer + Polly HTTP Enrichment |
| **Hata & İzlenebilirlik (`TB-6`)** | Exception yerine **Result Pattern** (`RFC 7807 ProblemDetails`), **Serilog + Seq** merkezi structured logging, uçtan uca `X-Correlation-Id`, Soft Delete + Audit Trail (`TR-3`) |
| **Test Kapsamı (`TB-3`)** | **131 otomatik test** (`113` Unit + `18` `WebApplicationFactory<Program>` HTTP Integration) — dış bağımlılık olmadan izole çalışır |

---

## İçindekiler

1. [Hızlı Başlangıç ve Çalıştırma](#1-hızlı-başlangıç-ve-çalıştırma)
2. [Sistem Mimarisi ve Altyapı Topolojisi](#2-sistem-mimarisi-ve-altyapı-topolojisi)
3. [Seed Data — Tenant'lar, Kullanıcılar ve Rol Matrisi](#3-seed-data--tenantlar-kullanıcılar-ve-rol-matrisi)
4. [Clean / Onion Architecture ve Çözüm Yapısı](#4-clean--onion-architecture-ve-çözüm-yapısı)
5. [Tasarım Desenleri ve İş Akışları](#5-tasarım-desenleri-ve-iş-akışları)
   - [5.1 CQRS, MediatR Pipeline ve Result Pattern](#51-cqrs-mediatr-pipeline-ve-result-pattern)
   - [5.2 Sıralı Harcama Onay İş Akışı (State Machine)](#52-sıralı-harcama-onay-iş-akışı-state-machine)
   - [5.3 Multi-Tenancy, Soft Delete ve Güvenlik](#53-multi-tenancy-soft-delete-ve-güvenlik)
   - [5.4 Merkezi Structured Logging (Serilog + Seq)](#54-merkezi-structured-logging-serilog--seq)
6. [Transactional Outbox, RabbitMQ ve Retry / DLQ Topolojisi](#6-transactional-outbox-rabbitmq-ve-retry--dlq-topolojisi)
   - [6.1 Uçtan Uca Olay Yaşam Döngüsü](#61-uçtan-uca-olay-yaşam-döngüsü)
   - [6.2 RabbitMQ Exchange, Exponential Backoff Retry ve Dead-Letter Queue](#62-rabbitmq-exchange-exponential-backoff-retry-ve-dead-letter-queue)
   - [6.3 Event Kontratları, Idempotency ve Polly Zenginleştirme](#63-event-kontratları-idempotency-ve-polly-zenginleştirme)
7. [Veritabanı Şeması (Database-per-Service)](#7-veritabanı-şeması-database-per-service)
8. [API Endpoint Referansı](#8-api-endpoint-referansı)
9. [Gereksinim Karşılama Matrisi (BR / TR / TB)](#9-gereksinim-karşılama-matrisi-br--tr--tb)
10. [Teknoloji Yığını, Yapılandırma ve Test Mimarisi](#10-teknoloji-yığını-yapılandırma-ve-test-mimarisi)

---

## 1. Hızlı Başlangıç ve Çalıştırma

### Docker Compose ile Tüm Yığını Başlatma (Önerilen)

```bash
# İlk kurulum (otomatik migration, seed ve Keycloak realm import dahil)
docker compose up --build

# Mevcut kurulumda git pull sonrası verileri koruyarak güncelleme
docker compose up -d --build --force-recreate keycloak seq expense-service notification-service

# Tamamen temiz başlangıç (tüm DB volume'larını sıfırlar)
docker compose down -v && docker compose up --build
```

### Servis Erişim Adresleri

| Bileşen | Adres | Kimlik Bilgisi / Not |
| --- | --- | --- |
| **ExpenseService Swagger UI** | `http://localhost:5001/swagger` | Bearer JWT (`/api/auth/login` tokenı ile) |
| **NotificationService Swagger UI** | `http://localhost:5002/swagger` | Bearer JWT (`/api/auth/login` tokenı ile) |
| **Keycloak Admin Console** | `http://localhost:8090` | `admin` / `admin` — Realm: `izometri` |
| **RabbitMQ Management UI** | `http://localhost:15674` | `guest` / `guest` |
| **Seq Structured Log UI** | `http://localhost:5341` | Merkezi Serilog log arama & CorrelationId takibi (kimliksiz dev modu) |
| **PostgreSQL 16** | `localhost:5435` | `postgres` / `postgres` (`expense_db`, `notification_db`) |

### Lokal .NET 10 SDK ile Derleme ve Test

```bash
dotnet build IzometriCase.sln
dotnet test IzometriCase.sln
```

> [!TIP]
> Tüm unit ve HTTP integration testleri EF Core InMemory ve sahte dış bağımlılıklarla çalıştığı için Docker, PostgreSQL, RabbitMQ veya Keycloak ayakta olmadan `dotnet test IzometriCase.sln` komutuyla tek seferde çalıştırılabilir.

---

## 2. Sistem Mimarisi ve Altyapı Topolojisi

Platform **Event-Driven Microservices** ve **Database-per-Service** ilkeleriyle kurgulanmıştır. Servisler birbirinin veritabanına erişmez; asenkron olay akışı **Transactional Outbox + RabbitMQ**, detay zenginleştirme ise **Polly** korumalı iç HTTP API üzerinden yürütülür.

```mermaid
flowchart TB
    Client["Istemci / Swagger UI / Postman"]

    subgraph Docker["Docker Compose Agi"]
        KC["Keycloak 26 OIDC - :8090\nRealm: izometri - RS256 JWKS - Admin REST API"]
        SEQ["Seq 2024.3 - :5341\nMerkezi Serilog Structured Log UI"]

        subgraph ExpSvc["izometri-expense-service - :5001"]
            ExpApi["ExpenseService.Api\nAuth, Users, Expenses, Internal API"]
            OutboxWorker["OutboxProcessorService\n2sn Polling - Batch 20"]
        end

        subgraph NotifSvc["izometri-notification-service - :5002"]
            NotifApi["NotificationService.Api\nNotifications REST API"]
            Consumer["ExpenseEventsConsumerService\nPrefetch 10 - Manual Ack"]
            Polly["ExpenseApiClient\nPolly Retry + Circuit Breaker"]
        end

        subgraph PG["izometri-postgres - PostgreSQL 16 - :5435"]
            ExpDb[("expense_db\ntenants | expense_requests | outbox_messages")]
            NotifDb[("notification_db\nnotifications")]
        end

        subgraph RMQ["izometri-rabbitmq - :5674 / :15674"]
            ExMain{{"Topic Exchange\nizometri.expense.events"}}
            QMain["Queue\nnotification.expense.events"]
            QRetry["Exponential Retry Queues\nretry.1 - 2sn | retry.2 - 4sn"]
            QDlq["Dead-Letter Queue\nnotification.expense.events.dlq"]
        end
    end

    Client -->|"HTTP + Bearer JWT + X-Correlation-Id"| ExpApi
    Client -->|"HTTP + Bearer JWT + X-Correlation-Id"| NotifApi
    Client -.->|"OAuth2 PKCE Login"| KC

    ExpApi -->|"Token Grant & Admin API - Polly v8"| KC
    NotifApi -.->|"JWKS Public Key Dogrulama"| KC
    ExpSvc -.->|"Serilog Structured Logs"| SEQ
    NotifSvc -.->|"Serilog Structured Logs"| SEQ

    ExpApi -->|"EF Core + Global Filters + Outbox"| ExpDb
    OutboxWorker -->|"Pending Outbox Okuma"| ExpDb
    OutboxWorker -->|"AMQP Publish - Persistent"| ExMain

    ExMain -->|"expense.*"| QMain
    QMain -->|"BasicConsume"| Consumer
    Consumer -.->|"1.-2. Hata -> 2sn / 4sn Backoff"| QRetry
    QRetry -.->|"TTL Dolunca Tekrar"| ExMain
    QMain -.->|"3. Hata -> Nack requeue=false"| QDlq

    Consumer -->|"Detay Zenginlestirme"| Polly
    Polly -->|"GET /api/internal/expenses/id"| ExpApi
    Consumer -->|"Idempotent Insert"| NotifDb
    NotifApi -->|"EF Core + Global Filters"| NotifDb
```

### Container ve Altyapı Bileşenleri (`docker-compose.yml`)

| Container | İmaj / Build | Portlar (Host -> Container) | Healthcheck & Başlangıç | Sorumluluk |
| --- | --- | --- | --- | --- |
| `izometri-postgres` | `postgres:16-alpine` | `5435 -> 5432` | `pg_isready -U postgres` | İlk açılışta `expense_db` ve `notification_db` oluşturur (`postgres_data` kalıcı volume). |
| `izometri-rabbitmq` | `rabbitmq:3.13-management-alpine` | `5674 -> 5672` / `15674 -> 15672` | `rabbitmq-diagnostics -q ping` | Ana Topic Exchange, Exponential Backoff retry kuyrukları (`2 sn -> 4 sn`), DLX/DLQ ve yönetim arayüzü. |
| `izometri-keycloak` | `quay.io/keycloak/keycloak:26.0` | `8090 -> 8080` | `/.well-known/openid-configuration` | `izometri-realm.json` ile otomatik import: 3 rol, 2 client, 9 kullanıcı, RS256 JWKS. |
| `izometri-seq` | `datalust/seq:2024.3` | `5341 -> 80` | `seq_data` kalıcı volume | Merkezi **Serilog + Seq** yapılandırılmış log toplama ve sorgulama arayüzü. |
| `izometri-expense-service` | Multi-stage `.NET 10` | `5001 -> 8080` | `postgres`, `rabbitmq`, `keycloak` | Harcama yaşam döngüsü, onay/red, Outbox worker ve Keycloak login/Admin API proxy. |
| `izometri-notification-service` | Multi-stage `.NET 10` | `5002 -> 8080` | `postgres`, `rabbitmq`, `keycloak`, `expense-service` | RabbitMQ tüketimi, Polly HTTP detay zenginleştirme ve bildirim API'si. |

---

## 3. Seed Data — Tenant'lar, Kullanıcılar ve Rol Matrisi

İlk açılışta `Keycloak` (`--import-realm`) tüm kullanıcıları ve rolleri; `ExpenseDbSeeder` ise `tenants` ve örnek `expense_requests` kayıtlarını idempotent olarak oluşturur.

### Tenant'lar

| Tenant Kodu | Tenant ID (`tenant_id`) | Şirket Adı | Başlangıç Harcama Kayıtları |
| --- | --- | --- | --- |
| **`ACME`** | `11111111-1111-1111-1111-111111111111` | Acme Teknoloji A.Ş. | `2.500 TRY` (`PendingHr`), `8.500 TRY` (`PendingHr`), `1.200 TRY` (`Draft`) |
| **`BETA`** | `22222222-2222-2222-2222-222222222222` | Beta Lojistik A.Ş. | `200 EUR` = `7.600 TRY` (`PendingHr` — izolasyon testi) |

### Hazır Test Kullanıcıları (Ortak Şifre: `Password123!`)

| Tenant | E-Posta | Keycloak `sub` (UserId) | Roller | Kullanım Senaryosu |
| --- | --- | --- | --- | --- |
| `ACME` | `admin@acme.com` | `33333333-3333-3333-3333-333333333301` | `Admin` | Kullanıcı/rol yönetimi, tüm ACME harcamaları, `>5.000 TRY` 2. onay |
| `ACME` | `hr@acme.com` | `33333333-3333-3333-3333-333333333302` | `HR` | Tüm ACME harcamalarını görme, `<=5.000 TRY` tek onay, `>5.000 TRY` 1. onay |
| `ACME` | `personel@acme.com` | `33333333-3333-3333-3333-333333333303` | `Personel` | Yalnız kendi harcamalarını oluşturma ve görüntüleme |
| `ACME` | `hr.admin@acme.com` | `33333333-3333-3333-3333-333333333304` | `HR`, `Admin` | Çoklu rol (`BR-2`) ile iki aşamalı onayı sırayla tamamlama |
| `ACME` | `ortak@izometri.com` | `33333333-3333-3333-3333-333333333305` | `Personel` | Tenant bazlı e-posta tekilliği testi (`ACME`) |
| `BETA` | `admin@beta.com` | `44444444-4444-4444-4444-444444444401` | `Admin` | Cross-tenant izolasyon testi (ACME verilerini göremez) |
| `BETA` | `hr@beta.com` | `44444444-4444-4444-4444-444444444402` | `HR` | BETA İK onay yetkilisi |
| `BETA` | `personel@beta.com` | `44444444-4444-4444-4444-444444444403` | `Personel` | BETA çalışanı |
| `BETA` | `ortak@izometri.com` | `44444444-4444-4444-4444-444444444404` | `Personel` | Aynı e-posta adresinin farklı tenant'ta kullanımı (`BETA`) |

### Rol Bazlı Yetki Matrisi (`BR-2`, `BR-3`, `BR-4`, `BR-6`)

| İşlem | `Admin` | `HR` | `Personel` | Politika / Kural |
| --- | :---: | :---: | :---: | --- |
| Kullanıcı & Rol Yönetimi (`/api/users`) | Evet | Hayır | Hayır | `AdminOnly` (Keycloak Admin API) |
| Harcama Oluşturma / Taslak Düzenleme / Gönderme | Evet | **Hayır (403)** | Evet | `PersonelOrAdmin` (düzenleme/gönderme yalnız sahibi) |
| Harcama Listeleme & Detay (`GET /api/expenses`) | Tüm Tenant | Tüm Tenant | Yalnız Kendi | `AuthenticatedUser` + Handler kapsam filtresi |
| Onaylama / Reddetme — `PendingHr` Aşaması | Hayır (403) | **Evet** | Hayır (403) | `HrOrAdmin` + Domain aşama kuralı |
| Onaylama / Reddetme — `PendingAdmin` (`>5.000 TRY`) | **Evet** | Hayır (403) | Hayır (403) | `HrOrAdmin` + Domain aşama kuralı |
| Harcama Silme (`DELETE /api/expenses/{id}`) | Her Kayıt | Hayır (403) | Kendi `Draft` | `PersonelOrAdmin` + Soft Delete |
| Bildirimleri Görme / Silme | Tüm Tenant | `HR` Bildirimleri | Kendi Bildirimleri | `EnsureCanAccess` (başka personele `403`) |

---

## 4. Clean / Onion Architecture ve Çözüm Yapısı

Bağımlılık yönü her zaman dış katmandan iç katmana (`Domain`) doğrudur. `Domain` katmanı EF Core, ASP.NET Core veya RabbitMQ'ya bağımlı değildir.

```mermaid
flowchart TB
    subgraph Service["Mikroservis Katmanlari - ExpenseService & NotificationService"]
        Api["*.Api - Presentation & Host\nProgram.cs | Endpoints/* | appsettings | Dockerfile"]
        Inf["*.Infrastructure\nDbContext | EF Config | Repositories | Migrations\nOutbox | RabbitMQ | Keycloak | Polly HTTP"]
        App["*.Application\nVertical Slices | Commands & Queries\nMediatR Handlers | FluentValidation"]
        Dom["*.Domain\nAggregates | ValueObjects | Enums\nDomain Events | Repository Contracts"]
    end

    subgraph Blocks["BuildingBlocks - Paylasilan Cekirdek"]
        BBI["BuildingBlocks.Infrastructure\nBaseDbContext | Interceptors | Middlewares\nSerilog + Seq | RabbitMQ | Keycloak OIDC & Swagger"]
        BBA["BuildingBlocks.Application\nLogging & Validation Behaviors | ResultExtensions\nIEndpoint | PagedResult | SecurityConstants"]
        BBC["BuildingBlocks.Contracts\nIntegration Events | InternalExpenseDetailDto\nRabbitMqConstants"]
        BBD["BuildingBlocks.Domain\nEntity | AggregateRoot | ValueObject\nResult / Error | IGenericRepository | IUnitOfWork"]
    end

    Api --> Inf
    Api --> App
    Inf --> App
    Inf --> BBI
    App --> Dom
    App --> BBA
    App --> BBC
    Dom --> BBD
    BBI --> BBA
    BBI --> BBC
    BBA --> BBD
```

### Dizin Haritası

```text
ExpenseMicroserviceSolution/
├── docker/
│   ├── keycloak/izometri-realm.json          # Keycloak 26 realm, roller, client'lar ve 9 seed kullanıcı
│   └── postgres-init/init-databases.sql      # expense_db ve notification_db başlangıç scripti
├── src/
│   ├── BuildingBlocks/
│   │   ├── BuildingBlocks.Domain/            # Entity, AggregateRoot, ValueObject, Result/Error, IGenericRepository, IUnitOfWork
│   │   ├── BuildingBlocks.Application/       # LoggingBehavior, ValidationBehavior, ToHttpResult, IEndpoint, PagedResult, Policies
│   │   ├── BuildingBlocks.Contracts/         # ExpenseCreated/Approved/RejectedIntegrationEvent, InternalExpenseDetailDto, Constants
│   │   └── BuildingBlocks.Infrastructure/    # BaseDbContext (Global Filters), Interceptors, Middlewares, Serilog+Seq, RabbitMQ, Keycloak OIDC
│   └── Services/
│       ├── ExpenseService/
│       │   ├── ExpenseService.Domain/        # Tenant, ExpenseRequest, Money, EmailAddress, ExpenseDescription, RejectionReason, Events
│       │   ├── ExpenseService.Application/   # Features/{Auth, Users, Expenses}/* (CQRS Commands, Queries, Validators, Handlers)
│       │   ├── ExpenseService.Infrastructure/# ExpenseDbContext, Migrations, Repositories, Outbox, Keycloak+Polly, Seed
│       │   └── ExpenseService.Api/           # Program.cs, Endpoints/{Auth,User,Expense,InternalExpense}Endpoints.cs, Swagger, Dockerfile
│       └── NotificationService/
│           ├── NotificationService.Domain/         # Notification Aggregate, Enums, INotificationRepository
│           ├── NotificationService.Application/    # Features/Events/ProcessExpenseEvents, Features/Notifications/ManageNotifications
│           ├── NotificationService.Infrastructure/ # NotificationDbContext, Migrations, RabbitMQ Exponential Retry/DLQ, ExpenseApiClient
│           └── NotificationService.Api/            # Program.cs, Endpoints/NotificationEndpoints.cs, Swagger, Dockerfile
└── tests/
    ├── ExpenseService.UnitTests/             # 86 birim testi (Domain, Result, Handlers, Multi-Tenancy, Soft Delete, Concurrency, Outbox, OIDC, Logging)
    ├── NotificationService.UnitTests/        # 27 birim testi (Event Handlers, Idempotency, Fallback, Exponential Retry/DLQ, Isolation)
    ├── ExpenseService.IntegrationTests/      # 14 HTTP entegrasyon testi (WebApplicationFactory<Program>)
    └── NotificationService.IntegrationTests/ # 4 HTTP entegrasyon testi (WebApplicationFactory<Program>)
```

---

## 5. Tasarım Desenleri ve İş Akışları

### 5.1 CQRS, MediatR Pipeline ve Result Pattern

Her özellik `*.Application/Features/<Modül>/<Özellik>/` altında **CQRS** dilimi (`Command/Query` + `Validator` + `Handler`), HTTP uç noktaları ise `*.Api/Endpoints/` altında (`IEndpoint`) düzenlenir. Beklenen iş/validasyon hataları için exception fırlatılmaz; tüm handler'lar `Result` / `Result<T>` döner ve `result.ToHttpResult(httpContext, ...)` ile standart **RFC 7807 `ProblemDetails`** yanıtına çevrilir.

```mermaid
flowchart LR
    Req["HTTP Istegi"] --> Corr["CorrelationIdMiddleware\nLogContext: CorrelationId"]
    Corr --> ReqLog["Serilog Request Logging\nStatusCode, Elapsed -> Seq"]
    ReqLog --> Ex["GlobalExceptionMiddleware\n4xx Warning | 5xx Error"]
    Ex --> Auth["Keycloak RS256 AuthN\n+ LogContextEnrichment"]
    Auth --> AuthZ["Policy AuthZ\n+ Minimal API Endpoint"]
    AuthZ --> Log["1. LoggingBehavior\nCommand/Query + ElapsedMs"]
    Log --> Val["2. ValidationBehavior\nFluentValidation"]
    Val -->|"Gecersiz"| Err400["Result.Failure\nError.Validation -> 400"]
    Val -->|"Gecerli"| Hnd["3. Command / Query Handler\nDomain + Structured Logs"]
    Hnd --> Map["result.ToHttpResult\n200/201/204 veya ProblemDetails"]
```

| `ErrorType` / Durum | HTTP Kodu | `ProblemDetails.title` | Kullanım Örneği |
| --- | :---: | --- | --- |
| `ErrorType.Validation` | `400` | `Validation Error` | FluentValidation alan bazlı `errors` sözlüğü |
| `ErrorType.Failure` | `400` | `Domain Rule Violation` | Geçersiz durum geçişi, kendi hesabını silme |
| `BadHttpRequestException` / `JsonException` | `400` | `Bad Request` | Bozuk JSON gövdesi (`ThrowOnBadRequest = true`) |
| `ErrorType.Unauthorized` | `401` | `Unauthorized` | Eksik/geçersiz JWT veya hatalı login bilgisi |
| `ErrorType.Forbidden` | `403` | `Forbidden` | Rol veya sahiplik yetkisi yetersiz |
| `ErrorType.NotFound` | `404` | `Not Found` | Kayıt yok, soft-deleted veya farklı tenant'ta |
| `ErrorType.Conflict` / `DbUpdateConcurrencyException` | `409` | `Conflict` | Aynı tenant içinde çakışan e-posta veya eşzamanlı güncelleme çakışması (`xmin` optimistic concurrency) |
| Login Rate Limit (`SlidingWindow`) | `429` | `Too Many Requests` | `POST /api/auth/login` IP başına limit aşımı (`Retry-After` + `rate_limit_exceeded`) |

---

### 5.2 Sıralı Harcama Onay İş Akışı (State Machine)

`ConfigurableCurrencyConverter`, harcamayı `AmountInTry` tutarına çevirir (`USD = 35.0`, `EUR = 38.0`). Çift onay eşiği **`5.000 TRY`** (`ExpenseRequest.DualApprovalThresholdTry`) olarak domain katmanında zorunlu kılınır.

```mermaid
stateDiagram-v2
    state Pending {
        PendingHr : Status = Pending / Stage = PendingHr
        PendingAdmin : Status = Pending / Stage = PendingAdmin
        PendingHr --> PendingAdmin : HR Onayi (AmountInTry > 5.000 TRY)
    }

    [*] --> Draft : POST /api/expenses (saveAsDraft = true)
    [*] --> PendingHr : POST /api/expenses (saveAsDraft = false) [expense.created]

    Draft --> Draft : PUT /api/expenses/id (Yalniz sahibi)
    Draft --> PendingHr : POST /api/expenses/id/submit [expense.created]

    PendingHr --> Approved : HR Onayi (AmountInTry <= 5.000 TRY) [expense.approved]
    PendingAdmin --> Approved : Admin Onayi [expense.approved]

    PendingHr --> Rejected : HR Reddi (min 10 karakter) [expense.rejected]
    PendingAdmin --> Rejected : Admin Reddi (min 10 karakter) [expense.rejected]

    Approved --> [*]
    Rejected --> [*]
```

---

### 5.3 Multi-Tenancy, Soft Delete ve Güvenlik

- **Fail-Closed Multi-Tenancy (`BaseDbContext`):** `ITenantEntity` uygulayan tüm entity'ler (`ExpenseRequest`, `Notification`) otomatik olarak `e.TenantId == CurrentTenantId` filtresine tabidir. `CurrentTenantId => tenantContext.TenantId ?? Guid.Empty` olduğundan tenant bağlamı eksikse hiçbir kayıt dönmez.
- **Soft Delete & Audit Trail (`AuditAndSoftDeleteInterceptor`):** Tüm entity'ler `ISoftDeletable` + `IAuditableEntity` uygular. Yanlışlıkla `Remove()` çağrılsa bile interceptor bunu `IsDeleted = true`, `DeletedAt`, `DeletedBy` alanlarıyla soft delete'e dönüştürür; `!e.IsDeleted` global filtresi silinmiş kayıtları gizler. Kullanıcı silme (`DELETE /api/users/{id}`) ise Keycloak'ta `enabled = false` + `deleted_at`/`deleted_by` attribute'u ile pasife alır.
- **Temiz OIDC JWT & Keycloak Kimlik Yönetimi:**
  - `ValidIssuers` hem container içi (`http://keycloak:8080/realms/izometri`) hem tarayıcı (`http://localhost:8090/realms/izometri`) issuer'larını kabul eder.
  - Token'da mükerrer `user_id` veya kök `roles` claim'i üretilmez; kullanıcı kimliği standart **`sub`**, roller ise standart **`realm_access.roles`** alanından yalnızca statik uygulama rolleri (`Admin`, `HR`, `Personel`) filtrelenerek `ClaimTypes.Role` olarak map edilir.
  - Tenant bazlı e-posta tekilliği Keycloak'ta `duplicateEmailsAllowed: true` ve `{tenantCode}:{email}` kullanıcı adı formatı (örn. `acme:ortak@izometri.com`, `beta:ortak@izometri.com`) ile sağlanır.
  - `KeycloakIdentityProviderService`, **Polly v8** (`AttemptTimeout = 5 sn`, `TotalRequestTimeout = 12 sn`, `MaxRetryAttempts = 2` Exponential+Jitter, `POST /users` hariç idempotent-safe retry ve Circuit Breaker) ile korunur.

---

### 5.4 Merkezi Structured Logging (Serilog + Seq)

Her iki mikroservis, `BuildingBlocks.Infrastructure.Logging.SerilogExtensions` üzerinden tüm logları yapılandırılmış JSON alanlarıyla hem konsola hem de merkezi **Seq** sunucusuna (`http://localhost:5341`) gönderir:

- **Otomatik `LogContext` Zenginleştirmesi:**
  - `CorrelationIdMiddleware` -> `CorrelationId`, `RequestMethod`, `RequestPath`
  - `LogContextEnrichmentMiddleware` (`UseAuthentication()` sonrası) -> `TenantId`, `UserId`, `UserEmail`, `UserRoles`
  - `OutboxProcessorService` & `ExpenseEventsConsumerService` -> Asenkron arka plan loglarında da aynı `CorrelationId` ve `TenantId` taşınır.
- **Katman Bazlı Yapılandırılmış Loglar:**
  - **HTTP Özeti (`UseStructuredRequestLogging`):** `StatusCode`, `Elapsed`, `EndpointName`, `ClientIp` (`5xx -> Error`, `4xx -> Warning`, `/health -> Debug`).
  - **CQRS Pipeline (`LoggingBehavior`):** `RequestKind` (`Command`/`Query`), `RequestName`, `ElapsedMs`, başarısız `Result` dönüşlerinde `ErrorType` / `ErrorCode` (`LogWarning`).
  - **Command & Query Handler'ları:** Tüm harcama, onay/red, kullanıcı, login ve bildirim handler'larında standart `ILogger<THandler>` ile iş olayı logları (`ExpenseId`, `AmountInTry`, `ApprovalStage`, `TotalCount` vb.; şifre gibi hassas alanlar loglanmaz).
  - **Merkezi İstisna Logları (`GlobalExceptionMiddleware`):** `ExceptionType`, `StatusCode`, `ErrorTitle`, `RequestMethod`, `RequestPath`, `QueryString`, `ClientIp` (`5xx -> Error`, `4xx -> Warning`).
- **Örnek Seq Filtreleri (`http://localhost:5341`):**
  - `CorrelationId = '<id>'` — İki mikroservis + Outbox + RabbitMQ boyunca tek bir isteği uçtan uca izleme
  - `Service = 'ExpenseService' and RequestKind = 'Command'` — Yalnızca yazma komutlarını filtreleme
  - `@Level in ['Warning', 'Error']` — Hata, validasyon ve yetki ihlallerini inceleme

---

## 6. Transactional Outbox, RabbitMQ ve Retry / DLQ Topolojisi

Veritabanı kaydı ve RabbitMQ mesaj yayını ayrı adımlarda yapıldığında oluşan **Dual-Write** riskini önlemek için domain event'ler (`ExpenseCreated`, `ExpenseApproved`, `ExpenseRejected`) `OutboxDomainEventsInterceptor` tarafından **aynı PostgreSQL ACID transaction'ı içinde** `outbox_messages` tablosuna yazılır.

### 6.1 Uçtan Uca Olay Yaşam Döngüsü

```mermaid
sequenceDiagram
    autonumber
    participant Client as Istemci
    participant ExpApi as ExpenseService API
    participant OutboxInt as OutboxInterceptor
    participant ExpDb as PostgreSQL - expense_db
    participant Worker as OutboxProcessorService
    participant RMQ as RabbitMQ - Topic + Retry + DLQ
    participant Consumer as ExpenseEventsConsumer
    participant Polly as ExpenseApiClient - Polly
    participant NotifDb as PostgreSQL - notification_db

    Client->>ExpApi: POST /api/expenses (veya submit / approve / reject)
    ExpApi->>ExpDb: unitOfWork.SaveChangesAsync()
    Note over OutboxInt,ExpDb: Atomik ACID Transaction: ExpenseRequest + OutboxMessage
    OutboxInt->>ExpDb: outbox_messages INSERT (ProcessedOnUtc = NULL)
    ExpDb-->>ExpApi: Commit Basarili
    ExpApi-->>Client: 201 Created / 200 OK

    loop Her 2 saniyede bir - Batch 20, MaxRetries 5
        Worker->>ExpDb: Bekleyen Outbox kayitlarini oku
        Worker->>RMQ: BasicPublish (Persistent + X-Correlation-Id)
        alt Yayin Basarili
            Worker->>ExpDb: ProcessedOnUtc = UtcNow
        else Yayin Hatasi
            Worker->>ExpDb: RetryCount++ ve LastError guncelle
        end
    end

    RMQ->>Consumer: Deliver (notification.expense.events, Manual Ack)
    Consumer->>NotifDb: ExistsBySourceEventIdAsync(EventId)
    alt Duplicate Event
        Consumer-->>RMQ: BasicAck (Idempotent atlandi)
    else Yeni Event
        Consumer->>Polly: GET /api/internal/expenses/id
        Polly->>ExpApi: X-Internal-Api-Key + X-Tenant-Id + X-Correlation-Id
        alt HTTP 200 OK
            ExpApi-->>Polly: InternalExpenseDetailDto
        else Servis Erisilemez / Timeout
            Polly-->>Consumer: null (Graceful Degradation: Event payload kullanilir)
        end
        Consumer->>NotifDb: Notification INSERT (Status = Sent / Failed)
        alt Isleme Basarili
            Consumer-->>RMQ: BasicAck
        else Hata - Deneme 1 veya 2
            Consumer->>RMQ: Backoff Headers Exchange (retry.1: 2sn / retry.2: 4sn) + BasicAck
        else Hata - 3. Deneme de Basarisiz
            Consumer-->>RMQ: BasicNack (requeue = false) -> Dead-Letter Queue
        end
    end
```

---

### 6.2 RabbitMQ Exchange, Exponential Backoff Retry ve Dead-Letter Queue

Tek kuyrukta mesaj bazlı TTL yerine **Head-of-Line Blocking** riskini sıfırlayan ve orijinal routing key'i (`expense.created`/`approved`/`rejected`) bozmadan koruyan **Headers Exchange + kademeli TTL kuyrukları** mimarisi kullanılır (`delay = min(maxDelay, baseDelay * 2^(retry - 1))`).

```mermaid
flowchart LR
    Pub["OutboxProcessorService\nExpenseService"] -->|"expense.created\nexpense.approved\nexpense.rejected"| ExMain{{"Topic Exchange\nizometri.expense.events"}}

    ExMain -->|"Binding: expense.*"| QMain["Ana Kuyruk\nnotification.expense.events\nDLX -> izometri.expense.events.dlx"]
    QMain -->|"Manual Ack\nprefetch = 10"| Cons["ExpenseEventsConsumerService\nNotificationService"]

    Cons -->|"Basarili"| Ack["BasicAck\nMesaj Tamamlandi"]
    Cons -->|"1.-2. Hata\nx-retry-tier: 1 / 2"| ExRetry{{"Headers Exchange\nizometri.expense.events.retry.backoff"}}

    ExRetry -->|"x-retry-tier = 1"| QRetry1["Retry Tier 1\nnotification.expense.events.retry.1\nx-message-ttl: 2000ms - 2sn"]
    ExRetry -->|"x-retry-tier = 2"| QRetry2["Retry Tier 2\nnotification.expense.events.retry.2\nx-message-ttl: 4000ms - 4sn"]

    QRetry1 -->|"2sn Sonra Dead-Letter\nOrijinal Routing Key ile"| ExMain
    QRetry2 -->|"4sn Sonra Dead-Letter\nOrijinal Routing Key ile"| ExMain

    Cons -->|"3. Hata - Poison Message\nBasicNack requeue=false"| ExDlx{{"Direct Exchange - DLX\nizometri.expense.events.dlx"}}
    ExDlx -->|"notification.expense.events.dlq"| QDlq["Dead-Letter Queue\nnotification.expense.events.dlq\nManuel Inceleme / Replay"]
```

| Bileşen | Adı | Özellikler |
| --- | --- | --- |
| **Ana Exchange** | `izometri.expense.events` | `Topic`, `durable: true`, `autoDelete: false` |
| **Ana Queue** | `notification.expense.events` | `durable: true`, `x-dead-letter-exchange: izometri.expense.events.dlx` |
| **Backoff Retry Exchange** | `izometri.expense.events.retry.backoff` | `Headers`, `durable: true`; `x-retry-tier` header'ına göre kademeli kuyruğa yönlendirir, orijinal routing key'i korur |
| **Kademeli Retry Kuyrukları** | `notification.expense.events.retry.1` (`2 sn`)<br/>`notification.expense.events.retry.2` (`4 sn`) | `min(60.000ms, 2.000ms * 2^(n-1))`; Head-of-Line blocking yoktur; TTL bitince ana exchange'e döner (`RabbitMq:ConsumerMaxRetryAttempts` / `ConsumerBaseRetryDelayMs` / `ConsumerMaxRetryDelayMs` ile yapılandırılabilir) |
| **DLX & DLQ** | `izometri.expense.events.dlx` / `notification.expense.events.dlq` | `Direct`, `durable: true`; 3 deneme tükendiğinde `BasicNack(requeue: false)` ile buraya yönlenir |
| **AMQP Header'ları** | `X-Correlation-Id`, `X-Tenant-Id`, `x-retry-count`, `x-retry-tier`, `x-last-error` | Uçtan uca izleme, tenant bağlamı, kademeli backoff ve hata takibi |

---

### 6.3 Event Kontratları, Idempotency ve Polly Zenginleştirme

| Integration Event | Routing Key | Tetiklenme Anı | Hedef Alıcı & Kanal |
| --- | --- | --- | --- |
| `ExpenseCreatedIntegrationEvent` | `expense.created` | Harcama onaya gönderildiğinde (`Submit` / `saveAsDraft: false`) | Tenant'taki `HR` rolü (`Channel: InApp`, `RecipientRole: "HR"`) |
| `ExpenseApprovedIntegrationEvent` | `expense.approved` | Nihai onay tamamlandığında (`<=5.000 TRY` HR; `>5.000 TRY` Admin) | Talebi açan Personel (`Channel: Email`, `RecipientUserId`) |
| `ExpenseRejectedIntegrationEvent` | `expense.rejected` | HR veya Admin tarafından reddedildiğinde | Talebi açan Personel (`Channel: Email`, `RecipientUserId`) |

- **Çift Katmanlı Idempotency:** Uygulama seviyesinde `ExistsBySourceEventIdAsync(evt.EventId)` + veritabanı seviyesinde `(TenantId, SourceEventId) WHERE "IsDeleted" = false` partial unique index.
- **Polly Standard Resilience & Graceful Degradation:** `ExpenseApiClient`, `AddStandardResilienceHandler()` (Retry + Circuit Breaker + 15 sn Timeout) kullanır. `ExpenseService` geçici olarak erişilemezse hata yutulup uyarı loglanır ve event payload'ı ile bildirim kesintisiz oluşturulur.

---

## 7. Veritabanı Şeması (Database-per-Service)

```mermaid
erDiagram
    TENANTS ||--o{ EXPENSE_REQUESTS : "TenantId izolasyonu"
    TENANTS ||--o{ OUTBOX_MESSAGES : "TenantId"

    TENANTS {
        uuid Id PK
        varchar Name
        varchar Code UK
        boolean IsActive
        boolean IsDeleted
        timestamp CreatedAt
    }

    EXPENSE_REQUESTS {
        uuid Id PK
        uuid TenantId
        uuid RequestedByUserId "Keycloak sub"
        varchar RequestedByFullName
        varchar RequestedByEmail
        varchar Category
        numeric Amount
        varchar Currency
        numeric AmountInTry
        varchar Description
        varchar Status
        varchar ApprovalStage
        uuid HrApprovedBy
        uuid AdminApprovedBy
        uuid RejectedBy
        varchar RejectionReason
        boolean IsDeleted
    }

    OUTBOX_MESSAGES {
        uuid Id PK
        uuid TenantId
        varchar EventType
        varchar RoutingKey
        text Payload
        varchar CorrelationId
        timestamp OccurredOnUtc
        timestamp ProcessedOnUtc
        int RetryCount
        text LastError
    }

    NOTIFICATIONS {
        uuid Id PK
        uuid TenantId
        uuid SourceEventId UK
        uuid ExpenseId
        uuid RecipientUserId "Keycloak sub"
        varchar RecipientRole
        varchar RecipientEmail
        varchar Type
        varchar Channel
        varchar Status
        varchar Title
        varchar Message
        text EnrichedMetadataJson
        boolean IsDeleted
    }
```

### İndeks ve Kısıt Özeti

| Veritabanı | Tablo | Önemli İndeksler ve Kurallar |
| --- | --- | --- |
| **`expense_db`** | `tenants` | `UNIQUE (Code) WHERE "IsDeleted" = false` |
| **`expense_db`** | `expense_requests` | `INDEX (TenantId, Status, Category, CreatedAt)`, `INDEX (TenantId, RequestedByUserId)`, `xmin` optimistic concurrency token, `RequestedByFullName/Email` snapshot kolonları |
| **`expense_db`** | `outbox_messages` | `INDEX (ProcessedOnUtc, OccurredOnUtc)` (FIFO polling) |
| **`notification_db`** | `notifications` | `UNIQUE (TenantId, SourceEventId) WHERE "IsDeleted" = false` (Idempotency), `INDEX (TenantId, RecipientUserId, CreatedAt)`, `INDEX (TenantId, RecipientRole, CreatedAt)` |

> [!IMPORTANT]
> Kullanıcı ve rol tabloları `20261210114956_RemoveLocalUsersAndRoles` migration'ı ile veritabanından kaldırılmıştır; kimlik verisinin tek kaynağı **Keycloak `izometri` realm'ı**dır.

---

## 8. API Endpoint Referansı

### Ortak Kurallar
- **Enum Serileştirme (`JsonStringEnumConverter`):** Tüm enum değerleri metin olarak gönderilir/döner (`Travel|Supplies|Education|Other`, `TRY|USD|EUR`, `Draft|Pending|Approved|Rejected`, `None|PendingHr|PendingAdmin|Completed|Rejected`, `ExpenseCreated|ExpenseApproved|ExpenseRejected`).
- **Header'lar:** `Authorization: Bearer <KEYCLOAK_JWT>`, opsiyonel `X-Correlation-Id` (yoksa otomatik üretilir), internal endpoint için `X-Internal-Api-Key` ve `X-Tenant-Id`.
- **Sayfalama (`PagedResult<T>`):** `pageNumber=1`, `pageSize=10` (maksimum `100`).

### ExpenseService (`http://localhost:5001`)

| # | Metot | Route | Yetki Politikası | Açıklama |
| :-: | :---: | --- | --- | --- |
| 1 | `GET` | `/health` | Anonymous | Servis sağlık durumu |
| 2 | `POST` | `/api/auth/login` | Anonymous | Keycloak RS256 JWT + kullanıcı özeti döner |
| 3 | `GET` | `/api/users` | `AdminOnly` | Tenant'taki aktif kullanıcıları Keycloak Admin API'den listeler |
| 4 | `POST` | `/api/users` | `AdminOnly` | Tenant içinde Keycloak kullanıcısı oluşturur (`409` duplicate) |
| 5 | `PUT` | `/api/users/{id}/roles` | `AdminOnly` | Kullanıcının Keycloak rollerini günceller (çoklu rol) |
| 6 | `DELETE` | `/api/users/{id}` | `AdminOnly` | Kullanıcıyı Keycloak'ta pasife alır (`enabled=false` + audit) |
| 7 | `POST` | `/api/expenses` | `PersonelOrAdmin` | Yeni harcama talebi oluşturur (`saveAsDraft`: `Draft` / `Pending`) |
| 8 | `GET` | `/api/expenses` | `AuthenticatedUser` | Filtreli & sayfalı harcama listesi (`Personel`: kendi, `HR`/`Admin`: tüm tenant) |
| 9 | `GET` | `/api/expenses/{id}` | `AuthenticatedUser` | Tekil harcama detayı (rol & tenant izolasyonlu) |
| 10 | `PUT` | `/api/expenses/{id}` | `PersonelOrAdmin` | `Draft` harcamayı sahibi tarafından günceller |
| 11 | `POST` | `/api/expenses/{id}/submit` | `PersonelOrAdmin` | `Draft` harcamayı onaya gönderir (`expense.created` eventi) |
| 12 | `POST` | `/api/expenses/{id}/approve` | `HrOrAdmin` | Sıralı onay (`<=5.000 TRY` HR; `>5.000 TRY` HR -> Admin) |
| 13 | `POST` | `/api/expenses/{id}/reject` | `HrOrAdmin` | Zorunlu red nedeni (10–500 karakter) ile reddeder (`expense.rejected`) |
| 14 | `DELETE` | `/api/expenses/{id}` | `PersonelOrAdmin` | Soft delete (`Admin`: her kayıt; `Personel`: yalnız kendi `Draft` talebi) |
| 15 | `GET` | `/api/internal/expenses/{id}` | Internal API Key | `NotificationService` için senkron harcama detay zenginleştirme |

### NotificationService (`http://localhost:5002`)

| # | Metot | Route | Yetki Politikası | Açıklama |
| :-: | :---: | --- | --- | --- |
| 16 | `GET` | `/health` | Anonymous | Servis sağlık durumu |
| 17 | `GET` | `/api/notifications` | `AuthenticatedUser` | Erişilebilir bildirimleri `type` filtresiyle sayfalı listeler |
| 18 | `DELETE` | `/api/notifications/{id}` | `AuthenticatedUser` | Bildirimi soft-delete eder (`EnsureCanAccess`) |

<details>
<summary><strong>Örnek Uçtan Uca İstek / Yanıt Gövdeleri (Genişletmek için tıklayın)</strong></summary>

#### 1. Giriş Yap (`POST http://localhost:5001/api/auth/login`)
```json
{
  "tenantCode": "ACME",
  "email": "personel@acme.com",
  "password": "Password123!"
}
```

#### 2. Çift Onay Gerektiren Harcama Oluştur (`POST http://localhost:5001/api/expenses`)
```json
{
  "category": "Education",
  "amount": 6500,
  "currency": "TRY",
  "description": "Cloud Native .NET 10 ve Distributed Systems mimari egitim programi katilim ucreti.",
  "saveAsDraft": false
}
```
> Atomik olarak `outbox_messages` tablosuna `expense.created` eventi yazılır -> RabbitMQ -> `NotificationService` HR için `InApp` bildirim oluşturur.

#### 3. HR Onayı (`hr@acme.com` token) -> `PendingAdmin`
`POST http://localhost:5001/api/expenses/{id}/approve`

#### 4. Admin Onayı (`admin@acme.com` token) -> `Approved` + Personele Bildirim
`POST http://localhost:5001/api/expenses/{id}/approve`

#### 5. Reddetme Örneği (`POST http://localhost:5001/api/expenses/{id}/reject`)
```json
{
  "reason": "Fatura belgesi ve harcama kalem dokumu eksik oldugu icin reddedildi."
}
```

#### 6. Standart Hata Yanıtı (`application/problem+json`)
```json
{
  "title": "Validation Error",
  "status": 400,
  "detail": "Bir veya daha fazla dogrulama hatasi olustu.",
  "instance": "/api/expenses",
  "correlationId": "a1b2c3d4e5f64789a0b1c2d3e4f56789",
  "errors": {
    "Description": ["Aciklama en az 20 karakter olmalidir."]
  }
}
```

</details>

---

## 9. Gereksinim Karşılama Matrisi (BR / TR / TB)

| Kod | Gereksinim | Uygulama Özeti |
| --- | --- | --- |
| **BR-1 / TR-2** | Multi-Tenant İzolasyon | Fail-closed `BaseDbContext` Global Query Filter (`TenantId ?? Guid.Empty`) + JWT `tenant_id` + Keycloak `{tenantCode}:{email}` |
| **BR-2 / TR-4** | Rol Tabanlı Yetkilendirme | Keycloak statik roller (`Admin`, `HR`, `Personel`), çoklu rol desteği, `AdminOnly` / `HrOrAdmin` / `PersonelOrAdmin` / `AuthenticatedUser` |
| **BR-3** | Harcama Talebi | `ExpenseCategory`, `Money` VO (`TRY`/`USD`/`EUR`), `ExpenseDescription` (20–1000 karakter), `Draft -> Pending -> Approved / Rejected` |
| **BR-4** | Sıralı Onay Süreci | `<= 5.000 TRY` HR tek onay; `> 5.000 TRY` HR (`PendingAdmin`) -> Admin; zorunlu `RejectionReason` (10–500 karakter) |
| **BR-5 / TR-7** | Asenkron + Senkron İletişim | RabbitMQ Topic Exchange + Exponential Backoff (`2 sn -> 4 sn`, 3 deneme) + DLX/DLQ + `NotificationService -> ExpenseService` Polly v8 HTTP zenginleştirme ve fallback |
| **BR-6** | Sorgulama & Sayfalama | Personel yalnız kendi kayıtları, HR/Admin tüm tenant; `status`, `category`, `fromDate`, `toDate` filtreleri + `PagedResult<T>` |
| **TR-1 / TR-5** | Mikroservis & Onion Architecture | 2 bağımsız API, Database-per-Service, `Domain -> Application -> Infrastructure -> Api`, `BuildingBlocks`, VSA |
| **TR-3** | Soft Delete & Audit | `AuditAndSoftDeleteInterceptor` (fiziksel silmeyi engeller), `!IsDeleted` Global Query Filter, Keycloak pasife alma + audit attribute |
| **TR-6 / TR-8 / TR-9** | Repo, UoW, Validation, EF Core | `IGenericRepository<T>`, `EfUnitOfWork`, Result-aware `ValidationBehavior`, EF Core 10 + Npgsql Code-First Migrations |
| **TR-10 / TB-2** | Keycloak OAuth 2.0 / OIDC | Keycloak 26 RS256 JWKS, standart `sub` + `realm_access.roles`, Swagger OAuth2 PKCE, Polly v8 korumalı Keycloak Admin API |
| **TB-1** | Transactional Outbox | `OutboxDomainEventsInterceptor` (atomik kayıt) + `OutboxProcessorService` (polling + retry) |
| **TB-3 / TB-4 / TB-5 / TB-6** | Test, Docker, Swagger, Logging | **131** Unit + Integration testi, Docker Compose (+ Seq), Swagger JWT, Login Rate Limiting, **Serilog + Seq** merkezi structured logging & uçtan uca `X-Correlation-Id` |

---

## 10. Teknoloji Yığını, Yapılandırma ve Test Mimarisi

### Merkezi Paket Yönetimi (`Directory.Packages.props`)

| Kategori | Paketler | Sürümler |
| --- | --- | --- |
| **CQRS & Validation** | `MediatR` / `FluentValidation` | `12.4.1` / `11.11.0` |
| **ORM & Veritabanı** | `Microsoft.EntityFrameworkCore` / `Npgsql.EntityFrameworkCore.PostgreSQL` | `10.0.3` |
| **Kimlik & API Docs** | `Microsoft.AspNetCore.Authentication.JwtBearer` / `Swashbuckle.AspNetCore` | `10.0.14` / `10.3.1` |
| **Mesajlaşma & Dayanıklılık** | `RabbitMQ.Client` / `Microsoft.Extensions.Http.Resilience` | `7.0.0` / `9.0.0` |
| **Structured Logging** | `Serilog.AspNetCore` / `Serilog.Sinks.Seq` / `Serilog.Enrichers.Environment` | `9.0.0` / `9.0.0` / `3.0.1` |
| **Test** | `xUnit` / `Moq` / `FluentAssertions` / `EF Core InMemory` / `AspNetCore.Mvc.Testing` | `2.9.3` / `4.20.72` / `6.12.0` / `10.0.7` / `10.0.14` |

### Kritik Yapılandırma Anahtarları

| Anahtar Grubu | Örnek / Varsayılan Değer |
| --- | --- |
| `ConnectionStrings:ExpenseDb` / `NotificationDb` | PostgreSQL 16 bağlantı dizeleri (`npgsql.EnableRetryOnFailure(3)`) |
| `Database:AutoMigrateAndSeed` / `AutoMigrate` | `true` (açılışta otomatik migration + idempotent seed) |
| `Keycloak:*` | `Authority`, `PublicAuthority`, `MetadataAddress`, `AdminBaseUrl`, `Realm` (`izometri`), `Audience` / `ClientId` (`expense-platform-api`), `ClientSecret`, `SwaggerClientId` |
| `InternalAuth:ApiKey` | `izometri-internal-service-secret-key-2026` |
| `Services:ExpenseServiceBaseUrl` | Lokal: `http://localhost:5001` / Docker: `http://expense-service:8080` |
| `RabbitMq:*` | `HostName`, `Port`, `UserName`, `Password`, `VirtualHost`, `ConsumerMaxRetryAttempts` (`3`), `ConsumerBaseRetryDelayMs` (`2000`), `ConsumerMaxRetryDelayMs` (`60000`) |
| `Seq:ServerUrl` | Lokal: `http://localhost:5341` / Docker: `http://seq:80` |
| `CurrencyRates:USD` / `EUR` | `35.0` / `38.0` |
| `RateLimiting:Login:*` | `PermitLimit` (`10`), `WindowSeconds` (`60`), `SegmentsPerWindow` (`6`), `QueueLimit` (`0`) |

### Otomatik Test Paketi (`dotnet test IzometriCase.sln` — 131 Test)

| Test Projesi | Tür | Adet | Kapsam |
| --- | --- | :-: | --- |
| `tests/ExpenseService.UnitTests` | Unit | **86** | Result Pattern, `ValidationBehavior`, `LoggingBehavior` & `GlobalExceptionMiddleware` (`409` concurrency dahil) structured logging, Value Object sınır değerleri, `<=5.000` / `>5.000 TRY` ve USD/EUR onay akışı, çoklu rol, CQRS handler'lar, fail-closed Multi-Tenancy, Soft Delete, `xmin` optimistic concurrency, Outbox atomikliği, `KeycloakClaimsMapper` ve idempotent-safe Polly kuralları |
| `tests/NotificationService.UnitTests` | Unit | **27** | Event handler'ları, Exponential Backoff (`2 sn -> 4 sn -> ... -> 60 sn cap`) `ConsumerRetryPolicy`, HTTP zenginleştirme & fallback, `SourceEventId` idempotency, rol/tenant izolasyonu ve soft delete |
| `tests/ExpenseService.IntegrationTests` | Integration | **14** | `WebApplicationFactory<Program>` ile tam HTTP pipeline: `/health`, `X-Correlation-Id`, bozuk JSON (`400`), validasyon, Keycloak-only `/api/auth/login` + Sliding Window Rate Limit (`429`) & `/api/users` CRUD, `PersonelOrAdmin` (`HR -> 403`), onay/red + Outbox, multi-tenant izolasyon, internal API Key |
| `tests/NotificationService.IntegrationTests` | Integration | **4** | `WebApplicationFactory<Program>` ile `/health`, `401`, pagination validasyon (`400`), event işleme + idempotency + fallback, HR/Personel/Admin erişim kuralları (`403`/`404`), `type` filtresi, soft delete |

### AI Agent Harness & Skills
- [AGENTS.md](AGENTS.md): Proje haritası, mimari değişmezler (Multi-Tenancy, Soft Delete, Result Pattern, Outbox, Onion sınırları) ve doğrulama komutları.
- `.agents/skills/`: `architect/SKILL.md`, `vertical-slice/SKILL.md`, `messaging-outbox/SKILL.md`, `tests/SKILL.md`.
