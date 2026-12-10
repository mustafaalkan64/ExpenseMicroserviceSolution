# Kurumsal Harcama Yönetim Sistemi — İzometri Bilişim Case Study (.NET 10)

Multi-Tenant SaaS modelinde, **Clean Architecture**, **Domain-Driven Design (DDD)**, **CQRS (MediatR)** ve **Vertical Slice Architecture (VSA)** prensipleriyle **.NET 10** üzerinde geliştirilmiş mikroservis tabanlı Kurumsal Harcama Yönetim Sistemi.

---

## Sistem Topolojisi

```mermaid
flowchart LR
    Client["Client / Swagger UI"]
    ExpenseApi["ExpenseService.Api (:5001)<br/>Auth, Users, Expenses"]
    NotificationApi["NotificationService.Api (:5002)<br/>Notifications API & Consumer"]
    ExpenseDb[("PostgreSQL<br/>expense_db + Outbox")]
    NotificationDb[("PostgreSQL<br/>notification_db")]
    RabbitMQ{{"RabbitMQ Topic Exchange<br/>izometri.expense.events"}}

    Client -->|JWT Bearer + X-Correlation-Id| ExpenseApi
    Client -->|JWT Bearer + X-Correlation-Id| NotificationApi
    ExpenseApi -->|EF Core + Global Filters + Outbox| ExpenseDb
    ExpenseApi -->|OutboxProcessorService<br/>expense.created / approved / rejected| RabbitMQ
    RabbitMQ -->|notification.expense.events| NotificationApi
    NotificationApi -->|Sync HTTP + Polly Resilience<br/>GET /api/internal/expenses/:id| ExpenseApi
    NotificationApi -->|EF Core + Global Filters| NotificationDb
```

---

## Mimari Tasarım

Proje **Clean Architecture (Onion)** bağımlılık kuralını koruyarak her mikroservisi **DDD + CQRS + Vertical Slice Architecture** kombinasyonuyla yapılandırır:

```text
src/
├── BuildingBlocks/
│   ├── BuildingBlocks.Domain/          # Entity, TenantEntity, AggregateRoot, ValueObject, IGenericRepository, IUnitOfWork
│   ├── BuildingBlocks.Application/     # CQRS Pipeline Behaviors (Validation, Logging), ITenantContext, IEndpoint, PagedResult
│   ├── BuildingBlocks.Contracts/       # RabbitMQ Integration Events & Internal HTTP DTOs
│   └── BuildingBlocks.Infrastructure/  # BaseDbContext (Global Query Filters), AuditAndSoftDeleteInterceptor, CorrelationId & Exception Middleware, JWT & Swagger
└── Services/
    ├── ExpenseService/
    │   ├── ExpenseService.Domain/         # DDD Aggregates (ExpenseRequest, User, Tenant, Role), ValueObjects (Money, EmailAddress, ExpenseDescription, RejectionReason), Domain Events
    │   ├── ExpenseService.Application/    # Vertical Slices (Features/Auth, Features/Users, Features/Expenses)
    │   ├── ExpenseService.Infrastructure/ # EF Core, Outbox Pattern, RabbitMQ Publisher, Migrations, Seed Data, JWT Generator
    │   └── ExpenseService.Api/            # Thin Host, Minimal API Vertical Slice Endpoints, Swagger
    └── NotificationService/
        ├── NotificationService.Domain/         # Notification Aggregate & Contracts
        ├── NotificationService.Application/    # Event Handlers & Notification Query/Command Vertical Slices
        ├── NotificationService.Infrastructure/ # EF Core, Migrations, RabbitMQ Consumer, Polly HTTP Enrichment Client, Mock Sender
        └── NotificationService.Api/            # Thin Host, Minimal API Endpoints, Swagger
tests/
├── ExpenseService.UnitTests/           # xUnit + Moq + FluentAssertions (Domain, CQRS Handlers, Multi-Tenancy, Soft Delete, Outbox)
└── NotificationService.UnitTests/      # xUnit + Moq + FluentAssertions (Event Processing, Idempotency, Isolation, Soft Delete)
```

---

## Karşılanan Gereksinimler Özeti

| Kod | Gereksinim | Uygulama Detayı |
| --- | --- | --- |
| **BR-1 / TR-2** | Multi-Tenant İzolasyon | `ITenantEntity` + `BaseDbContext` dinamik Global Query Filter (fail-closed) + JWT `tenant_id` çözümlemesi + Tenant bazlı `(TenantId, Email)` unique index |
| **BR-2 / TR-4** | Rol Tabanlı Yetkilendirme | Statik roller (`Admin`, `HR`, `Personel`), çoklu rol desteği (`UserRole`), JWT `role` claim'leri ve Endpoint Authorization Policies |
| **BR-3** | Harcama Talebi | Kategori (`Travel`, `Supplies`, `Education`, `Other`), `Money(Amount, Currency)` VO (`TRY`, `USD`, `EUR`), `ExpenseDescription` (min. 20 karakter), `Draft -> Pending -> Approved/Rejected` |
| **BR-4** | Sıralı Onay Süreci | `<= 5.000 TL`: Sadece HR onayı. `> 5.000 TL`: Önce HR (`PendingAdmin`), sonra Admin onayı. Red nedeni zorunlu (min. 10 karakter) |
| **BR-5 / TR-7** | Asenkron + Senkron İletişim | RabbitMQ Topic Exchange (`expense.created`, `expense.approved`, `expense.rejected`) + `NotificationService -> ExpenseService` senkron HTTP detay zenginleştirme (Polly Standard Resilience) |
| **BR-6** | Sorgulama & Sayfalama | Personel yalnızca kendi talepleri, HR/Admin tenant'taki tüm talepler; tarih, statü, kategori filtreleri ve `PagedResult<T>` |
| **TR-3** | Soft Delete | `ISoftDeletable` + `AuditAndSoftDeleteInterceptor` (fiziksel silmeyi otomatik Soft Delete'e çevirir) + Global Query Filter (`!IsDeleted`) |
| **TR-6** | Repository & Unit of Work | `IGenericRepository<T>`, özelleştirilmiş domain repository'leri ve `EfUnitOfWork<TDbContext>` |
| **TB-1** | Outbox Pattern | `OutboxDomainEventsInterceptor` ile DB transaction içinde atomik `OutboxMessage` kaydı + `OutboxProcessorService` background worker |
| **TB-3** | Unit Testing | xUnit + Moq + FluentAssertions + EF InMemory testleri |
| **TB-4 / TB-5 / TB-6** | Docker, Swagger, Correlation ID | `docker-compose.yml`, JWT destekli Swagger UI, `X-Correlation-Id` middleware + RabbitMQ + HTTP propagation |

---

## Çalıştırma Kılavuzu

### 1. Docker Compose ile Çalıştırma (Önerilen)

```bash
docker compose up --build
```

Servis adresleri:
- **Expense Service Swagger:** `http://localhost:5001/swagger`
- **Notification Service Swagger:** `http://localhost:5002/swagger`
- **RabbitMQ Management UI:** `http://localhost:15672` (`guest` / `guest`)
- **PostgreSQL:** `localhost:5432` (`postgres` / `postgres`, veritabanları: `expense_db`, `notification_db`)

Uygulama başlangıcında EF Core migration'ları otomatik uygulanır ve örnek seed verileri yüklenir.

### 2. Lokal .NET 10 SDK ile Derleme ve Test

```bash
dotnet build IzometriCase.sln
dotnet test IzometriCase.sln
```

Ayrı ayrı servisleri çalıştırmak için (PostgreSQL ve RabbitMQ çalışırken):

```bash
dotnet run --project src/Services/ExpenseService/ExpenseService.Api
dotnet run --project src/Services/NotificationService/NotificationService.Api
```

---

## Seed Data — Test Kullanıcıları ve Roller

Tüm test kullanıcılarının ortak şifresi: **`Password123!`**

| Tenant Kodu | E-Posta | Roller | Açıklama |
| --- | --- | --- | --- |
| `ACME` | `admin@acme.com` | `Admin` | ACME tenant yöneticisi (kullanıcı yönetimi + >5.000 TL 2. onay) |
| `ACME` | `hr@acme.com` | `HR` | ACME İK yetkilisi (<=5.000 TL tek onay, >5.000 TL 1. onay) |
| `ACME` | `personel@acme.com` | `Personel` | ACME çalışanı (yalnızca kendi talepleri) |
| `ACME` | `hr.admin@acme.com` | `HR`, `Admin` | Çoklu rol (BR-2) örnek kullanıcısı |
| `ACME` | `ortak@izometri.com` | `Personel` | Tenant bazlı e-posta tekilliği testi (ACME) |
| `BETA` | `admin@beta.com` | `Admin` | BETA tenant yöneticisi (ACME verilerini göremez) |
| `BETA` | `hr@beta.com` | `HR` | BETA İK yetkilisi |
| `BETA` | `personel@beta.com` | `Personel` | BETA çalışanı |
| `BETA` | `ortak@izometri.com` | `Personel` | Tenant bazlı e-posta tekilliği testi (BETA — aynı e-posta!) |

---

## Örnek API Akışı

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
   -> Atomik olarak `OutboxMessages` tablosuna `expense.created` eventi yazılır, RabbitMQ'ya yayınlanır ve `NotificationService` HR için bildirim oluşturur.
3. **HR Onayı (`hr@acme.com` token ile):**
   `POST http://localhost:5001/api/expenses/{id}/approve`
   -> Tutar > 5.000 TRY olduğu için `Status: Pending`, `ApprovalStage: PendingAdmin` olur.
4. **Admin Onayı (`admin@acme.com` token ile):**
   `POST http://localhost:5001/api/expenses/{id}/approve`
   -> `Status: Approved`, `ApprovalStage: Completed` olur ve `expense.approved` eventi ile Personele bildirim gider.
5. **Bildirimleri Sorgula:**
   `GET http://localhost:5002/api/notifications`
