using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.CreateExpense;

public sealed record CreateExpenseCommand(
    ExpenseCategory Category,
    decimal Amount,
    Currency Currency,
    string Description,
    bool SaveAsDraft = false) : IRequest<Result<ExpenseResponse>>;

public sealed class CreateExpenseCommandValidator : AbstractValidator<CreateExpenseCommand>
{
    public CreateExpenseCommandValidator()
    {
        RuleFor(x => x.Category)
            .IsInEnum().WithMessage("Geçerli bir harcama kategorisi seçilmelidir (Travel, Supplies, Education, Other).");

        RuleFor(x => x.Amount)
            .GreaterThan(0).WithMessage("Harcama tutarı sıfırdan büyük olmalıdır.");

        RuleFor(x => x.Currency)
            .IsInEnum().WithMessage("Geçerli bir para birimi seçilmelidir (TRY, USD, EUR).");

        RuleFor(x => x.Description)
            .NotEmpty().WithMessage("Açıklama zorunludur.")
            .MinimumLength(ExpenseDescription.MinLength)
            .WithMessage($"Açıklama en az {ExpenseDescription.MinLength} karakter olmalıdır.")
            .MaximumLength(ExpenseDescription.MaxLength);
    }
}

public sealed class CreateExpenseCommandHandler(
    ITenantContext tenantContext,
    ICurrentUserService currentUserService,
    ICurrencyConverter currencyConverter,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork,
    ILogger<CreateExpenseCommandHandler> logger)
    : IRequestHandler<CreateExpenseCommand, Result<ExpenseResponse>>
{

    public async Task<Result<ExpenseResponse>> Handle(CreateExpenseCommand request, CancellationToken cancellationToken)
    {
        if (tenantContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return Error.Unauthorized("Tenant bilgisi bulunamadı.");

        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized("Kullanıcı bilgisi bulunamadı.");

        var moneyResult = Money.TryCreate(request.Amount, request.Currency);
        if (moneyResult.IsFailure)
            return moneyResult.Error;

        var descriptionResult = ExpenseDescription.TryCreate(request.Description);
        if (descriptionResult.IsFailure)
            return descriptionResult.Error;

        var amountInTry = currencyConverter.ConvertToTry(moneyResult.Value);

        var requesterName = currentUserService.FullName ?? "Personel";
        var requesterEmail = currentUserService.Email ?? string.Empty;

        var expenseResult = ExpenseRequest.TryCreate(
            tenantId,
            userId,
            request.Category,
            moneyResult.Value,
            amountInTry,
            descriptionResult.Value,
            requestedByFullName: requesterName,
            requestedByEmail: requesterEmail);

        if (expenseResult.IsFailure)
            return expenseResult.Error;

        var expense = expenseResult.Value;

        if (!request.SaveAsDraft)
        {
            var submitResult = expense.Submit(
                userId,
                requesterName,
                requesterEmail,
                dateTimeProvider.UtcNow);

            if (submitResult.IsFailure)
                return submitResult.Error;
        }

        await expenseRepository.AddAsync(expense, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Expense {ExpenseId} created by {UserId} in tenant {TenantId} | Category={Category} Amount={Amount} Currency={Currency} AmountInTry={AmountInTry} Status={Status} ApprovalStage={ApprovalStage} RequiresAdminApproval={RequiresAdminApproval}",
            expense.Id, userId, tenantId, expense.Category, expense.Money.Amount, expense.Money.Currency,
            expense.AmountInTry, expense.Status, expense.ApprovalStage, expense.RequiresAdminApproval);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class CreateExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/expenses", async (CreateExpenseCommand command, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext, expense => Results.Created($"/api/expenses/{expense.Id}", expense));
            })
            .WithTags("Expenses")
            .WithName("CreateExpense")
            .RequireAuthorization(AuthorizationPolicies.PersonelOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
