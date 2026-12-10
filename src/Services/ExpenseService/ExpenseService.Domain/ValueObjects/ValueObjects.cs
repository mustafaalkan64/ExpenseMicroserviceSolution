using System.Text.RegularExpressions;
using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;
using ExpenseService.Domain.Enums;

namespace ExpenseService.Domain.ValueObjects;

public sealed class Money : ValueObject
{
    public decimal Amount { get; private set; }
    public Currency Currency { get; private set; }

    private Money() { }

    private Money(decimal amount, Currency currency)
    {
        Amount = decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
        Currency = currency;
    }

    public static Money Create(decimal amount, Currency currency)
    {
        if (amount <= 0)
            throw new DomainException("Harcama tutarı sıfırdan büyük olmalıdır.", "invalid_amount");

        if (!Enum.IsDefined(currency))
            throw new DomainException("Geçersiz para birimi. Desteklenenler: TRY, USD, EUR.", "invalid_currency");

        return new Money(amount, currency);
    }

    protected override IEnumerable<object?> GetAtomicValues()
    {
        yield return Amount;
        yield return Currency;
    }

    public override string ToString() => $"{Amount:N2} {Currency}";
}

public sealed class ExpenseDescription : ValueObject
{
    public const int MinLength = 20;
    public const int MaxLength = 1000;

    public string Value { get; private set; } = string.Empty;

    private ExpenseDescription() { }

    private ExpenseDescription(string value) => Value = value;

    public static ExpenseDescription Create(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length < MinLength)
            throw new DomainException($"Açıklama en az {MinLength} karakter olmalıdır.", "description_too_short");

        if (trimmed.Length > MaxLength)
            throw new DomainException($"Açıklama en fazla {MaxLength} karakter olabilir.", "description_too_long");

        return new ExpenseDescription(trimmed);
    }

    protected override IEnumerable<object?> GetAtomicValues()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}

public sealed class RejectionReason : ValueObject
{
    public const int MinLength = 10;
    public const int MaxLength = 500;

    public string Value { get; private set; } = string.Empty;

    private RejectionReason() { }

    private RejectionReason(string value) => Value = value;

    public static RejectionReason Create(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length < MinLength)
            throw new DomainException($"Red nedeni en az {MinLength} karakter olmalıdır.", "rejection_reason_too_short");

        if (trimmed.Length > MaxLength)
            throw new DomainException($"Red nedeni en fazla {MaxLength} karakter olabilir.", "rejection_reason_too_long");

        return new RejectionReason(trimmed);
    }

    protected override IEnumerable<object?> GetAtomicValues()
    {
        yield return Value;
    }

    public override string ToString() => Value;
}

public sealed partial class EmailAddress : ValueObject
{
    public string Value { get; private set; } = string.Empty;

    private EmailAddress() { }

    private EmailAddress(string value) => Value = value;

    public static EmailAddress Create(string value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized) || !EmailRegex().IsMatch(normalized))
            throw new DomainException("Geçerli bir e-posta adresi giriniz.", "invalid_email");

        return new EmailAddress(normalized);
    }

    protected override IEnumerable<object?> GetAtomicValues()
    {
        yield return Value;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex EmailRegex();
}
