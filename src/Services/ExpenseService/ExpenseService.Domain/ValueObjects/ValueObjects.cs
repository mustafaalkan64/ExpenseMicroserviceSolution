using System.Text.RegularExpressions;
using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;
using BuildingBlocks.Domain.Results;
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

    public static Result<Money> TryCreate(decimal amount, Currency currency)
    {
        if (amount <= 0)
            return Error.Failure("invalid_amount", "Harcama tutarı sıfırdan büyük olmalıdır.");

        if (!Enum.IsDefined(currency))
            return Error.Failure("invalid_currency", "Geçersiz para birimi. Desteklenenler: TRY, USD, EUR.");

        return new Money(amount, currency);
    }

    public static Money Create(decimal amount, Currency currency)
    {
        var result = TryCreate(amount, currency);
        return result.IsSuccess
            ? result.Value
            : throw new DomainException(result.Error.Message, result.Error.Code);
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

    public static Result<ExpenseDescription> TryCreate(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length < MinLength)
            return Error.Failure("description_too_short", $"Açıklama en az {MinLength} karakter olmalıdır.");

        if (trimmed.Length > MaxLength)
            return Error.Failure("description_too_long", $"Açıklama en fazla {MaxLength} karakter olabilir.");

        return new ExpenseDescription(trimmed);
    }

    public static ExpenseDescription Create(string value)
    {
        var result = TryCreate(value);
        return result.IsSuccess
            ? result.Value
            : throw new DomainException(result.Error.Message, result.Error.Code);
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

    public static Result<RejectionReason> TryCreate(string value)
    {
        var trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length < MinLength)
            return Error.Failure("rejection_reason_too_short", $"Red nedeni en az {MinLength} karakter olmalıdır.");

        if (trimmed.Length > MaxLength)
            return Error.Failure("rejection_reason_too_long", $"Red nedeni en fazla {MaxLength} karakter olabilir.");

        return new RejectionReason(trimmed);
    }

    public static RejectionReason Create(string value)
    {
        var result = TryCreate(value);
        return result.IsSuccess
            ? result.Value
            : throw new DomainException(result.Error.Message, result.Error.Code);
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

    public static Result<EmailAddress> TryCreate(string value)
    {
        var normalized = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalized) || !EmailRegex().IsMatch(normalized))
            return Error.Failure("invalid_email", "Geçerli bir e-posta adresi giriniz.");

        return new EmailAddress(normalized);
    }

    public static EmailAddress Create(string value)
    {
        var result = TryCreate(value);
        return result.IsSuccess
            ? result.Value
            : throw new DomainException(result.Error.Message, result.Error.Code);
    }

    protected override IEnumerable<object?> GetAtomicValues()
    {
        yield return Value;
    }

    public override string ToString() => Value;

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled | RegexOptions.IgnoreCase)]
    private static partial Regex EmailRegex();
}
