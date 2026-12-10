using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Application.Features.Auth.Login;
using ExpenseService.Application.Features.Expenses.CreateExpense;
using ExpenseService.Application.Features.Expenses.GetExpenses;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentAssertions;
using Moq;

namespace ExpenseService.UnitTests.Application;

public sealed class ExpenseHandlersTests
{
    [Fact]
    public async Task CreateExpenseHandler_SubmitImmediately_ShouldAddAndSaveAsPending()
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

        var cmd = new CreateExpenseCommand(
            ExpenseCategory.Education,
            200m,
            Currency.USD,
            "Uluslararası yazılım mimarisi konferansı katılım bileti ödemesi.",
            SaveAsDraft: false);

        var result = await handler.Handle(cmd, CancellationToken.None);

        result.Status.Should().Be("Pending");
        result.ApprovalStage.Should().Be("PendingHr");
        result.AmountInTry.Should().Be(7_000m);
        result.RequiresAdminApproval.Should().BeTrue();
        repo.Verify(x => x.AddAsync(It.IsAny<ExpenseRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        uow.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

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
        await handler.Handle(new GetExpensesQuery(PageNumber: 1, PageSize: 10), CancellationToken.None);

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
        await handler.Handle(new GetExpensesQuery(), CancellationToken.None);

        capturedFilter.Should().NotBeNull();
        capturedFilter!.RequestedByUserId.Should().BeNull();
    }

    [Fact]
    public async Task CreateUserHandler_DuplicateEmailInSameTenant_ShouldThrowConflictException()
    {
        var tenantId = Guid.NewGuid();
        var tenantCtx = new Mock<ITenantContext>();
        tenantCtx.Setup(x => x.TenantId).Returns(tenantId);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.EmailExistsInTenantAsync(tenantId, "ali@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var roleRepo = new Mock<IRoleRepository>();
        var hasher = new Mock<IPasswordHasher>();
        var uow = new Mock<IUnitOfWork>();

        var handler = new CreateUserCommandHandler(
            tenantCtx.Object, userRepo.Object, roleRepo.Object, hasher.Object, uow.Object);

        var act = () => handler.Handle(
            new CreateUserCommand("Ali Veli", "ali@acme.com", "Password123!", ["Personel"]),
            CancellationToken.None);

        await act.Should().ThrowAsync<ConflictException>();
    }

    [Fact]
    public async Task LoginHandler_ValidCredentials_ShouldSetTenantAndReturnJwt()
    {
        var tenant = Tenant.Create("Acme", "ACME");
        var role = Role.Create("HR", "HR");
        var user = User.Create(tenant.Id, "Ayşe Demir", EmailAddress.Create("hr@acme.com"), "hashed", [role]);

        var tenantRepo = new Mock<ITenantRepository>();
        tenantRepo.Setup(x => x.GetByCodeAsync("ACME", It.IsAny<CancellationToken>())).ReturnsAsync(tenant);

        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByEmailForTenantAsync(tenant.Id, "hr@acme.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var tenantCtx = new Mock<ITenantContext>();
        var hasher = new Mock<IPasswordHasher>();
        hasher.Setup(x => x.Verify("Password123!", "hashed")).Returns(true);

        var jwt = new Mock<IJwtTokenGenerator>();
        jwt.Setup(x => x.GenerateToken(user, tenant, It.IsAny<IReadOnlyCollection<string>>()))
            .Returns("mock-jwt-token");

        var handler = new LoginCommandHandler(
            tenantRepo.Object, userRepo.Object, tenantCtx.Object, hasher.Object, jwt.Object);

        var result = await handler.Handle(new LoginCommand("acme", "hr@acme.com", "Password123!"), CancellationToken.None);

        result.AccessToken.Should().Be("mock-jwt-token");
        result.TenantId.Should().Be(tenant.Id);
        result.Roles.Should().Contain("HR");
        tenantCtx.Verify(x => x.SetTenant(tenant.Id), Times.Once);
    }
}
