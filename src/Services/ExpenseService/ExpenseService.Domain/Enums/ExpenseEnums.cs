namespace ExpenseService.Domain.Enums;

public enum ExpenseCategory
{
    Travel = 1,      // Seyahat
    Supplies = 2,    // Malzeme
    Education = 3,   // Eğitim
    Other = 4        // Diğer
}

public enum Currency
{
    TRY = 1,
    USD = 2,
    EUR = 3
}

public enum ExpenseStatus
{
    Draft = 1,
    Pending = 2,
    Approved = 3,
    Rejected = 4
}

public enum ApprovalStage
{
    None = 0,
    PendingHr = 1,
    PendingAdmin = 2,
    Completed = 3,
    Rejected = 4
}
