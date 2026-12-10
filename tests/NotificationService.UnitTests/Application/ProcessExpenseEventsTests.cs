using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Contracts.Events;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Domain.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NotificationService.Application.Abstractions;
using NotificationService.Application.Features.Events.ProcessExpenseEvents;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;
using NotificationService.Domain.Repositories;

namespace NotificationService.UnitTests.Application;

public sealed class ProcessExpenseEventsTests
{
    [Fact]
    public async Task ProcessExpenseCreated_ShouldEnrichViaHttpAndNotifyHr()
    {
        var tenantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var tenantCtx = new Mock<ITenantContext>();
        var corrCtx = new Mock<ICorrelationContext>();
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.ExistsBySourceEventIdAsync(eventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        Notification? saved = null;
        repo.Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        var apiClient = new Mock<IExpenseApiClient>();
        apiClient.Setup(x => x.GetExpenseDetailAsync(expenseId, tenantId, "corr-1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new InternalExpenseDetailDto(
                expenseId, tenantId, requesterId, "Mehmet Kaya", "personel@acme.com",
                "Travel", 2500m, "TRY", 2500m, "Enriched description from ExpenseService HTTP API",
                "Pending", "PendingHr", null, null, null, null, null, null, null, DateTime.UtcNow));

        var sender = new Mock<INotificationSender>();
        var uow = new Mock<IUnitOfWork>();

        var handler = new ProcessExpenseCreatedCommandHandler(
            tenantCtx.Object, corrCtx.Object, clock.Object, repo.Object, apiClient.Object,
            sender.Object, uow.Object, NullLogger<ProcessExpenseCreatedCommandHandler>.Instance);

        var evt = new ExpenseCreatedIntegrationEvent(
            eventId, DateTime.UtcNow, tenantId, "corr-1", expenseId,
            requesterId, "Mehmet Kaya", "personel@acme.com", "Travel", 2500m, "TRY", 2500m, "Event desc");

        var result = await handler.Handle(new ProcessExpenseCreatedCommand(evt), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.TenantId.Should().Be(tenantId);
        saved.RecipientRole.Should().Be(StaticRoles.HR);
        saved.RecipientUserId.Should().BeNull();
        saved.Channel.Should().Be(NotificationChannel.InApp);
        saved.Type.Should().Be(NotificationType.ExpenseCreated);
        saved.Status.Should().Be(NotificationStatus.Sent);
        saved.Message.Should().Contain("Enriched description");
        saved.EnrichedMetadataJson.Should().NotBeNullOrWhiteSpace();

        apiClient.Verify(x => x.GetExpenseDetailAsync(expenseId, tenantId, "corr-1", It.IsAny<CancellationToken>()), Times.Once);
        sender.Verify(x => x.SendAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessExpenseCreated_WhenHttpEnrichmentReturnsNull_ShouldGracefullyFallbackToEventPayload()
    {
        var tenantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.ExistsBySourceEventIdAsync(eventId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Notification? saved = null;
        repo.Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        var apiClient = new Mock<IExpenseApiClient>();
        apiClient.Setup(x => x.GetExpenseDetailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((InternalExpenseDetailDto?)null);

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var handler = new ProcessExpenseCreatedCommandHandler(
            Mock.Of<ITenantContext>(), Mock.Of<ICorrelationContext>(), clock.Object,
            repo.Object, apiClient.Object, Mock.Of<INotificationSender>(), Mock.Of<IUnitOfWork>(),
            NullLogger<ProcessExpenseCreatedCommandHandler>.Instance);

        var evt = new ExpenseCreatedIntegrationEvent(
            eventId, DateTime.UtcNow, tenantId, "corr-fallback", expenseId,
            Guid.NewGuid(), "Mehmet Kaya", "personel@acme.com", "Education", 6500m, "TRY", 6500m, "Event payload description fallback");

        var result = await handler.Handle(new ProcessExpenseCreatedCommand(evt), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.Message.Should().Contain("Event payload description fallback");
        saved.EnrichedMetadataJson.Should().BeNull();
        saved.Status.Should().Be(NotificationStatus.Sent);
    }

    [Fact]
    public async Task ProcessExpenseCreated_WhenSenderThrows_ShouldPersistAsFailedStatus()
    {
        var eventId = Guid.NewGuid();
        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.ExistsBySourceEventIdAsync(eventId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Notification? saved = null;
        repo.Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        var sender = new Mock<INotificationSender>();
        sender.Setup(x => x.SendAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("SMTP down"));

        var uow = new Mock<IUnitOfWork>();
        var handler = new ProcessExpenseCreatedCommandHandler(
            Mock.Of<ITenantContext>(), Mock.Of<ICorrelationContext>(), Mock.Of<IDateTimeProvider>(),
            repo.Object, Mock.Of<IExpenseApiClient>(), sender.Object, uow.Object,
            NullLogger<ProcessExpenseCreatedCommandHandler>.Instance);

        var evt = new ExpenseCreatedIntegrationEvent(
            eventId, DateTime.UtcNow, Guid.NewGuid(), "corr-fail", Guid.NewGuid(),
            Guid.NewGuid(), "User", "u@acme.com", "Travel", 500m, "TRY", 500m, "desc");

        var result = await handler.Handle(new ProcessExpenseCreatedCommand(evt), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.Status.Should().Be(NotificationStatus.Failed);
        saved.FailureReason.Should().Contain("SMTP down");
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessExpenseCreated_DuplicateEvent_ShouldBeIdempotentAndSkip()
    {
        var eventId = Guid.NewGuid();
        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.ExistsBySourceEventIdAsync(eventId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var apiClient = new Mock<IExpenseApiClient>();
        var sender = new Mock<INotificationSender>();
        var uow = new Mock<IUnitOfWork>();

        var handler = new ProcessExpenseCreatedCommandHandler(
            Mock.Of<ITenantContext>(), Mock.Of<ICorrelationContext>(), Mock.Of<IDateTimeProvider>(),
            repo.Object, apiClient.Object, sender.Object, uow.Object,
            NullLogger<ProcessExpenseCreatedCommandHandler>.Instance);

        var evt = new ExpenseCreatedIntegrationEvent(
            eventId, DateTime.UtcNow, Guid.NewGuid(), "corr-2", Guid.NewGuid(),
            Guid.NewGuid(), "User", "u@acme.com", "Other", 500m, "TRY", 500m, "desc");

        var result = await handler.Handle(new ProcessExpenseCreatedCommand(evt), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        apiClient.Verify(x => x.GetExpenseDetailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        sender.Verify(x => x.SendAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()), Times.Never);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessExpenseApproved_ShouldNotifyPersonnelByEmail()
    {
        var tenantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.ExistsBySourceEventIdAsync(eventId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Notification? saved = null;
        repo.Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var handler = new ProcessExpenseApprovedCommandHandler(
            Mock.Of<ITenantContext>(), Mock.Of<ICorrelationContext>(), clock.Object,
            repo.Object, Mock.Of<IExpenseApiClient>(), Mock.Of<INotificationSender>(), Mock.Of<IUnitOfWork>(),
            NullLogger<ProcessExpenseApprovedCommandHandler>.Instance);

        var evt = new ExpenseApprovedIntegrationEvent(
            eventId, DateTime.UtcNow, tenantId, "corr-approved", expenseId,
            requesterId, "Mehmet Kaya", "personel@acme.com", Guid.NewGuid(), "Admin",
            6500m, "TRY", DateTime.UtcNow);

        var result = await handler.Handle(new ProcessExpenseApprovedCommand(evt), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.RecipientUserId.Should().Be(requesterId);
        saved.RecipientEmail.Should().Be("personel@acme.com");
        saved.Channel.Should().Be(NotificationChannel.Email);
        saved.Type.Should().Be(NotificationType.ExpenseApproved);
        saved.Message.Should().Contain("Admin");
        saved.Status.Should().Be(NotificationStatus.Sent);
    }

    [Fact]
    public async Task ProcessExpenseRejected_ShouldNotifyPersonnelWithReason()
    {
        var tenantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        var eventId = Guid.NewGuid();

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.ExistsBySourceEventIdAsync(eventId, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        Notification? saved = null;
        repo.Setup(x => x.AddAsync(It.IsAny<Notification>(), It.IsAny<CancellationToken>()))
            .Callback<Notification, CancellationToken>((n, _) => saved = n)
            .Returns(Task.CompletedTask);

        var apiClient = new Mock<IExpenseApiClient>();
        var sender = new Mock<INotificationSender>();
        var uow = new Mock<IUnitOfWork>();
        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var handler = new ProcessExpenseRejectedCommandHandler(
            Mock.Of<ITenantContext>(), Mock.Of<ICorrelationContext>(), clock.Object,
            repo.Object, apiClient.Object, sender.Object, uow.Object,
            NullLogger<ProcessExpenseRejectedCommandHandler>.Instance);

        var evt = new ExpenseRejectedIntegrationEvent(
            eventId, DateTime.UtcNow, tenantId, "corr-3", expenseId,
            requesterId, "Mehmet Kaya", "personel@acme.com", Guid.NewGuid(), "HR",
            "Fatura belge numarası okunamadığı için reddedildi.", DateTime.UtcNow);

        var result = await handler.Handle(new ProcessExpenseRejectedCommand(evt), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        saved.Should().NotBeNull();
        saved!.RecipientUserId.Should().Be(requesterId);
        saved.Type.Should().Be(NotificationType.ExpenseRejected);
        saved.Message.Should().Contain("Fatura belge numarası");
        saved.Status.Should().Be(NotificationStatus.Sent);
    }
}
