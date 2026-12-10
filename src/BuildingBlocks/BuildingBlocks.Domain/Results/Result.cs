namespace BuildingBlocks.Domain.Results;

public enum ErrorType
{
    Failure = 0,
    Validation = 1,
    NotFound = 2,
    Forbidden = 3,
    Unauthorized = 4,
    Conflict = 5
}

public sealed record Error(
    string Code,
    string Message,
    ErrorType Type = ErrorType.Failure,
    IReadOnlyDictionary<string, string[]>? ValidationErrors = null)
{
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.Failure);

    public static Error Failure(string code, string message) =>
        new(code, message, ErrorType.Failure);

    public static Error Validation(
        string message,
        IReadOnlyDictionary<string, string[]>? errors = null,
        string code = "validation_error") =>
        new(code, message, ErrorType.Validation, errors);

    public static Error NotFound(string resourceName, object key) =>
        new("not_found", $"{resourceName} ({key}) bulunamadı.", ErrorType.NotFound);

    public static Error NotFound(string message, string code = "not_found") =>
        new(code, message, ErrorType.NotFound);

    public static Error Forbidden(
        string message = "Bu işlem için yetkiniz bulunmamaktadır.",
        string code = "forbidden") =>
        new(code, message, ErrorType.Forbidden);

    public static Error Unauthorized(
        string message = "Kimlik doğrulama başarısız.",
        string code = "unauthorized") =>
        new(code, message, ErrorType.Unauthorized);

    public static Error Conflict(string message, string code = "conflict") =>
        new(code, message, ErrorType.Conflict);
}

public interface IOperationResult
{
    bool IsSuccess { get; }
    bool IsFailure { get; }
    Error Error { get; }
}

public class Result : IOperationResult
{
    protected Result(bool isSuccess, Error error)
    {
        if (isSuccess && error != Error.None)
            throw new InvalidOperationException("Successful result cannot contain an error.");

        if (!isSuccess && error == Error.None)
            throw new InvalidOperationException("Failed result must contain an error.");

        IsSuccess = isSuccess;
        Error = error;
    }

    public bool IsSuccess { get; }
    public bool IsFailure => !IsSuccess;
    public Error Error { get; }

    public static Result Success() => new(true, Error.None);
    public static Result Failure(Error error) => new(false, error);

    public static Result<TValue> Success<TValue>(TValue value) => new(value, true, Error.None);
    public static Result<TValue> Failure<TValue>(Error error) => new(default, false, error);

    public TResult Match<TResult>(Func<TResult> onSuccess, Func<Error, TResult> onFailure) =>
        IsSuccess ? onSuccess() : onFailure(Error);

    public static implicit operator Result(Error error) => Failure(error);
}

public sealed class Result<TValue> : Result
{
    private readonly TValue? _value;

    internal Result(TValue? value, bool isSuccess, Error error)
        : base(isSuccess, error)
    {
        _value = value;
    }

    public TValue Value => IsSuccess
        ? _value!
        : throw new InvalidOperationException($"Cannot access Value of a failed Result ({Error.Code}: {Error.Message}).");

    public TResult Match<TResult>(Func<TValue, TResult> onSuccess, Func<Error, TResult> onFailure) =>
        IsSuccess ? onSuccess(Value) : onFailure(Error);

    public static implicit operator Result<TValue>(TValue value) => Success(value);
    public static implicit operator Result<TValue>(Error error) => Failure<TValue>(error);
}
