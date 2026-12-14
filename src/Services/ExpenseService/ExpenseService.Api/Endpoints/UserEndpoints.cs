using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Application.Features.Users.ManageUsers;
using MediatR;

namespace ExpenseService.Api.Endpoints;

public sealed record UpdateUserRolesRequest(IReadOnlyList<string> Roles);

public sealed class UserEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/users")
            .WithTags("Users")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly);

        group.MapPost("", async (
                CreateUserCommand command,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext, user => Results.Created($"/api/users/{user.Id}", user));
            })
            .WithName("CreateUser")
            .Produces<UserResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("", async (
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new GetUsersQuery(), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("GetUsers")
            .Produces<IReadOnlyList<UserResponse>>(StatusCodes.Status200OK);

        group.MapPut("/{id:guid}/roles", async (
                Guid id,
                UpdateUserRolesRequest body,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new UpdateUserRolesCommand(id, body.Roles), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("UpdateUserRoles")
            .Produces<UserResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async (
                Guid id,
                ISender sender,
                HttpContext httpContext,
                CancellationToken ct) =>
            {
                var result = await sender.Send(new DeleteUserCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithName("DeleteUser")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
