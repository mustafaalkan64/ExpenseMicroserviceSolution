using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
using ExpenseService.Application.Features.Users.CreateUser;
using ExpenseService.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Users.ManageUsers;

// 1. Get Users Query
public sealed record GetUsersQuery : IRequest<IReadOnlyList<UserResponse>>;

public sealed class GetUsersQueryHandler(IUserRepository userRepository)
    : IRequestHandler<GetUsersQuery, IReadOnlyList<UserResponse>>
{
    public async Task<IReadOnlyList<UserResponse>> Handle(GetUsersQuery request, CancellationToken cancellationToken)
    {
        var users = await userRepository.GetAllWithRolesAsync(cancellationToken);
        return users.Select(u => new UserResponse(
            u.Id,
            u.TenantId,
            u.FullName,
            u.Email.Value,
            u.IsActive,
            u.GetActiveRoleNames(),
            u.CreatedAt)).ToList();
    }
}

// 2. Update User Roles Command
public sealed record UpdateUserRolesRequest(IReadOnlyList<string> Roles);
public sealed record UpdateUserRolesCommand(Guid UserId, IReadOnlyList<string> Roles) : IRequest<UserResponse>;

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
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IUnitOfWork unitOfWork)
    : IRequestHandler<UpdateUserRolesCommand, UserResponse>
{
    public async Task<UserResponse> Handle(UpdateUserRolesCommand request, CancellationToken cancellationToken)
    {
        var user = await userRepository.GetByIdWithRolesAsync(request.UserId, cancellationToken)
                   ?? throw new NotFoundException("User", request.UserId);

        var roles = await roleRepository.GetByNamesAsync(request.Roles, cancellationToken);
        if (roles.Count == 0)
            throw new DomainException("Belirtilen roller bulunamadı.");

        user.ReplaceRoles(roles, currentUserService.UserId, dateTimeProvider.UtcNow);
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
public sealed record DeleteUserCommand(Guid UserId) : IRequest<Unit>;

public sealed class DeleteUserCommandHandler(
    IUserRepository userRepository,
    ICurrentUserService currentUserService,
    IDateTimeProvider dateTimeProvider,
    IUnitOfWork unitOfWork)
    : IRequestHandler<DeleteUserCommand, Unit>
{
    public async Task<Unit> Handle(DeleteUserCommand request, CancellationToken cancellationToken)
    {
        if (currentUserService.UserId == request.UserId)
            throw new DomainException("Kendi kullanıcı hesabınızı silemezsiniz.");

        var user = await userRepository.GetByIdAsync(request.UserId, cancellationToken)
                   ?? throw new NotFoundException("User", request.UserId);

        userRepository.SoftDelete(user, currentUserService.UserId, dateTimeProvider.UtcNow);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        return Unit.Value;
    }
}

public sealed class ManageUsersEndpoints : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/users", async (ISender sender, CancellationToken ct) =>
            {
                var users = await sender.Send(new GetUsersQuery(), ct);
                return Results.Ok(users);
            })
            .WithTags("Users")
            .WithName("GetUsers")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces<IReadOnlyList<UserResponse>>(StatusCodes.Status200OK);

        app.MapPut("/api/users/{id:guid}/roles", async (Guid id, UpdateUserRolesRequest body, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.Send(new UpdateUserRolesCommand(id, body.Roles), ct);
                return Results.Ok(result);
            })
            .WithTags("Users")
            .WithName("UpdateUserRoles")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces<UserResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        app.MapDelete("/api/users/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.Send(new DeleteUserCommand(id), ct);
                return Results.NoContent();
            })
            .WithTags("Users")
            .WithName("DeleteUser")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
