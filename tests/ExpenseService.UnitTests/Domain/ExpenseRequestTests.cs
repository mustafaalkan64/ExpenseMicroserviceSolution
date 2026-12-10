using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Results;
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
    private static readonly Guid OtherUserId = Guid.NewGuid();
    private static readonly Guid HrUserId = Guid.NewGuid();
    private static readonly Guid AdminUserId = Guid.NewGuid();
    private const string ValidDescription = "Müşteri toplantısı için İstanbul - Ankara uçak bileti ve konaklama harcaması.";

    // --- Value Object Happy Paths & Edge Cases ---

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("19 karakterlik met.")]
    public void ExpenseDescription_ShorterThan20Chars_ShouldFail(string input)
    {
        var result = ExpenseDescription.TryCreate(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("description_too_short");
    }

    [Fact]
    public void ExpenseDescription_Exact20Chars_ShouldSucceed()
    {
        var exact20 = new string('a', 20);
        var result = ExpenseDescription.TryCreate(exact20);

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().HaveLength(20);
    }

    [Fact]
    public void ExpenseDescription_Over1000Chars_ShouldFail()
    {
        var result = ExpenseDescription.TryCreate(new string('a', 1001));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("description_too_long");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void Money_ZeroOrNegativeAmount_ShouldFail(decimal amount)
    {
        var result = Money.TryCreate(amount, Currency.TRY);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_amount");
    }

    [Fact]
    public void Money_InvalidCurrency_ShouldFail()
    {
        var result = Money.TryCreate(100m, (Currency)999);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_currency");
    }

    [Fact]
    public void Money_ShouldRoundToTwoDecimalsAndSupportValueEquality()
    {
        var m1 = Money.TryCreate(100.555m, Currency.EUR).Value;
        var m2 = Money.TryCreate(100.56m, Currency.EUR).Value;

        m1.Amount.Should().Be(100.56m);
        (m1 == m2).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("123456789")]
    public void RejectionReason_ShorterThan10Chars_ShouldFail(string input)
    {
        var result = RejectionReason.TryCreate(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("rejection_reason_too_short");
    }

    [Fact]
    public void RejectionReason_Exact10Chars_ShouldSucceed()
    {
        var result = RejectionReason.TryCreate("1234567890");
        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void RejectionReason_Over500Chars_ShouldFail()
    {
        var result = RejectionReason.TryCreate(new string('x', 501));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("rejection_reason_too_long");
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    [InlineData("user@domain")]
    public void EmailAddress_InvalidFormat_ShouldFail(string input)
    {
        var result = EmailAddress.TryCreate(input);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_email");
    }

    [Fact]
    public void EmailAddress_ShouldNormalizeCaseAndWhitespace()
    {
        var result = EmailAddress.TryCreate("  HR@ACME.COM  ");

        result.IsSuccess.Should().BeTrue();
        result.Value.Value.Should().Be("hr@acme.com");
    }

    // --- ExpenseRequest Creation & Draft Updates ---

    [Fact]
    public void TryCreate_WithInvalidInputs_ShouldReturnFailure()
    {
        var money = Money.Create(100m, Currency.TRY);
        var desc = ExpenseDescription.Create(ValidDescription);

        ExpenseRequest.TryCreate(Guid.Empty, RequesterId, ExpenseCategory.Travel, money, 100m, desc)
            .IsFailure.Should().BeTrue();
        ExpenseRequest.TryCreate(TenantId, Guid.Empty, ExpenseCategory.Travel, money, 100m, desc)
            .IsFailure.Should().BeTrue();
        ExpenseRequest.TryCreate(TenantId, RequesterId, (ExpenseCategory)99, money, 100m, desc)
            .Error.Code.Should().Be("invalid_category");
        ExpenseRequest.TryCreate(TenantId, RequesterId, ExpenseCategory.Travel, money, 0m, desc)
            .Error.Code.Should().Be("invalid_amount_try");
    }

    [Fact]
    public void UpdateDraft_ByOwner_ShouldUpdateFields()
    {
        var expense = CreateExpense(1_000m);
        var newDesc = ExpenseDescription.Create("Güncellenmiş en az yirmi karakter uzunluğundaki açıklama.");
        var newMoney = Money.Create(200m, Currency.EUR);

        var result = expense.UpdateDraft(ExpenseCategory.Education, newMoney, 7_600m, newDesc, RequesterId);

        result.IsSuccess.Should().BeTrue();
        expense.Category.Should().Be(ExpenseCategory.Education);
        expense.Money.Should().Be(newMoney);
        expense.AmountInTry.Should().Be(7_600m);
        expense.RequiresAdminApproval.Should().BeTrue();
    }

    [Fact]
    public void UpdateDraft_ByNonOwner_ShouldReturnForbidden()
    {
        var expense = CreateExpense(1_000m);

        var result = expense.UpdateDraft(
            ExpenseCategory.Supplies,
            Money.Create(500m, Currency.TRY),
            500m,
            ExpenseDescription.Create(ValidDescription),
            OtherUserId);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public void UpdateDraft_WhenAlreadyPending_ShouldReturnFailure()
    {
        var expense = CreateSubmittedExpense(1_000m);

        var result = expense.UpdateDraft(
            ExpenseCategory.Supplies,
            Money.Create(500m, Currency.TRY),
            500m,
            ExpenseDescription.Create(ValidDescription),
            RequesterId);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_status");
    }

    // --- Submit ---

    [Fact]
    public void Submit_FromDraft_ShouldTransitionToPendingHrAndRaiseExpenseCreatedEvent()
    {
        var expense = CreateExpense(3_000m);

        expense.Status.Should().Be(ExpenseStatus.Draft);
        var result = expense.Submit(RequesterId, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Pending);
        expense.ApprovalStage.Should().Be(ApprovalStage.PendingHr);
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseCreatedDomainEvent>();
    }

    [Fact]
    public void Submit_WhenAlreadyPending_ShouldReturnFailure()
    {
        var expense = CreateSubmittedExpense(3_000m);

        var result = expense.Submit(RequesterId, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_status");
    }

    [Fact]
    public void Submit_ByNonOwner_ShouldReturnForbidden()
    {
        var expense = CreateExpense(3_000m);

        var result = expense.Submit(OtherUserId, "Başka Kullanıcı", "other@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    // --- Approval Workflow (BR-4 Boundary & Sequential Rules) ---

    [Theory]
    [InlineData(1_000)]
    [InlineData(4_999.99)]
    [InlineData(5_000)]
    public void Approve_UnderOrEqual5000Try_ByHr_ShouldApproveImmediatelyAndRaiseEvent(decimal amountTry)
    {
        var expense = CreateSubmittedExpense(amountTry);
        expense.ClearDomainEvents();

        var result = expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Approved);
        expense.ApprovalStage.Should().Be(ApprovalStage.Completed);
        expense.HrApprovedBy.Should().Be(HrUserId);
        expense.AdminApprovedBy.Should().BeNull();
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseApprovedDomainEvent>();
    }

    [Fact]
    public void Approve_UnderOrEqual5000Try_ByAdminOnly_ShouldReturnForbidden()
    {
        var expense = CreateSubmittedExpense(5_000m);

        var result = expense.Approve(AdminUserId, ["Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public void Approve_Over5000Try_ByAdminBeforeHr_ShouldReturnForbidden()
    {
        var expense = CreateSubmittedExpense(5_000.01m);

        var result = expense.Approve(AdminUserId, ["Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
        result.Error.Message.Should().Contain("önce HR onayı");
    }

    [Fact]
    public void Approve_Over5000Try_SequentialHrThenAdmin_ShouldApproveAndRaiseEventOnAdminStep()
    {
        var expense = CreateSubmittedExpense(7_500m);
        expense.ClearDomainEvents();

        // Step 1: HR approves -> moves to PendingAdmin, status remains Pending
        var hrResult = expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        hrResult.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Pending);
        expense.ApprovalStage.Should().Be(ApprovalStage.PendingAdmin);
        expense.HrApprovedBy.Should().Be(HrUserId);
        expense.DomainEvents.Should().BeEmpty();

        // HR cannot approve the second stage
        var secondHrAttempt = expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        secondHrAttempt.IsFailure.Should().BeTrue();
        secondHrAttempt.Error.Type.Should().Be(ErrorType.Forbidden);

        // Step 2: Admin approves -> Approved + ExpenseApprovedDomainEvent
        var adminResult = expense.Approve(AdminUserId, ["Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        adminResult.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Approved);
        expense.ApprovalStage.Should().Be(ApprovalStage.Completed);
        expense.AdminApprovedBy.Should().Be(AdminUserId);
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseApprovedDomainEvent>();
    }

    [Fact]
    public void Approve_Over5000Try_MultiRoleHrAndAdminUser_ShouldCompleteInTwoSequentialCalls()
    {
        var multiRoleUserId = Guid.NewGuid();
        var expense = CreateSubmittedExpense(9_000m);
        expense.ClearDomainEvents();

        var step1 = expense.Approve(multiRoleUserId, ["HR", "Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        step1.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Pending);
        expense.ApprovalStage.Should().Be(ApprovalStage.PendingAdmin);

        var step2 = expense.Approve(multiRoleUserId, ["HR", "Admin"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        step2.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Approved);
        expense.ApprovalStage.Should().Be(ApprovalStage.Completed);
        expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseApprovedDomainEvent>();
    }

    [Fact]
    public void Approve_ByPersonel_ShouldReturnForbidden()
    {
        var expense = CreateSubmittedExpense(1_000m);

        var result = expense.Approve(RequesterId, ["Personel"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public void Approve_DraftExpense_ShouldReturnInvalidStatusFailure()
    {
        var expense = CreateExpense(1_000m);

        var result = expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_status");
    }

    // --- Reject Workflow ---

    [Fact]
    public void Reject_ByHrAtPendingHr_WithValidReason_ShouldRejectAndRaiseEvent()
    {
        var expense = CreateSubmittedExpense(2_000m);
        expense.ClearDomainEvents();
        var reason = RejectionReason.Create("Fatura bilgileri eksik ve şirket politikasına uygun değil.");

        var result = expense.Reject(HrUserId, ["HR"], reason, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Rejected);
        expense.ApprovalStage.Should().Be(ApprovalStage.Rejected);
        expense.RejectionReason!.Value.Should().Be(reason.Value);
        var evt = expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseRejectedDomainEvent>().Subject;
        evt.RejectedByRole.Should().Be("HR");
    }

    [Fact]
    public void Reject_ByAdminAtPendingHr_ShouldReturnForbidden()
    {
        var expense = CreateSubmittedExpense(6_000m);
        var reason = RejectionReason.Create("Yetersiz bütçe gerekçesiyle reddedildi.");

        var result = expense.Reject(AdminUserId, ["Admin"], reason, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public void Reject_ByAdminAtPendingAdmin_ShouldRejectAndRaiseEventWithAdminRole()
    {
        var expense = CreateSubmittedExpense(6_000m);
        expense.Approve(HrUserId, ["HR"], "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        expense.ClearDomainEvents();

        var reason = RejectionReason.Create("Bütçe limiti aşıldığı için üst yönetim tarafından reddedildi.");

        // HR cannot reject at PendingAdmin
        var hrReject = expense.Reject(HrUserId, ["HR"], reason, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        hrReject.IsFailure.Should().BeTrue();
        hrReject.Error.Type.Should().Be(ErrorType.Forbidden);

        // Admin rejects at PendingAdmin
        var adminReject = expense.Reject(AdminUserId, ["Admin"], reason, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);
        adminReject.IsSuccess.Should().BeTrue();
        expense.Status.Should().Be(ExpenseStatus.Rejected);
        var evt = expense.DomainEvents.Should().ContainSingle().Which.Should().BeOfType<ExpenseRejectedDomainEvent>().Subject;
        evt.RejectedByRole.Should().Be("Admin");
    }

    [Fact]
    public void Reject_DraftExpense_ShouldReturnInvalidStatusFailure()
    {
        var expense = CreateExpense(1_000m);
        var reason = RejectionReason.Create("Taslak talep reddedilemez testi.");

        var result = expense.Reject(HrUserId, ["HR"], reason, "Mehmet Kaya", "personel@acme.com", DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_status");
    }

    // --- Soft Delete Authorization Rules ---

    [Fact]
    public void EnsureCanSoftDelete_Rules_ShouldEnforceOwnerDraftOrAdmin()
    {
        var draft = CreateExpense(1_000m);
        var pending = CreateSubmittedExpense(1_000m);

        draft.EnsureCanSoftDelete(RequesterId, isAdmin: false).IsSuccess.Should().BeTrue();
        draft.EnsureCanSoftDelete(OtherUserId, isAdmin: false).Error.Type.Should().Be(ErrorType.Forbidden);
        pending.EnsureCanSoftDelete(RequesterId, isAdmin: false).Error.Code.Should().Be("invalid_status");
        pending.EnsureCanSoftDelete(AdminUserId, isAdmin: true).IsSuccess.Should().BeTrue();
    }

    // --- User Role Replacement (Soft Delete of Removed Roles) ---

    [Fact]
    public void User_ReplaceRoles_ShouldSoftDeleteRemovedRolesAndAddNewOnes()
    {
        var hrRole = Role.Create("HR", "HR");
        var adminRole = Role.Create("Admin", "Admin");
        var personelRole = Role.Create("Personel", "Personel");
        var user = User.Create(TenantId, "Zeynep Arslan", EmailAddress.Create("zeynep@acme.com"), "hash", [hrRole, personelRole]);

        var result = user.ReplaceRoles([adminRole, hrRole], AdminUserId, DateTime.UtcNow);

        result.IsSuccess.Should().BeTrue();
        user.GetActiveRoleNames().Should().BeEquivalentTo(["HR", "Admin"]);
        user.UserRoles.Single(ur => ur.RoleId == personelRole.Id).IsDeleted.Should().BeTrue();
    }

    [Fact]
    public void User_ReplaceRoles_WithEmptyList_ShouldReturnFailure()
    {
        var role = Role.Create("Personel", "Personel");
        var user = User.Create(TenantId, "Ali", EmailAddress.Create("ali@acme.com"), "hash", [role]);

        var result = user.ReplaceRoles([], AdminUserId, DateTime.UtcNow);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("empty_roles");
    }

    // --- Legacy Create Throws DomainException Check ---

    [Fact]
    public void ValueObject_Create_WithInvalidInput_ShouldStillThrowDomainExceptionForGuardSafety()
    {
        var act = () => ExpenseDescription.Create("Çok kısa açıklama");
        act.Should().Throw<DomainException>().Where(e => e.Code == "description_too_short");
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
