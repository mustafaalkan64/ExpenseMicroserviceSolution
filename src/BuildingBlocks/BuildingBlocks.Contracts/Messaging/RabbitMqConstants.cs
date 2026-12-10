namespace BuildingBlocks.Contracts.Messaging;

public static class RabbitMqConstants
{
    public const string ExpenseExchange = "izometri.expense.events";
    public const string NotificationQueue = "notification.expense.events";

    // Exponential Backoff Retry & Dead Letter Topology
    public const string RetryExchange = "izometri.expense.events.retry.backoff";
    public const string NotificationRetryQueuePrefix = "notification.expense.events.retry";
    public const string DeadLetterExchange = "izometri.expense.events.dlx";
    public const string NotificationDeadLetterQueue = "notification.expense.events.dlq";

    public const string ExpenseCreatedRoutingKey = "expense.created";
    public const string ExpenseApprovedRoutingKey = "expense.approved";
    public const string ExpenseRejectedRoutingKey = "expense.rejected";

    public const string CorrelationIdHeader = "X-Correlation-Id";
    public const string TenantIdHeader = "X-Tenant-Id";
    public const string InternalApiKeyHeader = "X-Internal-Api-Key";
    public const string RetryCountHeader = "x-retry-count";
    public const string RetryTierHeader = "x-retry-tier";
    public const string LastErrorHeader = "x-last-error";

    public const int ConsumerMaxRetryAttempts = 3;
    public const int ConsumerBaseRetryDelayMs = 2_000;
    public const int ConsumerMaxRetryDelayMs = 60_000;

    public static string GetNotificationRetryQueueName(int retryNumber) =>
        $"{NotificationRetryQueuePrefix}.{retryNumber}";
}
