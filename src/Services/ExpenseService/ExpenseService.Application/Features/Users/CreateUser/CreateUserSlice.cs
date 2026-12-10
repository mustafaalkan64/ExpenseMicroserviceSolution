using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Users.CreateUser;

public sealed record CreateUserCommand(
    string FullName,
    string Email,
    string Password,
    IReadOnlyList<string> Roles) : IRequest<Result<UserResponse>>;

public sealed record UserResponse(
    Guid Id,
    Guid TenantId,
    string FullName,
    string Email,
    bool IsActive,
    IReadOnlyList<string> Roles,
    DateTime CreatedAt);

public sealed class CreateUserCommandValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserCommandValidator()
    {
        RuleFor(x => x.FullName)
            .NotEmpty().WithMessage("Ad soyad zorunludur.")
            .MinimumLength(2)
            .MaximumLength(150);

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("E-posta adresi zorunludur.")
            .EmailAddress().WithMessage("Geçerli bir e-posta adresi giriniz.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Şifre zorunludur.")
            .MinimumLength(6).WithMessage("Şifre en az 6 karakter olmalıdır.");

        RuleFor(x => x.Roles)
            .NotEmpty().WithMessage("En az bir rol belirtilmelidir.")
            .Must(roles => roles.All(r => StaticRoles.All.Contains(r, StringComparer.OrdinalIgnoreCase)))
            .WithMessage($"Geçersiz rol. İzin verilen roller: {string.Join(", ", StaticRoles.All)}.");
    }
}

public sealed class CreateUserCommandHandler(
    ITenantContext tenantContext,
    ITenantRepository tenantRepository,
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    IIdentityProviderService identityProviderService,
    IUnitOfWork unitOfWork)
    : IRequestHandler<CreateUserCommand, Result<UserResponse>>
{
    public async Task<Result<UserResponse>> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        if (tenantContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
            return Error.Unauthorized("Tenant bilgisi bulunamadı.");

        var tenant = await tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null || !tenant.IsActive)
            return Error.Unauthorized("Tenant bilgisi bulunamadı veya pasif.");

        var emailResult = EmailAddress.TryCreate(request.Email);
        if (emailResult.IsFailure)
            return emailResult.Error;

        var email = emailResult.Value;
        var exists = await userRepository.EmailExistsInTenantAsync(tenantId, email.Value, cancellationToken);
        if (exists)
            return Error.Conflict($"'{email.Value}' e-posta adresi bu tenant içinde zaten kayıtlı.", "email_already_exists");

        var roles = await roleRepository.GetByNamesAsync(request.Roles, cancellationToken);
        if (roles.Count == 0)
            return Error.Failure("roles_not_found", "Belirtilen roller sistemde bulunamadı.");

        var user = User.Create(tenantId, request.FullName, email, "KEYCLOAK_MANAGED", roles);

        var idpResult = await identityProviderService.CreateUserAsync(
            user.Id,
            tenant.Id,
            tenant.Code,
            user.FullName,
            user.Email.Value,
            request.Password,
            user.GetActiveRoleNames(),
            cancellationToken);

        if (idpResult.IsFailure)
            return idpResult.Error;

        await userRepository.AddAsync(user, cancellationToken);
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

public sealed class CreateUserEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/users", async (CreateUserCommand command, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext, user => Results.Created($"/api/users/{user.Id}", user));
            })
            .WithTags("Users")
            .WithName("CreateUser")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces<UserResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
