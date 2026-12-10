using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ExpenseService.Application.Features.Auth.Login;

public sealed record LoginCommand(string TenantCode, string Email, string Password) : IRequest<Result<LoginResponse>>;

public sealed record LoginResponse(
    string AccessToken,
    Guid UserId,
    Guid TenantId,
    string TenantCode,
    string FullName,
    string Email,
    IReadOnlyList<string> Roles,
    string? RefreshToken = null,
    int ExpiresIn = 7200);

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.TenantCode)
            .NotEmpty().WithMessage("Tenant kodu zorunludur.")
            .MaximumLength(50);

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage("E-posta adresi zorunludur.")
            .EmailAddress().WithMessage("Geçerli bir e-posta adresi giriniz.");

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage("Şifre zorunludur.");
    }
}

public sealed class LoginCommandHandler(
    ITenantRepository tenantRepository,
    IUserRepository userRepository,
    ITenantContext tenantContext,
    IIdentityProviderService identityProviderService)
    : IRequestHandler<LoginCommand, Result<LoginResponse>>
{
    private static readonly Error InvalidCredentialsError =
        Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials");

    public async Task<Result<LoginResponse>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var normalizedTenantCode = request.TenantCode.Trim().ToUpperInvariant();
        var tenant = await tenantRepository.GetByCodeAsync(normalizedTenantCode, cancellationToken);
        if (tenant is null || !tenant.IsActive)
            return InvalidCredentialsError;

        tenantContext.SetTenant(tenant.Id);

        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var user = await userRepository.GetByEmailForTenantAsync(tenant.Id, normalizedEmail, cancellationToken);
        if (user is null || !user.IsActive)
            return InvalidCredentialsError;

        var tokenResult = await identityProviderService.LoginAsync(
            tenant.Code, normalizedEmail, request.Password, cancellationToken);

        if (tokenResult.IsFailure)
            return tokenResult.Error;

        var roles = user.GetActiveRoleNames();

        return new LoginResponse(
            tokenResult.Value.AccessToken,
            user.Id,
            tenant.Id,
            tenant.Code,
            user.FullName,
            user.Email.Value,
            roles,
            tokenResult.Value.RefreshToken,
            tokenResult.Value.ExpiresIn);
    }
}

public sealed class LoginEndpoint : IEndpoint
{
    public void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/login", async (LoginCommand command, ISender sender, HttpContext httpContext, CancellationToken ct) =>
            {
                var result = await sender.Send(command, ct);
                return result.ToHttpResult(httpContext);
            })
            .WithTags("Auth")
            .WithName("Login")
            .AllowAnonymous()
            .Produces<LoginResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);
    }
}
