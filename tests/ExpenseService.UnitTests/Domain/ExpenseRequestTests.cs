using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Events;
using ExpenseService.Domain.ValueObjects;
using FluentAssertions;

namespace ExpenseService.UnitTests.Domain;

public sealed class ExpenseRequestTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid RequesterId = Guid.NewGuid();
    private static readonly Guid HrUserId = Guid.NewGuid();
    private static readonly Guid AdminUserId = Guid.NewGuid();
    private const string ValidDescription = "Müşteri toplantısı için İstanbul - Ankara uçak bileti ve konaklama harcaması.";

    [Fact]
    public void Create_WithDescriptionShorterThan20Chars_ShouldThrowDomainException()
    {
        var act = () => ExpenseDescription.Create("Çok kısa açıklama");
        act.Should().Throw<DomainException>().Where(e => e.Code == "description_too_short");
    }

    [Fact]
    public void Create_WithZeroOrNegativeAmount_ShouldThrowDomainException()
    {
        var act = () => Money.Create(0, Currency.TRY);
        act.Should().Throw<DomainException>().Where(e => e.Code == "invalid_amount");
    }

    [Fact]
    public void Submit_FromDraft_ShouldTransitionToPendingHrAndRaiseExpenseCreatedEvent()
    {
        var expense = CreateExpense(3_000m);

        expense.Status.Should().Be(ExpenseStatus.Draft);
        expense.Submit(RequesterId, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        expense.Status.Should().Be(ExpenseStatus.Pending);
        expense.ApprovalStage.Should().Be(ApprovalStage.PendingHr);
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseCreatedDomainEvent>();
    }

    [Fact]
    public void Approve_UnderOrEqual5000Try_ByHr_ShouldApproveImmediatelyAndRaiseEvent()
    {
        var expense = CreateSubmittedExpense(5_000m);
        expense.ClearDomainEvents();

        expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        expense.Status.Should().Be(ExpenseStatus.Approved);
        expense.ApprovalStage.Should().Be(ApprovalStage.Completed);
        expense.HrApprovedBy.Should().Be(HrUserId);
        expense.AdminApprovedBy.Should().BeNull();
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseApprovedDomainEvent>();
    }

    [Fact]
    public void Approve_Over5000Try_ByAdminBeforeHr_ShouldThrowForbiddenException()
    {
        var expense = CreateSubmittedExpense(7_500m);

        var act = () => expense.Approve(AdminUserId, ["Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        act.Should().Throw<ForbiddenException>()
            .WithMessage("*önce HR onayı*");
    }

    [Fact]
    public void Approve_Over5000Try_SequentialHrThenAdmin_ShouldApproveAndRaiseEventOnAdminStep()
    {
        var expense = CreateSubmittedExpense(7_500m);
        expense.ClearDomainEvents();

        // Step 1: HR approves -> moves to PendingAdmin, status remains Pending
        expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        expense.Status.Should().Be(ExpenseStatus.Pending);
        expense.ApprovalStage.Should().Be(ApprovalStage.PendingAdmin);
        expense.HrApprovedBy.Should().Be(HrUserId);
        expense.DomainEvents.Should().BeEmpty();

        // Step 2: Admin approves -> Approved + ExpenseApprovedDomainEvent
        expense.Approve(AdminUserId, ["Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        expense.Status.Should().Be(ExpenseStatus.Approved);
        expense.ApprovalStage.Should().Be(ApprovalStage.Completed);
        expense.AdminApprovedBy.Should().Be(AdminUserId);
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseApprovedDomainEvent>();
    }

    [Fact]
    public void Reject_WithShortReason_ShouldThrowDomainException()
    {
        var act = () => RejectionReason.Create("Kısa red");
        act.Should().Throw<DomainException>().Where(e => e.Code == "rejection_reason_too_short");
    }

    [Fact]
    public void Reject_ByHr_WithValidReason_ShouldRejectAndRaiseEvent()
    {
        var expense = CreateSubmittedExpense(2_000m);
        expense.ClearDomainEvents();
        var reason = RejectionReason.Create("Fatura bilgileri eksik ve şirket politikasına uygun değil.");

        expense.Reject(HrUserId, ["HR"], reason, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        expense.Status.Should().Be(ExpenseStatus.Rejected);
        expense.ApprovalStage.Should().Be(ApprovalStage.Rejected);
        expense.RejectionReason!.Value.Should().Be(reason.Value);
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseRejectedDomainEvent>();
    }

    [Fact]
    public void Approve_ByPersonel_ShouldThrowForbiddenException()
    {
        var expense = CreateSubmittedExpense(1_000m);

        var act = () => expense.Approve(RequesterId, ["Personel"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        act.Should().Throw<ForbiddenException>();
    }

    private static ExpenseRequest CreateExpense(decimal amountTry) =>
        ExpenseRequest.Create(
            TenantId,
            RequesterId,
            ExpenseCategory.Travel,
            Money.Create(amountTry, Currency.TRY),
            amountTry,
            ExpenseDescription.Create(ValidDescription));

    private static ExpenseRequest CreateSubmittedExpense(decimal amountTry)
    {
        var expense = CreateExpense(amountTry);
        expense.Submit(RequesterId, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        return expense;
    }
}
