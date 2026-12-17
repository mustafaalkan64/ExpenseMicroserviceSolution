using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using ExpenseService.Api.Extensions;
using ExpenseService.Application.Features.Auth.Login;
using MediatR;

namespace ExpenseService.Api.Endpoints;

public sealed class AuthEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/login", async (
                LoginCommand command,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("Login")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitingExtensions.LoginPolicyName)
            .Produces<LoginResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}
