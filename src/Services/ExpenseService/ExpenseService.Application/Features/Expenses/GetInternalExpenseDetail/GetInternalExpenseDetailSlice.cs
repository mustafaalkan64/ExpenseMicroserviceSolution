using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Repositories;
using MediatR;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Expenses.GetInternalExpenseDetail;

public sealed record GetInternalExpenseDetailQuery(Guid ExpenseId, Guid TenantId) : IRequest<Result<InternalExpenseDetailDto>>;

public sealed class GetInternalExpenseDetailQueryHandler(
    ITenantContext tenantContext,
    IExpenseRepository expenseRepository,
    ILogger<GetInternalExpenseDetailQueryHandler> logger)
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

        logger.LogInformation(
            "Served internal expense enrichment detail for {ExpenseId} in tenant {TenantId} | Status={Status}",
            expense.Id, expense.TenantId, expense.Status);

        return new InternalExpenseDetailDto(
            expense.Id,
            expense.TenantId,
            expense.RequestedByUserId,
            expense.RequestedByFullName,
            expense.RequestedByEmail,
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
