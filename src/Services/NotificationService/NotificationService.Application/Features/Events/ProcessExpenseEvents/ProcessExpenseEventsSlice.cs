using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Contracts.Events;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using MediatR;
using Microsoft.Extensions.Logging;
using NotificationService.Application.Abstractions;
using NotificationService.Domain.Entities;
using NotificationService.Domain.Enums;
using NotificationService.Domain.Repositories;

namespace NotificationService.Application.Features.Events.ProcessExpenseEvents;

public sealed record ProcessExpenseCreatedCommand(ExpenseCreatedIntegrationEvent Event) : IRequest<Result>;
public sealed record ProcessExpenseApprovedCommand(ExpenseApprovedIntegrationEvent Event) : IRequest<Result>;
public sealed record ProcessExpenseRejectedCommand(ExpenseRejectedIntegrationEvent Event) : IRequest<Result>;

public sealed class ProcessExpenseCreatedCommandHandler(
    ITenantContext tenantContext,
    ICorrelationContext correlationContext,
    IDateTimeProvider dateTimeProvider,
    INotificationRepository notificationRepository,
    IExpenseApiClient expenseApiClient,
    INotificationSender notificationSender,
    IUnitOfWork unitOfWork,
    ILogger<ProcessExpenseCreatedCommandHandler> logger)
    : IRequestHandler<ProcessExpenseCreatedCommand, Result>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result> Handle(ProcessExpenseCreatedCommand request, CancellationToken cancellationToken)
    {
        var evt = request.Event;
        tenantContext.SetTenant(evt.TenantId);
        correlationContext.SetCorrelationId(evt.CorrelationId);

        if (await notificationRepository.ExistsBySourceEventIdAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate ExpenseCreated event {EventId} skipped.", evt.EventId);
            return Result.Success();
        }

        // TR-7: Synchronous HTTP enrichment call to ExpenseService (with Polly resilience)
        var detail = await expenseApiClient.GetExpenseDetailAsync(
            evt.ExpenseId, evt.TenantId, evt.CorrelationId, cancellationToken);

        var category = detail?.Category ?? evt.Category;
        var amount = detail?.Amount ?? evt.Amount;
        var currency = detail?.Currency ?? evt.Currency;
        var description = detail?.Description ?? evt.Description;
        var requesterName = detail?.RequestedByFullName ?? evt.RequestedByName;

        var title = $"Yeni Harcama Talebi ({category})";
        var message = $"{requesterName} tarafından {amount:N2} {currency} tutarında yeni bir harcama talebi oluşturuldu. Açıklama: {description}";
        var metadata = detail is not null ? JsonSerializer.Serialize(detail, JsonOptions) : null;

        // BR-5: ExpenseCreated -> notify HR role in tenant
        var notification = Notification.Create(
            evt.TenantId,
            evt.EventId,
            evt.ExpenseId,
            recipientUserId: null,
            recipientRole: StaticRoles.HR,
            recipientEmail: null,
            NotificationType.ExpenseCreated,
            NotificationChannel.InApp,
            title,
            message,
            metadata);

        await DispatchAndSaveAsync(notification, notificationSender, notificationRepository, unitOfWork, dateTimeProvider, cancellationToken);
        logger.LogInformation(
            "Processed ExpenseCreated event {EventId} -> Notification {NotificationId} ({Status}) for Expense {ExpenseId} in Tenant {TenantId} | Enriched={Enriched}",
            evt.EventId, notification.Id, notification.Status, evt.ExpenseId, evt.TenantId, detail is not null);
        return Result.Success();
    }

    internal static async Task DispatchAndSaveAsync(
        Notification notification,
        INotificationSender sender,
        INotificationRepository repository,
        IUnitOfWork unitOfWork,
        IDateTimeProvider dateTimeProvider,
        CancellationToken cancellationToken)
    {
        try
        {
            await sender.SendAsync(notification, cancellationToken);
            notification.MarkSent(dateTimeProvider.UtcNow);
        }
        catch (Exception ex)
        {
            notification.MarkFailed(ex.Message);
        }

        await repository.AddAsync(notification, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }
}

public sealed class ProcessExpenseApprovedCommandHandler(
    ITenantContext tenantContext,
    ICorrelationContext correlationContext,
    IDateTimeProvider dateTimeProvider,
    INotificationRepository notificationRepository,
    IExpenseApiClient expenseApiClient,
    INotificationSender notificationSender,
    IUnitOfWork unitOfWork,
    ILogger<ProcessExpenseApprovedCommandHandler> logger)
    : IRequestHandler<ProcessExpenseApprovedCommand, Result>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result> Handle(ProcessExpenseApprovedCommand request, CancellationToken cancellationToken)
    {
        var evt = request.Event;
        tenantContext.SetTenant(evt.TenantId);
        correlationContext.SetCorrelationId(evt.CorrelationId);

        if (await notificationRepository.ExistsBySourceEventIdAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate ExpenseApproved event {EventId} skipped.", evt.EventId);
            return Result.Success();
        }

        var detail = await expenseApiClient.GetExpenseDetailAsync(
            evt.ExpenseId, evt.TenantId, evt.CorrelationId, cancellationToken);

        var amount = detail?.Amount ?? evt.Amount;
        var currency = detail?.Currency ?? evt.Currency;
        var category = detail?.Category ?? "Harcama";

        var title = "Harcama Talebiniz Onaylandı";
        var message = $"{amount:N2} {currency} tutarındaki {category} harcama talebiniz {evt.ApprovedByRole} tarafından onaylandı.";
        var metadata = detail is not null ? JsonSerializer.Serialize(detail, JsonOptions) : null;

        // BR-5: ExpenseApproved -> notify Personnel
        var notification = Notification.Create(
            evt.TenantId,
            evt.EventId,
            evt.ExpenseId,
            recipientUserId: evt.RequestedByUserId,
            recipientRole: StaticRoles.Personel,
            recipientEmail: detail?.RequestedByEmail ?? evt.RequestedByEmail,
            NotificationType.ExpenseApproved,
            NotificationChannel.Email,
            title,
            message,
            metadata);

        await ProcessExpenseCreatedCommandHandler.DispatchAndSaveAsync(
            notification, notificationSender, notificationRepository, unitOfWork, dateTimeProvider, cancellationToken);

        logger.LogInformation(
            "Processed ExpenseApproved event {EventId} -> Notification {NotificationId} ({Status}) for Expense {ExpenseId} in Tenant {TenantId} | ApprovedByRole={ApprovedByRole} Enriched={Enriched}",
            evt.EventId, notification.Id, notification.Status, evt.ExpenseId, evt.TenantId, evt.ApprovedByRole, detail is not null);

        return Result.Success();
    }
}

public sealed class ProcessExpenseRejectedCommandHandler(
    ITenantContext tenantContext,
    ICorrelationContext correlationContext,
    IDateTimeProvider dateTimeProvider,
    INotificationRepository notificationRepository,
    IExpenseApiClient expenseApiClient,
    INotificationSender notificationSender,
    IUnitOfWork unitOfWork,
    ILogger<ProcessExpenseRejectedCommandHandler> logger)
    : IRequestHandler<ProcessExpenseRejectedCommand, Result>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<Result> Handle(ProcessExpenseRejectedCommand request, CancellationToken cancellationToken)
    {
        var evt = request.Event;
        tenantContext.SetTenant(evt.TenantId);
        correlationContext.SetCorrelationId(evt.CorrelationId);

        if (await notificationRepository.ExistsBySourceEventIdAsync(evt.EventId, cancellationToken))
        {
            logger.LogInformation("Duplicate ExpenseRejected event {EventId} skipped.", evt.EventId);
            return Result.Success();
        }

        var detail = await expenseApiClient.GetExpenseDetailAsync(
            evt.ExpenseId, evt.TenantId, evt.CorrelationId, cancellationToken);

        var reason = detail?.RejectionReason ?? evt.RejectionReason;
        var title = "Harcama Talebiniz Reddedildi";
        var message = $"Harcama talebiniz {evt.RejectedByRole} tarafından reddedildi. Red nedeni: {reason}";
        var metadata = detail is not null ? JsonSerializer.Serialize(detail, JsonOptions) : null;

        // BR-5: ExpenseRejected -> notify Personnel
        var notification = Notification.Create(
            evt.TenantId,
            evt.EventId,
            evt.ExpenseId,
            recipientUserId: evt.RequestedByUserId,
            recipientRole: StaticRoles.Personel,
            recipientEmail: detail?.RequestedByEmail ?? evt.RequestedByEmail,
            NotificationType.ExpenseRejected,
            NotificationChannel.Email,
            title,
            message,
            metadata);

        await ProcessExpenseCreatedCommandHandler.DispatchAndSaveAsync(
            notification, notificationSender, notificationRepository, unitOfWork, dateTimeProvider, cancellationToken);

        logger.LogInformation(
            "Processed ExpenseRejected event {EventId} -> Notification {NotificationId} ({Status}) for Expense {ExpenseId} in Tenant {TenantId} | RejectedByRole={RejectedByRole} Enriched={Enriched}",
            evt.EventId, notification.Id, notification.Status, evt.ExpenseId, evt.TenantId, evt.RejectedByRole, detail is not null);

        return Result.Success();
    }
}
