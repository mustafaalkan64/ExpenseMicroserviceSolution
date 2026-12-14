using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Expenses.GetInternalExpenseDetail;
using MediatR;

namespace ExpenseService.Api.Endpoints;

public sealed class InternalExpenseEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/internal/expenses").WithTags("Internal");

        // TR-7: Synchronous HTTP endpoint used by NotificationService to enrich expense details
        group.MapGet("/{id:guid}", async (
                Guid id,
                HttpContext httpContext,
                IConfiguration configuration,
                ISender sender,
                ILogger<InternalExpenseEndpoints> logger,
                CancellationToken ct) =>
            {
                var expectedKey = configuration["InternalAuth:ApiKey"] ?? "izometri-internal-service-secret-key-2026";
                var providedKey = httpContext.Request.Headers[RabbitMqConstants.InternalApiKeyHeader].FirstOrDefault();

                if (!string.Equals(expectedKey, providedKey, StringComparison.Ordinal))
                {
                    logger.LogWarning(
                        "Unauthorized internal enrichment request for expense {ExpenseId}: invalid API key", id);
                    return ResultExtensions.ToProblemResult(Error.Unauthorized("Geçersiz internal API key."), httpContext);
                }

                var tenantHeader = httpContext.Request.Headers[RabbitMqConstants.TenantIdHeader].FirstOrDefault();
                if (!Guid.TryParse(tenantHeader, out var tenantId) || tenantId == Guid.Empty)
                {
                    logger.LogWarning(
                        "Invalid internal enrichment request for expense {ExpenseId}: missing or invalid {Header}",
                        id, RabbitMqConstants.TenantIdHeader);
                    return ResultExtensions.ToProblemResult(
                        Error.Validation($"{RabbitMqConstants.TenantIdHeader} header is required."), httpContext);
                }

                var result = await sender.Send(new GetInternalExpenseDetailQuery(id, tenantId), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("GetInternalExpenseDetail")
            .AllowAnonymous()
            .Produces<InternalExpenseDetailDto>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
