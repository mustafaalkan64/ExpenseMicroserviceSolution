using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Events;
using ExpenseService.Domain.ValueObjects;

namespace ExpenseService.Domain.Entities;

public sealed class ExpenseRequest : AggregateRoot
{
    public const decimal DualApprovalThresholdTry = 5_000m;

    public Guid RequestedByUserId { get; private set; }
    public string RequestedByFullName { get; private set; } = string.Empty;
    public string RequestedByEmail { get; private set; } = string.Empty;
    public ExpenseCategory Category { get; private set; }
    public Money Money { get; private set; } = null!;
    public decimal AmountInTry { get; private set; }
    public ExpenseDescription Description { get; private set; } = null!;
    public ExpenseStatus Status { get; private set; }
    public ApprovalStage ApprovalStage { get; private set; }

    public Guid? HrApprovedBy { get; private set; }
    public DateTime? HrApprovedAt { get; private set; }
    public Guid? AdminApprovedBy { get; private set; }
    public DateTime? AdminApprovedAt { get; private set; }
    public Guid? RejectedBy { get; private set; }
    public DateTime? RejectedAt { get; private set; }
    public RejectionReason? RejectionReason { get; private set; }

    public bool RequiresAdminApproval => AmountInTry > DualApprovalThresholdTry;

    private ExpenseRequest() { }

    private ExpenseRequest(
        Guid id,
        Guid tenantId,
        Guid requestedByUserId,
        string requestedByFullName,
        string requestedByEmail,
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description)
        : base(id, tenantId)
    {
        RequestedByUserId = requestedByUserId;
        RequestedByFullName = string.IsNullOrWhiteSpace(requestedByFullName) ? "Personel" : requestedByFullName.Trim();
        RequestedByEmail = requestedByEmail?.Trim() ?? string.Empty;
        Category = category;
        Money = money;
        AmountInTry = decimal.Round(amountInTry, 2, MidpointRounding.AwayFromZero);
        Description = description;
        Status = ExpenseStatus.Draft;
        ApprovalStage = ApprovalStage.None;
    }

    public static Result<ExpenseRequest> TryCreate(
        Guid tenantId,
        Guid requestedByUserId,
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description,
        Guid? id = null,
        string requestedByFullName = "Personel",
        string requestedByEmail = "")
    {
        if (tenantId == Guid.Empty)
            return Error.Failure("invalid_tenant", "Tenant bilgisi zorunludur.");

        if (requestedByUserId == Guid.Empty)
            return Error.Failure("invalid_requester", "Talep sahibi kullanıcı bilgisi zorunludur.");

        if (!Enum.IsDefined(category))
            return Error.Failure("invalid_category", "Geçerli bir harcama kategorisi seçilmelidir.");

        if (amountInTry <= 0)
            return Error.Failure("invalid_amount_try", "TRY karşılığı sıfırdan büyük olmalıdır.");

        return new ExpenseRequest(
            id ?? Guid.NewGuid(),
            tenantId,
            requestedByUserId,
            requestedByFullName,
            requestedByEmail,
            category,
            money,
            amountInTry,
            description);
    }

    public static ExpenseRequest Create(
        Guid tenantId,
        Guid requestedByUserId,
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description,
        Guid? id = null,
        string requestedByFullName = "Personel",
        string requestedByEmail = "")
    {
        var result = TryCreate(
            tenantId,
            requestedByUserId,
            category,
            money,
            amountInTry,
            description,
            id,
            requestedByFullName,
            requestedByEmail);
        return result.IsSuccess
            ? result.Value
            : throw new DomainException(result.Error.Message, result.Error.Code);
    }

    public Result UpdateDraft(
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description,
        Guid actingUserId)
    {
        if (Status != ExpenseStatus.Draft)
            return Error.Failure("invalid_status", "Yalnızca taslak (Draft) durumundaki talepler güncellenebilir.");

        if (RequestedByUserId != actingUserId)
            return Error.Forbidden("Yalnızca kendi harcama taleplerinizi güncelleyebilirsiniz.");

        if (!Enum.IsDefined(category))
            return Error.Failure("invalid_category", "Geçerli bir harcama kategorisi seçilmelidir.");

        if (amountInTry <= 0)
            return Error.Failure("invalid_amount_try", "TRY karşılığı sıfırdan büyük olmalıdır.");

        Category = category;
        Money = money;
        AmountInTry = decimal.Round(amountInTry, 2, MidpointRounding.AwayFromZero);
        Description = description;
        return Result.Success();
    }

    public Result Submit(Guid actingUserId, string requesterFullName, string requesterEmail, DateTime nowUtc)
    {
        if (Status != ExpenseStatus.Draft)
            return Error.Failure("invalid_status", "Yalnızca taslak (Draft) durumundaki talepler onaya gönderilebilir.");

        if (RequestedByUserId != actingUserId)
            return Error.Forbidden("Yalnızca kendi harcama taleplerinizi onaya gönderebilirsiniz.");

        Status = ExpenseStatus.Pending;
        ApprovalStage = ApprovalStage.PendingHr;

        RaiseDomainEvent(new ExpenseCreatedDomainEvent(
            Guid.NewGuid(),
            nowUtc,
            TenantId,
            Id,
            RequestedByUserId,
            requesterFullName,
            requesterEmail,
            Category.ToString(),
            Money.Amount,
            Money.Currency.ToString(),
            AmountInTry,
            Description.Value));

        return Result.Success();
    }

    public Result Approve(
        Guid actorUserId,
        IReadOnlyCollection<string> actorRoles,
        string requesterFullName,
        string requesterEmail,
        DateTime nowUtc)
    {
        if (Status != ExpenseStatus.Pending)
            return Error.Failure("invalid_status", "Yalnızca onay bekleyen (Pending) talepler onaylanabilir.");

        var isHr = actorRoles.Contains("HR", StringComparer.OrdinalIgnoreCase);
        var isAdmin = actorRoles.Contains("Admin", StringComparer.OrdinalIgnoreCase);

        if (!isHr && !isAdmin)
            return Error.Forbidden("Harcama taleplerini yalnızca HR ve Admin onaylayabilir.");

        if (ApprovalStage == ApprovalStage.PendingHr)
        {
            if (!isHr)
                return Error.Forbidden(
                    RequiresAdminApproval
                        ? "5.000 TL üzeri harcamalarda önce HR onayı tamamlanmalıdır."
                        : "5.000 TL ve altı harcamalar yalnızca HR tarafından onaylanabilir.");

            HrApprovedBy = actorUserId;
            HrApprovedAt = nowUtc;

            if (!RequiresAdminApproval)
            {
                Status = ExpenseStatus.Approved;
                ApprovalStage = ApprovalStage.Completed;

                RaiseDomainEvent(new ExpenseApprovedDomainEvent(
                    Guid.NewGuid(),
                    nowUtc,
                    TenantId,
                    Id,
                    RequestedByUserId,
                    requesterFullName,
                    requesterEmail,
                    actorUserId,
                    "HR",
                    Money.Amount,
                    Money.Currency.ToString(),
                    nowUtc));
            }
            else
            {
                // Sequential approval: moves to PendingAdmin while overall status remains Pending
                ApprovalStage = ApprovalStage.PendingAdmin;
            }

            return Result.Success();
        }

        if (ApprovalStage == ApprovalStage.PendingAdmin)
        {
            if (!isAdmin)
                return Error.Forbidden("5.000 TL üzeri harcamaların ikinci onay adımı Admin tarafından yapılmalıdır.");

            AdminApprovedBy = actorUserId;
            AdminApprovedAt = nowUtc;
            Status = ExpenseStatus.Approved;
            ApprovalStage = ApprovalStage.Completed;

            RaiseDomainEvent(new ExpenseApprovedDomainEvent(
                Guid.NewGuid(),
                nowUtc,
                TenantId,
                Id,
                RequestedByUserId,
                requesterFullName,
                requesterEmail,
                actorUserId,
                "Admin",
                Money.Amount,
                Money.Currency.ToString(),
                nowUtc));

            return Result.Success();
        }

        return Error.Failure("invalid_approval_stage", "Harcama talebi onaylanabilir bir aşamada değil.");
    }

    public Result Reject(
        Guid actorUserId,
        IReadOnlyCollection<string> actorRoles,
        RejectionReason reason,
        string requesterFullName,
        string requesterEmail,
        DateTime nowUtc)
    {
        if (Status != ExpenseStatus.Pending)
            return Error.Failure("invalid_status", "Yalnızca onay bekleyen (Pending) talepler reddedilebilir.");

        var isHr = actorRoles.Contains("HR", StringComparer.OrdinalIgnoreCase);
        var isAdmin = actorRoles.Contains("Admin", StringComparer.OrdinalIgnoreCase);

        if (!isHr && !isAdmin)
            return Error.Forbidden("Harcama taleplerini yalnızca HR ve Admin reddedebilir.");

        string actingRole;
        if (ApprovalStage == ApprovalStage.PendingHr)
        {
            if (!isHr)
                return Error.Forbidden("HR onay aşamasındaki talepler yalnızca HR tarafından reddedilebilir.");
            actingRole = "HR";
        }
        else if (ApprovalStage == ApprovalStage.PendingAdmin)
        {
            if (!isAdmin)
                return Error.Forbidden("Admin onay aşamasındaki talepler yalnızca Admin tarafından reddedilebilir.");
            actingRole = "Admin";
        }
        else
        {
            return Error.Failure("invalid_approval_stage", "Harcama talebi reddedilebilir bir aşamada değil.");
        }

        Status = ExpenseStatus.Rejected;
        ApprovalStage = ApprovalStage.Rejected;
        RejectedBy = actorUserId;
        RejectedAt = nowUtc;
        RejectionReason = reason;

        RaiseDomainEvent(new ExpenseRejectedDomainEvent(
            Guid.NewGuid(),
            nowUtc,
            TenantId,
            Id,
            RequestedByUserId,
            requesterFullName,
            requesterEmail,
            actorUserId,
            actingRole,
            reason.Value,
            nowUtc));

        return Result.Success();
    }

    public Result EnsureCanSoftDelete(Guid actingUserId, bool isAdmin)
    {
        if (isAdmin) return Result.Success();

        if (RequestedByUserId != actingUserId)
            return Error.Forbidden("Yalnızca kendi harcama taleplerinizi silebilirsiniz.");

        if (Status != ExpenseStatus.Draft)
            return Error.Failure("invalid_status", "Onaya gönderilmiş harcama talepleri yalnızca Admin tarafından silinebilir.");

        return Result.Success();
    }
}
