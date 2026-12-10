using System.Diagnostics;
using System.Reflection;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain.Results;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BuildingBlocks.Application.Behaviors;

public sealed class ValidationBehavior<TRequest, TResponse>(
    IEnumerable<IValidator<TRequest>> validators)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        if (!validators.Any())
        {
            return await next();
        }

        var context = new ValidationContext<TRequest>(request);
        var validationResults = await Task.WhenAll(
            validators.Select(v => v.ValidateAsync(context, cancellationToken)));

        var failures = validationResults
            .SelectMany(r => r.Errors)
            .Where(f => f is not null)
            .ToList();

        if (failures.Count != 0)
        {
            if (TryCreateValidationFailureResult(failures, out var failureResult))
            {
                return failureResult;
            }

            throw new ValidationException(failures);
        }

        return await next();
    }

    private static bool TryCreateValidationFailureResult(
        List<FluentValidation.Results.ValidationFailure> failures,
        out TResponse result)
    {
        var errors = failures
            .GroupBy(e => e.PropertyName)
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());

        var error = Error.Validation("Bir veya daha fazla doğrulama hatası oluştu.", errors);

        if (typeof(TResponse) == typeof(Result))
        {
            result = (TResponse)(object)Result.Failure(error);
            return true;
        }

        if (typeof(TResponse).IsGenericType &&
            typeof(TResponse).GetGenericTypeDefinition() == typeof(Result<>))
        {
            var valueType = typeof(TResponse).GetGenericArguments()[0];
            var failureMethod = typeof(Result)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(m => m.Name == nameof(Result.Failure) && m.IsGenericMethodDefinition)
                .MakeGenericMethod(valueType);

            result = (TResponse)failureMethod.Invoke(null, [error])!;
            return true;
        }

        result = default!;
        return false;
    }
}

public sealed class LoggingBehavior<TRequest, TResponse>(
    ILogger<LoggingBehavior<TRequest, TResponse>> logger,
    ICorrelationContext correlationContext,
    ICurrentUserService currentUserService)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        var requestKind = ResolveRequestKind(requestName);
        var stopwatch = Stopwatch.StartNew();

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["RequestName"] = requestName,
            ["RequestKind"] = requestKind,
            ["CorrelationId"] = correlationContext.CorrelationId,
            ["TenantId"] = currentUserService.TenantId,
            ["UserId"] = currentUserService.UserId
        });

        logger.LogInformation(
            "Executing {RequestKind} {RequestName} | CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId}",
            requestKind,
            requestName,
            correlationContext.CorrelationId,
            currentUserService.TenantId,
            currentUserService.UserId);

        try
        {
            var response = await next();
            stopwatch.Stop();

            if (response is Result result && result.IsFailure)
            {
                logger.LogWarning(
                    "Completed {RequestKind} {RequestName} with failure in {ElapsedMs}ms | ErrorType={ErrorType} ErrorCode={ErrorCode} ErrorMessage={ErrorMessage} CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId}",
                    requestKind,
                    requestName,
                    stopwatch.ElapsedMilliseconds,
                    result.Error.Type,
                    result.Error.Code,
                    result.Error.Message,
                    correlationContext.CorrelationId,
                    currentUserService.TenantId,
                    currentUserService.UserId);
            }
            else
            {
                logger.LogInformation(
                    "Completed {RequestKind} {RequestName} successfully in {ElapsedMs}ms | CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId}",
                    requestKind,
                    requestName,
                    stopwatch.ElapsedMilliseconds,
                    correlationContext.CorrelationId,
                    currentUserService.TenantId,
                    currentUserService.UserId);
            }

            return response;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            logger.LogError(
                ex,
                "Unhandled exception in {RequestKind} {RequestName} after {ElapsedMs}ms | CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId}",
                requestKind,
                requestName,
                stopwatch.ElapsedMilliseconds,
                correlationContext.CorrelationId,
                currentUserService.TenantId,
                currentUserService.UserId);
            throw;
        }
    }

    private static string ResolveRequestKind(string requestName)
    {
        if (requestName.EndsWith("Command", StringComparison.Ordinal))
            return "Command";
        if (requestName.EndsWith("Query", StringComparison.Ordinal))
            return "Query";
        return "Request";
    }
}
