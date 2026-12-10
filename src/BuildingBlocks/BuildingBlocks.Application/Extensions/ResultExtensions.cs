using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain.Results;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Application.Extensions;

public static class ResultExtensions
{
    public static IResult ToHttpResult(
        this Result result,
        HttpContext httpContext,
        Func<IResult>? onSuccess = null)
    {
        if (result.IsSuccess)
        {
            return onSuccess is not null ? onSuccess() : Microsoft.AspNetCore.Http.Results.NoContent();
        }

        return ToProblemResult(result.Error, httpContext);
    }

    public static IResult ToHttpResult<TValue>(
        this Result<TValue> result,
        HttpContext httpContext,
        Func<TValue, IResult>? onSuccess = null)
    {
        if (result.IsSuccess)
        {
            return onSuccess is not null ? onSuccess(result.Value) : Microsoft.AspNetCore.Http.Results.Ok(result.Value);
        }

        return ToProblemResult(result.Error, httpContext);
    }

    public static IResult ToProblemResult(Error error, HttpContext httpContext)
    {
        var (statusCode, title) = error.Type switch
        {
            ErrorType.Validation => (StatusCodes.Status400BadRequest, "Validation Error"),
            ErrorType.NotFound => (StatusCodes.Status404NotFound, "Not Found"),
            ErrorType.Forbidden => (StatusCodes.Status403Forbidden, "Forbidden"),
            ErrorType.Unauthorized => (StatusCodes.Status401Unauthorized, "Unauthorized"),
            ErrorType.Conflict => (StatusCodes.Status409Conflict, "Conflict"),
            _ => (StatusCodes.Status400BadRequest, "Domain Rule Violation")
        };

        var correlationContext = httpContext.RequestServices?.GetService<ICorrelationContext>();
        var correlationId = correlationContext?.CorrelationId ?? httpContext.TraceIdentifier;

        var extensions = new Dictionary<string, object?>
        {
            ["correlationId"] = correlationId,
            ["errorCode"] = error.Code
        };

        if (error.ValidationErrors is not null)
        {
            extensions["errors"] = error.ValidationErrors;
        }

        return Microsoft.AspNetCore.Http.Results.Problem(
            title: title,
            detail: error.Message,
            statusCode: statusCode,
            instance: httpContext.Request.Path.Value,
            extensions: extensions);
    }
}
