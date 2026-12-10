using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationService.Application.Abstractions;
using NotificationService.Domain.Entities;

namespace NotificationService.Infrastructure.HttpClients;

public sealed class ExpenseApiClient(
    HttpClient httpClient,
    IOptions<InternalServiceAuthSettings> authSettings,
    ILogger<ExpenseApiClient> logger) : IExpenseApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<InternalExpenseDetailDto?> GetExpenseDetailAsync(
        Guid expenseId,
        Guid tenantId,
        string correlationId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/internal/expenses/{expenseId}");
            request.Headers.Add(RabbitMqConstants.InternalApiKeyHeader, authSettings.Value.ApiKey);
            request.Headers.Add(RabbitMqConstants.TenantIdHeader, tenantId.ToString());
            request.Headers.Add(RabbitMqConstants.CorrelationIdHeader, correlationId);

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "ExpenseService returned {StatusCode} for expense {ExpenseId} | TenantId={TenantId} CorrelationId={CorrelationId}",
                    response.StatusCode, expenseId, tenantId, correlationId);
                return null;
            }

            return await response.Content.ReadFromJsonAsync<InternalExpenseDetailDto>(JsonOptions, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to fetch expense detail {ExpenseId} from ExpenseService; falling back to event payload | CorrelationId={CorrelationId}",
                expenseId, correlationId);
            return null;
        }
    }
}

public sealed class MockNotificationSender(ILogger<MockNotificationSender> logger) : INotificationSender
{
    public Task SendAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        logger.LogInformation(
            "[MOCK NOTIFICATION DISPATCHED] Channel={Channel} Type={Type} TenantId={TenantId} ExpenseId={ExpenseId} RecipientUserId={RecipientUserId} RecipientRole={RecipientRole} RecipientEmail={RecipientEmail} Title={Title} Message={Message}",
            notification.Channel,
            notification.Type,
            notification.TenantId,
            notification.ExpenseId,
            notification.RecipientUserId,
            notification.RecipientRole,
            notification.RecipientEmail,
            notification.Title,
            notification.Message);

        return Task.CompletedTask;
    }
}
