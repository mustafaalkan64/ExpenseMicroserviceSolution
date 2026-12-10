using System.Globalization;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Contracts.Events;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Infrastructure.Messaging;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationService.Application.Features.Events.ProcessExpenseEvents;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Serilog.Context;

namespace NotificationService.Infrastructure.Messaging;

public sealed record ConsumerRetryDecision(
    bool ShouldRetry,
    int AttemptNumber,
    int NextRetryCount,
    int DelayMs,
    string? RetryQueueName);

public static class ConsumerRetryPolicy
{
    public static int GetRetryCount(IDictionary<string, object?>? headers)
    {
        if (headers is null || !headers.TryGetValue(RabbitMqConstants.RetryCountHeader, out var raw) || raw is null)
            return 0;

        return raw switch
        {
            int i => Math.Max(0, i),
            long l => (int)Math.Max(0, l),
            short s => Math.Max(0, (int)s),
            byte b => b,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => Math.Max(0, parsed),
            string str when int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => Math.Max(0, parsed),
            _ => 0
        };
    }

    /// <summary>
    /// Computes exponential backoff delay: min(maxDelayMs, baseDelayMs * 2^(retryNumber - 1)).
    /// Example with baseDelayMs=2000, maxDelayMs=60000:
    /// - Retry 1 -> 2,000 ms (2s)
    /// - Retry 2 -> 4,000 ms (4s)
    /// - Retry 3 -> 8,000 ms (8s)
    /// - Retry 4 -> 16,000 ms (16s)
    /// - Retry 5 -> 32,000 ms (32s)
    /// - Retry 6+ -> 60,000 ms (capped)
    /// </summary>
    public static int CalculateExponentialBackoffMs(
        int retryNumber,
        int baseDelayMs = RabbitMqConstants.ConsumerBaseRetryDelayMs,
        int maxDelayMs = RabbitMqConstants.ConsumerMaxRetryDelayMs)
    {
        if (retryNumber <= 0)
            return 0;

        var safeBase = Math.Max(100, baseDelayMs);
        var safeMax = Math.Max(safeBase, maxDelayMs);
        var exponent = Math.Min(retryNumber - 1, 20);
        var computed = (long)safeBase * (1L << exponent);

        return (int)Math.Min(computed, safeMax);
    }

    /// <summary>
    /// Evaluates whether a failed delivery should be retried via a tiered exponential backoff queue or dead-lettered.
    /// With maxAttempts = 3 and baseDelayMs = 2000:
    /// - Failure on Attempt 1 (retryCount=0) -> Retry 1 (2s TTL, notification.expense.events.retry.1)
    /// - Failure on Attempt 2 (retryCount=1) -> Retry 2 (4s TTL, notification.expense.events.retry.2)
    /// - Failure on Attempt 3 (retryCount=2) -> DeadLetter (requeue: false -> DLX -> DLQ)
    /// </summary>
    public static ConsumerRetryDecision EvaluateFailure(
        IDictionary<string, object?>? headers,
        int maxAttempts = RabbitMqConstants.ConsumerMaxRetryAttempts,
        int baseDelayMs = RabbitMqConstants.ConsumerBaseRetryDelayMs,
        int maxDelayMs = RabbitMqConstants.ConsumerMaxRetryDelayMs)
    {
        var safeMaxAttempts = Math.Max(1, maxAttempts);
        var currentRetryCount = GetRetryCount(headers);
        var attemptNumber = currentRetryCount + 1;
        var shouldRetry = attemptNumber < safeMaxAttempts;

        if (!shouldRetry)
        {
            return new ConsumerRetryDecision(false, attemptNumber, currentRetryCount + 1, 0, null);
        }

        var nextRetry = currentRetryCount + 1;
        var delayMs = CalculateExponentialBackoffMs(nextRetry, baseDelayMs, maxDelayMs);
        var queueName = RabbitMqConstants.GetNotificationRetryQueueName(nextRetry);

        return new ConsumerRetryDecision(true, attemptNumber, nextRetry, delayMs, queueName);
    }
}

public sealed class ExpenseEventsConsumerService(
    IRabbitMqConnectionProvider connectionProvider,
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqSettings> rabbitMqOptions,
    ILogger<ExpenseEventsConsumerService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private int MaxAttempts => Math.Max(1, rabbitMqOptions.Value.ConsumerMaxRetryAttempts);
    private int BaseRetryDelayMs => Math.Max(100, rabbitMqOptions.Value.ConsumerBaseRetryDelayMs);
    private int MaxRetryDelayMs => Math.Max(BaseRetryDelayMs, rabbitMqOptions.Value.ConsumerMaxRetryDelayMs);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var connection = await connectionProvider.GetConnectionAsync(stoppingToken);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await DeclareTopologyAsync(channel, stoppingToken);
                await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    var routingKey = ea.RoutingKey;
                    var payload = Encoding.UTF8.GetString(ea.Body.ToArray());
                    var correlationId = ea.BasicProperties?.CorrelationId ?? string.Empty;
                    var tenantId = ExtractHeaderString(ea.BasicProperties?.Headers, RabbitMqConstants.TenantIdHeader);

                    using (LogContext.PushProperty("CorrelationId", correlationId))
                    using (LogContext.PushProperty("TenantId", tenantId))
                    using (LogContext.PushProperty("RoutingKey", routingKey))
                    {
                        try
                        {
                            await HandleMessageAsync(routingKey, payload, stoppingToken);
                            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                        }
                        catch (Exception ex)
                        {
                            await HandleFailureAsync(channel, ea, ex, stoppingToken);
                        }
                    }
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.NotificationQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                var schedule = Enumerable.Range(1, Math.Max(0, MaxAttempts - 1))
                    .Select(r => $"{ConsumerRetryPolicy.CalculateExponentialBackoffMs(r, BaseRetryDelayMs, MaxRetryDelayMs)}ms");

                logger.LogInformation(
                    "NotificationService RabbitMQ consumer listening on queue {Queue} (MaxAttempts={MaxAttempts}, ExponentialBackoff=[{BackoffSchedule}], DLQ={Dlq}).",
                    RabbitMqConstants.NotificationQueue,
                    MaxAttempts,
                    string.Join(" -> ", schedule),
                    RabbitMqConstants.NotificationDeadLetterQueue);

                await Task.Delay(Timeout.Infinite, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "RabbitMQ consumer connection failed; retrying in 5 seconds.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        // 1. Main Topic Exchange
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.ExpenseExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        // 2. Dead Letter Exchange & DLQ
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.DeadLetterExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.NotificationDeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.NotificationDeadLetterQueue,
            exchange: RabbitMqConstants.DeadLetterExchange,
            routingKey: RabbitMqConstants.NotificationDeadLetterQueue,
            cancellationToken: cancellationToken);

        // 3. Exponential Backoff Retry Topology (Headers Exchange + Tiered TTL Queues -> avoids Head-of-Line blocking and preserves original routing key)
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.RetryExchange,
            type: ExchangeType.Headers,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        for (var retryNumber = 1; retryNumber < MaxAttempts; retryNumber++)
        {
            var delayMs = ConsumerRetryPolicy.CalculateExponentialBackoffMs(retryNumber, BaseRetryDelayMs, MaxRetryDelayMs);
            var retryQueueName = RabbitMqConstants.GetNotificationRetryQueueName(retryNumber);

            var retryQueueArgs = new Dictionary<string, object?>
            {
                ["x-message-ttl"] = delayMs,
                ["x-dead-letter-exchange"] = RabbitMqConstants.ExpenseExchange
            };

            await channel.QueueDeclareAsync(
                queue: retryQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: retryQueueArgs,
                cancellationToken: cancellationToken);

            var bindingArgs = new Dictionary<string, object?>
            {
                ["x-match"] = "all",
                [RabbitMqConstants.RetryTierHeader] = retryNumber.ToString(CultureInfo.InvariantCulture)
            };

            await channel.QueueBindAsync(
                queue: retryQueueName,
                exchange: RabbitMqConstants.RetryExchange,
                routingKey: string.Empty,
                arguments: bindingArgs,
                cancellationToken: cancellationToken);
        }

        // 4. Main Notification Queue wired to DLX/DLQ on Nack(requeue: false)
        var mainQueueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqConstants.DeadLetterExchange,
            ["x-dead-letter-routing-key"] = RabbitMqConstants.NotificationDeadLetterQueue
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.NotificationQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: mainQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(RabbitMqConstants.NotificationQueue, RabbitMqConstants.ExpenseExchange, RabbitMqConstants.ExpenseCreatedRoutingKey, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(RabbitMqConstants.NotificationQueue, RabbitMqConstants.ExpenseExchange, RabbitMqConstants.ExpenseApprovedRoutingKey, cancellationToken: cancellationToken);
        await channel.QueueBindAsync(RabbitMqConstants.NotificationQueue, RabbitMqConstants.ExpenseExchange, RabbitMqConstants.ExpenseRejectedRoutingKey, cancellationToken: cancellationToken);
    }

    private async Task HandleFailureAsync(
        IChannel channel,
        BasicDeliverEventArgs ea,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var decision = ConsumerRetryPolicy.EvaluateFailure(
            ea.BasicProperties?.Headers,
            MaxAttempts,
            BaseRetryDelayMs,
            MaxRetryDelayMs);

        if (decision.ShouldRetry)
        {
            logger.LogWarning(
                exception,
                "Failed consuming message {RoutingKey} on attempt {Attempt}/{MaxAttempts}; scheduling exponential backoff retry #{Retry} ({DelayMs}ms via {RetryQueue}).",
                ea.RoutingKey,
                decision.AttemptNumber,
                MaxAttempts,
                decision.NextRetryCount,
                decision.DelayMs,
                decision.RetryQueueName);

            var headers = ea.BasicProperties?.Headers is not null
                ? new Dictionary<string, object?>(ea.BasicProperties.Headers)
                : new Dictionary<string, object?>();

            headers[RabbitMqConstants.RetryCountHeader] = decision.NextRetryCount;
            headers[RabbitMqConstants.RetryTierHeader] = decision.NextRetryCount.ToString(CultureInfo.InvariantCulture);
            headers[RabbitMqConstants.LastErrorHeader] = exception.Message.Length > 500
                ? exception.Message[..500]
                : exception.Message;

            var retryProperties = new BasicProperties
            {
                Persistent = true,
                ContentType = ea.BasicProperties?.ContentType ?? "application/json",
                CorrelationId = ea.BasicProperties?.CorrelationId,
                Type = ea.BasicProperties?.Type,
                Headers = headers
            };

            await channel.BasicPublishAsync(
                exchange: RabbitMqConstants.RetryExchange,
                routingKey: ea.RoutingKey,
                mandatory: false,
                basicProperties: retryProperties,
                body: ea.Body,
                cancellationToken: cancellationToken);

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: cancellationToken);
            return;
        }

        logger.LogError(
            exception,
            "Exhausted {Attempt}/{MaxAttempts} attempts for message {RoutingKey}; routing to DLQ ({Dlq}) via BasicNack(requeue: false).",
            decision.AttemptNumber,
            MaxAttempts,
            ea.RoutingKey,
            RabbitMqConstants.NotificationDeadLetterQueue);

        await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: cancellationToken);
    }

    private static string ExtractHeaderString(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var raw) || raw is null)
            return string.Empty;

        return raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string str => str,
            _ => raw.ToString() ?? string.Empty
        };
    }

    private async Task HandleMessageAsync(string routingKey, string payload, CancellationToken cancellationToken)
    {
        using var scope = scopeFactory.CreateScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        switch (routingKey)
        {
            case RabbitMqConstants.ExpenseCreatedRoutingKey:
            {
                var evt = JsonSerializer.Deserialize<ExpenseCreatedIntegrationEvent>(payload, JsonOptions)
                          ?? throw new InvalidOperationException("Failed to deserialize ExpenseCreatedIntegrationEvent.");
                await sender.Send(new ProcessExpenseCreatedCommand(evt), cancellationToken);
                break;
            }
            case RabbitMqConstants.ExpenseApprovedRoutingKey:
            {
                var evt = JsonSerializer.Deserialize<ExpenseApprovedIntegrationEvent>(payload, JsonOptions)
                          ?? throw new InvalidOperationException("Failed to deserialize ExpenseApprovedIntegrationEvent.");
                await sender.Send(new ProcessExpenseApprovedCommand(evt), cancellationToken);
                break;
            }
            case RabbitMqConstants.ExpenseRejectedRoutingKey:
            {
                var evt = JsonSerializer.Deserialize<ExpenseRejectedIntegrationEvent>(payload, JsonOptions)
                          ?? throw new InvalidOperationException("Failed to deserialize ExpenseRejectedIntegrationEvent.");
                await sender.Send(new ProcessExpenseRejectedCommand(evt), cancellationToken);
                break;
            }
            default:
                logger.LogWarning("Unhandled RabbitMQ routing key: {RoutingKey}", routingKey);
                break;
        }
    }
}
