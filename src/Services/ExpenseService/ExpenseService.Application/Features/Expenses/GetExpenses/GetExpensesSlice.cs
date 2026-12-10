using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Common;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.Common;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.GetExpenses;

public sealed record GetExpensesQuery(
    ExpenseStatus? Status = null,
    ExpenseCategory? Category = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    int PageNumber = PaginationDefaults.DefaultPageNumber,
    int PageSize = PaginationDefaults.DefaultPageSize) : IRequest<Result<PagedResult<ExpenseResponse>>>;

public sealed class GetExpensesQueryValidator : AbstractValidator<GetExpensesQuery>
{
    public GetExpensesQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, PaginationDefaults.MaxPageSize);
        RuleFor(x => x.ToDate)
            .GreaterThanOrEqualTo(x => x.FromDate)
            .When(x => x.FromDate.HasValue && x.ToDate.HasValue)
            .WithMessage("Bitiş tarihi başlangıç tarihinden küçük olamaz.");
    }
}

public sealed class GetExpensesQueryHandler(
    ICurrentUserService currentUserService,
    IExpenseRepository expenseRepository,
    ILogger<GetExpensesQueryHandler> logger)
    : IRequestHandler<GetExpensesQuery, Result<PagedResult<ExpenseResponse>>>
{

    public async Task<Result<PagedResult<ExpenseResponse>>> Handle(GetExpensesQuery request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized();

        // BR-6: Personnel only sees own requests; HR and Admin see all requests within their tenant.
        var canSeeAllInTenant = currentUserService.IsInRole(StaticRoles.HR) ||
                                currentUserService.IsInRole(StaticRoles.Admin);

        var filter = new ExpenseQueryFilter(
            RequestedByUserId: canSeeAllInTenant ? null : userId,
            Status: request.Status,
            Category: request.Category,
            FromDateUtc: request.FromDate?.ToUniversalTime(),
            ToDateUtc: request.ToDate?.ToUniversalTime(),
            PageNumber: request.PageNumber,
            PageSize: request.PageSize);

        var (items, totalCount) = await expenseRepository.GetPagedAsync(filter, cancellationToken);
        var mapped = items.Select(ExpenseResponse.FromEntity).ToList();

        logger.LogInformation(
            "Listed expenses for {UserId} | Scope={Scope} StatusFilter={StatusFilter} CategoryFilter={CategoryFilter} PageNumber={PageNumber} PageSize={PageSize} ReturnedCount={ReturnedCount} TotalCount={TotalCount}",
            userId, canSeeAllInTenant ? "TenantAll" : "OwnOnly", request.Status, request.Category,
            request.PageNumber, request.PageSize, mapped.Count, totalCount);

        return new PagedResult<ExpenseResponse>(mapped, request.PageNumber, request.PageSize, totalCount);
    }
}

public sealed class GetExpensesEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/expenses", async (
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
            .WithTags("Expenses")
            .WithName("GetExpenses")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<PagedResult<ExpenseResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
