using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.ApproveExpense;

public sealed record ApproveExpenseCommand(Guid ExpenseId) : IRequest<Result<ExpenseResponse>>;

public sealed class ApproveExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork,
    ILogger<ApproveExpenseCommandHandler> logger)
    : IRequestHandler<ApproveExpenseCommand, Result<ExpenseResponse>>
{

    public async Task<Result<ExpenseResponse>> Handle(ApproveExpenseCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } actorUserId || actorUserId == Guid.Empty)
            return Error.Unauthorized();

        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken);
        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var previousStage = expense.ApprovalStage;
        var approveResult = expense.Approve(
            actorUserId,
            currentUserService.Roles,
            expense.RequestedByFullName,
            expense.RequestedByEmail,
            dateTimeProvider.UtcNow);

        if (approveResult.IsFailure)
            return approveResult.Error;

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Expense {ExpenseId} approved by {ActorUserId} ({ActorRoles}) | PreviousStage={PreviousStage} NewStatus={Status} NewStage={ApprovalStage} AmountInTry={AmountInTry}",
            expense.Id, actorUserId, currentUserService.Roles, previousStage, expense.Status, expense.ApprovalStage, expense.AmountInTry);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class ApproveExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/expenses/{id:guid}/approve", async (Guid id, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new ApproveExpenseCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Expenses")
            .WithName("ApproveExpense")
            .RequireAuthorization(AuthorizationPolicies.HrOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
