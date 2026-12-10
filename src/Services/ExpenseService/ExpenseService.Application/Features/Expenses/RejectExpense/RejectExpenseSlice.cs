using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Expenses.RejectExpense;

public sealed record RejectExpenseRequest(string Reason);
public sealed record RejectExpenseCommand(Guid ExpenseId, string Reason) : IRequest<Result<ExpenseResponse>>;

public sealed class RejectExpenseCommandValidator : AbstractValidator<RejectExpenseCommand>
{
    public RejectExpenseCommandValidator()
    {
        RuleFor(x => x.ExpenseId).NotEmpty();
        RuleFor(x => x.Reason)
            .NotEmpty().WithMessage("Red nedeni zorunludur.")
            .MinimumLength(RejectionReason.MinLength)
            .WithMessage($"Red nedeni en az {RejectionReason.MinLength} karakter olmalıdır.")
            .MaximumLength(RejectionReason.MaxLength);
    }
}

public sealed class RejectExpenseCommandHandler(
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUserRepository userRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<RejectExpenseCommand, Result<ExpenseResponse>>
{
    public async Task<Result<ExpenseResponse>> Handle(RejectExpenseCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } actorUserId || actorUserId == Guid.Empty)
            return Error.Unauthorized();

        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken);
        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var reasonResult = RejectionReason.TryCreate(request.Reason);
        if (reasonResult.IsFailure)
            return reasonResult.Error;

        var requester = await userRepository.GetByIdAsync(expense.RequestedByUserId, cancellationToken);

        var rejectResult = expense.Reject(
            actorUserId,
            currentUserService.Roles,
            reasonResult.Value,
            requester?.FullName ?? "Personel",
            requester?.Email.Value ?? string.Empty,
            dateTimeProvider.UtcNow);

        if (rejectResult.IsFailure)
            return rejectResult.Error;

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class RejectExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/expenses/{id:guid}/reject", async (Guid id, RejectExpenseRequest body, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new RejectExpenseCommand(id, body.Reason), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Expenses")
            .WithName("RejectExpense")
            .RequireAuthorization(AuthorizationPolicies.HrOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
