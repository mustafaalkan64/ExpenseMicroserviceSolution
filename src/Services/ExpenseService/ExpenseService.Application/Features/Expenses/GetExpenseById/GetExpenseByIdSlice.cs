using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Expenses.GetExpenseById;

public sealed record GetExpenseByIdQuery(Guid ExpenseId) : IRequest<ExpenseResponse>;

public sealed class GetExpenseByIdQueryHandler(
    ICurrentUserService currentUserService,
    IExpenseRepository expenseRepository)
    : IRequestHandler<GetExpenseByIdQuery, ExpenseResponse>
{
    public async Task<ExpenseResponse> Handle(GetExpenseByIdQuery request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken)
                      ?? throw new NotFoundException("ExpenseRequest", request.ExpenseId);

        var canSeeAll = currentUserService.IsInRole(StaticRoles.HR) ||
                        currentUserService.IsInRole(StaticRoles.Admin);

        if (!canSeeAll && expense.RequestedByUserId != userId)
            throw new ForbiddenException("Sadece kendi harcama taleplerinizi görüntüleyebilirsiniz.");

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class GetExpenseByIdEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/expenses/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var response = await sender.Send(new GetExpenseByIdQuery(id), ct);
                return Results.Ok(response);
            })
            .WithTags("Expenses")
            .WithName("GetExpenseById")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
