using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.SubmitExpense;

public sealed record SubmitExpenseCommand(Guid ExpenseId) : IRequest<Result<ExpenseResponse>>;

public sealed class SubmitExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork,
    ILogger<SubmitExpenseCommandHandler> logger)
    : IRequestHandler<SubmitExpenseCommand, Result<ExpenseResponse>>
{

    public async Task<Result<ExpenseResponse>> Handle(SubmitExpenseCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized();

        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken);
        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var submitResult = expense.Submit(
            userId,
            currentUserService.FullName ?? "Personel",
            currentUserService.Email ?? string.Empty,
            dateTimeProvider.UtcNow);

        if (submitResult.IsFailure)
            return submitResult.Error;

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Expense {ExpenseId} submitted for approval by {UserId} | Status={Status} ApprovalStage={ApprovalStage} AmountInTry={AmountInTry}",
            expense.Id, userId, expense.Status, expense.ApprovalStage, expense.AmountInTry);

        return ExpenseResponse.FromEntity(expense);
    }
}
