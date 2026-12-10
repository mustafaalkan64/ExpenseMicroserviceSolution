using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;
using BuildingBlocks.Domain.Results;
using NotificationService.Domain.Enums;

namespace NotificationService.Domain.Entities;

public sealed class Notification : AggregateRoot
{
    public Guid SourceEventId { get; private set; }
    public Guid ExpenseId { get; private set; }
    public Guid? RecipientUserId { get; private set; }
    public string? RecipientRole { get; private set; }
    public string? RecipientEmail { get; private set; }
    public NotificationType Type { get; private set; }
    public NotificationChannel Channel { get; private set; }
    public NotificationStatus Status { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public string Message { get; private set; } = string.Empty;
    public string? EnrichedMetadataJson { get; private set; }
    public bool IsRead { get; private set; }
    public DateTime? ReadAt { get; private set; }
    public DateTime? SentAt { get; private set; }
    public string? FailureReason { get; private set; }

    private Notification() { }

    private Notification(
        Guid id,
        Guid tenantId,
        Guid sourceEventId,
        Guid expenseId,
        Guid? recipientUserId,
        string? recipientRole,
        string? recipientEmail,
        NotificationType type,
        NotificationChannel channel,
        string title,
        string message,
        string? enrichedMetadataJson)
        : base(id, tenantId)
    {
        SourceEventId = sourceEventId;
        ExpenseId = expenseId;
        RecipientUserId = recipientUserId;
        RecipientRole = recipientRole;
        RecipientEmail = recipientEmail;
        Type = type;
        Channel = channel;
        Title = title;
        Message = message;
        EnrichedMetadataJson = enrichedMetadataJson;
        Status = NotificationStatus.Pending;
        IsRead = false;
    }

    public static Notification Create(
        Guid tenantId,
        Guid sourceEventId,
        Guid expenseId,
        Guid? recipientUserId,
        string? recipientRole,
        string? recipientEmail,
        NotificationType type,
        NotificationChannel channel,
        string title,
        string message,
        string? enrichedMetadataJson = null)
    {
        if (sourceEventId == Guid.Empty)
            throw new DomainException("SourceEventId boş olamaz.");

        if (expenseId == Guid.Empty)
            throw new DomainException("ExpenseId boş olamaz.");

        if (recipientUserId is null && string.IsNullOrWhiteSpace(recipientRole))
            throw new DomainException("Alıcı kullanıcı veya alıcı rolü belirtilmelidir.");

        if (string.IsNullOrWhiteSpace(title))
            throw new DomainException("Bildirim başlığı boş olamaz.");

        if (string.IsNullOrWhiteSpace(message))
            throw new DomainException("Bildirim içeriği boş olamaz.");

        return new Notification(
            Guid.NewGuid(),
            tenantId,
            sourceEventId,
            expenseId,
            recipientUserId,
            recipientRole?.Trim(),
            recipientEmail?.Trim(),
            type,
            channel,
            title.Trim(),
            message.Trim(),
            enrichedMetadataJson);
    }

    public void MarkSent(DateTime sentAtUtc)
    {
        Status = NotificationStatus.Sent;
        SentAt = sentAtUtc;
        FailureReason = null;
    }

    public void MarkFailed(string reason)
    {
        Status = NotificationStatus.Failed;
        FailureReason = reason;
    }

    public Result MarkAsRead(Guid actingUserId, IReadOnlyCollection<string> actingRoles, DateTime readAtUtc)
    {
        var access = EnsureCanAccess(actingUserId, actingRoles);
        if (access.IsFailure)
            return access;

        if (IsRead) return Result.Success();
        IsRead = true;
        ReadAt = readAtUtc;
        return Result.Success();
    }

    public Result EnsureCanAccess(Guid actingUserId, IReadOnlyCollection<string> actingRoles)
    {
        if (actingRoles.Contains("Admin", StringComparer.OrdinalIgnoreCase))
            return Result.Success();

        if (RecipientUserId.HasValue)
        {
            return RecipientUserId.Value == actingUserId
                ? Result.Success()
                : Error.Forbidden("Bu bildirime erişim yetkiniz bulunmamaktadır.");
        }

        if (!string.IsNullOrWhiteSpace(RecipientRole) &&
            actingRoles.Contains(RecipientRole, StringComparer.OrdinalIgnoreCase))
            return Result.Success();

        return Error.Forbidden("Bu bildirime erişim yetkiniz bulunmamaktadır.");
    }
}
