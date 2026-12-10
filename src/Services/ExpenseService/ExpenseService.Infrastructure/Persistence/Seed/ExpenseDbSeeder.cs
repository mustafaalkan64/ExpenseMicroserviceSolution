using BuildingBlocks.Application.Security;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Infrastructure.Persistence.Seed;

public static class SeedConstants
{
    public static readonly Guid AcmeTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BetaTenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static readonly Guid AdminRoleId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
    public static readonly Guid HrRoleId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2");
    public static readonly Guid PersonelRoleId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3");

    // Deterministic user IDs matching Keycloak izometri-realm.json user_id attributes
    public static readonly Guid AcmeAdminUserId = Guid.Parse("33333333-3333-3333-3333-333333333301");
    public static readonly Guid AcmeHrUserId = Guid.Parse("33333333-3333-3333-3333-333333333302");
    public static readonly Guid AcmePersonelUserId = Guid.Parse("33333333-3333-3333-3333-333333333303");
    public static readonly Guid AcmeHrAdminUserId = Guid.Parse("33333333-3333-3333-3333-333333333304");
    public static readonly Guid AcmeSharedEmailUserId = Guid.Parse("33333333-3333-3333-3333-333333333305");

    public static readonly Guid BetaAdminUserId = Guid.Parse("44444444-4444-4444-4444-444444444401");
    public static readonly Guid BetaHrUserId = Guid.Parse("44444444-4444-4444-4444-444444444402");
    public static readonly Guid BetaPersonelUserId = Guid.Parse("44444444-4444-4444-4444-444444444403");
    public static readonly Guid BetaSharedEmailUserId = Guid.Parse("44444444-4444-4444-4444-444444444404");

    public const string DefaultPassword = "Password123!";
}

public sealed class ExpenseDbSeeder(
    ExpenseDbContext dbContext,
    IPasswordHasher passwordHasher,
    ILogger<ExpenseDbSeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (await dbContext.Tenants.IgnoreQueryFilters().AnyAsync(cancellationToken))
        {
            logger.LogInformation("ExpenseDb already seeded. Skipping.");
            return;
        }

        var now = DateTime.UtcNow;

        // 1. Static Roles (shared across all tenants)
        var adminRole = Role.Create(StaticRoles.Admin, "Tenant yönetici rolü", SeedConstants.AdminRoleId);
        var hrRole = Role.Create(StaticRoles.HR, "İnsan kaynakları onay rolü", SeedConstants.HrRoleId);
        var personelRole = Role.Create(StaticRoles.Personel, "Standart çalışan rolü", SeedConstants.PersonelRoleId);
        dbContext.Roles.AddRange(adminRole, hrRole, personelRole);

        // 2. Tenants
        var acme = Tenant.Create("Acme Teknoloji A.Ş.", "ACME", SeedConstants.AcmeTenantId);
        var beta = Tenant.Create("Beta Lojistik A.Ş.", "BETA", SeedConstants.BetaTenantId);
        dbContext.Tenants.AddRange(acme, beta);

        var hash = passwordHasher.Hash(SeedConstants.DefaultPassword);

        // 3. ACME Users (IDs synced with Keycloak izometri-realm.json)
        var acmeAdmin = User.Create(acme.Id, "Ahmet Yılmaz (ACME Admin)", EmailAddress.Create("admin@acme.com"), hash, [adminRole], SeedConstants.AcmeAdminUserId);
        var acmeHr = User.Create(acme.Id, "Ayşe Demir (ACME HR)", EmailAddress.Create("hr@acme.com"), hash, [hrRole], SeedConstants.AcmeHrUserId);
        var acmePersonel = User.Create(acme.Id, "Mehmet Kaya (ACME Personel)", EmailAddress.Create("personel@acme.com"), hash, [personelRole], SeedConstants.AcmePersonelUserId);
        // Multi-role user (BR-2: a user can have multiple roles)
        var acmeHrAdmin = User.Create(acme.Id, "Zeynep Arslan (ACME HR+Admin)", EmailAddress.Create("hr.admin@acme.com"), hash, [hrRole, adminRole], SeedConstants.AcmeHrAdminUserId);
        // Same email in both ACME & BETA (demonstrates tenant-scoped email uniqueness)
        var acmeSharedEmail = User.Create(acme.Id, "Ortak Kullanıcı (ACME)", EmailAddress.Create("ortak@izometri.com"), hash, [personelRole], SeedConstants.AcmeSharedEmailUserId);

        // 4. BETA Users
        var betaAdmin = User.Create(beta.Id, "Can Öztürk (BETA Admin)", EmailAddress.Create("admin@beta.com"), hash, [adminRole], SeedConstants.BetaAdminUserId);
        var betaHr = User.Create(beta.Id, "Elif Şahin (BETA HR)", EmailAddress.Create("hr@beta.com"), hash, [hrRole], SeedConstants.BetaHrUserId);
        var betaPersonel = User.Create(beta.Id, "Burak Çelik (BETA Personel)", EmailAddress.Create("personel@beta.com"), hash, [personelRole], SeedConstants.BetaPersonelUserId);
        var betaSharedEmail = User.Create(beta.Id, "Ortak Kullanıcı (BETA)", EmailAddress.Create("ortak@izometri.com"), hash, [personelRole], SeedConstants.BetaSharedEmailUserId);

        dbContext.Users.AddRange(
            acmeAdmin, acmeHr, acmePersonel, acmeHrAdmin, acmeSharedEmail,
            betaAdmin, betaHr, betaPersonel, betaSharedEmail);

        // 5. Sample Expenses for ACME
        var acmeExpenseSmall = ExpenseRequest.Create(
            acme.Id,
            acmePersonel.Id,
            ExpenseCategory.Travel,
            Money.Create(2_500m, Currency.TRY),
            2_500m,
            ExpenseDescription.Create("Ankara müşteri ziyareti hızlı tren ve şehir içi ulaşım masrafı."));
        acmeExpenseSmall.Submit(acmePersonel.Id, acmePersonel.FullName, acmePersonel.Email.Value, now);
        acmeExpenseSmall.ClearDomainEvents(); // Seed data does not trigger live RabbitMQ events

        var acmeExpenseLarge = ExpenseRequest.Create(
            acme.Id,
            acmePersonel.Id,
            ExpenseCategory.Education,
            Money.Create(8_500m, Currency.TRY),
            8_500m,
            ExpenseDescription.Create("Distributed Systems ve Microservices Architecture ileri düzey eğitim sertifikası."));
        acmeExpenseLarge.Submit(acmePersonel.Id, acmePersonel.FullName, acmePersonel.Email.Value, now);
        acmeExpenseLarge.ClearDomainEvents();

        var acmeExpenseDraft = ExpenseRequest.Create(
            acme.Id,
            acmePersonel.Id,
            ExpenseCategory.Supplies,
            Money.Create(1_200m, Currency.TRY),
            1_200m,
            ExpenseDescription.Create("Ofis ergonomik klavye, fare ve monitör standı ekipman alımı."));

        // 6. Sample Expense for BETA (to verify multi-tenant isolation)
        var betaExpense = ExpenseRequest.Create(
            beta.Id,
            betaPersonel.Id,
            ExpenseCategory.Other,
            Money.Create(200m, Currency.EUR),
            7_600m,
            ExpenseDescription.Create("Avrupa lojistik fuarı katılım bileti ve konaklama harcaması."));
        betaExpense.Submit(betaPersonel.Id, betaPersonel.FullName, betaPersonel.Email.Value, now);
        betaExpense.ClearDomainEvents();

        dbContext.ExpenseRequests.AddRange(acmeExpenseSmall, acmeExpenseLarge, acmeExpenseDraft, betaExpense);

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("ExpenseDb seed data inserted successfully (2 tenants, 3 roles, 9 users, 4 sample expenses).");
    }
}
