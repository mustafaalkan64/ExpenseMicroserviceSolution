using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.GetExpenseById;

public sealed record GetExpenseByIdQuery(Guid ExpenseId) : IRequest<Result<ExpenseResponse>>;

public sealed class GetExpenseByIdQueryHandler(
    ICurrentUserService currentUserService,
    IExpenseRepository expenseRepository,
    ILogger<GetExpenseByIdQueryHandler> logger)
    : IRequestHandler<GetExpenseByIdQuery, Result<ExpenseResponse>>
{

    public async Task<Result<ExpenseResponse>> Handle(GetExpenseByIdQuery request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized();

        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken);
        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var canSeeAll = currentUserService.IsInRole(StaticRoles.HR) ||
                        currentUserService.IsInRole(StaticRoles.Admin);

        if (!canSeeAll && expense.RequestedByUserId != userId)
        {
            logger.LogWarning(
                "Forbidden expense detail access: user {UserId} attempted to read expense {ExpenseId} owned by {OwnerUserId}",
                userId, expense.Id, expense.RequestedByUserId);
            return Error.Forbidden("Sadece kendi harcama taleplerinizi görüntüleyebilirsiniz.");
        }

        logger.LogInformation(
            "Retrieved expense {ExpenseId} for user {UserId} | Status={Status} ApprovalStage={ApprovalStage}",
            expense.Id, userId, expense.Status, expense.ApprovalStage);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class GetExpenseByIdEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/expenses/{id:guid}", async (Guid id, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new GetExpenseByIdQuery(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Expenses")
            .WithName("GetExpenseById")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
