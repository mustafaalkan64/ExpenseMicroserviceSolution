using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Contracts.Messaging;
using ExpenseService.IntegrationTests.Infrastructure;
using FluentAssertions;

namespace ExpenseService.IntegrationTests.Endpoints;

public sealed class HealthAndMiddlewareIntegrationTests : IClassFixture<ExpenseServiceWebApplicationFactory>
{
    private readonly ExpenseServiceWebApplicationFactory _factory;

    public HealthAndMiddlewareIntegrationTests(ExpenseServiceWebApplicationFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task HealthEndpoint_ShouldReturnOkAndPropagateCorrelationIdHeader()
    {
        using var client = _factory.CreateAnonymousClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add(RabbitMqConstants.CorrelationIdHeader, "integration-corr-123");

        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.GetValues(RabbitMqConstants.CorrelationIdHeader)
            .Should().ContainSingle().Which.Should().Be("integration-corr-123");
    }

    [Fact]
    public async Task MalformedJsonRequest_ShouldReturn400BadRequestWithCorrelationId()
    {
        using var client = _factory.CreateAnonymousClient();
        // Regression test: missing opening quote on email value should return 400, not 500
        using var content = new StringContent(
            """{"tenantCode":"ACME","email": hr@acme.com","password":"Password123!"}""",
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/auth/login", content);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(400);
        doc.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ValidationError_ShouldReturn400ProblemDetailsWithFieldErrors()
    {
        using var client = _factory.CreateAcmePersonelClient();

        var response = await client.PostAsJsonAsync("/api/expenses", new
        {
            category = "Travel",
            amount = -50,
            currency = "TRY",
            description = "Kısa",
            saveAsDraft = false
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("title").GetString().Should().Be("Validation Error");
        doc.RootElement.GetProperty("errors").TryGetProperty("Amount", out _).Should().BeTrue();
        doc.RootElement.GetProperty("errors").TryGetProperty("Description", out _).Should().BeTrue();
        doc.RootElement.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task ProtectedEndpoints_WithoutAuthentication_ShouldReturn401Unauthorized()
    {
        using var client = _factory.CreateAnonymousClient();

        (await client.GetAsync("/api/expenses")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync("/api/users")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
