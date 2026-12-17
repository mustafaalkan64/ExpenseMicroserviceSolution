using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Common;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using ExpenseService.Application.Features.Expenses.ApproveExpense;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Application.Features.Expenses.CreateExpense;
using ExpenseService.Application.Features.Expenses.DeleteExpense;
using ExpenseService.Application.Features.Expenses.GetExpenseById;
using ExpenseService.Application.Features.Expenses.GetExpenses;
using ExpenseService.Application.Features.Expenses.RejectExpense;
using ExpenseService.Application.Features.Expenses.SubmitExpense;
using ExpenseService.Application.Features.Expenses.UpdateExpense;
using ExpenseService.Domain.Enums;
using MediatR;

namespace ExpenseService.Api.Endpoints;

public sealed record UpdateExpenseRequest(
    ExpenseCategory Category,
    decimal Amount,
    Currency Currency,
    string Description);

public sealed record RejectExpenseRequest(string Reason);

public sealed class ExpenseEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/expenses").WithTags("Expenses");

        group.MapPost("", async (
                CreateExpenseCommand command,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext, expense => Results.Created($"/api/expenses/{expense.Id}", expense));
            })
            .WithName("CreateExpense")
            .RequireAuthorization(AuthorizationPolicies.PersonelOnly)
            .Produces<ExpenseResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("", async (
                ExpenseStatus? status,
                ExpenseCategory? category,
                DateTime? fromDate,
                DateTime? toDate,
                int? pageNumber,
                int? pageSize,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var query = new GetExpensesQuery(
                    status,
                    category,
                    fromDate,
                    toDate,
                    pageNumber ?? PaginationDefaults.DefaultPageNumber,
                    pageSize ?? PaginationDefaults.DefaultPageSize);

                var result = await sender.Send(query, ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("GetExpenses")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<PagedResult<ExpenseResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/{id:guid}", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new GetExpenseByIdQuery(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("GetExpenseById")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}", async (
                Guid id,
                UpdateExpenseRequest body,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var command = new UpdateExpenseCommand(id, body.Category, body.Amount, body.Currency, body.Description);
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("UpdateDraftExpense")
            .RequireAuthorization(AuthorizationPolicies.PersonelOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/submit", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new SubmitExpenseCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("SubmitExpense")
            .RequireAuthorization(AuthorizationPolicies.PersonelOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/approve", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new ApproveExpenseCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("ApproveExpense")
            .RequireAuthorization(AuthorizationPolicies.HrOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/{id:guid}/reject", async (
                Guid id,
                RejectExpenseRequest body,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new RejectExpenseCommand(id, body.Reason), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("RejectExpense")
            .RequireAuthorization(AuthorizationPolicies.HrOrAdmin)
            .Produces<ExpenseResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/{id:guid}", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new DeleteExpenseCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("DeleteExpense")
            .RequireAuthorization(AuthorizationPolicies.PersonelOrAdmin)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
