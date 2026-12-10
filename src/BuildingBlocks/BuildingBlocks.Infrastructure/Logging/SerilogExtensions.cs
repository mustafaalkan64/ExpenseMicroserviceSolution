using BuildingBlocks.Application.Abstractions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using Serilog.Events;

namespace BuildingBlocks.Infrastructure.Logging;

public static class SerilogExtensions
{
    private const string ConsoleTemplate =
        "[{Timestamp:HH:mm:ss} {Level:u3}] [{Service}] [Corr:{CorrelationId}] [Tenant:{TenantId}] {Message:lj}{NewLine}{Exception}";

    public static WebApplicationBuilder AddStructuredLogging(
        this WebApplicationBuilder builder,
        string serviceName)
    {
        builder.Host.UseSerilog((context, services, configuration) =>
        {
            configuration
                .ReadFrom.Configuration(context.Configuration)
                .ReadFrom.Services(services)
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
                .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.WithEnvironmentName()
                .Enrich.WithProperty("Service", serviceName)
                .WriteTo.Console(outputTemplate: ConsoleTemplate);

            if (!context.HostingEnvironment.IsEnvironment("Testing"))
            {
                var seqUrl = context.Configuration["Seq:ServerUrl"];
                var seqApiKey = context.Configuration["Seq:ApiKey"];
                if (!string.IsNullOrWhiteSpace(seqUrl))
                {
                    configuration.WriteTo.Seq(
                        serverUrl: seqUrl,
                        apiKey: string.IsNullOrWhiteSpace(seqApiKey) ? null : seqApiKey);
                }
            }
        });

        return builder;
    }

    public static IApplicationBuilder UseStructuredRequestLogging(this IApplicationBuilder app)
    {
        return app.UseSerilogRequestLogging(options =>
        {
            options.MessageTemplate =
                "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";

            options.GetLevel = (httpContext, _, ex) =>
            {
                if (ex is not null || httpContext.Response.StatusCode >= StatusCodes.Status500InternalServerError)
                    return LogEventLevel.Error;

                if (httpContext.Response.StatusCode >= StatusCodes.Status400BadRequest)
                    return LogEventLevel.Warning;

                if (httpContext.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
                    return LogEventLevel.Debug;

                return LogEventLevel.Information;
            };

            options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
            {
                var correlation = httpContext.RequestServices.GetService<ICorrelationContext>();
                var tenant = httpContext.RequestServices.GetService<ITenantContext>();
                var currentUser = httpContext.RequestServices.GetService<ICurrentUserService>();

                diagnosticContext.Set("CorrelationId", correlation?.CorrelationId ?? string.Empty);
                diagnosticContext.Set("TenantId", tenant?.TenantId?.ToString() ?? string.Empty);
                diagnosticContext.Set("UserId", currentUser?.UserId?.ToString() ?? string.Empty);
                diagnosticContext.Set("UserRoles", currentUser?.Roles is { Count: > 0 } roles
                    ? string.Join(',', roles)
                    : string.Empty);
                diagnosticContext.Set("EndpointName", httpContext.GetEndpoint()?.DisplayName ?? string.Empty);
                diagnosticContext.Set("RequestHost", httpContext.Request.Host.Value ?? string.Empty);
                diagnosticContext.Set("QueryString", httpContext.Request.QueryString.Value ?? string.Empty);
                diagnosticContext.Set("ClientIp", httpContext.Connection.RemoteIpAddress?.ToString() ?? string.Empty);
            };
        });
    }
}
