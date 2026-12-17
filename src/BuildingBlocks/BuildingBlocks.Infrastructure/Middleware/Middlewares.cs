using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Contracts.Messaging;
using BuildingBlocks.Domain.Exceptions;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Serilog.Context;

namespace BuildingBlocks.Infrastructure.Middleware;

public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context, ICorrelationContext correlationContext)
    {
        var correlationId = context.Request.Headers[RabbitMqConstants.CorrelationIdHeader].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            correlationId = Guid.NewGuid().ToString("N");
        }

        correlationContext.SetCorrelationId(correlationId);
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[RabbitMqConstants.CorrelationIdHeader] = correlationId;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty("CorrelationId", correlationId))
        using (LogContext.PushProperty("RequestMethod", context.Request.Method))
        using (LogContext.PushProperty("RequestPath", context.Request.Path.Value ?? string.Empty))
        using (logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId
        }))
        {
            await next(context);
        }
    }
}

public sealed class LogContextEnrichmentMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(
        HttpContext context,
        ITenantContext tenantContext,
        ICurrentUserService currentUserService)
    {
        var tenantId = tenantContext.TenantId?.ToString() ?? string.Empty;
        var userId = currentUserService.UserId?.ToString() ?? string.Empty;
        var userEmail = currentUserService.Email ?? string.Empty;
        var userRoles = currentUserService.Roles.Count > 0
            ? string.Join(',', currentUserService.Roles)
            : string.Empty;

        using (LogContext.PushProperty("TenantId", tenantId))
        using (LogContext.PushProperty("UserId", userId))
        using (LogContext.PushProperty("UserEmail", userEmail))
        using (LogContext.PushProperty("UserRoles", userRoles))
        {
            await next(context);
        }
    }
}

public sealed class GlobalExceptionMiddleware(RequestDelegate next, ILogger<GlobalExceptionMiddleware> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task InvokeAsync(
        HttpContext context,
        ICorrelationContext correlationContext,
        ITenantContext tenantContext,
        ICurrentUserService currentUserService)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(
                context,
                ex,
                correlationContext.CorrelationId,
                tenantContext.TenantId,
                currentUserService.UserId);
        }
    }

    private async Task HandleExceptionAsync(
        HttpContext context,
        Exception exception,
        string correlationId,
        Guid? tenantId,
        Guid? userId)
    {
        var (statusCode, title, detail, errors) = exception switch
        {
            ValidationException validationEx => (
                StatusCodes.Status400BadRequest,
                "Validation Error",
                "Bir veya daha fazla doğrulama hatası oluştu.",
                validationEx.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray())
            ),
            NotFoundException notFoundEx => (
                StatusCodes.Status404NotFound,
                "Not Found",
                notFoundEx.Message,
                null
            ),
            ForbiddenException forbiddenEx => (
                StatusCodes.Status403Forbidden,
                "Forbidden",
                forbiddenEx.Message,
                null
            ),
            UnauthorizedException unauthorizedEx => (
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                unauthorizedEx.Message,
                null
            ),
            ConflictException conflictEx => (
                StatusCodes.Status409Conflict,
                "Conflict",
                conflictEx.Message,
                null
            ),
            DbUpdateConcurrencyException => (
                StatusCodes.Status409Conflict,
                "Conflict",
                "Kayıt başka bir işlem tarafından güncellendi. Lütfen güncel veriyi alıp tekrar deneyiniz.",
                null
            ),
            DomainException domainEx => (
                StatusCodes.Status400BadRequest,
                "Domain Rule Violation",
                domainEx.Message,
                null
            ),
            BadHttpRequestException badReqEx => (
                StatusCodes.Status400BadRequest,
                "Bad Request",
                badReqEx.InnerException is JsonException
                    ? "Geçersiz JSON formatı. Lütfen istek gövdesini kontrol ediniz."
                    : badReqEx.Message,
                null
            ),
            JsonException => (
                StatusCodes.Status400BadRequest,
                "Bad Request",
                "Geçersiz JSON formatı. Lütfen istek gövdesini kontrol ediniz.",
                null
            ),
            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                "Beklenmeyen bir sunucu hatası oluştu.",
                null
            )
        };

        var exceptionType = exception.GetType().Name;
        var method = context.Request.Method;
        var path = context.Request.Path.Value ?? string.Empty;
        var queryString = context.Request.QueryString.Value ?? string.Empty;
        var clientIp = context.Connection.RemoteIpAddress?.ToString() ?? string.Empty;

        if (statusCode >= StatusCodes.Status500InternalServerError)
        {
            logger.LogError(
                exception,
                "Unhandled exception {ExceptionType} on {RequestMethod} {RequestPath}{QueryString} -> {StatusCode} ({ErrorTitle}) | CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId} ClientIp={ClientIp}",
                exceptionType,
                method,
                path,
                queryString,
                statusCode,
                title,
                correlationId,
                tenantId,
                userId,
                clientIp);
        }
        else
        {
            logger.LogWarning(
                exception,
                "Handled exception {ExceptionType} on {RequestMethod} {RequestPath}{QueryString} -> {StatusCode} ({ErrorTitle}): {ErrorDetail} | CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId} ClientIp={ClientIp}",
                exceptionType,
                method,
                path,
                queryString,
                statusCode,
                title,
                detail,
                correlationId,
                tenantId,
                userId,
                clientIp);
        }

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };
        problem.Extensions["correlationId"] = correlationId;
        if (errors is not null)
        {
            problem.Extensions["errors"] = errors;
        }

        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(problem, JsonOptions));
    }
}
