using System.Globalization;
using System.Text.Json;
using System.Threading.RateLimiting;
using BuildingBlocks.Application.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace ExpenseService.Api.Extensions;

public sealed class LoginRateLimitSettings
{
    public const string SectionName = "RateLimiting:Login";
    public int PermitLimit { get; set; } = 10;
    public int WindowSeconds { get; set; } = 60;
    public int SegmentsPerWindow { get; set; } = 6;
    public int QueueLimit { get; set; } = 0;
}

public static class RateLimitingExtensions
{
    public const string LoginPolicyName = "LoginSlidingWindow";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IServiceCollection AddLoginRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<LoginRateLimitSettings>(
            configuration.GetSection(LoginRateLimitSettings.SectionName));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.AddPolicy(LoginPolicyName, httpContext =>
            {
                var settings = httpContext.RequestServices
                    .GetRequiredService<IOptions<LoginRateLimitSettings>>()
                    .Value;

                var permitLimit = Math.Max(1, settings.PermitLimit);
                var windowSeconds = Math.Max(1, settings.WindowSeconds);
                var segmentsPerWindow = Math.Clamp(settings.SegmentsPerWindow, 1, windowSeconds);
                var queueLimit = Math.Max(0, settings.QueueLimit);
                var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

                return RateLimitPartition.GetSlidingWindowLimiter(
                    partitionKey: clientIp,
                    factory: _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = permitLimit,
                        Window = TimeSpan.FromSeconds(windowSeconds),
                        SegmentsPerWindow = segmentsPerWindow,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = queueLimit,
                        AutoReplenishment = true
                    });
            });

            options.OnRejected = async (context, cancellationToken) =>
            {
                var httpContext = context.HttpContext;
                var settings = httpContext.RequestServices
                    .GetService<IOptions<LoginRateLimitSettings>>()
                    ?.Value ?? new LoginRateLimitSettings();
                var fallbackWindowSeconds = Math.Max(1, settings.WindowSeconds);

                var correlationContext = httpContext.RequestServices.GetService<ICorrelationContext>();
                var correlationId = correlationContext?.CorrelationId ?? httpContext.TraceIdentifier;
                var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

                var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    : fallbackWindowSeconds;

                httpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                httpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
                httpContext.Response.ContentType = "application/problem+json";

                var logger = httpContext.RequestServices
                    .GetService<ILoggerFactory>()
                    ?.CreateLogger("ExpenseService.Api.RateLimiting");

                logger?.LogWarning(
                    "Rate limit exceeded on {RequestMethod} {RequestPath} | ClientIp={ClientIp} RetryAfterSeconds={RetryAfterSeconds} CorrelationId={CorrelationId}",
                    httpContext.Request.Method,
                    httpContext.Request.Path.Value ?? string.Empty,
                    clientIp,
                    retryAfterSeconds,
                    correlationId);

                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Too Many Requests",
                    Detail = "Çok fazla giriş denemesi yaptınız. Lütfen kısa bir süre sonra tekrar deneyiniz.",
                    Instance = httpContext.Request.Path.Value
                };
                problem.Extensions["correlationId"] = correlationId;
                problem.Extensions["errorCode"] = "rate_limit_exceeded";
                problem.Extensions["retryAfterSeconds"] = retryAfterSeconds;

                await httpContext.Response.WriteAsync(JsonSerializer.Serialize(problem, JsonOptions), cancellationToken);
            };
        });

        return services;
    }
}
