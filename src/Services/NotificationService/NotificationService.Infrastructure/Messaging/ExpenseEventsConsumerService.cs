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
using NotificationService.Application.Features.Events.ProcessExpenseEvents;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace NotificationService.Infrastructure.Messaging;

public sealed record ConsumerRetryDecision(bool ShouldRetry, int AttemptNumber, int NextRetryCount);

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
    /// Evaluates whether a failed delivery should be retried or dead-lettered.
    /// With maxAttempts = 3:
    /// - Failure on Attempt 1 (retryCount=0) -> Retry (x-retry-count=1)
    /// - Failure on Attempt 2 (retryCount=1) -> Retry (x-retry-count=2)
    /// - Failure on Attempt 3 (retryCount=2) -> DeadLetter (requeue: false -> DLX -> DLQ)
    /// </summary>
    public static ConsumerRetryDecision EvaluateFailure(
        IDictionary<string, object?>? headers,
        int maxAttempts = RabbitMqConstants.ConsumerMaxRetryAttempts)
    {
        var currentRetryCount = GetRetryCount(headers);
        var attemptNumber = currentRetryCount + 1;
        var shouldRetry = attemptNumber < maxAttempts;
        return new ConsumerRetryDecision(shouldRetry, attemptNumber, currentRetryCount + 1);
    }
}

public sealed class ExpenseEventsConsumerService(
    IRabbitMqConnectionProvider connectionProvider,
    IServiceScopeFactory scopeFactory,
    ILogger<ExpenseEventsConsumerService> logger) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

                    try
                    {
                        await HandleMessageAsync(routingKey, payload, stoppingToken);
                        await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        await HandleFailureAsync(channel, ea, ex, stoppingToken);
                    }
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.NotificationQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "NotificationService RabbitMQ consumer listening on queue {Queue} (MaxAttempts={MaxAttempts}, RetryDelayMs={RetryDelayMs}, DLQ={Dlq}).",
                    RabbitMqConstants.NotificationQueue,
                    RabbitMqConstants.ConsumerMaxRetryAttempts,
                    RabbitMqConstants.ConsumerRetryDelayMs,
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

    private static async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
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

        // 3. Delayed Retry Exchange & Retry Queue (TTL -> dead-letters back to main exchange preserving original routing key)
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.RetryExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var retryQueueArgs = new Dictionary<string, object?>
        {
            ["x-message-ttl"] = RabbitMqConstants.ConsumerRetryDelayMs,
            ["x-dead-letter-exchange"] = RabbitMqConstants.ExpenseExchange
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.NotificationRetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryQueueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.NotificationRetryQueue,
            exchange: RabbitMqConstants.RetryExchange,
            routingKey: "#",
            cancellationToken: cancellationToken);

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
            RabbitMqConstants.ConsumerMaxRetryAttempts);

        if (decision.ShouldRetry)
        {
            logger.LogWarning(
                exception,
                "Failed consuming message {RoutingKey} on attempt {Attempt}/{MaxAttempts}; scheduling delayed retry ({DelayMs}ms).",
                ea.RoutingKey,
                decision.AttemptNumber,
                RabbitMqConstants.ConsumerMaxRetryAttempts,
                RabbitMqConstants.ConsumerRetryDelayMs);

            var headers = ea.BasicProperties?.Headers is not null
                ? new Dictionary<string, object?>(ea.BasicProperties.Headers)
                : new Dictionary<string, object?>();

            headers[RabbitMqConstants.RetryCountHeader] = decision.NextRetryCount;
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
            RabbitMqConstants.ConsumerMaxRetryAttempts,
            ea.RoutingKey,
            RabbitMqConstants.NotificationDeadLetterQueue);

        await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: cancellationToken);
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
