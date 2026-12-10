using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Expenses.DeleteExpense;

public sealed record DeleteExpenseCommand(Guid ExpenseId) : IRequest<Unit>;

public sealed class DeleteExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<DeleteExpenseCommand, Unit>
{
    public async Task<Unit> Handle(DeleteExpenseCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken)
                      ?? throw new NotFoundException("ExpenseRequest", request.ExpenseId);

        var isAdmin = currentUserService.IsInRole(StaticRoles.Admin);
        expense.EnsureCanSoftDelete(userId, isAdmin);

        expenseRepository.SoftDelete(expense, userId, dateTimeProvider.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return Unit.Value;
    }
}

public sealed class DeleteExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapDelete("/api/expenses/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteExpenseCommand(id), ct);
                return Results.NoContent();
            })
            .WithTags("Expenses")
            .WithName("DeleteExpense")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
