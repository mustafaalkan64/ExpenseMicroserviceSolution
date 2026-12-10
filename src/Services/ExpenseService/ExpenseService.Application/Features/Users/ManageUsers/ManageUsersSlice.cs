using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace ExpenseService.Application.Features.Users.ManageUsers;

// 1. Get Users Query (Keycloak-backed, tenant-scoped)
public sealed record GetUsersQuery : IRequest<Result<IReadOnlyList<UserResponse>>>;

public sealed class GetUsersQueryHandler(
    ITenantContext tenantContext,
    IIdentityProviderService identityProviderService,
    ILogger<GetUsersQueryHandler> logger)
    : IRequestHandler<GetUsersQuery, Result<IReadOnlyList<UserResponse>>>
{

    public async Task<Result<IReadOnlyList<UserResponse>>> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        if (tenantContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return Error.Unauthorized("Tenant bilgisi bulunamadı.");

        var usersResult = await identityProviderService.GetUsersByTenantAsync(tenantId, cancellationToken);
        if (usersResult.IsFailure)
            return usersResult.Error;

        IReadOnlyList<UserResponse> mapped = usersResult.Value
            .Select(UserResponse.FromIdentity)
            .ToList();

        logger.LogInformation(
            "Fetched {UserCount} active Keycloak users for tenant {TenantId}",
            mapped.Count, tenantId);

        return Result.Success(mapped);
    }
}

// 2. Update User Roles Command (Keycloak-backed, tenant-scoped)
public sealed record UpdateUserRolesRequest(IReadOnlyList<string> Roles);
public sealed record UpdateUserRolesCommand(Guid UserId, IReadOnlyList<string> Roles) : IRequest<Result<UserResponse>>;

public sealed class UpdateUserRolesCommandValidator : AbstractValidator<UpdateUserRolesCommand>
{
    public UpdateUserRolesCommandValidator()
    {
        RuleFor(x => x.UserId).NotEmpty();
        RuleFor(x => x.Roles)
            .NotEmpty().WithMessage("En az bir rol seçilmelidir.")
            .Must(roles => roles.All(r => StaticRoles.All.Contains(r, StringComparer.OrdinalIgnoreCase)))
            .WithMessage($"Geçersiz rol. İzin verilen roller: {string.Join(", ", StaticRoles.All)}.");
    }
}

public sealed class UpdateUserRolesCommandHandler(
    ITenantContext tenantContext,
    IIdentityProviderService identityProviderService,
    ILogger<UpdateUserRolesCommandHandler> logger)
    : IRequestHandler<UpdateUserRolesCommand, Result<UserResponse>>
{

    public async Task<Result<UserResponse>> Handle(UpdateUserRolesCommand request, CancellationToken cancellationToken)
    {
        if (tenantContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return Error.Unauthorized("Tenant bilgisi bulunamadı.");

        var idpResult = await identityProviderService.ReplaceUserRolesAsync(
            request.UserId,
            tenantId,
            request.Roles,
            cancellationToken);

        if (idpResult.IsFailure)
            return idpResult.Error;

        logger.LogInformation(
            "Updated roles for user {TargetUserId} in tenant {TenantId} to {Roles}",
            request.UserId, tenantId, idpResult.Value.Roles);

        return UserResponse.FromIdentity(idpResult.Value);
    }
}

// 3. Soft Delete User Command (Keycloak disable + audit attributes)
public sealed record DeleteUserCommand(Guid UserId) : IRequest<Result>;

public sealed class DeleteUserCommandHandler(
    ITenantContext tenantContext,
    IIdentityProviderService identityProviderService,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    ILogger<DeleteUserCommandHandler> logger)
    : IRequestHandler<DeleteUserCommand, Result>
{

    public async Task<Result> Handle(DeleteUserCommand request, CancellationToken cancellationToken)
    {
        if (tenantContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return Error.Unauthorized("Tenant bilgisi bulunamadı.");

        if (currentUserService.UserId == request.UserId)
            return Error.Failure("cannot_delete_self", "Kendi kullanıcı hesabınızı silemezsiniz.");

        var result = await identityProviderService.DisableUserAsync(
            request.UserId,
            tenantId,
            currentUserService.UserId,
            dateTimeProvider.UtcNow,
            cancellationToken);

        if (result.IsSuccess)
        {
            logger.LogInformation(
                "Soft-deleted (disabled) user {TargetUserId} in tenant {TenantId} by {ActorUserId}",
                request.UserId, tenantId, currentUserService.UserId);
        }

        return result;
    }
}

public sealed class ManageUsersEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/users", async (ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new GetUsersQuery(), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Users")
            .WithName("GetUsers")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces<IReadOnlyList<UserResponse>>(StatusCodes.Status200OK);

        app.MapPut("/api/users/{id:guid}/roles", async (Guid id, UpdateUserRolesRequest body, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new UpdateUserRolesCommand(id, body.Roles), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Users")
            .WithName("UpdateUserRoles")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces<UserResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapDelete("/api/users/{id:guid}", async (Guid id, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(new DeleteUserCommand(id), ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Users")
            .WithName("DeleteUser")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
