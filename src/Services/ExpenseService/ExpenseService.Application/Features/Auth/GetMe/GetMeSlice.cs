using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Auth.GetMe;

public sealed record GetMeQuery : IRequest<Result<CurrentUserResponse>>;

public sealed record CurrentUserResponse(
    Guid? UserId,
    Guid? TenantId,
    string? FullName,
    string? Email,
    IReadOnlyCollection<string> Roles);

public sealed class GetMeQueryHandler(ICurrentUserService currentUserService)
    : IRequestHandler<GetMeQuery, Result<CurrentUserResponse>>
{
    public Task<Result<CurrentUserResponse>> Handle(GetMeQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(Result.Success(new CurrentUserResponse(
            currentUserService.UserId,
            currentUserService.TenantId,
            currentUserService.FullName,
            currentUserService.Email,
            currentUserService.Roles)));
}

public sealed class GetMeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/auth/me", async (ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new GetMeQuery(), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Auth")
            .WithName("GetCurrentUser")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<CurrentUserResponse>(StatusCodes.Status200OK);
    }
}
