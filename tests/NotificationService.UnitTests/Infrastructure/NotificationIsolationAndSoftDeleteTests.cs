using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Infrastructure.Context;
using BuildingBlocks.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;
using NotificationService.Domain.Repositories;
using NotificationService.Infrastructure.Persistence;
using NotificationService.Infrastructure.Persistence.Repositories;

namespace NotificationService.UnitTests.Infrastructure;

public sealed class NotificationIsolationAndSoftDeleteTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public Guid? TenantId { get; private set; }
        public void SetTenant(Guid tenantId) => TenantId = tenantId;
        public void Clear() => TenantId = null;
    }

    [Fact]
    public async Task NotificationDbContext_ShouldEnforceTenantIsolationFailClosedAndSoftDelete()
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var userA = Guid.NewGuid();

        var tenantContext = new TestTenantContext();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userA);
        var interceptor = new AuditAndSoftDeleteInterceptor(currentUser.Object, new SystemDateTimeProvider());

        var options = new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase(dbName)
            .AddInterceptors(interceptor)
            .Options;

        var notifA = Notification.Create(
            tenantA, Guid.NewGuid(), Guid.NewGuid(), userA, "Personel", "a@acme.com",
            NotificationType.ExpenseApproved, NotificationChannel.Email, "Onay", "Harcama onaylandı.");
        var notifB = Notification.Create(
            tenantB, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Personel", "b@beta.com",
            NotificationType.ExpenseApproved, NotificationChannel.Email, "Onay", "Beta harcama onaylandı.");

        tenantContext.SetTenant(tenantA);
        await using (var ctx = new NotificationDbContext(options, tenantContext))
        {
            ctx.Notifications.AddRange(notifA, notifB);
            await ctx.SaveChangesAsync();

            var listForA = await ctx.Notifications.ToListAsync();
            listForA.Should().ContainSingle().Which.Id.Should().Be(notifA.Id);

            // Fail-closed: null tenant returns empty
            tenantContext.Clear();
            (await ctx.Notifications.ToListAsync()).Should().BeEmpty();

            // Soft delete notifA under tenantA
            tenantContext.SetTenant(tenantA);
            ctx.Notifications.Remove(notifA);
            await ctx.SaveChangesAsync();

            (await ctx.Notifications.ToListAsync()).Should().BeEmpty();
            var raw = await ctx.Notifications.IgnoreQueryFilters().SingleAsync(n => n.Id == notifA.Id);
            raw.IsDeleted.Should().BeTrue();
            raw.DeletedBy.Should().Be(userA);
        }
    }

    [Fact]
    public async Task NotificationRepository_GetPagedAsync_ShouldFilterByRoleVisibilityAndReadStatus()
    {
        var dbName = Guid.NewGuid().ToString();
        var tenantId = Guid.NewGuid();
        var personelId = Guid.NewGuid();
        var hrUserId = Guid.NewGuid();

        var tenantContext = new TestTenantContext();
        tenantContext.SetTenant(tenantId);

        var options = new DbContextOptionsBuilder<NotificationDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        var hrNotification = Notification.Create(
            tenantId, Guid.NewGuid(), Guid.NewGuid(), recipientUserId: null, StaticRoles.HR, null,
            NotificationType.ExpenseCreated, NotificationChannel.InApp, "Yeni Talep", "HR için");
        var personelNotification = Notification.Create(
            tenantId, Guid.NewGuid(), Guid.NewGuid(), personelId, StaticRoles.Personel, "p@acme.com",
            NotificationType.ExpenseApproved, NotificationChannel.Email, "Onaylandı", "Personel için");

        await using var ctx = new NotificationDbContext(options, tenantContext);
        ctx.Notifications.AddRange(hrNotification, personelNotification);
        await ctx.SaveChangesAsync();

        var repo = new NotificationRepository(ctx);

        // Personel sees only own direct notification, NOT HR role-based notification
        var (personelItems, personelTotal) = await repo.GetPagedAsync(
            new NotificationQueryFilter(personelId, [StaticRoles.Personel], IsAdmin: false, IsRead: null, Type: null, 1, 10));
        personelTotal.Should().Be(1);
        personelItems.Should().ContainSingle().Which.Id.Should().Be(personelNotification.Id);

        // HR sees role-based HR notification
        var (hrItems, hrTotal) = await repo.GetPagedAsync(
            new NotificationQueryFilter(hrUserId, [StaticRoles.HR], IsAdmin: false, IsRead: false, Type: NotificationType.ExpenseCreated, 1, 10));
        hrTotal.Should().Be(1);
        hrItems.Should().ContainSingle().Which.Id.Should().Be(hrNotification.Id);

        // Admin sees all tenant notifications
        var (adminItems, adminTotal) = await repo.GetPagedAsync(
            new NotificationQueryFilter(Guid.NewGuid(), [StaticRoles.Admin], IsAdmin: true, IsRead: null, Type: null, 1, 10));
        adminTotal.Should().Be(2);
        adminItems.Should().HaveCount(2);
    }
}
