using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace ExpenseService.Application.Features.Expenses.GetInternalExpenseDetail;

public sealed record GetInternalExpenseDetailQuery(Guid ExpenseId, Guid TenantId) : IRequest<Result<InternalExpenseDetailDto>>;

public sealed class GetInternalExpenseDetailQueryHandler(
    ITenantContext tenantContext,
    IExpenseRepository expenseRepository,
    IUserRepository userRepository)
    : IRequestHandler<GetInternalExpenseDetailQuery, Result<InternalExpenseDetailDto>>
{
    public async Task<Result<InternalExpenseDetailDto>> Handle(
        GetInternalExpenseDetailQuery request,
        CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty)
            return Error.Validation($"{RabbitMqConstants.TenantIdHeader} header is required.");

        tenantContext.SetTenant(request.TenantId);

        var expense = await expenseRepository.GetByIdIgnoringTenantFilterAsync(
            request.ExpenseId, request.TenantId, cancellationToken);

        if (expense is null)
            return Error.NotFound("ExpenseRequest", request.ExpenseId);

        var requester = await userRepository.GetByIdAsync(expense.RequestedByUserId, cancellationToken);

        return new InternalExpenseDetailDto(
            expense.Id,
            expense.TenantId,
            expense.RequestedByUserId,
            requester?.FullName ?? "Personel",
            requester?.Email.Value ?? string.Empty,
            expense.Category.ToString(),
            expense.Money.Amount,
            expense.Money.Currency.ToString(),
            expense.AmountInTry,
            expense.Description.Value,
            expense.Status.ToString(),
            expense.ApprovalStage.ToString(),
            expense.HrApprovedBy,
            expense.HrApprovedAt,
            expense.AdminApprovedBy,
            expense.AdminApprovedAt,
            expense.RejectedBy,
            expense.RejectedAt,
            expense.RejectionReason?.Value,
            expense.CreatedAt);
    }
}

public sealed class GetInternalExpenseDetailEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        // TR-7: Synchronous HTTP endpoint used by NotificationService to enrich expense details
        app.MapGet("/api/internal/expenses/{id:guid}", async (
                Guid id,
                HttpContext httpContext,
                IConfiguration configuration,
                ISender sender,
                CancellationToken ct) =>
            {
                var expectedKey = configuration["InternalAuth:ApiKey"] ?? "izometri-internal-service-secret-key-2026";
                var providedKey = httpContext.Request.Headers[RabbitMqConstants.InternalApiKeyHeader].FirstOrDefault();

                if (!string.Equals(expectedKey, providedKey, StringComparison.Ordinal))
                    return ResultExtensions.ToProblemResult(Error.Unauthorized("Geçersiz internal API key."), httpContext);

                var tenantHeader = httpContext.Request.Headers[RabbitMqConstants.TenantIdHeader].FirstOrDefault();
                if (!Guid.TryParse(tenantHeader, out var tenantId) || tenantId == Guid.Empty)
                    return ResultExtensions.ToProblemResult(
                        Error.Validation($"{RabbitMqConstants.TenantIdHeader} header is required."), httpContext);

                var result = await sender.Send(new GetInternalExpenseDetailQuery(id, tenantId), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Internal")
            .WithName("GetInternalExpenseDetail")
            .AllowAnonymous()
            .Produces<InternalExpenseDetailDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
