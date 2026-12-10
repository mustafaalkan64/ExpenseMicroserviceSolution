using System.Security.Claims;
using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Infrastructure.Context;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

namespace BuildingBlocks.Infrastructure.Security;

public sealed class KeycloakSettings
{
    public const string SectionName = "Keycloak";
    public string Authority { get; set; } = "http://localhost:8090/realms/izometri";
    public string PublicAuthority { get; set; } = "http://localhost:8090/realms/izometri";
    public string? MetadataAddress { get; set; }
    public string AdminBaseUrl { get; set; } = "http://localhost:8090";
    public string Realm { get; set; } = "izometri";
    public string Audience { get; set; } = "expense-platform-api";
    public string ClientId { get; set; } = "expense-platform-api";
    public string ClientSecret { get; set; } = "izometri-keycloak-client-secret-2026";
    public string SwaggerClientId { get; set; } = "expense-platform-swagger";
}

public sealed class InternalServiceAuthSettings
{
    public const string SectionName = "InternalAuth";
    public string ApiKey { get; set; } = "izometri-internal-service-secret-key-2026";
}

public static class KeycloakClaimsMapper
{
    public static void MapKeycloakClaims(ClaimsPrincipal? principal)
    {
        if (principal?.Identity is not ClaimsIdentity identity)
            return;

        var existingRoles = identity.FindAll(ClaimTypes.Role)
            .Select(c => c.Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Standard OIDC Keycloak "realm_access": { "roles": [...] } JSON claim — map only static app roles
        var realmAccess = identity.FindFirst("realm_access")?.Value;
        if (!string.IsNullOrWhiteSpace(realmAccess))
        {
            try
            {
                using var doc = JsonDocument.Parse(realmAccess);
                if (doc.RootElement.TryGetProperty("roles", out var rolesElement) &&
                    rolesElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var role in rolesElement.EnumerateArray())
                    {
                        var roleName = role.GetString();
                        var matchedStaticRole = StaticRoles.All
                            .FirstOrDefault(r => string.Equals(r, roleName, StringComparison.OrdinalIgnoreCase));

                        if (matchedStaticRole is not null && existingRoles.Add(matchedStaticRole))
                        {
                            identity.AddClaim(new Claim(ClaimTypes.Role, matchedStaticRole));
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed realm_access claim
            }
        }

        // Ensure ClaimTypes.NameIdentifier, ClaimTypes.Name and ClaimTypes.Email are populated from standard OIDC claims
        if (!identity.HasClaim(c => c.Type == ClaimTypes.NameIdentifier))
        {
            var sub = identity.FindFirst(CustomClaimTypes.Subject)?.Value;
            if (!string.IsNullOrWhiteSpace(sub))
            {
                identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, sub));
            }
        }

        if (!identity.HasClaim(c => c.Type == ClaimTypes.Name))
        {
            var name = identity.FindFirst("name")?.Value
                       ?? identity.FindFirst("preferred_username")?.Value;
            if (!string.IsNullOrWhiteSpace(name))
            {
                identity.AddClaim(new Claim(ClaimTypes.Name, name));
            }
        }

        if (!identity.HasClaim(c => c.Type == ClaimTypes.Email))
        {
            var email = identity.FindFirst("email")?.Value;
            if (!string.IsNullOrWhiteSpace(email))
            {
                identity.AddClaim(new Claim(ClaimTypes.Email, email));
            }
        }
    }
}

public static class BuildingBlocksServiceCollectionExtensions
{
    public static IServiceCollection AddBuildingBlocksCore(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<ITenantContext, TenantContext>();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<ICorrelationContext, CorrelationContext>();
        services.AddSingleton<IDateTimeProvider, SystemDateTimeProvider>();
        services.AddScoped<Persistence.AuditAndSoftDeleteInterceptor>();

        services.Configure<KeycloakSettings>(configuration.GetSection(KeycloakSettings.SectionName));
        services.Configure<InternalServiceAuthSettings>(configuration.GetSection(InternalServiceAuthSettings.SectionName));
        services.Configure<Messaging.RabbitMqSettings>(configuration.GetSection(Messaging.RabbitMqSettings.SectionName));

        return services;
    }

    public static IServiceCollection AddJwtAuthenticationAndPolicies(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var keycloak = configuration.GetSection(KeycloakSettings.SectionName).Get<KeycloakSettings>()
                       ?? new KeycloakSettings();

        var authority = keycloak.Authority.TrimEnd('/');
        var publicAuthority = string.IsNullOrWhiteSpace(keycloak.PublicAuthority)
            ? authority
            : keycloak.PublicAuthority.TrimEnd('/');

        var validIssuers = new[] { authority, publicAuthority }
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                options.Authority = authority;
                if (!string.IsNullOrWhiteSpace(keycloak.MetadataAddress))
                {
                    options.MetadataAddress = keycloak.MetadataAddress;
                }
                options.RequireHttpsMetadata = false;
                options.SaveToken = true;
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    ValidateIssuer = true,
                    ValidIssuers = validIssuers,
                    ValidateAudience = true,
                    ValidAudience = keycloak.Audience,
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    NameClaimType = ClaimTypes.Name,
                    RoleClaimType = ClaimTypes.Role
                };
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        KeycloakClaimsMapper.MapKeycloakClaims(context.Principal);
                        return Task.CompletedTask;
                    }
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthorizationPolicies.AdminOnly, policy =>
                policy.RequireAuthenticatedUser().RequireRole(StaticRoles.Admin))
            .AddPolicy(AuthorizationPolicies.HrOrAdmin, policy =>
                policy.RequireAuthenticatedUser().RequireRole(StaticRoles.HR, StaticRoles.Admin))
            .AddPolicy(AuthorizationPolicies.PersonelOnly, policy =>
                policy.RequireAuthenticatedUser().RequireRole(StaticRoles.Personel))
            .AddPolicy(AuthorizationPolicies.PersonelOrAdmin, policy =>
                policy.RequireAuthenticatedUser().RequireRole(StaticRoles.Personel, StaticRoles.Admin))
            .AddPolicy(AuthorizationPolicies.AuthenticatedUser, policy =>
                policy.RequireAuthenticatedUser());

        return services;
    }

    public static IServiceCollection AddSwaggerWithJwt(
        this IServiceCollection services,
        IConfiguration configuration,
        string title,
        string description)
    {
        var keycloak = configuration.GetSection(KeycloakSettings.SectionName).Get<KeycloakSettings>()
                       ?? new KeycloakSettings();
        var publicAuthority = string.IsNullOrWhiteSpace(keycloak.PublicAuthority)
            ? keycloak.Authority.TrimEnd('/')
            : keycloak.PublicAuthority.TrimEnd('/');

        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = title,
                Version = "v1",
                Description = description
            });

            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "Keycloak JWT Bearer token giriniz. Örnek: Bearer {token}"
            });

            options.AddSecurityDefinition("OAuth2", new OpenApiSecurityScheme
            {
                Type = SecuritySchemeType.OAuth2,
                Description = "Keycloak OAuth2 / OIDC (Authorization Code + PKCE)",
                Flows = new OpenApiOAuthFlows
                {
                    AuthorizationCode = new OpenApiOAuthFlow
                    {
                        AuthorizationUrl = new Uri($"{publicAuthority}/protocol/openid-connect/auth"),
                        TokenUrl = new Uri($"{publicAuthority}/protocol/openid-connect/token"),
                        Scopes = new Dictionary<string, string>
                        {
                            ["openid"] = "OpenID Connect",
                            ["profile"] = "User Profile",
                            ["email"] = "Email Address"
                        }
                    }
                }
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("OAuth2", document)] = ["openid", "profile", "email"]
            });
        });

        return services;
    }
}
