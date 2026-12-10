using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Common;
using BuildingBlocks.Contracts.Events;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NotificationService.Application.Features.Events.ProcessExpenseEvents;
using NotificationService.Application.Features.Notifications.ManageNotifications;
using NotificationService.Infrastructure.Persistence;
using NotificationService.IntegrationTests.Infrastructure;

namespace NotificationService.IntegrationTests.Endpoints;

public sealed class NotificationsApiIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task HealthAndAuth_ShouldEnforceCorrelationIdAndRequireAuthentication()
    {
        await using var factory = new NotificationServiceWebApplicationFactory();
        using var anon = factory.CreateAnonymousClient();

        using var healthReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        healthReq.Headers.Add(RabbitMqConstants.CorrelationIdHeader, "notif-corr-999");
        var healthRes = await anon.SendAsync(healthReq);
        healthRes.StatusCode.Should().Be(HttpStatusCode.OK);
        healthRes.Headers.GetValues(RabbitMqConstants.CorrelationIdHeader)
            .Should().ContainSingle().Which.Should().Be("notif-corr-999");

        (await anon.GetAsync("/api/notifications")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetNotifications_WithInvalidPagination_ShouldReturn400ValidationProblemDetails()
    {
        await using var factory = new NotificationServiceWebApplicationFactory();
        using var admin = factory.CreateAcmeAdminClient();

        var response = await admin.GetAsync("/api/notifications?pageNumber=0&pageSize=500");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("title").GetString().Should().Be("Validation Error");
        doc.RootElement.GetProperty("errors").TryGetProperty("PageNumber", out _).Should().BeTrue();
        doc.RootElement.GetProperty("errors").TryGetProperty("PageSize", out _).Should().BeTrue();
        doc.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task RoleBroadcastNotification_ShouldAllowMatchingRoleAndAdmin_AndForbidOtherRoles()
    {
        await using var factory = new NotificationServiceWebApplicationFactory();
        var expenseId = Guid.NewGuid();
        var createdEvt = new ExpenseCreatedIntegrationEvent(
            Guid.NewGuid(), DateTime.UtcNow, NotificationServiceWebApplicationFactory.AcmeTenantId, "corr-hr-1",
            expenseId, NotificationServiceWebApplicationFactory.AcmePersonelUserId,
            "Mehmet Kaya", "personel@acme.com", "Travel", 1800m, "TRY", 1800m,
            "Müşteri ziyareti ulaşım harcaması açıklaması.");

        using (var scope = factory.Services.CreateScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            (await sender.Send(new ProcessExpenseCreatedCommand(createdEvt))).IsSuccess.Should().BeTrue();
        }

        using var hrClient = factory.CreateAcmeHrClient();
        using var personelClient = factory.CreateAcmePersonelClient();
        using var adminClient = factory.CreateAcmeAdminClient();

        var hrList = await hrClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);
        hrList!.TotalCount.Should().Be(1);
        var hrNotifId = hrList.Items[0].Id;

        // Personel cannot mark HR's role-broadcast notification as read
        (await personelClient.PatchAsync($"/api/notifications/{hrNotifId}/read", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // HR can mark HR's role-broadcast notification as read
        var hrRead = await hrClient.PatchAsync($"/api/notifications/{hrNotifId}/read", null);
        hrRead.StatusCode.Should().Be(HttpStatusCode.OK);
        (await hrRead.Content.ReadFromJsonAsync<NotificationResponse>(JsonOptions))!.IsRead.Should().BeTrue();

        // Admin in same tenant can soft-delete any notification
        (await adminClient.DeleteAsync($"/api/notifications/{hrNotifId}"))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task EventProcessingAndHttpApi_ShouldEnforceRoleVisibilityIdempotencyMultiTenancyAndSoftDelete()
    {
        await using var factory = new NotificationServiceWebApplicationFactory();
        var expenseId = Guid.NewGuid();
        var createdEventId = Guid.NewGuid();
        var approvedEventId = Guid.NewGuid();
        var rejectedEventId = Guid.NewGuid();

        // 1. Dispatch Created (with enrichment), Duplicate Created (idempotent), Approved (fallback null), Rejected
        factory.ExpenseApiClient.NextDetail = new InternalExpenseDetailDto(
            expenseId,
            NotificationServiceWebApplicationFactory.AcmeTenantId,
            NotificationServiceWebApplicationFactory.AcmePersonelUserId,
            "Mehmet Kaya",
            "personel@acme.com",
            "Education",
            6500m,
            "TRY",
            6500m,
            "Enriched integration test description for education expense.",
            "Pending",
            "PendingHr",
            null, null, null, null, null, null, null,
            DateTime.UtcNow);

        var createdEvt = new ExpenseCreatedIntegrationEvent(
            createdEventId, DateTime.UtcNow, NotificationServiceWebApplicationFactory.AcmeTenantId, "corr-1",
            expenseId, NotificationServiceWebApplicationFactory.AcmePersonelUserId,
            "Mehmet Kaya", "personel@acme.com", "Education", 6500m, "TRY", 6500m, "Fallback desc");

        using (var scope = factory.Services.CreateScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            (await sender.Send(new ProcessExpenseCreatedCommand(createdEvt))).IsSuccess.Should().BeTrue();
        }

        // Duplicate event -> must be skipped idempotently
        using (var scope = factory.Services.CreateScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            (await sender.Send(new ProcessExpenseCreatedCommand(createdEvt))).IsSuccess.Should().BeTrue();
        }

        // Fallback test (ExpenseService unreachable -> returns null)
        factory.ExpenseApiClient.NextDetail = null;
        using (var scope = factory.Services.CreateScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var approvedEvt = new ExpenseApprovedIntegrationEvent(
                approvedEventId, DateTime.UtcNow, NotificationServiceWebApplicationFactory.AcmeTenantId, "corr-2",
                expenseId, NotificationServiceWebApplicationFactory.AcmePersonelUserId,
                "Mehmet Kaya", "personel@acme.com", NotificationServiceWebApplicationFactory.AcmeAdminUserId,
                "Admin", 6500m, "TRY", DateTime.UtcNow);
            (await sender.Send(new ProcessExpenseApprovedCommand(approvedEvt))).IsSuccess.Should().BeTrue();
        }

        using (var scope = factory.Services.CreateScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var rejectedEvt = new ExpenseRejectedIntegrationEvent(
                rejectedEventId, DateTime.UtcNow, NotificationServiceWebApplicationFactory.AcmeTenantId, "corr-3",
                Guid.NewGuid(), NotificationServiceWebApplicationFactory.AcmePersonelUserId,
                "Mehmet Kaya", "personel@acme.com", NotificationServiceWebApplicationFactory.AcmeHrUserId,
                "HR", "Fatura eksik olduğu için reddedildi.", DateTime.UtcNow);
            (await sender.Send(new ProcessExpenseRejectedCommand(rejectedEvt))).IsSuccess.Should().BeTrue();
        }

        // 2. Verify HTTP GET /api/notifications visibility per role & tenant
        using var hrClient = factory.CreateAcmeHrClient();
        using var personelClient = factory.CreateAcmePersonelClient();
        using var otherPersonelClient = factory.CreateAcmeOtherPersonelClient();
        using var adminClient = factory.CreateAcmeAdminClient();
        using var betaAdminClient = factory.CreateBetaAdminClient();

        var hrNotifs = await hrClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);
        var pNotifs = await personelClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);
        var otherNotifs = await otherPersonelClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);
        var adminNotifs = await adminClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);
        var betaNotifs = await betaAdminClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);

        // Idempotency guaranteed: total ACME notifications = 3 (1 Created + 1 Approved + 1 Rejected)
        adminNotifs!.TotalCount.Should().Be(3);
        hrNotifs!.TotalCount.Should().Be(1);
        hrNotifs.Items[0].Type.Should().Be("ExpenseCreated");
        hrNotifs.Items[0].Message.Should().Contain("Enriched integration test description");

        pNotifs!.TotalCount.Should().Be(2);
        pNotifs.Items.Select(n => n.Type).Should().BeEquivalentTo(["ExpenseApproved", "ExpenseRejected"]);

        otherNotifs!.TotalCount.Should().Be(0);
        betaNotifs!.TotalCount.Should().Be(0);

        // 3. PATCH /api/notifications/{id}/read
        var personelNotifId = pNotifs.Items[0].Id;
        (await otherPersonelClient.PatchAsync($"/api/notifications/{personelNotifId}/read", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await betaAdminClient.PatchAsync($"/api/notifications/{personelNotifId}/read", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var readRes = await personelClient.PatchAsync($"/api/notifications/{personelNotifId}/read", null);
        readRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var readDto = await readRes.Content.ReadFromJsonAsync<NotificationResponse>(JsonOptions);
        readDto!.IsRead.Should().BeTrue();
        readDto.ReadAt.Should().NotBeNull();

        // Filter isRead=true
        var readOnly = await personelClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications?isRead=true", JsonOptions);
        readOnly!.TotalCount.Should().Be(1);

        // 4. DELETE /api/notifications/{id} (Soft Delete)
        (await otherPersonelClient.DeleteAsync($"/api/notifications/{personelNotifId}"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var delRes = await personelClient.DeleteAsync($"/api/notifications/{personelNotifId}");
        delRes.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var afterDelete = await personelClient.GetFromJsonAsync<PagedResult<NotificationResponse>>("/api/notifications", JsonOptions);
        afterDelete!.TotalCount.Should().Be(1);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            var softDeleted = await db.Notifications.IgnoreQueryFilters().SingleAsync(n => n.Id == personelNotifId);
            softDeleted.IsDeleted.Should().BeTrue();
            softDeleted.DeletedBy.Should().Be(NotificationServiceWebApplicationFactory.AcmePersonelUserId);
        }
    }
}
