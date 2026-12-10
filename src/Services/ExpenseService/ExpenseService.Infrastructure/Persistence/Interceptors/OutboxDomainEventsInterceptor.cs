using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Contracts.Events;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Domain.Primitives;
using BuildingBlocks.Infrastructure.Persistence;
using ExpenseService.Domain.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ExpenseService.Infrastructure.Persistence.Interceptors;

public sealed class OutboxDomainEventsInterceptor(ICorrelationContext correlationContext) : SaveChangesInterceptor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        ConvertDomainEventsToOutboxMessages(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ConvertDomainEventsToOutboxMessages(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void ConvertDomainEventsToOutboxMessages(DbContext? context)
    {
        if (context is not ExpenseDbContext expenseDbContext) return;

        var aggregates = expenseDbContext.ChangeTracker
            .Entries<IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(e => e.DomainEvents.Count != 0)
            .ToList();

        var domainEvents = aggregates.SelectMany(a => a.DomainEvents).ToList();
        foreach (var aggregate in aggregates)
        {
            aggregate.ClearDomainEvents();
        }

        foreach (var domainEvent in domainEvents)
        {
            var outboxMessage = MapToOutboxMessage(domainEvent, correlationContext.CorrelationId);
            if (outboxMessage is not null)
            {
                expenseDbContext.OutboxMessages.Add(outboxMessage);
            }
        }
    }

    private static OutboxMessage? MapToOutboxMessage(IDomainEvent domainEvent, string correlationId)
    {
        return domainEvent switch
        {
            ExpenseCreatedDomainEvent created => CreateOutbox(
                created.TenantId,
                nameof(ExpenseCreatedIntegrationEvent),
                RabbitMqConstants.ExpenseCreatedRoutingKey,
                new ExpenseCreatedIntegrationEvent(
                    created.EventId,
                    created.OccurredOnUtc,
                    created.TenantId,
                    correlationId,
                    created.ExpenseId,
                    created.RequestedByUserId,
                    created.RequestedByName,
                    created.RequestedByEmail,
                    created.Category,
                    created.Amount,
                    created.Currency,
                    created.AmountInTry,
                    created.Description),
                correlationId,
                created.OccurredOnUtc),

            ExpenseApprovedDomainEvent approved => CreateOutbox(
                approved.TenantId,
                nameof(ExpenseApprovedIntegrationEvent),
                RabbitMqConstants.ExpenseApprovedRoutingKey,
                new ExpenseApprovedIntegrationEvent(
                    approved.EventId,
                    approved.OccurredOnUtc,
                    approved.TenantId,
                    correlationId,
                    approved.ExpenseId,
                    approved.RequestedByUserId,
                    approved.RequestedByName,
                    approved.RequestedByEmail,
                    approved.ApprovedByUserId,
                    approved.ApprovedByRole,
                    approved.Amount,
                    approved.Currency,
                    approved.ApprovedAtUtc),
                correlationId,
                approved.OccurredOnUtc),

            ExpenseRejectedDomainEvent rejected => CreateOutbox(
                rejected.TenantId,
                nameof(ExpenseRejectedIntegrationEvent),
                RabbitMqConstants.ExpenseRejectedRoutingKey,
                new ExpenseRejectedIntegrationEvent(
                    rejected.EventId,
                    rejected.OccurredOnUtc,
                    rejected.TenantId,
                    correlationId,
                    rejected.ExpenseId,
                    rejected.RequestedByUserId,
                    rejected.RequestedByName,
                    rejected.RequestedByEmail,
                    rejected.RejectedByUserId,
                    rejected.RejectedByRole,
                    rejected.RejectionReason,
                    rejected.RejectedAtUtc),
                correlationId,
                rejected.OccurredOnUtc),

            _ => null
        };
    }

    private static OutboxMessage CreateOutbox<TEvent>(
        Guid tenantId,
        string eventType,
        string routingKey,
        TEvent integrationEvent,
        string correlationId,
        DateTime occurredOnUtc) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        EventType = eventType,
        RoutingKey = routingKey,
        Payload = JsonSerializer.Serialize(integrationEvent, JsonOptions),
        CorrelationId = correlationId,
        OccurredOnUtc = occurredOnUtc
    };
}
