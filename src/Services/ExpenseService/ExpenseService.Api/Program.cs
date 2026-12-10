using System.Text.Json.Serialization;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Infrastructure.Logging;
using BuildingBlocks.Infrastructure.Middleware;
using BuildingBlocks.Infrastructure.Security;
using ExpenseService.Application;
using ExpenseService.Infrastructure;
using ExpenseService.Infrastructure.Persistence;
using ExpenseService.Infrastructure.Persistence.Seed;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddStructuredLogging("ExpenseService");

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
builder.Services.Configure<RouteHandlerOptions>(options =>
{
    options.ThrowOnBadRequest = true;
});

builder.Services.AddBuildingBlocksCore(builder.Configuration);
builder.Services.AddJwtAuthenticationAndPolicies(builder.Configuration);
builder.Services.AddSwaggerWithJwt(
    builder.Configuration,
    "Izometri Expense Service API",
    "Multi-Tenant Kurumsal Harcama Yönetim Sistemi (Keycloak OAuth2/OIDC + Clean Architecture + DDD + CQRS + VSA)");

builder.Services.AddExpenseApplication();
builder.Services.AddExpenseInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseStructuredRequestLogging();
app.UseMiddleware<GlobalExceptionMiddleware>();

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Expense Service API v1");
    options.RoutePrefix = "swagger";
    options.OAuthClientId(builder.Configuration["Keycloak:SwaggerClientId"] ?? "expense-platform-swagger");
    options.OAuthAppName("Izometri Expense Service Swagger");
    options.OAuthUsePkce();
});

app.UseAuthentication();
app.UseMiddleware<LogContextEnrichmentMiddleware>();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { service = "ExpenseService", status = "Healthy", utcNow = DateTime.UtcNow }))
    .WithTags("Health")
    .AllowAnonymous();

app.MapEndpoints();

if (app.Configuration.GetValue<bool>("Database:AutoMigrateAndSeed", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<ExpenseDbContext>();
    await db.Database.MigrateAsync();

    var seeder = scope.ServiceProvider.GetRequiredService<ExpenseDbSeeder>();
    await seeder.SeedAsync();
}

await app.RunAsync();

public partial class Program;
