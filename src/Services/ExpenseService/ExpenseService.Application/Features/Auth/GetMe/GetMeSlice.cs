using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Auth.GetMe;

public sealed record GetMeQuery : IRequest<CurrentUserResponse>;

public sealed record CurrentUserResponse(
    Guid? UserId,
    Guid? TenantId,
    string? FullName,
    string? Email,
    IReadOnlyCollection<string> Roles);

public sealed class GetMeQueryHandler(ICurrentUserService currentUserService)
    : IRequestHandler<GetMeQuery, CurrentUserResponse>
{
    public Task<CurrentUserResponse> Handle(GetMeQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(new CurrentUserResponse(
            currentUserService.UserId,
            currentUserService.TenantId,
            currentUserService.FullName,
            currentUserService.Email,
            currentUserService.Roles));
}

public sealed class GetMeEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/auth/me", async (ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new GetMeQuery(), ct);
                return Results.Ok(result);
            })
            .WithTags("Auth")
            .WithName("GetCurrentUser")
            .RequireAuthorization(AuthorizationPolicies.AuthenticatedUser)
            .Produces<CurrentUserResponse>(StatusCodes.Status200OK);
    }
}
