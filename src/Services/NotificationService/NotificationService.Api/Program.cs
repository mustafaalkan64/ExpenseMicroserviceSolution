using System.Text.Json.Serialization;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Infrastructure.Middleware;
using BuildingBlocks.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using NotificationService.Application;
using NotificationService.Infrastructure;
using NotificationService.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddBuildingBlocksCore(builder.Configuration);
builder.Services.AddJwtAuthenticationAndPolicies(builder.Configuration);
builder.Services.AddSwaggerWithJwt(
    "Izometri Notification Service API",
    "Multi-Tenant Asenkron Bildirim Mikroservisi (RabbitMQ Consumer + Polly HTTP Enrichment + Clean VSA)");

builder.Services.AddNotificationApplication();
builder.Services.AddNotificationInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<GlobalExceptionMiddleware>();

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", "Notification Service API v1");
    options.RoutePrefix = "swagger";
});

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { service = "NotificationService", status = "Healthy", utcNow = DateTime.UtcNow }))
    .WithTags("Health")
    .AllowAnonymous();

app.MapEndpoints();

if (app.Configuration.GetValue<bool>("Database:AutoMigrate", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
    await db.Database.MigrateAsync();
}

await app.RunAsync();

public partial class Program;
