using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Exceptions;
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
    IReadOnlyList<string> Roles) : IRequest<UserResponse>;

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
    IUserRepository userRepository,
    IRoleRepository roleRepository,
    IPasswordHasher passwordHasher,
    IUnitOfWork unitOfWork)
    : IRequestHandler<CreateUserCommand, UserResponse>
{
    public async Task<UserResponse> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId
                       ?? throw new UnauthorizedException("Tenant bilgisi bulunamadı.");

        var email = EmailAddress.Create(request.Email);
        var exists = await userRepository.EmailExistsInTenantAsync(tenantId, email.Value, cancellationToken);
        if (exists)
            throw new ConflictException($"'{email.Value}' e-posta adresi bu tenant içinde zaten kayıtlı.");

        var roles = await roleRepository.GetByNamesAsync(request.Roles, cancellationToken);
        if (roles.Count == 0)
            throw new DomainException("Belirtilen roller sistemde bulunamadı.");

        var passwordHash = passwordHasher.Hash(request.Password);
        var user = User.Create(tenantId, request.FullName, email, passwordHash, roles);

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
        app.MapPost("/api/users", async (CreateUserCommand command, ISender sender, CancellationToken ct) =>
            {
                var response = await sender.Send(command, ct);
                return Results.Created($"/api/users/{response.Id}", response);
            })
            .WithTags("Users")
            .WithName("CreateUser")
            .RequireAuthorization(AuthorizationPolicies.AdminOnly)
            .Produces<UserResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
