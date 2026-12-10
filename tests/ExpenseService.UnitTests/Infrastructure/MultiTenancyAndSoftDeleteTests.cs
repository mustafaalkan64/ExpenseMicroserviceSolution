using System.Security.Claims;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Infrastructure.Context;
using BuildingBlocks.Infrastructure.Persistence;
using BuildingBlocks.Infrastructure.Security;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.ValueObjects;
using ExpenseService.Infrastructure.Persistence;
using ExpenseService.Infrastructure.Persistence.Interceptors;
using ExpenseService.Infrastructure.Services;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Moq;

namespace ExpenseService.UnitTests.Infrastructure;

public sealed class MultiTenancyAndSoftDeleteTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public Guid? TenantId { get; private set; }
        public void SetTenant(Guid tenantId) => TenantId = tenantId;
        public void Clear() => TenantId = null;
    }

    private static ExpenseDbContext CreateDbContext(
        string dbName,
        ITenantContext tenantContext,
        Guid currentUserId)
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(currentUserId);

        var clock = new SystemDateTimeProvider();
        var correlation = new CorrelationContext();

        var options = new DbContextOptionsBuilder<ExpenseDbContext>()
            .UseInMemoryDatabase(dbName)
            .AddInterceptors(
                new AuditAndSoftDeleteInterceptor(currentUser.Object, clock),
                new OutboxDomainEventsInterceptor(correlation))
            .Options;

        return new ExpenseDbContext(options, tenantContext);
    }

    [Fact]
    public async Task GlobalQueryFilter_ShouldIsolateTenantADataFromTenantB()
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        var tenantContext = new TestTenantContext();
        tenantContext.SetTenant(tenantA);

        await using (var ctx = CreateDbContext(dbName, tenantContext, userA))
        {
            ctx.ExpenseRequests.Add(ExpenseRequest.Create(
                tenantA, userA, ExpenseCategory.Travel, Money.Create(1500m, Currency.TRY), 1500m,
                ExpenseDescription.Create("Tenant A seyahat gideri açıklaması en az 20 karakter.")));
            ctx.ExpenseRequests.Add(ExpenseRequest.Create(
                tenantB, userB, ExpenseCategory.Supplies, Money.Create(2500m, Currency.TRY), 2500m,
                ExpenseDescription.Create("Tenant B malzeme gideri açıklaması en az 20 karakter.")));
            await ctx.SaveChangesAsync();
        }

        // Query as Tenant A
        tenantContext.SetTenant(tenantA);
        await using (var ctxA = CreateDbContext(dbName, tenantContext, userA))
        {
            var expensesA = await ctxA.ExpenseRequests.ToListAsync();
            expensesA.Should().ContainSingle();
            expensesA[0].TenantId.Should().Be(tenantA);
        }

        // Query as Tenant B
        tenantContext.SetTenant(tenantB);
        await using (var ctxB = CreateDbContext(dbName, tenantContext, userB))
        {
            var expensesB = await ctxB.ExpenseRequests.ToListAsync();
            expensesB.Should().ContainSingle();
            expensesB[0].TenantId.Should().Be(tenantB);
        }

        // Fail-closed: when TenantContext is null, zero records should be returned
        tenantContext.Clear();
        await using (var ctxNone = CreateDbContext(dbName, tenantContext, userA))
        {
            var expensesNone = await ctxNone.ExpenseRequests.ToListAsync();
            expensesNone.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task SoftDeleteInterceptor_RemovingEntity_ShouldNeverHardDeleteAndShouldFilterOut()
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        var adminUserId = Guid.NewGuid();

        var tenantContext = new TestTenantContext();
        tenantContext.SetTenant(tenantId);

        var expense = ExpenseRequest.Create(
            tenantId, adminUserId, ExpenseCategory.Other, Money.Create(900m, Currency.TRY), 900m,
            ExpenseDescription.Create("Soft delete testi için oluşturulmuş örnek harcama talebi."));

        await using (var ctx = CreateDbContext(dbName, tenantContext, adminUserId))
        {
            ctx.ExpenseRequests.Add(expense);
            await ctx.SaveChangesAsync();

            // Attempt physical Remove() -> interceptor converts to soft delete
            ctx.ExpenseRequests.Remove(expense);
            await ctx.SaveChangesAsync();
        }

        await using (var verifyCtx = CreateDbContext(dbName, tenantContext, adminUserId))
        {
            // Global query filter hides soft-deleted record
            var activeList = await verifyCtx.ExpenseRequests.ToListAsync();
            activeList.Should().BeEmpty();

            // Record still exists physically with audit trail
            var deletedRecord = await verifyCtx.ExpenseRequests
                .IgnoreQueryFilters()
                .SingleAsync(e => e.Id == expense.Id);

            deletedRecord.IsDeleted.Should().BeTrue();
            deletedRecord.DeletedAt.Should().NotBeNull();
            deletedRecord.DeletedBy.Should().Be(adminUserId);
        }
    }

    [Fact]
    public async Task OutboxInterceptor_SubmittingExpense_ShouldPersistOutboxMessageAtomically()
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var tenantContext = new TestTenantContext();
        tenantContext.SetTenant(tenantId);

        var expense = ExpenseRequest.Create(
            tenantId, userId, ExpenseCategory.Travel, Money.Create(3_200m, Currency.TRY), 3_200m,
            ExpenseDescription.Create("Outbox pattern atomiklik testi için seyahat harcaması."));
        expense.Submit(userId, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        await using (var ctx = CreateDbContext(dbName, tenantContext, userId))
        {
            ctx.ExpenseRequests.Add(expense);
            await ctx.SaveChangesAsync();

            var outbox = await ctx.OutboxMessages.ToListAsync();
            outbox.Should().ContainSingle();
            outbox[0].TenantId.Should().Be(tenantId);
            outbox[0].RoutingKey.Should().Be("expense.created");
            outbox[0].ProcessedOnUtc.Should().BeNull();
        }
    }

    [Fact]
    public void CurrencyConverter_ShouldConvertTryUsdEurAndRespectDualApprovalThreshold()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["CurrencyRates:USD"] = "35.0",
                ["CurrencyRates:EUR"] = "38.0"
            })
            .Build();

        var converter = new ConfigurableCurrencyConverter(config);

        converter.ConvertToTry(Money.Create(5_000m, Currency.TRY)).Should().Be(5_000m);
        converter.ConvertToTry(Money.Create(142m, Currency.USD)).Should().Be(4_970m);
        converter.ConvertToTry(Money.Create(143m, Currency.USD)).Should().Be(5_005m);
        converter.ConvertToTry(Money.Create(200m, Currency.EUR)).Should().Be(7_600m);
    }

    [Fact]
    public void KeycloakClaimsMapper_ShouldMapOnlyStaticRolesFromRealmAccessAndStandardOidcSubject()
    {
        var userId = Guid.NewGuid().ToString();
        var identity = new ClaimsIdentity(
        [
            new Claim(CustomClaimTypes.Subject, userId),
            new Claim("name", "Zeynep Arslan"),
            new Claim("email", "hr.admin@acme.com"),
            new Claim("realm_access", """{"roles":["HR","Admin","default-roles-izometri","offline_access","uma_authorization"]}""")
        ], "Bearer");
        var principal = new ClaimsPrincipal(identity);

        KeycloakClaimsMapper.MapKeycloakClaims(principal);

        principal.FindAll(ClaimTypes.Role).Select(c => c.Value)
            .Should().BeEquivalentTo([StaticRoles.HR, StaticRoles.Admin]);
        principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be(userId);
        principal.FindFirstValue(ClaimTypes.Name).Should().Be("Zeynep Arslan");
        principal.FindFirstValue(ClaimTypes.Email).Should().Be("hr.admin@acme.com");
    }
}
