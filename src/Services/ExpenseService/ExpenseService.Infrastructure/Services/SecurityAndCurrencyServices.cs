using System.Security.Cryptography;
using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using Microsoft.Extensions.Configuration;

namespace ExpenseService.Infrastructure.Services;

public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int Iterations = 100_000;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string passwordHash)
    {
        var parts = passwordHash.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations))
            return false;

        var salt = Convert.FromBase64String(parts[1]);
        var expectedHash = Convert.FromBase64String(parts[2]);
        var actualHash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expectedHash.Length);

        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }
}

public sealed class ConfigurableCurrencyConverter(IConfiguration configuration) : ICurrencyConverter
{
    public decimal ConvertToTry(Money money)
    {
        var rate = money.Currency switch
        {
            Currency.TRY => 1m,
            Currency.USD => configuration.GetValue<decimal?>("CurrencyRates:USD") ?? 35.00m,
            Currency.EUR => configuration.GetValue<decimal?>("CurrencyRates:EUR") ?? 38.00m,
            _ => throw new InvalidOperationException($"Unsupported currency: {money.Currency}")
        };

        return decimal.Round(money.Amount * rate, 2, MidpointRounding.AwayFromZero);
    }
}
