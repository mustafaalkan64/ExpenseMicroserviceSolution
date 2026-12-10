using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Infrastructure.Context;
using BuildingBlocks.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;
using NotificationService.Infrastructure.Persistence;

namespace NotificationService.UnitTests.Infrastructure;

public sealed class NotificationIsolationAndSoftDeleteTests
{
    private sealed class TestTenantContext : ITenantContext
    {
        public Guid? TenantId { get; private set; }
        public void SetTenant(Guid tenantId) => TenantId = tenantId;
    }

    [Fact]
    public async Task NotificationDbContext_ShouldEnforceTenantIsolationAndSoftDelete()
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

            // Soft delete notifA
            ctx.Notifications.Remove(notifA);
            await ctx.SaveChangesAsync();

            (await ctx.Notifications.ToListAsync()).Should().BeEmpty();
            var raw = await ctx.Notifications.IgnoreQueryFilters().SingleAsync(n => n.Id == notifA.Id);
            raw.IsDeleted.Should().BeTrue();
            raw.DeletedBy.Should().Be(userA);
        }
    }
}
