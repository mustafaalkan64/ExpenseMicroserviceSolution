using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Expenses.CreateExpense;

public sealed record CreateExpenseCommand(
    ExpenseCategory Category,
    decimal Amount,
    Currency Currency,
    string Description,
    bool SaveAsDraft = false) : IRequest<ExpenseResponse>;

public sealed class CreateExpenseCommandValidator : AbstractValidator<CreateExpenseCommand>
{
    public CreateExpenseCommandValidator()
    {
        RuleFor(x => x.Category)
            .IsInEnum().WithMessage("Geçerli bir harcama kategorisi seçilmelidir (Travel, Supplies, Education, Other).");

        RuleFor(x => x.Amount)
            .GreaterThan(0).WithMessage("Harcama tutarı sıfırdan büyük olmalıdır.");

        RuleFor(x => x.Currency)
            .IsInEnum().WithMessage("Geçerli bir para birimi seçilmelidir (TRY, USD, EUR).");

        RuleFor(x => x.Description)
            .NotEmpty().WithMessage("Açıklama zorunludur.")
            .MinimumLength(ExpenseDescription.MinLength)
            .WithMessage($"Açıklama en az {ExpenseDescription.MinLength} karakter olmalıdır.")
            .MaximumLength(ExpenseDescription.MaxLength);
    }
}

public sealed class CreateExpenseCommandHandler(
    ITenantContext tenantContext,
    ICurrentUserService currentUserService,
    ICurrencyConverter currencyConverter,
    IDateTimeProvider dateTimeProvider,
    IExpenseRepository expenseRepository,
    IUnitOfWork unitOfWork)
    : IRequestHandler<CreateExpenseCommand, ExpenseResponse>
{
    public async Task<ExpenseResponse> Handle(CreateExpenseCommand request, CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
                       ?? throw new UnauthorizedException("Tenant bilgisi bulunamadı.");
        var userId = currentUserService.UserId
                     ?? throw new UnauthorizedException("Kullanıcı bilgisi bulunamadı.");

        var money = Money.Create(request.Amount, request.Currency);
        var amountInTry = currencyConverter.ConvertToTry(money);
        var description = ExpenseDescription.Create(request.Description);

        var expense = ExpenseRequest.Create(
            tenantId,
            userId,
            request.Category,
            money,
            amountInTry,
            description);

        if (!request.SaveAsDraft)
        {
            expense.Submit(
                userId,
                currentUserService.FullName ?? "Personel",
                currentUserService.Email ?? string.Empty,
                dateTimeProvider.UtcNow);
        }

        await expenseRepository.AddAsync(expense, cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ExpenseResponse.FromEntity(expense);
    }
}

public sealed class CreateExpenseEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/expenses", async (CreateExpenseCommand command, ISender sender, CancellationToken ct) =>
            {
                var response = await sender.Send(command, ct);
                return Results.Created($"/api/expenses/{response.Id}", response);
            })
            .WithTags("Expenses")
            .WithName("CreateExpense")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExpenseResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
