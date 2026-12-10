using System.Security.Claims;
using System.Text.Encodings.Web;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Contracts.Internal;
using BuildingBlocks.Infrastructure.Persistence;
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
using NotificationService.Application.Abstractions;
using NotificationService.Infrastructure.Messaging;
using NotificationService.Infrastructure.Persistence;

namespace NotificationService.IntegrationTests.Infrastructure;

public sealed class NotificationServiceWebApplicationFactory : WebApplicationFactory<Program>
{
    public static readonly Guid AcmeTenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid BetaTenantId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid AcmeAdminUserId = Guid.Parse("33333333-3333-3333-3333-333333333301");
    public static readonly Guid AcmeHrUserId = Guid.Parse("33333333-3333-3333-3333-333333333302");
    public static readonly Guid AcmePersonelUserId = Guid.Parse("33333333-3333-3333-3333-333333333303");
    public static readonly Guid AcmeOtherPersonelUserId = Guid.Parse("33333333-3333-3333-3333-333333333305");
    public static readonly Guid BetaAdminUserId = Guid.Parse("44444444-4444-4444-4444-444444444401");

    private readonly string _databaseName = $"NotificationIntegrationDb_{Guid.NewGuid():N}";
    public FakeExpenseApiClient ExpenseApiClient { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:AutoMigrate"] = "false"
            });
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<NotificationDbContext>>();
            services.RemoveAll<IDbContextOptionsConfiguration<NotificationDbContext>>();
            services.RemoveAll<NotificationDbContext>();

            services.AddDbContext<NotificationDbContext>((sp, options) =>
            {
                options.UseInMemoryDatabase(_databaseName);
                options.AddInterceptors(sp.GetRequiredService<AuditAndSoftDeleteInterceptor>());
            });

            var consumerWorker = services.SingleOrDefault(
                d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ExpenseEventsConsumerService));
            if (consumerWorker is not null)
                services.Remove(consumerWorker);

            services.RemoveAll<IExpenseApiClient>();
            services.AddSingleton<IExpenseApiClient>(ExpenseApiClient);

            services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = NotificationTestAuthHandler.SchemeName;
                options.DefaultChallengeScheme = NotificationTestAuthHandler.SchemeName;
                options.DefaultScheme = NotificationTestAuthHandler.SchemeName;
            }).AddScheme<AuthenticationSchemeOptions, NotificationTestAuthHandler>(NotificationTestAuthHandler.SchemeName, _ => { });
        });
    }

    public HttpClient CreateAnonymousClient() =>
        CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    public HttpClient CreateClientAs(Guid userId, Guid tenantId, string email, params string[] roles)
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Add(NotificationTestAuthHandler.UserIdHeader, userId.ToString());
        client.DefaultRequestHeaders.Add(NotificationTestAuthHandler.TenantIdHeader, tenantId.ToString());
        client.DefaultRequestHeaders.Add(NotificationTestAuthHandler.EmailHeader, email);
        client.DefaultRequestHeaders.Add(NotificationTestAuthHandler.RolesHeader, string.Join(',', roles));
        return client;
    }

    public HttpClient CreateAcmeAdminClient() => CreateClientAs(AcmeAdminUserId, AcmeTenantId, "admin@acme.com", StaticRoles.Admin);
    public HttpClient CreateAcmeHrClient() => CreateClientAs(AcmeHrUserId, AcmeTenantId, "hr@acme.com", StaticRoles.HR);
    public HttpClient CreateAcmePersonelClient() => CreateClientAs(AcmePersonelUserId, AcmeTenantId, "personel@acme.com", StaticRoles.Personel);
    public HttpClient CreateAcmeOtherPersonelClient() => CreateClientAs(AcmeOtherPersonelUserId, AcmeTenantId, "ortak@izometri.com", StaticRoles.Personel);
    public HttpClient CreateBetaAdminClient() => CreateClientAs(BetaAdminUserId, BetaTenantId, "admin@beta.com", StaticRoles.Admin);
}

public sealed class NotificationTestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "NotificationIntegrationTestAuth";
    public const string UserIdHeader = "X-Test-UserId";
    public const string TenantIdHeader = "X-Test-TenantId";
    public const string EmailHeader = "X-Test-Email";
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

        if (Request.Headers.TryGetValue(EmailHeader, out var email))
            claims.Add(new Claim(ClaimTypes.Email, email.First()!));

        if (Request.Headers.TryGetValue(RolesHeader, out var rolesHeader))
        {
            foreach (var role in rolesHeader.First()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                claims.Add(new Claim(ClaimTypes.Role, role));
            }
        }

        var identity = new ClaimsIdentity(claims, SchemeName);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

public sealed class FakeExpenseApiClient : IExpenseApiClient
{
    public InternalExpenseDetailDto? NextDetail { get; set; }

    public Task<InternalExpenseDetailDto?> GetExpenseDetailAsync(
        Guid expenseId,
        Guid tenantId,
        string correlationId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(NextDetail);
}
