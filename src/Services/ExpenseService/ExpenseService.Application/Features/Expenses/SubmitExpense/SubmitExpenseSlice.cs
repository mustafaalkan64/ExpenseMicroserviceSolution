using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Expenses.SubmitExpense;

public sealed record SubmitExpenseCommand(Guid ExpenseId) : IRequest<ExpenseResponse>;

public sealed class SubmitExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<SubmitExpenseCommand, ExpenseResponse>
{
    public async Task<ExpenseResponse> Handle(SubmitExpenseCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken)
                      ?? throw new NotFoundException("ExpenseRequest", request.ExpenseId);

        expense.Submit(
            userId,
            currentUserService.FullName ?? "Personel",
            currentUserService.Email ?? string.Empty,
            dateTimeProvider.UtcNow);

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class SubmitExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/expenses/{id:guid}/submit", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var response = await sender.Send(new SubmitExpenseCommand(id), ct);
                return Results.Ok(response);
            })
            .WithTags("Expenses")
            .WithName("SubmitExpense")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
