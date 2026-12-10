using BuildingBlocks.Application.Behaviors;
using BuildingBlocks.Domain.Results;
using FluentAssertions;
using FluentValidation;
using MediatR;

namespace ExpenseService.UnitTests.Domain;

public sealed class ResultPatternTests
{
    public sealed record SampleResultRequest(string Name) : IRequest<Result<string>>;
    public sealed record SampleVoidResultRequest(string Name) : IRequest<Result>;
    public sealed record SamplePlainRequest(string Name) : IRequest<string>;

    private sealed class SampleResultValidator : AbstractValidator<SampleResultRequest>
    {
        public SampleResultValidator() =>
            RuleFor(x => x.Name).NotEmpty().WithMessage("Ad zorunludur.");
    }

    private sealed class SampleVoidResultValidator : AbstractValidator<SampleVoidResultRequest>
    {
        public SampleVoidResultValidator() =>
            RuleFor(x => x.Name).NotEmpty().WithMessage("Ad zorunludur.");
    }

    private sealed class SamplePlainValidator : AbstractValidator<SamplePlainRequest>
    {
        public SamplePlainValidator() =>
            RuleFor(x => x.Name).NotEmpty().WithMessage("Ad zorunludur.");
    }

    [Fact]
    public void Result_Success_ShouldHaveNoError()
    {
        var result = Result.Success();

        result.IsSuccess.Should().BeTrue();
        result.IsFailure.Should().BeFalse();
        result.Error.Should().Be(Error.None);
    }

    [Fact]
    public void Result_Failure_ShouldCarryError()
    {
        var error = Error.NotFound("ExpenseRequest", Guid.NewGuid());
        Result result = error;

        result.IsFailure.Should().BeTrue();
        result.IsSuccess.Should().BeFalse();
        result.Error.Should().Be(error);
        result.Error.Type.Should().Be(ErrorType.NotFound);
    }

    [Fact]
    public void ResultOfT_Success_ImplicitConversionAndMatch_ShouldReturnValue()
    {
        Result<int> result = 42;

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(42);
        result.Match(v => $"ok:{v}", e => $"err:{e.Code}").Should().Be("ok:42");
    }

    [Fact]
    public void ResultOfT_Failure_AccessingValue_ShouldThrowInvalidOperationException()
    {
        Result<int> result = Error.Forbidden("Yetki yok");

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Forbidden);
        result.Match(v => $"ok:{v}", e => $"err:{e.Code}").Should().Be("err:forbidden");

        var act = () => _ = result.Value;
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Result_FailureWithNoneError_ShouldThrowInvalidOperationException()
    {
        var act = () => Result.Failure(Error.None);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task ValidationBehavior_WithResultOfT_WhenInvalid_ShouldReturnValidationResultWithoutThrowing()
    {
        var behavior = new ValidationBehavior<SampleResultRequest, Result<string>>([new SampleResultValidator()]);
        var nextCalled = false;

        var result = await behavior.Handle(
            new SampleResultRequest(string.Empty),
            () =>
            {
                nextCalled = true;
                return Task.FromResult(Result.Success("ok"));
            },
            CancellationToken.None);

        nextCalled.Should().BeFalse();
        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().ContainKey("Name");
        result.Error.ValidationErrors!["Name"].Should().Contain("Ad zorunludur.");
    }

    [Fact]
    public async Task ValidationBehavior_WithVoidResult_WhenInvalid_ShouldReturnValidationResultWithoutThrowing()
    {
        var behavior = new ValidationBehavior<SampleVoidResultRequest, Result>([new SampleVoidResultValidator()]);

        var result = await behavior.Handle(
            new SampleVoidResultRequest(string.Empty),
            () => Task.FromResult(Result.Success()),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Type.Should().Be(ErrorType.Validation);
        result.Error.ValidationErrors.Should().ContainKey("Name");
    }

    [Fact]
    public async Task ValidationBehavior_WithResultOfT_WhenValid_ShouldInvokeNext()
    {
        var behavior = new ValidationBehavior<SampleResultRequest, Result<string>>([new SampleResultValidator()]);

        var result = await behavior.Handle(
            new SampleResultRequest("Izometri"),
            () => Task.FromResult(Result.Success("passed")),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be("passed");
    }

    [Fact]
    public async Task ValidationBehavior_WithNonResultResponse_WhenInvalid_ShouldThrowValidationException()
    {
        var behavior = new ValidationBehavior<SamplePlainRequest, string>([new SamplePlainValidator()]);

        var act = () => behavior.Handle(
            new SamplePlainRequest(string.Empty),
            () => Task.FromResult("never"),
            CancellationToken.None);

        await act.Should().ThrowAsync<ValidationException>();
    }
}
