using System.Text.Json;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Behaviors;
using BuildingBlocks.Domain.Results;
using BuildingBlocks.Infrastructure.Middleware;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace ExpenseService.UnitTests.Infrastructure;

public sealed class StructuredLoggingTests
{
    public sealed record SampleTestCommand(string Name) : IRequest<Result<string>>;
    public sealed record SampleTestQuery(Guid Id) : IRequest<Result<string>>;

    [Fact]
    public async Task LoggingBehavior_SuccessfulCommand_ShouldLogExecutingAndCompletedInformation()
    {
        var logger = new Mock<ILogger<LoggingBehavior<SampleTestCommand, Result<string>>>>();
        var correlation = new Mock<ICorrelationContext>();
        correlation.Setup(x => x.CorrelationId).Returns("corr-log-1");
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.TenantId).Returns(Guid.NewGuid());
        currentUser.Setup(x => x.UserId).Returns(Guid.NewGuid());

        var behavior = new LoggingBehavior<SampleTestCommand, Result<string>>(
            logger.Object, correlation.Object, currentUser.Object);

        var result = await behavior.Handle(
            new SampleTestCommand("Test"),
            () => Task.FromResult(Result.Success("ok")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        logger.Verify(
            x => x.Log(
                LogLevel.Information,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("SampleTestCommand") && v.ToString()!.Contains("Command")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.AtLeast(2));
    }

    [Fact]
    public async Task LoggingBehavior_FailedQueryResult_ShouldLogWarningWithErrorCode()
    {
        var logger = new Mock<ILogger<LoggingBehavior<SampleTestQuery, Result<string>>>>();
        var correlation = new Mock<ICorrelationContext>();
        correlation.Setup(x => x.CorrelationId).Returns("corr-log-2");
        var currentUser = new Mock<ICurrentUserService>();

        var behavior = new LoggingBehavior<SampleTestQuery, Result<string>>(
            logger.Object, correlation.Object, currentUser.Object);

        var result = await behavior.Handle(
            new SampleTestQuery(Guid.NewGuid()),
            () => Task.FromResult<Result<string>>(Error.NotFound("ExpenseRequest", Guid.NewGuid())),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("SampleTestQuery") && v.ToString()!.Contains("ErrorType=NotFound")),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task GlobalExceptionMiddleware_UnhandledException_ShouldLogErrorAndReturn500ProblemDetails()
    {
        var logger = new Mock<ILogger<GlobalExceptionMiddleware>>();
        var middleware = new GlobalExceptionMiddleware(
            _ => throw new InvalidOperationException("Simulated boom"),
            logger.Object);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Request.Path = "/api/expenses";
        httpContext.Response.Body = new MemoryStream();

        var correlation = new Mock<ICorrelationContext>();
        correlation.Setup(x => x.CorrelationId).Returns("corr-err-500");
        var tenant = new Mock<ITenantContext>();
        tenant.Setup(x => x.TenantId).Returns(Guid.NewGuid());
        var user = new Mock<ICurrentUserService>();
        user.Setup(x => x.UserId).Returns(Guid.NewGuid());

        await middleware.InvokeAsync(httpContext, correlation.Object, tenant.Object, user.Object);

        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        httpContext.Response.ContentType.Should().Be("application/problem+json");

        httpContext.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(httpContext.Response.Body);
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be("corr-err-500");

        logger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("InvalidOperationException") && v.ToString()!.Contains("corr-err-500")),
                It.IsAny<InvalidOperationException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task GlobalExceptionMiddleware_JsonException_ShouldLogWarningAndReturn400ProblemDetails()
    {
        var logger = new Mock<ILogger<GlobalExceptionMiddleware>>();
        var middleware = new GlobalExceptionMiddleware(
            _ => throw new JsonException("Malformed JSON payload"),
            logger.Object);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Request.Path = "/api/auth/login";
        httpContext.Response.Body = new MemoryStream();

        var correlation = new Mock<ICorrelationContext>();
        correlation.Setup(x => x.CorrelationId).Returns("corr-err-400");

        await middleware.InvokeAsync(
            httpContext,
            correlation.Object,
            Mock.Of<ITenantContext>(),
            Mock.Of<ICurrentUserService>());

        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("JsonException") && v.ToString()!.Contains("corr-err-400")),
                It.IsAny<JsonException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Fact]
    public async Task GlobalExceptionMiddleware_DbUpdateConcurrencyException_ShouldLogWarningAndReturn409ConflictProblemDetails()
    {
        var logger = new Mock<ILogger<GlobalExceptionMiddleware>>();
        var middleware = new GlobalExceptionMiddleware(
            _ => throw new DbUpdateConcurrencyException("Simulated optimistic concurrency conflict"),
            logger.Object);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Method = HttpMethods.Post;
        httpContext.Request.Path = "/api/expenses/11111111-1111-1111-1111-111111111111/approve";
        httpContext.Response.Body = new MemoryStream();

        var correlation = new Mock<ICorrelationContext>();
        correlation.Setup(x => x.CorrelationId).Returns("corr-err-409");

        await middleware.InvokeAsync(
            httpContext,
            correlation.Object,
            Mock.Of<ITenantContext>(),
            Mock.Of<ICurrentUserService>());

        httpContext.Response.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        httpContext.Response.ContentType.Should().Be("application/problem+json");

        httpContext.Response.Body.Position = 0;
        using var doc = await JsonDocument.ParseAsync(httpContext.Response.Body);
        doc.RootElement.GetProperty("status").GetInt32().Should().Be(409);
        doc.RootElement.GetProperty("title").GetString().Should().Be("Conflict");
        doc.RootElement.GetProperty("correlationId").GetString().Should().Be("corr-err-409");

        logger.Verify(
            x => x.Log(
                LogLevel.Warning,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains("DbUpdateConcurrencyException") && v.ToString()!.Contains("corr-err-409")),
                It.IsAny<DbUpdateConcurrencyException>(),
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }
}
