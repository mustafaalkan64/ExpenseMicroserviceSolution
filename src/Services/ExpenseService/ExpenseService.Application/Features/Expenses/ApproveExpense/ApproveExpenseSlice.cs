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

namespace ExpenseService.Application.Features.Expenses.ApproveExpense;

public sealed record ApproveExpenseCommand(Guid ExpenseId) : IRequest<ExpenseResponse>;

public sealed class ApproveExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUserRepository userRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<ApproveExpenseCommand, ExpenseResponse>
{
    public async Task<ExpenseResponse> Handle(ApproveExpenseCommand request, CancellationToken cancellationToken)
    {
        var actorUserId = currentUserService.UserId ?? throw new UnauthorizedException();
        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken)
                      ?? throw new NotFoundException("ExpenseRequest", request.ExpenseId);

        var requester = await userRepository.GetByIdAsync(expense.RequestedByUserId, cancellationToken);

        expense.Approve(
            actorUserId,
            currentUserService.Roles,
            requester?.FullName ?? "Personel",
            requester?.Email.Value ?? string.Empty,
            dateTimeProvider.UtcNow);

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class ApproveExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/expenses/{id:guid}/approve", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                var response = await sender.Send(new ApproveExpenseCommand(id), ct);
                return Results.Ok(response);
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
