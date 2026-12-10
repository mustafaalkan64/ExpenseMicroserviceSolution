using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Expenses.UpdateExpense;

public sealed record UpdateExpenseRequest(
    ExpenseCategory Category,
    decimal Amount,
    Currency Currency,
    string Description);

public sealed record UpdateExpenseCommand(
    Guid ExpenseId,
    ExpenseCategory Category,
    decimal Amount,
    Currency Currency,
    string Description) : IRequest<ExpenseResponse>;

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
    IUnitOfWork unitOfWork)
    : IRequestHandler<UpdateExpenseCommand, ExpenseResponse>
{
    public async Task<ExpenseResponse> Handle(UpdateExpenseCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId ?? throw new UnauthorizedException();
        var expense = await expenseRepository.GetByIdAsync(request.ExpenseId, cancellationToken)
                      ?? throw new NotFoundException("ExpenseRequest", request.ExpenseId);

        var money = Money.Create(request.Amount, request.Currency);
        var amountInTry = currencyConverter.ConvertToTry(money);
        var description = ExpenseDescription.Create(request.Description);

        expense.UpdateDraft(request.Category, money, amountInTry, description, userId);

        expenseRepository.Update(expense);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class UpdateExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/expenses/{id:guid}", async (Guid id, UpdateExpenseRequest body, ISender sender, CancellationToken ct) =>
            {
                var command = new UpdateExpenseCommand(id, body.Category, body.Amount, body.Currency, body.Description);
                var response = await sender.Send(command, ct);
                return Results.Ok(response);
            })
            .WithTags("Expenses")
            .WithName("UpdateDraftExpense")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
