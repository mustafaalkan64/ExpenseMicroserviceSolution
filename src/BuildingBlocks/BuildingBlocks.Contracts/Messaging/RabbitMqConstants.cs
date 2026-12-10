namespace BuildingBlocks.Contracts.Messaging;

public static class RabbitMqConstants
{
    public const string ExpenseExchange = "izometri.expense.events";
    public const string NotificationQueue = "notification.expense.events";

    public const string ExpenseCreatedRoutingKey = "expense.created";
    public const string ExpenseApprovedRoutingKey = "expense.approved";
    public const string ExpenseRejectedRoutingKey = "expense.rejected";

    public const string CorrelationIdHeader = "X-Correlation-Id";
    public const string TenantIdHeader = "X-Tenant-Id";
    public const string InternalApiKeyHeader = "X-Internal-Api-Key";
}
