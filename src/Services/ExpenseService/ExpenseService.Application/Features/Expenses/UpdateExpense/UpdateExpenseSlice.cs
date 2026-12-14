using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.UpdateExpense;

public sealed record UpdateExpenseCommand(
    Guid ExpenseId,
    ExpenseCategory Category,
    decimal Amount,
    Currency Currency,
    string Description) : IRequest<Result<ExpenseResponse>>;

public sealed class UpdateExpenseCommandValidator : AbstractValidator<UpdateExpenseCommand>
{
    public UpdateExpenseCommandValidator()
    {
        RuleFor(x => x.ExpenseId).NotEmpty();
        RuleFor(x => x.Category).IsInEnum();
        RuleFor(x => x.Amount).GreaterThan(0);
        RuleFor(x => x.Currency).IsInEnum();
        RuleFor(x => x.Description)
            .NotEmpty()
            .MinimumLength(ExpenseDescription.MinLength)
            .MaximumLength(ExpenseDescription.MaxLength);
    }
}

public sealed class UpdateExpenseCommandHandler(
    ICurrentUserService currentUserService,
    ICurrencyConverter currencyConverter,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork,
    ILogger<UpdateExpenseCommandHandler> logger)
    : IRequestHandler<UpdateExpenseCommand, Result<ExpenseResponse>>
{

    public async Task<Result<ExpenseResponse>> Handle(UpdateExpenseCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized();

        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken);
        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var moneyResult = Money.TryCreate(request.Amount, request.Currency);
        if (moneyResult.IsFailure)
            return moneyResult.Error;

        var descriptionResult = ExpenseDescription.TryCreate(request.Description);
        if (descriptionResult.IsFailure)
            return descriptionResult.Error;

        var amountInTry = currencyConverter.ConvertToTry(moneyResult.Value);

        var updateResult = expense.UpdateDraft(
            request.Category,
            moneyResult.Value,
            amountInTry,
            descriptionResult.Value,
            userId);

        if (updateResult.IsFailure)
            return updateResult.Error;

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Draft expense {ExpenseId} updated by {UserId} | Category={Category} Amount={Amount} Currency={Currency} AmountInTry={AmountInTry}",
            expense.Id, userId, expense.Category, expense.Money.Amount, expense.Money.Currency, expense.AmountInTry);

        return ExpenseResponse.FromEntity(expense);
    }
}
