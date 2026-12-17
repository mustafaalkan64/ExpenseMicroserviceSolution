using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Infrastructure.Messaging;
using BuildingBlocks.Infrastructure.Persistence;
using ExpenseService.Domain.Repositories;
using ExpenseService.Infrastructure.Messaging;
using ExpenseService.Infrastructure.Persistence;
using ExpenseService.Infrastructure.Persistence.Interceptors;
using ExpenseService.Infrastructure.Persistence.Repositories;
using ExpenseService.Infrastructure.Persistence.Seed;
using ExpenseService.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;

namespace ExpenseService.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddExpenseInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddScoped<OutboxDomainEventsInterceptor>();

        var connectionString = configuration.GetConnectionString("ExpenseDb")
                               ?? "Host=localhost;Port=5435;Database=expense_db;Username=postgres;Password=postgres";

        services.AddDbContext<ExpenseDbContext>((sp, options) =>
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(ExpenseDbContext).Assembly.FullName);
                npgsql.EnableRetryOnFailure(3);
            });
            options.AddInterceptors(
                sp.GetRequiredService<AuditAndSoftDeleteInterceptor>(),
                sp.GetRequiredService<OutboxDomainEventsInterceptor>());
        });

        // Repositories & Unit of Work (TR-6)
        services.AddScoped<ITenantRepository, TenantRepository>();
        services.AddScoped<IExpenseRepository, ExpenseRepository>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork<ExpenseDbContext>>();

        // Domain & Infra Services (Users & Roles are managed exclusively by Keycloak with Polly v8 Resilience)
        services.AddSingleton<ICurrencyConverter, ConfigurableCurrencyConverter>();
        services.AddHttpClient<IIdentityProviderService, KeycloakIdentityProviderService>(client =>
        {
            // Timeouts are managed by Polly AttemptTimeout (5s) and TotalRequestTimeout (12s)
            client.Timeout = Timeout.InfiniteTimeSpan;
        })
        .AddStandardResilienceHandler(options =>
        {
            options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(5);
            options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(12);

            options.Retry.MaxRetryAttempts = 2;
            options.Retry.BackoffType = DelayBackoffType.Exponential;
            options.Retry.UseJitter = true;
            options.Retry.Delay = TimeSpan.FromMilliseconds(500);

            // Avoid retrying non-idempotent POST /admin/realms/{realm}/users while keeping token/GET/PUT retries active
            var defaultShouldHandle = options.Retry.ShouldHandle;
            options.Retry.ShouldHandle = args =>
            {
                var request = args.Outcome.Result?.RequestMessage;
                if (KeycloakIdentityProviderService.IsNonIdempotentUserCreation(request))
                {
                    return ValueTask.FromResult(false);
                }

                return defaultShouldHandle(args);
            };

            // Circuit Breaker (SamplingDuration must be >= 2 * AttemptTimeout)
            options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(15);
            options.CircuitBreaker.MinimumThroughput = 5;
            options.CircuitBreaker.FailureRatio = 0.5;
            options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(15);
        });

        // Messaging & Outbox (TR-7 & TB-1)
        services.AddSingleton<IRabbitMqConnectionProvider, RabbitMqConnectionProvider>();
        services.AddSingleton<IRabbitMqEventPublisher, RabbitMqEventPublisher>();
        services.AddHostedService<OutboxProcessorService>();

        // Seeder
        services.AddScoped<ExpenseDbSeeder>();

        return services;
    }
}

public sealed class ExpenseDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ExpenseDbContext>
{
    public ExpenseDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString = configuration.GetConnectionString("ExpenseDb")
                               ?? "Host=localhost;Port=5435;Database=expense_db;Username=postgres;Password=postgres";

        var optionsBuilder = new DbContextOptionsBuilder<ExpenseDbContext>();
        optionsBuilder.UseNpgsql(
            connectionString,
            b => b.MigrationsAssembly(typeof(ExpenseDbContext).Assembly.FullName));

        return new ExpenseDbContext(optionsBuilder.Options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public Guid? TenantId => null;
        public void SetTenant(Guid tenantId) { }
    }
}
