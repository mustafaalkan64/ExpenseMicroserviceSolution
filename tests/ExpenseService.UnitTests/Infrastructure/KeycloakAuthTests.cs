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
    public void MapKeycloakClaims_ShouldExtractRolesFromDirectClaimAndRealmAccessJson()
    {
        var identity = new ClaimsIdentity(
        [
            new Claim("roles", "HR"),
            new Claim("realm_access", """{"roles":["HR","Admin","offline_access"]}"""),
            new Claim("name", "Zeynep Arslan"),
            new Claim("email", "hr.admin@acme.com")
        ], "Bearer");

        var principal = new ClaimsPrincipal(identity);
        KeycloakClaimsMapper.MapKeycloakClaims(principal);

        var mappedRoles = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        mappedRoles.Should().Contain(["HR", "Admin", "offline_access"]);
        mappedRoles.Count(r => r.Equals("HR", StringComparison.OrdinalIgnoreCase)).Should().Be(1);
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
}
