using ExpenseService.Domain.Entities;

namespace ExpenseService.Application.Features.Expenses.Common;

public sealed record ExpenseResponse(
    Guid Id,
    Guid TenantId,
    Guid RequestedByUserId,
    string Category,
    decimal Amount,
    string Currency,
    decimal AmountInTry,
    bool RequiresAdminApproval,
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
    DateTime CreatedAt,
    DateTime? UpdatedAt)
{
    public static ExpenseResponse FromEntity(ExpenseRequest entity) => new(
        entity.Id,
        entity.TenantId,
        entity.RequestedByUserId,
        entity.Category.ToString(),
        entity.Money.Amount,
        entity.Money.Currency.ToString(),
        entity.AmountInTry,
        entity.RequiresAdminApproval,
        entity.Description.Value,
        entity.Status.ToString(),
        entity.ApprovalStage.ToString(),
        entity.HrApprovedBy,
        entity.HrApprovedAt,
        entity.AdminApprovedBy,
        entity.AdminApprovedAt,
        entity.RejectedBy,
        entity.RejectedAt,
        entity.RejectionReason?.Value,
        entity.CreatedAt,
        entity.UpdatedAt);
}
