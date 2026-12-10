using System.Security.Claims;
using System.Text.Encodings.Web;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using BuildingBlocks.Infrastructure.Persistence;
using ExpenseService.Domain.Repositories;
using ExpenseService.Infrastructure.Messaging;
using ExpenseService.Infrastructure.Persistence;
using ExpenseService.Infrastructure.Persistence.Interceptors;
using ExpenseService.Infrastructure.Persistence.Seed;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ExpenseService.IntegrationTests.Infrastructure;

public sealed class ExpenseServiceWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _databaseName = $"ExpenseIntegrationDb_{Guid.NewGuid():N}";
    private bool _seeded;
    private readonly object _seedLock = new();

    public FakeIdentityProviderService IdentityProvider { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:AutoMigrateAndSeed"] = "false",
                ["InternalAuth:ApiKey"] = "test-internal-api-key",
                ["CurrencyRates:USD"] = "35.0",
                ["CurrencyRates:EUR"] = "38.0"
            });
        });

        builder.ConfigureServices(services =>
        {
            // Remove Npgsql DbContext registrations (including EF Core 9/10 IDbContextOptionsConfiguration)
            services.RemoveAll<DbContextOptions<ExpenseDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<ExpenseDbContext>>();
            services.RemoveAll<ExpenseDbContext>();

            services.AddDbContext<ExpenseDbContext>((sp, options) =>
            {
                options.UseInMemoryDatabase(_databaseName);
                options.AddInterceptors(
                    sp.GetRequiredService<AuditAndSoftDeleteInterceptor>(),
                    sp.GetRequiredService<OutboxDomainEventsInterceptor>());
            });

            // Remove Outbox background worker so RabbitMQ is not required
            var outboxWorker = services.SingleOrDefault(
                d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(OutboxProcessorService));
            if (outboxWorker is not null)
                services.Remove(outboxWorker);

            // Replace Keycloak HTTP client with in-memory FakeIdentityProviderService
            services.RemoveAll<IIdentityProviderService>();
            services.AddSingleton<IIdentityProviderService>(IdentityProvider);

            // Replace OIDC JwtBearer default auth with deterministic header-based TestAuthHandler
            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                options.DefaultScheme = TestAuthHandler.SchemeName;
            }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        });
    }

    public void EnsureSeeded()
    {
        if (_seeded) return;
        lock (_seedLock)
        {
            if (_seeded) return;
            using var scope = Services.CreateScope();
            var seeder = scope.ServiceProvider.GetRequiredService<ExpenseDbSeeder>();
            seeder.SeedAsync().GetAwaiter().GetResult();
            _seeded = true;
        }
    }

    public HttpClient CreateAnonymousClient()
    {
        EnsureSeeded();
        return CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public HttpClient CreateClientAs(
        Guid userId,
        Guid tenantId,
        string tenantCode,
        string email,
        string fullName,
        params string[] roles)
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.UserIdHeader, userId.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.TenantIdHeader, tenantId.ToString());
        client.DefaultRequestHeaders.Add(TestAuthHandler.TenantCodeHeader, tenantCode);
        client.DefaultRequestHeaders.Add(TestAuthHandler.EmailHeader, email);
        client.DefaultRequestHeaders.Add(TestAuthHandler.NameHeader, fullName);
        client.DefaultRequestHeaders.Add(TestAuthHandler.RolesHeader, string.Join(',', roles));
        return client;
    }

    public HttpClient CreateAcmeAdminClient() => CreateClientAs(
        SeedConstants.AcmeAdminUserId, SeedConstants.AcmeTenantId, "ACME",
        "admin@acme.com", "Ahmet Yılmaz (ACME Admin)", StaticRoles.Admin);

    public HttpClient CreateAcmeHrClient() => CreateClientAs(
        SeedConstants.AcmeHrUserId, SeedConstants.AcmeTenantId, "ACME",
        "hr@acme.com", "Ayşe Demir (ACME HR)", StaticRoles.HR);

    public HttpClient CreateAcmePersonelClient() => CreateClientAs(
        SeedConstants.AcmePersonelUserId, SeedConstants.AcmeTenantId, "ACME",
        "personel@acme.com", "Mehmet Kaya (ACME Personel)", StaticRoles.Personel);

    public HttpClient CreateAcmeSharedEmailClient() => CreateClientAs(
        SeedConstants.AcmeSharedEmailUserId, SeedConstants.AcmeTenantId, "ACME",
        "ortak@izometri.com", "Ortak Kullanıcı (ACME)", StaticRoles.Personel);

    public HttpClient CreateBetaAdminClient() => CreateClientAs(
        SeedConstants.BetaAdminUserId, SeedConstants.BetaTenantId, "BETA",
        "admin@beta.com", "Can Öztürk (BETA Admin)", StaticRoles.Admin);
}

public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "IntegrationTestAuth";
    public const string UserIdHeader = "X-Test-UserId";
    public const string TenantIdHeader = "X-Test-TenantId";
    public const string TenantCodeHeader = "X-Test-TenantCode";
    public const string EmailHeader = "X-Test-Email";
    public const string NameHeader = "X-Test-Name";
    public const string RolesHeader = "X-Test-Roles";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(UserIdHeader, out var userIdValues) ||
            string.IsNullOrWhiteSpace(userIdValues.FirstOrDefault()))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var claims = new List<Claim>
        {
            new(CustomClaimTypes.UserId, userIdValues.First()!),
            new(ClaimTypes.NameIdentifier, userIdValues.First()!)
        };

        if (Request.Headers.TryGetValue(TenantIdHeader, out var tenantId))
            claims.Add(new Claim(CustomClaimTypes.TenantId, tenantId.First()!));

        if (Request.Headers.TryGetValue(TenantCodeHeader, out var tenantCode))
            claims.Add(new Claim(CustomClaimTypes.TenantCode, tenantCode.First()!));

        if (Request.Headers.TryGetValue(EmailHeader, out var email))
            claims.Add(new Claim(ClaimTypes.Email, email.First()!));

        if (Request.Headers.TryGetValue(NameHeader, out var name))
            claims.Add(new Claim(ClaimTypes.Name, name.First()!));

        if (Request.Headers.TryGetValue(RolesHeader, out var rolesHeader))
        {
            foreach (var role in rolesHeader.First()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
            }
        }

        var identity = new ClaimsIdentity(claims, SchemeName);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

public sealed class FakeIdentityProviderService : IIdentityProviderService
{
    public List<string> CreatedUsernames { get; } = [];
    public List<(string Username, IReadOnlyCollection<string> Roles)> RoleUpdates { get; } = [];
    public List<string> DisabledUsernames { get; } = [];

    private readonly Dictionary<string, string> _passwords = new(StringComparer.OrdinalIgnoreCase);

    public Task<Result<IdentityTokenResponse>> LoginAsync(
        string tenantCode,
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        var username = $"{tenantCode.Trim().ToLowerInvariant()}:{email.Trim().ToLowerInvariant()}";
        if (DisabledUsernames.Contains(username, StringComparer.OrdinalIgnoreCase))
            return Task.FromResult<Result<IdentityTokenResponse>>(
                Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials"));

        var expectedPassword = _passwords.TryGetValue(username, out var custom) ? custom : SeedConstants.DefaultPassword;
        if (password != expectedPassword)
            return Task.FromResult<Result<IdentityTokenResponse>>(
                Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials"));

        return Task.FromResult<Result<IdentityTokenResponse>>(
            new IdentityTokenResponse($"fake-kc-token-{username}", $"fake-refresh-{username}", 7200, "Bearer"));
    }

    public Task<Result> CreateUserAsync(
        Guid userId,
        Guid tenantId,
        string tenantCode,
        string fullName,
        string email,
        string password,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var username = $"{tenantCode.Trim().ToLowerInvariant()}:{email.Trim().ToLowerInvariant()}";
        CreatedUsernames.Add(username);
        _passwords[username] = password;
        return Task.FromResult(Result.Success());
    }

    public Task<Result> ReplaceUserRolesAsync(
        string tenantCode,
        string email,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var username = $"{tenantCode.Trim().ToLowerInvariant()}:{email.Trim().ToLowerInvariant()}";
        RoleUpdates.Add((username, roles));
        return Task.FromResult(Result.Success());
    }

    public Task<Result> DisableUserAsync(
        string tenantCode,
        string email,
        CancellationToken cancellationToken = default)
    {
        var username = $"{tenantCode.Trim().ToLowerInvariant()}:{email.Trim().ToLowerInvariant()}";
        DisabledUsernames.Add(username);
        return Task.FromResult(Result.Success());
    }
}
