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
            new(CustomClaimTypes.Subject, userIdValues.First()!),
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
    private sealed class FakeKeycloakUser
    {
        public Guid Id { get; init; }
        public Guid TenantId { get; init; }
        public string TenantCode { get; init; } = string.Empty;
        public string Username => $"{TenantCode.ToLowerInvariant()}:{Email.ToLowerInvariant()}";
        public string FullName { get; init; } = string.Empty;
        public string Email { get; init; } = string.Empty;
        public string Password { get; set; } = SeedConstants.DefaultPassword;
        public bool Enabled { get; set; } = true;
        public DateTime? DeletedAtUtc { get; set; }
        public Guid? DeletedByUserId { get; set; }
        public IReadOnlyList<string> Roles { get; set; } = [];
        public DateTime CreatedAt { get; init; } = DateTime.UtcNow;

        public IdentityUserInfo ToInfo() => new(Id, TenantId, FullName, Email, Enabled, Roles, CreatedAt);
    }

    private readonly List<FakeKeycloakUser> _users = [];
    public List<string> CreatedUsernames { get; } = [];
    public List<(Guid UserId, IReadOnlyCollection<string> Roles)> RoleUpdates { get; } = [];
    public List<(Guid UserId, Guid? DeletedBy)> DisabledUsers { get; } = [];

    public FakeIdentityProviderService()
    {
        // Seed deterministic users matching docker/keycloak/izometri-realm.json
        _users.AddRange(
        [
            new FakeKeycloakUser { Id = SeedConstants.AcmeAdminUserId, TenantId = SeedConstants.AcmeTenantId, TenantCode = "ACME", FullName = "Ahmet Yılmaz (ACME Admin)", Email = "admin@acme.com", Roles = [StaticRoles.Admin] },
            new FakeKeycloakUser { Id = SeedConstants.AcmeHrUserId, TenantId = SeedConstants.AcmeTenantId, TenantCode = "ACME", FullName = "Ayşe Demir (ACME HR)", Email = "hr@acme.com", Roles = [StaticRoles.HR] },
            new FakeKeycloakUser { Id = SeedConstants.AcmePersonelUserId, TenantId = SeedConstants.AcmeTenantId, TenantCode = "ACME", FullName = "Mehmet Kaya (ACME Personel)", Email = "personel@acme.com", Roles = [StaticRoles.Personel] },
            new FakeKeycloakUser { Id = SeedConstants.AcmeHrAdminUserId, TenantId = SeedConstants.AcmeTenantId, TenantCode = "ACME", FullName = "Zeynep Arslan (ACME HR+Admin)", Email = "hr.admin@acme.com", Roles = [StaticRoles.HR, StaticRoles.Admin] },
            new FakeKeycloakUser { Id = SeedConstants.AcmeSharedEmailUserId, TenantId = SeedConstants.AcmeTenantId, TenantCode = "ACME", FullName = "Ortak Kullanıcı (ACME)", Email = "ortak@izometri.com", Roles = [StaticRoles.Personel] },
            new FakeKeycloakUser { Id = SeedConstants.BetaAdminUserId, TenantId = SeedConstants.BetaTenantId, TenantCode = "BETA", FullName = "Can Öztürk (BETA Admin)", Email = "admin@beta.com", Roles = [StaticRoles.Admin] },
            new FakeKeycloakUser { Id = SeedConstants.BetaHrUserId, TenantId = SeedConstants.BetaTenantId, TenantCode = "BETA", FullName = "Elif Şahin (BETA HR)", Email = "hr@beta.com", Roles = [StaticRoles.HR] },
            new FakeKeycloakUser { Id = SeedConstants.BetaPersonelUserId, TenantId = SeedConstants.BetaTenantId, TenantCode = "BETA", FullName = "Burak Çelik (BETA Personel)", Email = "personel@beta.com", Roles = [StaticRoles.Personel] },
            new FakeKeycloakUser { Id = SeedConstants.BetaSharedEmailUserId, TenantId = SeedConstants.BetaTenantId, TenantCode = "BETA", FullName = "Ortak Kullanıcı (BETA)", Email = "ortak@izometri.com", Roles = [StaticRoles.Personel] }
        ]);
    }

    public Task<Result<IdentityLoginResult>> LoginAsync(
        string tenantCode,
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        var username = $"{tenantCode.Trim().ToLowerInvariant()}:{email.Trim().ToLowerInvariant()}";
        var user = _users.FirstOrDefault(u => u.Enabled && string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase));
        if (user is null || user.Password != password)
        {
            return Task.FromResult<Result<IdentityLoginResult>>(
                Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials"));
        }

        return Task.FromResult<Result<IdentityLoginResult>>(
            new IdentityLoginResult(
                $"fake-kc-token-{username}",
                user.Id,
                user.TenantId,
                user.TenantCode,
                user.FullName,
                user.Email,
                user.Roles,
                $"fake-refresh-{username}",
                7200,
                "Bearer"));
    }

    public Task<Result<IReadOnlyList<IdentityUserInfo>>> GetUsersByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<IdentityUserInfo> users = _users
            .Where(u => u.Enabled && u.TenantId == tenantId)
            .OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase)
            .Select(u => u.ToInfo())
            .ToList();

        return Task.FromResult(Result.Success(users));
    }

    public Task<Result<IdentityUserInfo>> CreateUserAsync(
        Guid tenantId,
        string tenantCode,
        string fullName,
        string email,
        string password,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var normalizedTenantCode = tenantCode.Trim().ToUpperInvariant();
        var username = $"{normalizedTenantCode.ToLowerInvariant()}:{normalizedEmail}";

        if (_users.Any(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase)))
        {
            return Task.FromResult<Result<IdentityUserInfo>>(
                Error.Conflict($"'{normalizedEmail}' e-posta adresi bu tenant içinde zaten kayıtlı.", "email_already_exists"));
        }

        var normalizedRoles = roles
            .Select(r => StaticRoles.All.First(s => string.Equals(s, r, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var created = new FakeKeycloakUser
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            TenantCode = normalizedTenantCode,
            FullName = fullName.Trim(),
            Email = normalizedEmail,
            Password = password,
            Roles = normalizedRoles
        };

        _users.Add(created);
        CreatedUsernames.Add(username);
        return Task.FromResult(Result.Success(created.ToInfo()));
    }

    public Task<Result<IdentityUserInfo>> ReplaceUserRolesAsync(
        Guid userId,
        Guid tenantId,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var user = _users.FirstOrDefault(u => u.Id == userId && u.TenantId == tenantId && u.Enabled);
        if (user is null)
            return Task.FromResult<Result<IdentityUserInfo>>(Error.NotFound("User", userId));

        user.Roles = roles
            .Select(r => StaticRoles.All.First(s => string.Equals(s, r, StringComparison.OrdinalIgnoreCase)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        RoleUpdates.Add((userId, user.Roles));
        return Task.FromResult(Result.Success(user.ToInfo()));
    }

    public Task<Result> DisableUserAsync(
        Guid userId,
        Guid tenantId,
        Guid? deletedByUserId,
        DateTime deletedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var user = _users.FirstOrDefault(u => u.Id == userId && u.TenantId == tenantId && u.Enabled);
        if (user is null)
            return Task.FromResult<Result>(Error.NotFound("User", userId));

        user.Enabled = false;
        user.DeletedAtUtc = deletedAtUtc;
        user.DeletedByUserId = deletedByUserId;
        DisabledUsers.Add((userId, deletedByUserId));
        return Task.FromResult(Result.Success());
    }
}
