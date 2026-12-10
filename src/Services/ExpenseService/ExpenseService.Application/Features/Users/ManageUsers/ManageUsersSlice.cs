using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Users.ManageUsers;

// 1. Get Users Query
public sealed record GetUsersQuery : IRequest<Result<IReadOnlyList<UserResponse>>>;

public sealed class GetUsersQueryHandler(IUserRepository userRepository)
    : IRequestHandler<GetUsersQuery, Result<IReadOnlyList<UserResponse>>>
{
    public async Task<Result<IReadOnlyList<UserResponse>>> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        var users = await userRepository.GetAllWithRolesAsync(cancellationToken);
        IReadOnlyList<UserResponse> mapped = users.Select(u => new UserResponse(
            u.Id,
            u.TenantId,
            u.FullName,
            u.Email.Value,
            u.IsActive,
            u.GetActiveRoleNames(),
            u.CreatedAt)).ToList();

        return Result.Success(mapped);
    }
}

// 2. Update User Roles Command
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
    ITenantRepository tenantRepository,
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    IIdentityProviderService identityProviderService,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IUnitOfWork unitOfWork)
    : IRequestHandler<UpdateUserRolesCommand, Result<UserResponse>>
{
    public async Task<Result<UserResponse>> Handle(UpdateUserRolesCommand request, CancellationToken cancellationToken)
    {
        var user = await userRepository.GetByIdWithRolesAsync(request.UserId, cancellationToken);
        if (user is null)
            return Error.NotFound("User", request.UserId);

        var tenant = await tenantRepository.GetByIdAsync(user.TenantId, cancellationToken);
        if (tenant is null)
            return Error.NotFound("Tenant", user.TenantId);

        var roles = await roleRepository.GetByNamesAsync(request.Roles, cancellationToken);
        if (roles.Count == 0)
            return Error.Failure("roles_not_found", "Belirtilen roller bulunamadı.");

        var idpResult = await identityProviderService.ReplaceUserRolesAsync(
            tenant.Code,
            user.Email.Value,
            roles.Select(r => r.Name).ToArray(),
            cancellationToken);

        if (idpResult.IsFailure)
            return idpResult.Error;

        var replaceResult = user.ReplaceRoles(roles, currentUserService.UserId, dateTimeProvider.UtcNow);
        if (replaceResult.IsFailure)
            return replaceResult.Error;

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return new UserResponse(
            user.Id,
            user.TenantId,
            user.FullName,
            user.Email.Value,
            user.IsActive,
            user.GetActiveRoleNames(),
            user.CreatedAt);
    }
}

// 3. Soft Delete User Command
public sealed record DeleteUserCommand(Guid UserId) : IRequest<Result>;

public sealed class DeleteUserCommandHandler(
    ITenantRepository tenantRepository,
    IUserRepository userRepository,
    IIdentityProviderService identityProviderService,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IUnitOfWork unitOfWork)
    : IRequestHandler<DeleteUserCommand, Result>
{
    public async Task<Result> Handle(DeleteUserCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId == request.UserId)
            return Error.Failure("cannot_delete_self", "Kendi kullanıcı hesabınızı silemezsiniz.");

        var user = await userRepository.GetByIdAsync(request.UserId, cancellationToken);
        if (user is null)
            return Error.NotFound("User", request.UserId);

        var tenant = await tenantRepository.GetByIdAsync(user.TenantId, cancellationToken);
        if (tenant is not null)
        {
            var idpResult = await identityProviderService.DisableUserAsync(
                tenant.Code, user.Email.Value, cancellationToken);
            if (idpResult.IsFailure)
                return idpResult.Error;
        }

        userRepository.SoftDelete(user, currentUserService.UserId, dateTimeProvider.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Result.Success();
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
