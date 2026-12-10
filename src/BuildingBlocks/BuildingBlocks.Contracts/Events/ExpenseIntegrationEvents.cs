namespace BuildingBlocks.Contracts.Events;

public interface IIntegrationEvent
{
    Guid EventId { get; }
    DateTime OccurredOnUtc { get; }
    Guid TenantId { get; }
    string CorrelationId { get; }
}

public sealed record ExpenseCreatedIntegrationEvent(
    Guid EventId,
    DateTime OccurredOnUtc,
    Guid TenantId,
    string CorrelationId,
    Guid ExpenseId,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    string Category,
    decimal Amount,
    string Currency,
    decimal AmountInTry,
    string Description) : IIntegrationEvent;

public sealed record ExpenseApprovedIntegrationEvent(
    Guid EventId,
    DateTime OccurredOnUtc,
    Guid TenantId,
    string CorrelationId,
    Guid ExpenseId,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    Guid ApprovedByUserId,
    string ApprovedByRole,
    decimal Amount,
    string Currency,
    DateTime ApprovedAtUtc) : IIntegrationEvent;

public sealed record ExpenseRejectedIntegrationEvent(
    Guid EventId,
    DateTime OccurredOnUtc,
    Guid TenantId,
    string CorrelationId,
    Guid ExpenseId,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    Guid RejectedByUserId,
    string RejectedByRole,
    string RejectionReason,
    DateTime RejectedAtUtc) : IIntegrationEvent;
