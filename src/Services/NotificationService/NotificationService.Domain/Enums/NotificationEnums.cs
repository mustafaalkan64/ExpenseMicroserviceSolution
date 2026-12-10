namespace NotificationService.Domain.Enums;

public enum NotificationType
{
    ExpenseCreated = 1,
    ExpenseApproved = 2,
    ExpenseRejected = 3
}

public enum NotificationChannel
{
    InApp = 1,
    Email = 2
}

public enum NotificationStatus
{
    Pending = 1,
    Sent = 2,
    Failed = 3
}
