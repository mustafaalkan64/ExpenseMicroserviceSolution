using System.Security.Claims;
using BuildingBlocks.Infrastructure.Security;
using ExpenseService.Infrastructure.Services;
using FluentAssertions;

namespace ExpenseService.UnitTests.Infrastructure;

public sealed class KeycloakAuthTests
{
    [Fact]
    public void BuildUsername_ShouldFormatTenantPrefixedLowercaseUsername()
    {
        KeycloakIdentityProviderService.BuildUsername(" ACME ", " Ortak@Izometri.COM ")
            .Should().Be("acme:ortak@izometri.com");

        KeycloakIdentityProviderService.BuildUsername("BETA", "ortak@izometri.com")
            .Should().Be("beta:ortak@izometri.com");
    }

    [Fact]
    public void MapKeycloakClaims_ShouldExtractOnlyStaticAppRolesFromRealmAccessAndIgnoreSystemRoles()
    {
        var userId = Guid.NewGuid().ToString();
        var identity = new ClaimsIdentity(
        [
            new Claim("sub", userId),
            new Claim("realm_access", """{"roles":["HR","Admin","offline_access","default-roles-izometri","uma_authorization"]}"""),
            new Claim("name", "Zeynep Arslan"),
            new Claim("email", "hr.admin@acme.com")
        ], "Bearer");

        var principal = new ClaimsPrincipal(identity);
        KeycloakClaimsMapper.MapKeycloakClaims(principal);

        var mappedRoles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        mappedRoles.Should().BeEquivalentTo(["HR", "Admin"]);
        principal.FindFirstValue(ClaimTypes.NameIdentifier).Should().Be(userId);
        principal.FindFirstValue(ClaimTypes.Name).Should().Be("Zeynep Arslan");
        principal.FindFirstValue(ClaimTypes.Email).Should().Be("hr.admin@acme.com");
    }

    [Fact]
    public void MapKeycloakClaims_WithMalformedRealmAccess_ShouldNotThrow()
    {
        var identity = new ClaimsIdentity([new Claim("realm_access", "not-valid-json")], "Bearer");
        var principal = new ClaimsPrincipal(identity);

        var act = () => KeycloakClaimsMapper.MapKeycloakClaims(principal);
        act.Should().NotThrow();
    }

    [Fact]
    public void IsNonIdempotentUserCreation_ShouldOnlyMatchPostToAdminUsersEndpoint()
    {
        KeycloakIdentityProviderService.IsNonIdempotentUserCreation(
            new HttpRequestMessage(HttpMethod.Post, "http://keycloak:8080/admin/realms/izometri/users"))
            .Should().BeTrue();

        KeycloakIdentityProviderService.IsNonIdempotentUserCreation(
            new HttpRequestMessage(HttpMethod.Post, "http://keycloak:8080/realms/izometri/protocol/openid-connect/token"))
            .Should().BeFalse();

        KeycloakIdentityProviderService.IsNonIdempotentUserCreation(
            new HttpRequestMessage(HttpMethod.Get, "http://keycloak:8080/admin/realms/izometri/users"))
            .Should().BeFalse();

        KeycloakIdentityProviderService.IsNonIdempotentUserCreation(
            new HttpRequestMessage(HttpMethod.Put, "http://keycloak:8080/admin/realms/izometri/users/123"))
            .Should().BeFalse();

        KeycloakIdentityProviderService.IsNonIdempotentUserCreation(null).Should().BeFalse();
    }
}
