using System.Text;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Infrastructure.Messaging;
using BuildingBlocks.Infrastructure.Persistence;
using ExpenseService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Serilog.Context;

namespace ExpenseService.Infrastructure.Messaging;

public interface IRabbitMqEventPublisher
{
    Task PublishRawAsync(
        string routingKey,
        string payload,
        string eventType,
        Guid tenantId,
        string correlationId,
        CancellationToken cancellationToken = default);
}

public sealed class RabbitMqEventPublisher(
    IRabbitMqConnectionProvider connectionProvider,
    ILogger<RabbitMqEventPublisher> logger) : IRabbitMqEventPublisher
{
    public async Task PublishRawAsync(
        string routingKey,
        string payload,
        string eventType,
        Guid tenantId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        var connection = await connectionProvider.GetConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.ExpenseExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var body = Encoding.UTF8.GetBytes(payload);
        var properties = new BasicProperties
        {
            Persistent = true,
            ContentType = "application/json",
            CorrelationId = correlationId,
            Type = eventType,
            Headers = new Dictionary<string, object?>
            {
                [RabbitMqConstants.CorrelationIdHeader] = correlationId,
                [RabbitMqConstants.TenantIdHeader] = tenantId.ToString()
            }
        };

        await channel.BasicPublishAsync(
            exchange: RabbitMqConstants.ExpenseExchange,
            routingKey: routingKey,
            mandatory: false,
            basicProperties: properties,
            body: body,
            cancellationToken: cancellationToken);

        logger.LogInformation(
            "Published event {EventType} to exchange {Exchange} with routing key {RoutingKey} | TenantId={TenantId} CorrelationId={CorrelationId}",
            eventType, RabbitMqConstants.ExpenseExchange, routingKey, tenantId, correlationId);
    }
}

public sealed class OutboxProcessorService(
    IServiceScopeFactory scopeFactory,
    IRabbitMqEventPublisher publisher,
    ILogger<OutboxProcessorService> logger) : BackgroundService
{
    private const int BatchSize = 20;
    private const int MaxRetries = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("OutboxProcessorService started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingMessagesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error in OutboxProcessorService polling cycle.");
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task ProcessPendingMessagesAsync(CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();

        var pendingMessages = await dbContext.OutboxMessages
            .Where(m => m.ProcessedOnUtc == null && m.RetryCount < MaxRetries)
            .OrderBy(m => m.OccurredOnUtc)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        if (pendingMessages.Count == 0)
            return;

        foreach (var message in pendingMessages)
        {
            using (LogContext.PushProperty("CorrelationId", message.CorrelationId))
            using (LogContext.PushProperty("TenantId", message.TenantId.ToString()))
            using (LogContext.PushProperty("OutboxMessageId", message.Id))
            {
                try
                {
                    await publisher.PublishRawAsync(
                        message.RoutingKey,
                        message.Payload,
                        message.EventType,
                        message.TenantId,
                        message.CorrelationId,
                        cancellationToken);

                    message.ProcessedOnUtc = DateTime.UtcNow;
                    message.LastError = null;
                }
                catch (Exception ex)
                {
                    message.RetryCount++;
                    message.LastError = ex.Message.Length > 1000 ? ex.Message[..1000] : ex.Message;
                    logger.LogWarning(
                        ex,
                        "Failed to publish outbox message {OutboxMessageId} ({EventType}) (Attempt {RetryCount}/{MaxRetries})",
                        message.Id, message.EventType, message.RetryCount, MaxRetries);
                }
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
