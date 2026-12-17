using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Contracts.Messaging;
using ExpenseService.Application.Features.Auth.Login;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Infrastructure.Persistence.Seed;
using ExpenseService.IntegrationTests.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Configuration;

namespace ExpenseService.IntegrationTests.Endpoints;

public sealed class AuthAndUsersIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Login_ValidAndInvalidCredentials_ShouldDelegateToIdentityProvider()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var client = factory.CreateAnonymousClient();

        var okResponse = await client.PostAsJsonAsync("/api/auth/login", new
        {
            tenantCode = "ACME",
            email = "hr@acme.com",
            password = SeedConstants.DefaultPassword
        });

        okResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var login = await okResponse.Content.ReadFromJsonAsync<LoginResponse>(JsonOptions);
        login.Should().NotBeNull();
        login!.AccessToken.Should().Be("fake-kc-token-acme:hr@acme.com");
        login.UserId.Should().Be(SeedConstants.AcmeHrUserId);
        login.TenantId.Should().Be(SeedConstants.AcmeTenantId);
        login.Roles.Should().Contain("HR");

        var wrongPassResponse = await client.PostAsJsonAsync("/api/auth/login", new
        {
            tenantCode = "ACME",
            email = "hr@acme.com",
            password = "WrongPassword!"
        });
        wrongPassResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UsersEndpoints_NonAdminRoles_ShouldReturn403Forbidden()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var personelClient = factory.CreateAcmePersonelClient();
        using var hrClient = factory.CreateAcmeHrClient();

        (await personelClient.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await hrClient.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task UsersCrud_KeycloakOnly_AdminCanListCreateUpdateRolesDisableAndIsolateTenants()
    {
        await using var factory = new ExpenseServiceWebApplicationFactory();
        using var anonClient = factory.CreateAnonymousClient();
        using var acmeAdmin = factory.CreateAcmeAdminClient();
        using var betaAdmin = factory.CreateBetaAdminClient();

        // 0. GET /api/users returns only ACME tenant users
        var initialAcmeUsers = await acmeAdmin.GetFromJsonAsync<List<UserResponse>>("/api/users", JsonOptions);
        initialAcmeUsers.Should().NotBeNull();
        initialAcmeUsers!.Should().OnlyContain(u => u.TenantId == SeedConstants.AcmeTenantId);
        initialAcmeUsers.Should().HaveCount(5);

        // 1. Create user in ACME
        var createRes = await acmeAdmin.PostAsJsonAsync("/api/users", new
        {
            fullName = "Selin Kaya",
            email = "selin@shared.com",
            password = "NewPassword123!",
            roles = new[] { "Personel" }
        });

        createRes.StatusCode.Should().Be(HttpStatusCode.Created);
        var created = await createRes.Content.ReadFromJsonAsync<UserResponse>(JsonOptions);
        created.Should().NotBeNull();
        created!.TenantId.Should().Be(SeedConstants.AcmeTenantId);
        created.Roles.Should().BeEquivalentTo(["Personel"]);
        factory.IdentityProvider.CreatedUsernames.Should().Contain("acme:selin@shared.com");

        // 2. Duplicate email in same tenant -> 409 Conflict
        var dupRes = await acmeAdmin.PostAsJsonAsync("/api/users", new
        {
            fullName = "Selin Duplicate",
            email = "selin@shared.com",
            password = "NewPassword123!",
            roles = new[] { "Personel" }
        });
        dupRes.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // 3. Same email in BETA tenant -> 201 Created (tenant-scoped uniqueness!)
        var betaRes = await betaAdmin.PostAsJsonAsync("/api/users", new
        {
            fullName = "Selin Beta",
            email = "selin@shared.com",
            password = "NewPassword123!",
            roles = new[] { "HR" }
        });
        betaRes.StatusCode.Should().Be(HttpStatusCode.Created);

        // 4. Cross-tenant admin cannot update ACME user roles -> 404 NotFound
        var crossTenantUpdate = await betaAdmin.PutAsJsonAsync($"/api/users/{created.Id}/roles", new
        {
            roles = new[] { "Admin" }
        });
        crossTenantUpdate.StatusCode.Should().Be(HttpStatusCode.NotFound);

        // 5. Update roles in ACME (multi-role)
        var updateRes = await acmeAdmin.PutAsJsonAsync($"/api/users/{created.Id}/roles", new
        {
            roles = new[] { "HR", "Admin" }
        });
        updateRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var updated = await updateRes.Content.ReadFromJsonAsync<UserResponse>(JsonOptions);
        updated!.Roles.Should().BeEquivalentTo(["HR", "Admin"]);
        factory.IdentityProvider.RoleUpdates.Should().ContainSingle(r => r.UserId == created.Id);

        // 6. Admin cannot delete own account -> 400 Bad Request
        var selfDeleteRes = await acmeAdmin.DeleteAsync($"/api/users/{SeedConstants.AcmeAdminUserId}");
        selfDeleteRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // 7. Disable (soft delete) user in Keycloak -> 204 No Content, hidden from GET /api/users, cannot login
        var deleteRes = await acmeAdmin.DeleteAsync($"/api/users/{created.Id}");
        deleteRes.StatusCode.Should().Be(HttpStatusCode.NoContent);
        factory.IdentityProvider.DisabledUsers.Should().Contain((created.Id, SeedConstants.AcmeAdminUserId));

        var afterDeleteUsers = await acmeAdmin.GetFromJsonAsync<List<UserResponse>>("/api/users", JsonOptions);
        afterDeleteUsers!.Should().NotContain(u => u.Id == created.Id);

        var disabledLogin = await anonClient.PostAsJsonAsync("/api/auth/login", new
        {
            tenantCode = "ACME",
            email = "selin@shared.com",
            password = "NewPassword123!"
        });
        disabledLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_ExceedingRateLimit_ShouldReturn429ProblemDetailsWithRetryAfterAndNotBlockOtherEndpoints()
    {
        await using var baseFactory = new ExpenseServiceWebApplicationFactory();
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["RateLimiting:Login:PermitLimit"] = "3",
                    ["RateLimiting:Login:WindowSeconds"] = "60",
                    ["RateLimiting:Login:SegmentsPerWindow"] = "6",
                    ["RateLimiting:Login:QueueLimit"] = "0"
                });
            });
        });

        using var client = factory.CreateClient();
        var invalidPayload = new
        {
            tenantCode = "ACME",
            email = "hr@acme.com",
            password = "WrongPassword!"
        };

        // First 3 attempts are within permit limit -> 401 Unauthorized
        for (var i = 0; i < 3; i++)
        {
            var attempt = await client.PostAsJsonAsync("/api/auth/login", invalidPayload);
            attempt.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // 4th attempt exceeds login rate limit -> 429 Too Many Requests with RFC 7807 ProblemDetails
        using var throttledReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(invalidPayload)
        };
        throttledReq.Headers.Add(RabbitMqConstants.CorrelationIdHeader, "login-rate-limit-429");

        var throttledRes = await client.SendAsync(throttledReq);

        throttledRes.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        throttledRes.Headers.TryGetValues("Retry-After", out var retryAfterValues).Should().BeTrue();
        int.Parse(retryAfterValues!.Single()).Should().BeGreaterThan(0);
        throttledRes.Headers.GetValues(RabbitMqConstants.CorrelationIdHeader)
            .Should().ContainSingle().Which.Should().Be("login-rate-limit-429");
        throttledRes.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        using var doc = JsonDocument.Parse(await throttledRes.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(429);
        doc.RootElement.GetProperty("title").GetString().Should().Be("Too Many Requests");
        doc.RootElement.GetProperty("errorCode").GetString().Should().Be("rate_limit_exceeded");
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be("login-rate-limit-429");
        doc.RootElement.GetProperty("retryAfterSeconds").GetInt32().Should().BeGreaterThan(0);

        // Non-login endpoints must remain unaffected by login rate limit
        var healthRes = await client.GetAsync("/health");
        healthRes.StatusCode.Should().Be(HttpStatusCode.OK);
    }
}
