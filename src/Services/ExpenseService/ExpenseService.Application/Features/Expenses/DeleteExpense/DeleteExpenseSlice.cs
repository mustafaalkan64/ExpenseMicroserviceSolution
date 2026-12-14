using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.DeleteExpense;

public sealed record DeleteExpenseCommand(Guid ExpenseId) : IRequest<Result>;

public sealed class DeleteExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork,
    ILogger<DeleteExpenseCommandHandler> logger)
    : IRequestHandler<DeleteExpenseCommand, Result>
{

    public async Task<Result> Handle(DeleteExpenseCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized();

        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken);
        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var isAdmin = currentUserService.IsInRole(StaticRoles.Admin);
        var canDelete = expense.EnsureCanSoftDelete(userId, isAdmin);
        if (canDelete.IsFailure)
            return canDelete;

        expenseRepository.SoftDelete(expense, userId, dateTimeProvider.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Expense {ExpenseId} soft-deleted by {ActorUserId} | IsAdmin={IsAdmin} PreviousStatus={Status}",
            expense.Id, userId, isAdmin, expense.Status);

        return Result.Success();
    }
}
