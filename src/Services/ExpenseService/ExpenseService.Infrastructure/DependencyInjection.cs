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

namespace ExpenseService.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddExpenseInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddScoped<OutboxDomainEventsInterceptor>();

        var connectionString = configuration.GetConnectionString("ExpenseDb")
                               ?? "Host=localhost;Port=5432;Database=expense_db;Username=postgres;Password=postgres";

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
        services.AddScoped<IRoleRepository, RoleRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IExpenseRepository, ExpenseRepository>();
        services.AddScoped<IUnitOfWork, EfUnitOfWork<ExpenseDbContext>>();

        // Domain & Infra Services
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ICurrencyConverter, ConfigurableCurrencyConverter>();
        services.AddHttpClient<IIdentityProviderService, KeycloakIdentityProviderService>(client =>
        {
            client.Timeout = TimeSpan.FromSeconds(15);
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
        var optionsBuilder = new DbContextOptionsBuilder<ExpenseDbContext>();
        optionsBuilder.UseNpgsql(
            "Host=localhost;Port=5432;Database=expense_db;Username=postgres;Password=postgres",
            b => b.MigrationsAssembly(typeof(ExpenseDbContext).Assembly.FullName));

        return new ExpenseDbContext(optionsBuilder.Options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public Guid? TenantId => null;
        public void SetTenant(Guid tenantId) { }
    }
}
