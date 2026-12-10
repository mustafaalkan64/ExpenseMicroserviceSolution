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

                await channel.ExchangeDeclareAsync(
                    exchange: RabbitMqConstants.ExpenseExchange,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                await channel.QueueDeclareAsync(
                    queue: RabbitMqConstants.NotificationQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    cancellationToken: stoppingToken);

                await channel.QueueBindAsync(RabbitMqConstants.NotificationQueue, RabbitMqConstants.ExpenseExchange, RabbitMqConstants.ExpenseCreatedRoutingKey, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(RabbitMqConstants.NotificationQueue, RabbitMqConstants.ExpenseExchange, RabbitMqConstants.ExpenseApprovedRoutingKey, cancellationToken: stoppingToken);
                await channel.QueueBindAsync(RabbitMqConstants.NotificationQueue, RabbitMqConstants.ExpenseExchange, RabbitMqConstants.ExpenseRejectedRoutingKey, cancellationToken: stoppingToken);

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
                        logger.LogError(ex, "Error consuming message with routing key {RoutingKey}", routingKey);
                        await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, cancellationToken: stoppingToken);
                    }
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.NotificationQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation("NotificationService RabbitMQ consumer listening on queue {Queue}.", RabbitMqConstants.NotificationQueue);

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
