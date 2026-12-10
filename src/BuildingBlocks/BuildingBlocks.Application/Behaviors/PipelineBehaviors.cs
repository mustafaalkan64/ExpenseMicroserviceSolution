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
        var stopwatch = Stopwatch.StartNew();

        logger.LogInformation(
            "Handling CQRS request {RequestName} | CorrelationId={CorrelationId} TenantId={TenantId} UserId={UserId}",
            requestName,
            correlationContext.CorrelationId,
            currentUserService.TenantId,
            currentUserService.UserId);

        var response = await next();

        stopwatch.Stop();
        logger.LogInformation(
            "Handled CQRS request {RequestName} in {ElapsedMs}ms | CorrelationId={CorrelationId}",
            requestName,
            stopwatch.ElapsedMilliseconds,
            correlationContext.CorrelationId);

        return response;
    }
}
