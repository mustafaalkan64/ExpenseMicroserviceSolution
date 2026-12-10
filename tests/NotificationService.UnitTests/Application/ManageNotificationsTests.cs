using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NotificationService.Application.Features.Notifications.ManageNotifications;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;
using NotificationService.Domain.Repositories;

namespace NotificationService.UnitTests.Application;

public sealed class ManageNotificationsTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid OwnerId = Guid.NewGuid();
    private static readonly Guid OtherUserId = Guid.NewGuid();

    [Fact]
    public async Task MarkNotificationRead_ByOwner_ShouldMarkReadAndBeIdempotent()
    {
        var firstReadTime = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var secondReadTime = new DateTime(2026, 12, 10, 11, 0, 0, DateTimeKind.Utc);

        var notif = Notification.Create(
            TenantId, Guid.NewGuid(), Guid.NewGuid(), OwnerId, StaticRoles.Personel, "p@acme.com",
            NotificationType.ExpenseApproved, NotificationChannel.Email, "Onay", "Talebiniz onaylandı.");

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(OwnerId);
        currentUser.Setup(x => x.Roles).Returns([StaticRoles.Personel]);

        var clock = new Mock<IDateTimeProvider>();
        clock.SetupSequence(x => x.UtcNow).Returns(firstReadTime).Returns(secondReadTime);

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.GetByIdAsync(notif.Id, It.IsAny<CancellationToken>())).ReturnsAsync(notif);

        var uow = new Mock<IUnitOfWork>();
        var handler = new MarkNotificationReadCommandHandler(
            currentUser.Object, clock.Object, repo.Object, uow.Object, NullLogger<MarkNotificationReadCommandHandler>.Instance);

        var firstResult = await handler.Handle(new MarkNotificationReadCommand(notif.Id), CancellationToken.None);
        firstResult.IsSuccess.Should().BeTrue();
        firstResult.Value.IsRead.Should().BeTrue();
        firstResult.Value.ReadAt.Should().Be(firstReadTime);

        var secondResult = await handler.Handle(new MarkNotificationReadCommand(notif.Id), CancellationToken.None);
        secondResult.IsSuccess.Should().BeTrue();
        secondResult.Value.ReadAt.Should().Be(firstReadTime);
    }

    [Fact]
    public async Task MarkNotificationRead_ByUnauthorizedPersonel_ShouldReturnForbidden()
    {
        var notif = Notification.Create(
            TenantId, Guid.NewGuid(), Guid.NewGuid(), OwnerId, null, "p@acme.com",
            NotificationType.ExpenseApproved, NotificationChannel.Email, "Onay", "Talebiniz onaylandı.");

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(OtherUserId);
        currentUser.Setup(x => x.Roles).Returns([StaticRoles.Personel]);

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.GetByIdAsync(notif.Id, It.IsAny<CancellationToken>())).ReturnsAsync(notif);

        var uow = new Mock<IUnitOfWork>();
        var handler = new MarkNotificationReadCommandHandler(
            currentUser.Object, Mock.Of<IDateTimeProvider>(), repo.Object, uow.Object, NullLogger<MarkNotificationReadCommandHandler>.Instance);

        var result = await handler.Handle(new MarkNotificationReadCommand(notif.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MarkNotificationRead_RoleBasedHrNotification_ShouldAllowHrUser()
    {
        var notif = Notification.Create(
            TenantId, Guid.NewGuid(), Guid.NewGuid(), recipientUserId: null, StaticRoles.HR, null,
            NotificationType.ExpenseCreated, NotificationChannel.InApp, "Yeni Talep", "HR onayı bekleniyor.");

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(OtherUserId);
        currentUser.Setup(x => x.Roles).Returns([StaticRoles.HR]);

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.GetByIdAsync(notif.Id, It.IsAny<CancellationToken>())).ReturnsAsync(notif);

        var handler = new MarkNotificationReadCommandHandler(
            currentUser.Object, clock.Object, repo.Object, Mock.Of<IUnitOfWork>(), NullLogger<MarkNotificationReadCommandHandler>.Instance);

        var result = await handler.Handle(new MarkNotificationReadCommand(notif.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.IsRead.Should().BeTrue();
    }

    [Fact]
    public async Task DeleteNotification_NotFound_ShouldReturnNotFoundResult()
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(OwnerId);

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Notification?)null);

        var handler = new DeleteNotificationCommandHandler(
            currentUser.Object, Mock.Of<IDateTimeProvider>(), repo.Object, Mock.Of<IUnitOfWork>(), NullLogger<DeleteNotificationCommandHandler>.Instance);

        var result = await handler.Handle(new DeleteNotificationCommand(Guid.NewGuid()), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task DeleteNotification_ByAdmin_ShouldSoftDeleteSuccessfully()
    {
        var notif = Notification.Create(
            TenantId, Guid.NewGuid(), Guid.NewGuid(), OwnerId, null, "p@acme.com",
            NotificationType.ExpenseRejected, NotificationChannel.Email, "Red", "Reddedildi.");

        var adminId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);
        currentUser.Setup(x => x.Roles).Returns([StaticRoles.Admin]);

        var clock = new Mock<IDateTimeProvider>();
        var now = DateTime.UtcNow;
        clock.Setup(x => x.UtcNow).Returns(now);

        var repo = new Mock<INotificationRepository>();
        repo.Setup(x => x.GetByIdAsync(notif.Id, It.IsAny<CancellationToken>())).ReturnsAsync(notif);

        var uow = new Mock<IUnitOfWork>();
        var handler = new DeleteNotificationCommandHandler(
            currentUser.Object, clock.Object, repo.Object, uow.Object, NullLogger<DeleteNotificationCommandHandler>.Instance);

        var result = await handler.Handle(new DeleteNotificationCommand(notif.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        repo.Verify(x => x.SoftDelete(notif, adminId, now), Times.Once);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void GetNotificationsValidator_InvalidPagination_ShouldFail()
    {
        var validator = new GetNotificationsQueryValidator();

        validator.Validate(new GetNotificationsQuery(PageNumber: 0, PageSize: 10)).IsValid.Should().BeFalse();
        validator.Validate(new GetNotificationsQuery(PageNumber: 1, PageSize: 101)).IsValid.Should().BeFalse();
        validator.Validate(new GetNotificationsQuery(PageNumber: 1, PageSize: 20)).IsValid.Should().BeTrue();
    }
}
