using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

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
    DateTime CreatedAt)
{
    public static UserResponse FromIdentity(IdentityUserInfo user) => new(
        user.Id,
        user.TenantId,
        user.FullName,
        user.Email,
        user.IsActive,
        user.Roles,
        user.CreatedAt);
}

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
    IIdentityProviderService identityProviderService,
    ILogger<CreateUserCommandHandler> logger)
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

        var idpResult = await identityProviderService.CreateUserAsync(
            tenant.Id,
            tenant.Code,
            request.FullName.Trim(),
            emailResult.Value.Value,
            request.Password,
            request.Roles,
            cancellationToken);

        if (idpResult.IsFailure)
            return idpResult.Error;

        var created = idpResult.Value;
        logger.LogInformation(
            "Created user {CreatedUserId} ({Email}) in tenant {TenantCode} ({TenantId}) with roles {Roles}",
            created.Id, created.Email, tenant.Code, tenant.Id, created.Roles);

        return UserResponse.FromIdentity(created);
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
