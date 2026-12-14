---
name: vertical-slice
description: >-
  Step-by-step recipe for creating or modifying CQRS Vertical Slice endpoints
  (Minimal API + MediatR + FluentValidation + Result Pattern + Swagger) in
  ExpenseService.Application or NotificationService.Application. Activate when
  adding or changing an API endpoint, command, query, or validator.
---

# Vertical Slice Skill — ExpenseMicroserviceSolution

Follow this procedure whenever adding or modifying an endpoint in `ExpenseService.Api/Endpoints/` / `NotificationService.Api/Endpoints/` and its corresponding application slice in `ExpenseService.Application/Features/` / `NotificationService.Application/Features/`.

## 1. File Structure

1. **Application Slice**:
   `src/Services/<Service>/<Service>.Application/Features/<Module>/<Action>/<Action>Slice.cs`
   Containing in order:
   - Command/Query `sealed record` implementing `IRequest<Result<TResponse>>` or `IRequest<Result>` (+ Response DTO)
   - `sealed class <Action>Validator : AbstractValidator<...>` (when input validation applies)
   - `sealed class <Action>Handler(...) : IRequestHandler<..., Result<TResponse>>`

2. **API Endpoint**:
   `src/Services/<Service>/<Service>.Api/Endpoints/<Module>Endpoints.cs`
   Containing:
   - HTTP Request body DTO (if route parameters are combined with body)
   - `sealed class <Module>Endpoints : IEndpoint` mapping the Minimal API routes to MediatR `ISender` and `result.ToHttpResult(httpContext, ...)`

## 2. Handler & Endpoint Template

```csharp
public sealed record ExampleCommand(string Field) : IRequest<Result<ExampleResponse>>;

public sealed class ExampleCommandValidator : AbstractValidator<ExampleCommand>
{
    public ExampleCommandValidator()
    {
        RuleFor(x => x.Field).NotEmpty().MaximumLength(200);
    }
}

public sealed class ExampleCommandHandler(
    ICurrentUserService currentUserService,
    IUnitOfWork unitOfWork)
    : IRequestHandler<ExampleCommand, Result<ExampleResponse>>
{
    public async Task<Result<ExampleResponse>> Handle(ExampleCommand request, CancellationToken ct)
    {
        if (currentUserService.UserId is not { } userId || userId == Guid.Empty)
            return Error.Unauthorized();

        // Call domain methods returning Result / Result<T>
        // Return Error.NotFound / Error.Forbidden / Error.Conflict / Error.Failure on failure
        await unitOfWork.SaveChangesAsync(ct);
        return new ExampleResponse(...);
    }
}

public sealed class ExampleEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/example", async (
                ExampleCommand command,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext, res => Results.Created($"/api/example/{res.Id}", res));
            })
            .WithTags("Example")
            .WithName("CreateExample")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<ExampleResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
```

## 3. Rules to Verify

- **Auto-Registration**: `AddEndpointsFromAssembly` discovers `IEndpoint` automatically; never register endpoints manually in `Program.cs`.
- **Authorization**: Explicitly set `.AllowAnonymous()` or `.RequireAuthorization(AuthorizationPolicies.AuthenticatedUser | HrOrAdmin | AdminOnly)`.
- **Pagination**: List endpoints MUST use `PaginationDefaults` (`DefaultPageNumber = 1`, `DefaultPageSize = 10`, `MaxPageSize = 100`) and return `Result<PagedResult<TDto>>`.
- **HTTP Mapping**: Always map via `result.ToHttpResult(httpContext, ...)` so failures return RFC 7807 `ProblemDetails` with `correlationId`, `errorCode`, and `errors`.
- **Documentation**: Update the Endpoint Reference table and details in `README.md` for every added or modified endpoint.
