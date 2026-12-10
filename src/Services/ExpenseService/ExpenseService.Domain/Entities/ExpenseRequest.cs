using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Events;
using ExpenseService.Domain.ValueObjects;

namespace ExpenseService.Domain.Entities;

public sealed class ExpenseRequest : AggregateRoot
{
    public const decimal DualApprovalThresholdTry = 5_000m;

    public Guid RequestedByUserId { get; private set; }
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
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description)
        : base(id, tenantId)
    {
        RequestedByUserId = requestedByUserId;
        Category = category;
        Money = money;
        AmountInTry = decimal.Round(amountInTry, 2, MidpointRounding.AwayFromZero);
        Description = description;
        Status = ExpenseStatus.Draft;
        ApprovalStage = ApprovalStage.None;
    }

    public static ExpenseRequest Create(
        Guid tenantId,
        Guid requestedByUserId,
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description,
        Guid? id = null)
    {
        if (requestedByUserId == Guid.Empty)
            throw new DomainException("Talep sahibi kullanıcı bilgisi zorunludur.");

        if (!Enum.IsDefined(category))
            throw new DomainException("Geçerli bir harcama kategorisi seçilmelidir.", "invalid_category");

        if (amountInTry <= 0)
            throw new DomainException("TRY karşılığı sıfırdan büyük olmalıdır.");

        return new ExpenseRequest(
            id ?? Guid.NewGuid(),
            tenantId,
            requestedByUserId,
            category,
            money,
            amountInTry,
            description);
    }

    public void UpdateDraft(
        ExpenseCategory category,
        Money money,
        decimal amountInTry,
        ExpenseDescription description,
        Guid actingUserId)
    {
        if (Status != ExpenseStatus.Draft)
            throw new DomainException("Yalnızca taslak (Draft) durumundaki talepler güncellenebilir.", "invalid_status");

        if (RequestedByUserId != actingUserId)
            throw new ForbiddenException("Yalnızca kendi harcama taleplerinizi güncelleyebilirsiniz.");

        if (!Enum.IsDefined(category))
            throw new DomainException("Geçerli bir harcama kategorisi seçilmelidir.", "invalid_category");

        Category = category;
        Money = money;
        AmountInTry = decimal.Round(amountInTry, 2, MidpointRounding.AwayFromZero);
        Description = description;
    }

    public void Submit(Guid actingUserId, string requesterFullName, string requesterEmail, DateTime nowUtc)
    {
        if (Status != ExpenseStatus.Draft)
            throw new DomainException("Yalnızca taslak (Draft) durumundaki talepler onaya gönderilebilir.", "invalid_status");

        if (RequestedByUserId != actingUserId)
            throw new ForbiddenException("Yalnızca kendi harcama taleplerinizi onaya gönderebilirsiniz.");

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
    }

    public void Approve(
        Guid actorUserId,
        IReadOnlyCollection<string> actorRoles,
        string requesterFullName,
        string requesterEmail,
        DateTime nowUtc)
    {
        if (Status != ExpenseStatus.Pending)
            throw new DomainException("Yalnızca onay bekleyen (Pending) talepler onaylanabilir.", "invalid_status");

        var isHr = actorRoles.Contains("HR", StringComparer.OrdinalIgnoreCase);
        var isAdmin = actorRoles.Contains("Admin", StringComparer.OrdinalIgnoreCase);

        if (!isHr && !isAdmin)
            throw new ForbiddenException("Harcama taleplerini yalnızca HR ve Admin onaylayabilir.");

        if (ApprovalStage == ApprovalStage.PendingHr)
        {
            if (!isHr)
                throw new ForbiddenException(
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

            return;
        }

        if (ApprovalStage == ApprovalStage.PendingAdmin)
        {
            if (!isAdmin)
                throw new ForbiddenException("5.000 TL üzeri harcamaların ikinci onay adımı Admin tarafından yapılmalıdır.");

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
            return;
        }

        throw new DomainException("Harcama talebi onaylanabilir bir aşamada değil.", "invalid_approval_stage");
    }

    public void Reject(
        Guid actorUserId,
        IReadOnlyCollection<string> actorRoles,
        RejectionReason reason,
        string requesterFullName,
        string requesterEmail,
        DateTime nowUtc)
    {
        if (Status != ExpenseStatus.Pending)
            throw new DomainException("Yalnızca onay bekleyen (Pending) talepler reddedilebilir.", "invalid_status");

        var isHr = actorRoles.Contains("HR", StringComparer.OrdinalIgnoreCase);
        var isAdmin = actorRoles.Contains("Admin", StringComparer.OrdinalIgnoreCase);

        if (!isHr && !isAdmin)
            throw new ForbiddenException("Harcama taleplerini yalnızca HR ve Admin reddedebilir.");

        string actingRole;
        if (ApprovalStage == ApprovalStage.PendingHr)
        {
            if (!isHr)
                throw new ForbiddenException("HR onay aşamasındaki talepler yalnızca HR tarafından reddedilebilir.");
            actingRole = "HR";
        }
        else if (ApprovalStage == ApprovalStage.PendingAdmin)
        {
            if (!isAdmin)
                throw new ForbiddenException("Admin onay aşamasındaki talepler yalnızca Admin tarafından reddedilebilir.");
            actingRole = "Admin";
        }
        else
        {
            throw new DomainException("Harcama talebi reddedilebilir bir aşamada değil.", "invalid_approval_stage");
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
    }

    public void EnsureCanSoftDelete(Guid actingUserId, bool isAdmin)
    {
        if (isAdmin) return;

        if (RequestedByUserId != actingUserId)
            throw new ForbiddenException("Yalnızca kendi harcama taleplerinizi silebilirsiniz.");

        if (Status != ExpenseStatus.Draft)
            throw new DomainException("Onaya gönderilmiş harcama talepleri yalnızca Admin tarafından silinebilir.");
    }
}
