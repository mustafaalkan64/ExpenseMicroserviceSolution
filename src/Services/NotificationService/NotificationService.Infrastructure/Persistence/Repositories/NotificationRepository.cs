using BuildingBlocks.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Repositories;

namespace NotificationService.Infrastructure.Persistence.Repositories;

public sealed class NotificationRepository(NotificationDbContext dbContext)
    : GenericRepository<Notification, NotificationDbContext>(dbContext), INotificationRepository
{
    public async Task<bool> ExistsBySourceEventIdAsync(Guid sourceEventId, CancellationToken cancellationToken = default) =>
        await DbSet.AnyAsync(n => n.SourceEventId == sourceEventId, cancellationToken);

    public async Task<(IReadOnlyList<Notification> Items, int TotalCount)> GetPagedAsync(
        NotificationQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        IQueryable<Notification> query = DbSet.AsNoTracking();

        if (!filter.IsAdmin)
        {
            var userId = filter.UserId;
            var roles = filter.Roles.ToList();
            query = query.Where(n =>
                (n.RecipientUserId.HasValue && n.RecipientUserId == userId) ||
                (n.RecipientUserId == null && n.RecipientRole != null && roles.Contains(n.RecipientRole)));
        }

        if (filter.IsRead.HasValue)
            query = query.Where(n => n.IsRead == filter.IsRead.Value);

        if (filter.Type.HasValue)
            query = query.Where(n => n.Type == filter.Type.Value);

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(n => n.CreatedAt)
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }
}
