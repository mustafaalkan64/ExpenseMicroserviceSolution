using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Auth.Login;
using ExpenseService.Application.Features.Expenses.ApproveExpense;
using ExpenseService.Application.Features.Expenses.CreateExpense;
using ExpenseService.Application.Features.Expenses.DeleteExpense;
using ExpenseService.Application.Features.Expenses.GetExpenseById;
using ExpenseService.Application.Features.Expenses.GetExpenses;
using ExpenseService.Application.Features.Expenses.GetInternalExpenseDetail;
using ExpenseService.Application.Features.Expenses.RejectExpense;
using ExpenseService.Application.Features.Expenses.SubmitExpense;
using ExpenseService.Application.Features.Expenses.UpdateExpense;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Application.Features.Users.ManageUsers;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentAssertions;
using Moq;

namespace ExpenseService.UnitTests.Application;

public sealed class ExpenseHandlersTests
{
    private const string ValidDesc = "Uluslararası yazılım mimarisi konferansı katılım bileti ödemesi.";

    // --- CreateExpense ---

    [Fact]
    public async Task CreateExpenseHandler_SubmitImmediately_ShouldReturnSuccessAsPending()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns(tenantId);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.FullName).Returns("Mehmet Kaya");
        currentUser.Setup(x => x.Email).Returns("personel@acme.com");

        var converter = new Mock<ICurrencyConverter>();
        converter.Setup(x => x.ConvertToTry(It.IsAny<Money>())).Returns(7_000m);

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var repo = new Mock<IExpenseRepository>();
        var uow = new Mock<IUnitOfWork>();

        var handler = new CreateExpenseCommandHandler(
            tenantCtx.Object, currentUser.Object, converter.Object, clock.Object, repo.Object, uow.Object);

        var cmd = new CreateExpenseCommand(ExpenseCategory.Education, 200m, Currency.USD, ValidDesc, SaveAsDraft: false);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Pending");
        result.Value.ApprovalStage.Should().Be("PendingHr");
        result.Value.AmountInTry.Should().Be(7_000m);
        result.Value.RequiresAdminApproval.Should().BeTrue();
        repo.Verify(x => x.AddAsync(It.IsAny<ExpenseRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateExpenseHandler_SaveAsDraft_ShouldRemainDraftWithoutDomainEvents()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns(tenantId);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);

        var converter = new Mock<ICurrencyConverter>();
        converter.Setup(x => x.ConvertToTry(It.IsAny<Money>())).Returns(1_500m);

        ExpenseRequest? captured = null;
        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.AddAsync(It.IsAny<ExpenseRequest>(), It.IsAny<CancellationToken>()))
            .Callback<ExpenseRequest, CancellationToken>((e, _) => captured = e)
            .Returns(Task.CompletedTask);

        var uow = new Mock<IUnitOfWork>();
        var handler = new CreateExpenseCommandHandler(
            tenantCtx.Object, currentUser.Object, converter.Object, Mock.Of<IDateTimeProvider>(), repo.Object, uow.Object);

        var result = await handler.Handle(
            new CreateExpenseCommand(ExpenseCategory.Supplies, 1_500m, Currency.TRY, ValidDesc, SaveAsDraft: true),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Draft");
        result.Value.ApprovalStage.Should().Be("None");
        captured!.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateExpenseHandler_WithoutTenantContext_ShouldReturnUnauthorized()
    {
        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns((Guid?)null);

        var handler = new CreateExpenseCommandHandler(
            tenantCtx.Object, Mock.Of<ICurrentUserService>(), Mock.Of<ICurrencyConverter>(),
            Mock.Of<IDateTimeProvider>(), Mock.Of<IExpenseRepository>(), Mock.Of<IUnitOfWork>());

        var result = await handler.Handle(
            new CreateExpenseCommand(ExpenseCategory.Travel, 100m, Currency.TRY, ValidDesc),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Unauthorized);
    }

    // --- UpdateExpense & SubmitExpense ---

    [Fact]
    public async Task UpdateExpenseHandler_NotFound_ShouldReturnNotFoundResult()
    {
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.GetByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ExpenseRequest?)null);

        var handler = new UpdateExpenseCommandHandler(
            currentUser.Object, Mock.Of<ICurrencyConverter>(), repo.Object, Mock.Of<IUnitOfWork>());

        var result = await handler.Handle(
            new UpdateExpenseCommand(Guid.NewGuid(), ExpenseCategory.Travel, 500m, Currency.TRY, ValidDesc),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public async Task SubmitExpenseHandler_DraftOwnedByUser_ShouldTransitionToPending()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var expense = ExpenseRequest.Create(
            tenantId, userId, ExpenseCategory.Travel, Money.Create(2_000m, Currency.TRY), 2_000m,
            ExpenseDescription.Create(ValidDesc));

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.FullName).Returns("Mehmet Kaya");
        currentUser.Setup(x => x.Email).Returns("personel@acme.com");

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.GetByIdAsync(expense.Id, It.IsAny<CancellationToken>())).ReturnsAsync(expense);

        var uow = new Mock<IUnitOfWork>();
        var handler = new SubmitExpenseCommandHandler(currentUser.Object, clock.Object, repo.Object, uow.Object);

        var result = await handler.Handle(new SubmitExpenseCommand(expense.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Pending");
        result.Value.ApprovalStage.Should().Be("PendingHr");
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // --- ApproveExpense & RejectExpense ---

    [Fact]
    public async Task ApproveExpenseHandler_ValidHrForSmallExpense_ShouldApproveAndPersist()
    {
        var tenantId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        var hrId = Guid.NewGuid();

        var expense = ExpenseRequest.Create(
            tenantId, requesterId, ExpenseCategory.Travel, Money.Create(3_000m, Currency.TRY), 3_000m,
            ExpenseDescription.Create(ValidDesc));
        expense.Submit(requesterId, "Mehmet", "m@acme.com", DateTime.UtcNow);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(hrId);
        currentUser.Setup(x => x.Roles).Returns(["HR"]);

        var clock = new Mock<IDateTimeProvider>();
        clock.Setup(x => x.UtcNow).Returns(DateTime.UtcNow);

        var expenseRepo = new Mock<IExpenseRepository>();
        expenseRepo.Setup(x => x.GetByIdAsync(expense.Id, It.IsAny<CancellationToken>())).ReturnsAsync(expense);

        var uow = new Mock<IUnitOfWork>();
        var handler = new ApproveExpenseCommandHandler(
            currentUser.Object, clock.Object, expenseRepo.Object, Mock.Of<IUserRepository>(), uow.Object);

        var result = await handler.Handle(new ApproveExpenseCommand(expense.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Approved");
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task RejectExpenseHandler_WithShortReason_ShouldReturnFailureWithoutSaving()
    {
        var tenantId = Guid.NewGuid();
        var requesterId = Guid.NewGuid();
        var expense = ExpenseRequest.Create(
            tenantId, requesterId, ExpenseCategory.Other, Money.Create(1_000m, Currency.TRY), 1_000m,
            ExpenseDescription.Create(ValidDesc));
        expense.Submit(requesterId, "Mehmet", "m@acme.com", DateTime.UtcNow);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(Guid.NewGuid());
        currentUser.Setup(x => x.Roles).Returns(["HR"]);

        var expenseRepo = new Mock<IExpenseRepository>();
        expenseRepo.Setup(x => x.GetByIdAsync(expense.Id, It.IsAny<CancellationToken>())).ReturnsAsync(expense);

        var uow = new Mock<IUnitOfWork>();
        var handler = new RejectExpenseCommandHandler(
            currentUser.Object, Mock.Of<IDateTimeProvider>(), expenseRepo.Object, Mock.Of<IUserRepository>(), uow.Object);

        var result = await handler.Handle(new RejectExpenseCommand(expense.Id, "Kısa"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("rejection_reason_too_short");
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- DeleteExpense ---

    [Fact]
    public async Task DeleteExpenseHandler_NonAdminDeletingPendingExpense_ShouldReturnFailure()
    {
        var userId = Guid.NewGuid();
        var expense = ExpenseRequest.Create(
            Guid.NewGuid(), userId, ExpenseCategory.Travel, Money.Create(1_000m, Currency.TRY), 1_000m,
            ExpenseDescription.Create(ValidDesc));
        expense.Submit(userId, "Mehmet", "m@acme.com", DateTime.UtcNow);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.IsInRole(StaticRoles.Admin)).Returns(false);

        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.GetByIdAsync(expense.Id, It.IsAny<CancellationToken>())).ReturnsAsync(expense);

        var uow = new Mock<IUnitOfWork>();
        var handler = new DeleteExpenseCommandHandler(currentUser.Object, Mock.Of<IDateTimeProvider>(), repo.Object, uow.Object);

        var result = await handler.Handle(new DeleteExpenseCommand(expense.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("invalid_status");
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    // --- GetExpenses & GetExpenseById & GetInternalExpenseDetail ---

    [Fact]
    public async Task GetExpensesHandler_ForPersonel_ShouldFilterByOwnUserId()
    {
        var userId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.IsInRole(StaticRoles.HR)).Returns(false);
        currentUser.Setup(x => x.IsInRole(StaticRoles.Admin)).Returns(false);

        ExpenseQueryFilter? capturedFilter = null;
        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.GetPagedAsync(It.IsAny<ExpenseQueryFilter>(), It.IsAny<CancellationToken>()))
            .Callback<ExpenseQueryFilter, CancellationToken>((f, _) => capturedFilter = f)
            .ReturnsAsync((Array.Empty<ExpenseRequest>(), 0));

        var handler = new GetExpensesQueryHandler(currentUser.Object, repo.Object);
        var result = await handler.Handle(new GetExpensesQuery(PageNumber: 1, PageSize: 10), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        capturedFilter.Should().NotBeNull();
        capturedFilter!.RequestedByUserId.Should().Be(userId);
    }

    [Fact]
    public async Task GetExpensesHandler_ForHr_ShouldNotRestrictToOwnUserId()
    {
        var userId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(userId);
        currentUser.Setup(x => x.IsInRole(StaticRoles.HR)).Returns(true);
        currentUser.Setup(x => x.IsInRole(StaticRoles.Admin)).Returns(false);

        ExpenseQueryFilter? capturedFilter = null;
        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.GetPagedAsync(It.IsAny<ExpenseQueryFilter>(), It.IsAny<CancellationToken>()))
            .Callback<ExpenseQueryFilter, CancellationToken>((f, _) => capturedFilter = f)
            .ReturnsAsync((Array.Empty<ExpenseRequest>(), 0));

        var handler = new GetExpensesQueryHandler(currentUser.Object, repo.Object);
        var result = await handler.Handle(new GetExpensesQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        capturedFilter.Should().NotBeNull();
        capturedFilter!.RequestedByUserId.Should().BeNull();
    }

    [Fact]
    public void GetExpensesValidator_InvalidDateRangeOrPageSize_ShouldFail()
    {
        var validator = new GetExpensesQueryValidator();

        var invalidDateResult = validator.Validate(new GetExpensesQuery(
            FromDate: new DateTime(2026, 5, 10, 0, 0, 0, DateTimeKind.Utc),
            ToDate: new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc)));
        invalidDateResult.IsValid.Should().BeFalse();

        var invalidPageResult = validator.Validate(new GetExpensesQuery(PageNumber: 0, PageSize: 200));
        invalidPageResult.IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task GetExpenseByIdHandler_PersonelAccessingOthersExpense_ShouldReturnForbidden()
    {
        var ownerId = Guid.NewGuid();
        var otherPersonelId = Guid.NewGuid();
        var expense = ExpenseRequest.Create(
            Guid.NewGuid(), ownerId, ExpenseCategory.Travel, Money.Create(1_000m, Currency.TRY), 1_000m,
            ExpenseDescription.Create(ValidDesc));

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(otherPersonelId);
        currentUser.Setup(x => x.IsInRole(StaticRoles.HR)).Returns(false);
        currentUser.Setup(x => x.IsInRole(StaticRoles.Admin)).Returns(false);

        var repo = new Mock<IExpenseRepository>();
        repo.Setup(x => x.GetByIdAsync(expense.Id, It.IsAny<CancellationToken>())).ReturnsAsync(expense);

        var handler = new GetExpenseByIdQueryHandler(currentUser.Object, repo.Object);
        var result = await handler.Handle(new GetExpenseByIdQuery(expense.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
    }

    [Fact]
    public async Task GetInternalExpenseDetailHandler_ValidRequest_ShouldSetTenantAndReturnDto()
    {
        var tenantId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var expense = ExpenseRequest.Create(
            tenantId, ownerId, ExpenseCategory.Education, Money.Create(100m, Currency.USD), 3_500m,
            ExpenseDescription.Create(ValidDesc));

        var tenantCtx = new Mock<ITenantContext>();
        var expenseRepo = new Mock<IExpenseRepository>();
        expenseRepo.Setup(x => x.GetByIdIgnoringTenantFilterAsync(expense.Id, tenantId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(expense);

        var handler = new GetInternalExpenseDetailQueryHandler(tenantCtx.Object, expenseRepo.Object, Mock.Of<IUserRepository>());
        var result = await handler.Handle(new GetInternalExpenseDetailQuery(expense.Id, tenantId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Id.Should().Be(expense.Id);
        result.Value.TenantId.Should().Be(tenantId);
        tenantCtx.Verify(x => x.SetTenant(tenantId), Times.Once);
    }

    // --- Users (Keycloak Admin API Sync) ---

    [Fact]
    public async Task CreateUserHandler_HappyPath_ShouldSyncToKeycloakAndPersistLocally()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var hrRole = Role.Create("HR", "HR");

        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns(tenant.Id);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByIdAsync(tenant.Id, It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.EmailExistsInTenantAsync(tenant.Id, "yeni@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var roleRepo = new Mock<IRoleRepository>();
        roleRepo.Setup(x => x.GetByNamesAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([hrRole]);

        var idp = new Mock<IIdentityProviderService>();
        idp.Setup(x => x.CreateUserAsync(
                It.IsAny<Guid>(), tenant.Id, "ACME", "Yeni Kullanıcı", "yeni@acme.com", "Password123!",
                It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        var uow = new Mock<IUnitOfWork>();
        var handler = new CreateUserCommandHandler(
            tenantCtx.Object, tenantRepo.Object, userRepo.Object, roleRepo.Object, idp.Object, uow.Object);

        var result = await handler.Handle(
            new CreateUserCommand("Yeni Kullanıcı", "yeni@acme.com", "Password123!", ["HR"]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Email.Should().Be("yeni@acme.com");
        result.Value.Roles.Should().Contain("HR");
        idp.Verify(x => x.CreateUserAsync(
            result.Value.Id, tenant.Id, "ACME", "Yeni Kullanıcı", "yeni@acme.com", "Password123!",
            It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateUserHandler_DuplicateEmailInSameTenant_ShouldReturnConflictResult()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns(tenant.Id);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByIdAsync(tenant.Id, It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.EmailExistsInTenantAsync(tenant.Id, "ali@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var idp = new Mock<IIdentityProviderService>();
        var handler = new CreateUserCommandHandler(
            tenantCtx.Object, tenantRepo.Object, userRepo.Object, Mock.Of<IRoleRepository>(), idp.Object, Mock.Of<IUnitOfWork>());

        var result = await handler.Handle(
            new CreateUserCommand("Ali Veli", "ali@acme.com", "Password123!", ["Personel"]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Conflict);
        idp.Verify(x => x.CreateUserAsync(
            It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(),
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateUserHandler_WhenKeycloakFails_ShouldNotPersistUserInDb()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var role = Role.Create("Personel", "Personel");

        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns(tenant.Id);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByIdAsync(tenant.Id, It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var roleRepo = new Mock<IRoleRepository>();
        roleRepo.Setup(x => x.GetByNamesAsync(It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>())).ReturnsAsync([role]);

        var idp = new Mock<IIdentityProviderService>();
        idp.Setup(x => x.CreateUserAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Error.Failure("identity_provider_unavailable", "Keycloak down"));

        var uow = new Mock<IUnitOfWork>();
        var handler = new CreateUserCommandHandler(
            tenantCtx.Object, tenantRepo.Object, Mock.Of<IUserRepository>(), roleRepo.Object, idp.Object, uow.Object);

        var result = await handler.Handle(
            new CreateUserCommand("Ali Veli", "ali@acme.com", "Password123!", ["Personel"]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity_provider_unavailable");
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task DeleteUserHandler_DeletingSelf_ShouldReturnFailure()
    {
        var adminId = Guid.NewGuid();
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);

        var handler = new DeleteUserCommandHandler(
            Mock.Of<ITenantRepository>(), Mock.Of<IUserRepository>(), Mock.Of<IIdentityProviderService>(),
            currentUser.Object, Mock.Of<IDateTimeProvider>(), Mock.Of<IUnitOfWork>());

        var result = await handler.Handle(new DeleteUserCommand(adminId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("cannot_delete_self");
    }

    [Fact]
    public async Task DeleteUserHandler_ValidUser_ShouldDisableInKeycloakAndSoftDeleteLocally()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var role = Role.Create("Personel", "Personel");
        var user = User.Create(tenant.Id, "Mehmet", EmailAddress.Create("m@acme.com"), "KEYCLOAK_MANAGED", [role]);
        var adminId = Guid.NewGuid();

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByIdAsync(tenant.Id, It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>())).ReturnsAsync(user);

        var idp = new Mock<IIdentityProviderService>();
        idp.Setup(x => x.DisableUserAsync("ACME", "m@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        var clock = new Mock<IDateTimeProvider>();
        var now = DateTime.UtcNow;
        clock.Setup(x => x.UtcNow).Returns(now);

        var uow = new Mock<IUnitOfWork>();
        var handler = new DeleteUserCommandHandler(
            tenantRepo.Object, userRepo.Object, idp.Object, currentUser.Object, clock.Object, uow.Object);

        var result = await handler.Handle(new DeleteUserCommand(user.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        idp.Verify(x => x.DisableUserAsync("ACME", "m@acme.com", It.IsAny<CancellationToken>()), Times.Once);
        userRepo.Verify(x => x.SoftDelete(user, adminId, now), Times.Once);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // --- Login (Keycloak OAuth2 Token Delegation) ---

    [Fact]
    public async Task LoginHandler_ValidCredentials_ShouldDelegateToKeycloakAndReturnToken()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var role = Role.Create("HR", "HR");
        var user = User.Create(tenant.Id, "Ayşe Demir", EmailAddress.Create("hr@acme.com"), "KEYCLOAK_MANAGED", [role]);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByCodeAsync("ACME", It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByEmailForTenantAsync(tenant.Id, "hr@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var tenantCtx = new Mock<ITenantContext>();
        var idp = new Mock<IIdentityProviderService>();
        idp.Setup(x => x.LoginAsync("ACME", "hr@acme.com", "Password123!", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new IdentityTokenResponse("keycloak-rs256-jwt", "keycloak-refresh", 7200, "Bearer"));

        var handler = new LoginCommandHandler(
            tenantRepo.Object, userRepo.Object, tenantCtx.Object, idp.Object);

        var result = await handler.Handle(new LoginCommand("acme", "HR@ACME.COM", "Password123!"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.AccessToken.Should().Be("keycloak-rs256-jwt");
        result.Value.RefreshToken.Should().Be("keycloak-refresh");
        result.Value.TenantId.Should().Be(tenant.Id);
        result.Value.Roles.Should().Contain("HR");
        tenantCtx.Verify(x => x.SetTenant(tenant.Id), Times.Once);
    }

    [Fact]
    public async Task LoginHandler_WrongPassword_ShouldReturnUnauthorizedFromKeycloak()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var role = Role.Create("HR", "HR");
        var user = User.Create(tenant.Id, "Ayşe Demir", EmailAddress.Create("hr@acme.com"), "KEYCLOAK_MANAGED", [role]);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByCodeAsync("ACME", It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByEmailForTenantAsync(tenant.Id, "hr@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var idp = new Mock<IIdentityProviderService>();
        idp.Setup(x => x.LoginAsync("ACME", "hr@acme.com", "WrongPass!", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials"));

        var handler = new LoginCommandHandler(
            tenantRepo.Object, userRepo.Object, Mock.Of<ITenantContext>(), idp.Object);

        var result = await handler.Handle(new LoginCommand("ACME", "hr@acme.com", "WrongPass!"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Unauthorized);
    }

    [Fact]
    public async Task LoginHandler_UnknownTenant_ShouldReturnUnauthorizedWithoutCallingKeycloak()
    {
        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByCodeAsync("UNKNOWN", It.IsAny<CancellationToken>())).ReturnsAsync((Tenant?)null);

        var idp = new Mock<IIdentityProviderService>();
        var handler = new LoginCommandHandler(
            tenantRepo.Object, Mock.Of<IUserRepository>(), Mock.Of<ITenantContext>(), idp.Object);

        var result = await handler.Handle(new LoginCommand("UNKNOWN", "hr@acme.com", "Password123!"), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Unauthorized);
        idp.Verify(x => x.LoginAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
