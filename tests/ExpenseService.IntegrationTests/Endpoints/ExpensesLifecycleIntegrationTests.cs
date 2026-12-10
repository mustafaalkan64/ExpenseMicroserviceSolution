using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Common;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Infrastructure.Persistence;
using ExpenseService.Infrastructure.Persistence.Seed;
using ExpenseService.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ExpenseService.IntegrationTests.Endpoints;

public sealed class ExpensesLifecycleIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task CreateExpense_RoleAuthorization_ShouldAllowPersonelAndAdminAndForbidHr()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var hrClient = factory.CreateAcmeHrClient();
        using var adminClient = factory.CreateAcmeAdminClient();
        using var personelClient = factory.CreateAcmePersonelClient();

        var body = new
        {
            category = "Travel",
            amount = 1500m,
            currency = "TRY",
            description = "Entegrasyon yetki testi için oluşturulan seyahat harcaması.",
            saveAsDraft = true
        };

        (await hrClient.PostAsJsonAsync("/api/expenses", body)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await adminClient.PostAsJsonAsync("/api/expenses", body)).StatusCode.Should().Be(HttpStatusCode.Created);
        (await personelClient.PostAsJsonAsync("/api/expenses", body)).StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task ExpenseFlow_Under5000Try_DraftUpdateSubmitHrApprove_ShouldPersistOutboxAtomically()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var personel = factory.CreateAcmePersonelClient();
        using var hr = factory.CreateAcmeHrClient();
        using var admin = factory.CreateAcmeAdminClient();

        // 1. Create Draft -> 0 outbox messages
        var createRes = await personel.PostAsJsonAsync("/api/expenses", new
        {
            category = "Supplies",
            amount = 1800m,
            currency = "TRY",
            description = "Ofis malzemeleri ve ergonomi ekipmanı taslak harcama talebi.",
            saveAsDraft = true
        });
        createRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var draft = await createRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        draft!.Status.Should().Be("Draft");

        // 2. Update Draft
        var updateRes = await personel.PutAsJsonAsync($"/api/expenses/{draft.Id}", new
        {
            category = "Travel",
            amount = 4500m,
            currency = "TRY",
            description = "Güncellenmiş İstanbul-Ankara seyahat ve konaklama harcama talebi."
        });
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await updateRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        updated!.AmountInTry.Should().Be(4500m);
        updated.RequiresAdminApproval.Should().BeFalse();

        // 3. Submit Draft -> PendingHr + Outbox expense.created
        var submitRes = await personel.PostAsync($"/api/expenses/{draft.Id}/submit", null);
        submitRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var submitted = await submitRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        submitted!.Status.Should().Be("Pending");
        submitted.ApprovalStage.Should().Be("PendingHr");

        // 4. Admin blocked on <= 5.000 TRY
        (await admin.PostAsync($"/api/expenses/{draft.Id}/approve", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 5. HR approves -> Approved + Outbox expense.approved
        var approveRes = await hr.PostAsync($"/api/expenses/{draft.Id}/approve", null);
        approveRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var approved = await approveRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        approved!.Status.Should().Be("Approved");
        approved.ApprovalStage.Should().Be("Completed");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();
        var outboxKeys = await db.OutboxMessages
            .OrderBy(o => o.OccurredOnUtc)
            .Select(o => o.RoutingKey)
            .ToListAsync();
        outboxKeys.Should().ContainInOrder(
            RabbitMqConstants.ExpenseCreatedRoutingKey,
            RabbitMqConstants.ExpenseApprovedRoutingKey);
    }

    [Fact]
    public async Task ExpenseFlow_Over5000Try_ShouldRequireSequentialHrThenAdminApproval()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var personel = factory.CreateAcmePersonelClient();
        using var hr = factory.CreateAcmeHrClient();
        using var admin = factory.CreateAcmeAdminClient();

        // 200 EUR * 38 = 7,600 TRY (> 5,000 TRY)
        var createRes = await personel.PostAsJsonAsync("/api/expenses", new
        {
            category = "Education",
            amount = 200m,
            currency = "EUR",
            description = "Uluslararası yazılım mimarisi konferansı ve sertifika ücreti.",
            saveAsDraft = false
        });
        createRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var expense = await createRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        expense!.AmountInTry.Should().Be(7600m);
        expense.RequiresAdminApproval.Should().BeTrue();

        // Admin cannot approve before HR
        (await admin.PostAsync($"/api/expenses/{expense.Id}/approve", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Step 1: HR approves -> PendingAdmin
        var step1 = await hr.PostAsync($"/api/expenses/{expense.Id}/approve", null);
        step1.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterHr = await step1.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        afterHr!.Status.Should().Be("Pending");
        afterHr.ApprovalStage.Should().Be("PendingAdmin");

        // HR cannot approve Step 2
        (await hr.PostAsync($"/api/expenses/{expense.Id}/approve", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Step 2: Admin approves -> Approved + Completed
        var step2 = await admin.PostAsync($"/api/expenses/{expense.Id}/approve", null);
        step2.StatusCode.Should().Be(HttpStatusCode.OK);
        var afterAdmin = await step2.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        afterAdmin!.Status.Should().Be("Approved");
        afterAdmin.ApprovalStage.Should().Be("Completed");
    }

    [Fact]
    public async Task RejectExpense_ShouldValidateMinReasonAndEmitRejectedOutboxEvent()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var personel = factory.CreateAcmePersonelClient();
        using var hr = factory.CreateAcmeHrClient();

        var createRes = await personel.PostAsJsonAsync("/api/expenses", new
        {
            category = "Other",
            amount = 800m,
            currency = "TRY",
            description = "Red testi için oluşturulan en az yirmi karakter harcama.",
            saveAsDraft = false
        });
        var expense = await createRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);

        // Short reason -> 400
        (await hr.PostAsJsonAsync($"/api/expenses/{expense!.Id}/reject", new { reason = "Kısa" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // Valid reason -> 200 Rejected + Outbox expense.rejected
        var rejectRes = await hr.PostAsJsonAsync($"/api/expenses/{expense.Id}/reject", new
        {
            reason = "Fatura eklenmediği için harcama talebi reddedildi."
        });
        rejectRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var rejected = await rejectRes.Content.ReadFromJsonAsync<ExpenseResponse>(JsonOptions);
        rejected!.Status.Should().Be("Rejected");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();
        (await db.OutboxMessages.AnyAsync(o => o.RoutingKey == RabbitMqConstants.ExpenseRejectedRoutingKey))
            .Should().BeTrue();
    }

    [Fact]
    public async Task VisibilityMultiTenancyAndSoftDelete_ShouldBeEnforcedEndToEnd()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var personel1 = factory.CreateAcmePersonelClient();
        using var personel2 = factory.CreateAcmeSharedEmailClient();
        using var hr = factory.CreateAcmeHrClient();
        using var betaAdmin = factory.CreateBetaAdminClient();

        // Personel 1 sees own 3 seeded ACME expenses; Personel 2 sees 0
        var p1List = await personel1.GetFromJsonAsync<PagedResult<ExpenseResponse>>("/api/expenses?pageSize=50", JsonOptions);
        var p2List = await personel2.GetFromJsonAsync<PagedResult<ExpenseResponse>>("/api/expenses?pageSize=50", JsonOptions);
        var hrList = await hr.GetFromJsonAsync<PagedResult<ExpenseResponse>>("/api/expenses?pageSize=50", JsonOptions);
        var betaList = await betaAdmin.GetFromJsonAsync<PagedResult<ExpenseResponse>>("/api/expenses?pageSize=50", JsonOptions);

        p1List!.TotalCount.Should().Be(3);
        p2List!.TotalCount.Should().Be(0);
        hrList!.TotalCount.Should().Be(3);
        betaList!.TotalCount.Should().Be(1);
        betaList.Items.Should().OnlyContain(e => e.TenantId == SeedConstants.BetaTenantId);

        var acmeExpenseId = p1List.Items[0].Id;

        // Personel 2 cannot view Personel 1's expense -> 403 Forbidden
        (await personel2.GetAsync($"/api/expenses/{acmeExpenseId}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // BETA Admin cannot view ACME expense -> 404 Not Found (isolated by Global Query Filter)
        (await betaAdmin.GetAsync($"/api/expenses/{acmeExpenseId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Soft delete draft by owner
        var draft = p1List.Items.Single(e => e.Status == "Draft");
        (await hr.DeleteAsync($"/api/expenses/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await personel1.DeleteAsync($"/api/expenses/{draft.Id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var afterDelete = await personel1.GetFromJsonAsync<PagedResult<ExpenseResponse>>("/api/expenses?pageSize=50", JsonOptions);
        afterDelete!.TotalCount.Should().Be(2);
    }

    [Fact]
    public async Task InternalExpenseDetailEndpoint_ShouldEnforceApiKeyAndTenantIsolation()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var personel = factory.CreateAcmePersonelClient();
        using var anon = factory.CreateAnonymousClient();

        var list = await personel.GetFromJsonAsync<PagedResult<ExpenseResponse>>("/api/expenses", JsonOptions);
        var acmeExpenseId = list!.Items[0].Id;

        // Missing API key -> 401
        (await anon.GetAsync($"/api/internal/expenses/{acmeExpenseId}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Wrong tenant ID -> 404
        using var wrongTenantReq = new HttpRequestMessage(HttpMethod.Get, $"/api/internal/expenses/{acmeExpenseId}");
        wrongTenantReq.Headers.Add(RabbitMqConstants.InternalApiKeyHeader, "test-internal-api-key");
        wrongTenantReq.Headers.Add(RabbitMqConstants.TenantIdHeader, SeedConstants.BetaTenantId.ToString());
        (await anon.SendAsync(wrongTenantReq)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Valid API key + matching tenant -> 200 OK
        using var validReq = new HttpRequestMessage(HttpMethod.Get, $"/api/internal/expenses/{acmeExpenseId}");
        validReq.Headers.Add(RabbitMqConstants.InternalApiKeyHeader, "test-internal-api-key");
        validReq.Headers.Add(RabbitMqConstants.TenantIdHeader, SeedConstants.AcmeTenantId.ToString());
        var okRes = await anon.SendAsync(validReq);
        okRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var dto = await okRes.Content.ReadFromJsonAsync<InternalExpenseDetailDto>(JsonOptions);
        dto!.Id.Should().Be(acmeExpenseId);
        dto.TenantId.Should().Be(SeedConstants.AcmeTenantId);
    }
}
