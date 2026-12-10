using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Infrastructure.Persistence.Seed;

public static class SeedConstants
{
    public static readonly Guid AcmeTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BetaTenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // Deterministic Keycloak user IDs (sub) matching docker/keycloak/izometri-realm.json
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

        // 1. Tenants (users & static roles are managed exclusively in Keycloak)
        var acme = Tenant.Create("Acme Teknoloji A.Ş.", "ACME", SeedConstants.AcmeTenantId);
        var beta = Tenant.Create("Beta Lojistik A.Ş.", "BETA", SeedConstants.BetaTenantId);
        dbContext.Tenants.AddRange(acme, beta);

        // 2. Sample Expenses for ACME
        const string acmePersonelName = "Mehmet Kaya (ACME Personel)";
        const string acmePersonelEmail = "personel@acme.com";

        var acmeExpenseSmall = ExpenseRequest.Create(
            acme.Id,
            SeedConstants.AcmePersonelUserId,
            ExpenseCategory.Travel,
            Money.Create(2_500m, Currency.TRY),
            2_500m,
            ExpenseDescription.Create("Ankara müşteri ziyareti hızlı tren ve şehir içi ulaşım masrafı."),
            requestedByFullName: acmePersonelName,
            requestedByEmail: acmePersonelEmail);
        acmeExpenseSmall.Submit(SeedConstants.AcmePersonelUserId, acmePersonelName, acmePersonelEmail, now);
        acmeExpenseSmall.ClearDomainEvents(); // Seed data does not trigger live RabbitMQ events

        var acmeExpenseLarge = ExpenseRequest.Create(
            acme.Id,
            SeedConstants.AcmePersonelUserId,
            ExpenseCategory.Education,
            Money.Create(8_500m, Currency.TRY),
            8_500m,
            ExpenseDescription.Create("Distributed Systems ve Microservices Architecture ileri düzey eğitim sertifikası."),
            requestedByFullName: acmePersonelName,
            requestedByEmail: acmePersonelEmail);
        acmeExpenseLarge.Submit(SeedConstants.AcmePersonelUserId, acmePersonelName, acmePersonelEmail, now);
        acmeExpenseLarge.ClearDomainEvents();

        var acmeExpenseDraft = ExpenseRequest.Create(
            acme.Id,
            SeedConstants.AcmePersonelUserId,
            ExpenseCategory.Supplies,
            Money.Create(1_200m, Currency.TRY),
            1_200m,
            ExpenseDescription.Create("Ofis ergonomik klavye, fare ve monitör standı ekipman alımı."),
            requestedByFullName: acmePersonelName,
            requestedByEmail: acmePersonelEmail);

        // 3. Sample Expense for BETA (to verify multi-tenant isolation)
        const string betaPersonelName = "Burak Çelik (BETA Personel)";
        const string betaPersonelEmail = "personel@beta.com";

        var betaExpense = ExpenseRequest.Create(
            beta.Id,
            SeedConstants.BetaPersonelUserId,
            ExpenseCategory.Other,
            Money.Create(200m, Currency.EUR),
            7_600m,
            ExpenseDescription.Create("Avrupa lojistik fuarı katılım bileti ve konaklama harcaması."),
            requestedByFullName: betaPersonelName,
            requestedByEmail: betaPersonelEmail);
        betaExpense.Submit(SeedConstants.BetaPersonelUserId, betaPersonelName, betaPersonelEmail, now);
        betaExpense.ClearDomainEvents();

        dbContext.ExpenseRequests.AddRange(acmeExpenseSmall, acmeExpenseLarge, acmeExpenseDraft, betaExpense);

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("ExpenseDb seed data inserted successfully (2 tenants, 4 sample expenses; users/roles managed in Keycloak).");
    }
}
