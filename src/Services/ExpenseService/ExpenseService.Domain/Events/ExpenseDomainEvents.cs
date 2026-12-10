using BuildingBlocks.Domain.Primitives;

namespace ExpenseService.Domain.Events;

public sealed record ExpenseCreatedDomainEvent(
    Guid EventId,
    DateTime OccurredOnUtc,
    Guid TenantId,
    Guid ExpenseId,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    string Category,
    decimal Amount,
    string Currency,
    decimal AmountInTry,
    string Description) : IDomainEvent;

public sealed record ExpenseApprovedDomainEvent(
    Guid EventId,
    DateTime OccurredOnUtc,
    Guid TenantId,
    Guid ExpenseId,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    Guid ApprovedByUserId,
    string ApprovedByRole,
    decimal Amount,
    string Currency,
    DateTime ApprovedAtUtc) : IDomainEvent;

public sealed record ExpenseRejectedDomainEvent(
    Guid EventId,
    DateTime OccurredOnUtc,
    Guid TenantId,
    Guid ExpenseId,
    Guid RequestedByUserId,
    string RequestedByName,
    string RequestedByEmail,
    Guid RejectedByUserId,
    string RejectedByRole,
    string RejectionReason,
    DateTime RejectedAtUtc) : IDomainEvent;
