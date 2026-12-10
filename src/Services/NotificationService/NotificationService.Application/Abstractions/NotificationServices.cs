using BuildingBlocks.Contracts.Internal;
using NotificationService.Domain.Entities;

namespace NotificationService.Application.Abstractions;

public interface IExpenseApiClient
{
    Task<InternalExpenseDetailDto?> GetExpenseDetailAsync(
        Guid expenseId,
        Guid tenantId,
        string correlationId,
        CancellationToken cancellationToken = default);
}

public interface INotificationSender
{
    Task SendAsync(Notification notification, CancellationToken cancellationToken = default);
}
