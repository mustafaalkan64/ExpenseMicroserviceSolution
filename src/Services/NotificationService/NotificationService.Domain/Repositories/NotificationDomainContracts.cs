using BuildingBlocks.Domain.Abstractions;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;

namespace NotificationService.Domain.Repositories;

public sealed record NotificationQueryFilter(
    Guid? UserId,
    IReadOnlyCollection<string> Roles,
    bool IsAdmin,
    bool? IsRead,
    NotificationType? Type,
    int PageNumber,
    int PageSize);

public interface INotificationRepository : IGenericRepository<Notification>
{
    Task<bool> ExistsBySourceEventIdAsync(Guid sourceEventId, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<Notification> Items, int TotalCount)> GetPagedAsync(
        NotificationQueryFilter filter,
        CancellationToken cancellationToken = default);
}
