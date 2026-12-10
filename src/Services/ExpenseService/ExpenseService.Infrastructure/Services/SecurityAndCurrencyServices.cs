using ExpenseService.Domain.Enums;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using Microsoft.Extensions.Configuration;

namespace ExpenseService.Infrastructure.Services;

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
