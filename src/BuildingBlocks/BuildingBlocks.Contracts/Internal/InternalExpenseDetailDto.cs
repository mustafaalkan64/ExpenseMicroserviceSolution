namespace BuildingBlocks.Contracts.Internal;

public sealed record InternalExpenseDetailDto(
    Guid Id,
    Guid TenantId,
    Guid RequestedByUserId,
    string RequestedByFullName,
    string RequestedByEmail,
    string Category,
    decimal Amount,
    string Currency,
    decimal AmountInTry,
    string Description,
    string Status,
    string ApprovalStage,
    Guid? HrApprovedBy,
    DateTime? HrApprovedAt,
    Guid? AdminApprovedBy,
    DateTime? AdminApprovedAt,
    Guid? RejectedBy,
    DateTime? RejectedAt,
    string? RejectionReason,
    DateTime CreatedAt);
