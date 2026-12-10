using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;

namespace ExpenseService.Application.Features.Expenses.GetInternalExpenseDetail;

public sealed record GetInternalExpenseDetailQuery(Guid ExpenseId, Guid TenantId) : IRequest<InternalExpenseDetailDto>;

public sealed class GetInternalExpenseDetailQueryHandler(
    ITenantContext tenantContext,
    IExpenseRepository expenseRepository,
    IUserRepository userRepository)
    : IRequestHandler<GetInternalExpenseDetailQuery, InternalExpenseDetailDto>
{
    public async Task<InternalExpenseDetailDto> Handle(
        GetInternalExpenseDetailQuery request,
        CancellationToken cancellationToken)
    {
        tenantContext.SetTenant(request.TenantId);

        var expense = await expenseRepository.GetByIdIgnoringTenantFilterAsync(
                          request.ExpenseId, request.TenantId, cancellationToken)
                      ?? throw new NotFoundException("ExpenseRequest", request.ExpenseId);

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
                HttpRequest httpRequest,
                IConfiguration configuration,
                ISender sender,
                CancellationToken ct) =>
            {
                var expectedKey = configuration["InternalAuth:ApiKey"] ?? "izometri-internal-service-secret-key-2026";
                var providedKey = httpRequest.Headers[RabbitMqConstants.InternalApiKeyHeader].FirstOrDefault();

                if (!string.Equals(expectedKey, providedKey, StringComparison.Ordinal))
                    return Results.Unauthorized();

                var tenantHeader = httpRequest.Headers[RabbitMqConstants.TenantIdHeader].FirstOrDefault();
                if (!Guid.TryParse(tenantHeader, out var tenantId) || tenantId == Guid.Empty)
                    return Results.BadRequest(new { error = $"{RabbitMqConstants.TenantIdHeader} header is required." });

                var detail = await sender.Send(new GetInternalExpenseDetailQuery(id, tenantId), ct);
                return Results.Ok(detail);
            })
            .WithTags("Internal")
            .WithName("GetInternalExpenseDetail")
            .AllowAnonymous()
            .Produces<InternalExpenseDetailDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
