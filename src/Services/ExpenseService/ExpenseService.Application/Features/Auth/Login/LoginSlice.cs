using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Extensions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Repositories;
using FluentValidation;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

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
    IIdentityProviderService identityProviderService,
    ILogger<LoginCommandHandler> logger)
    : IRequestHandler<LoginCommand, Result<LoginResponse>>
{

    private static readonly Error InvalidCredentialsError =
        Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials");

    public async Task<Result<LoginResponse>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var normalizedTenantCode = request.TenantCode.Trim().ToUpperInvariant();
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        var tenant = await tenantRepository.GetByCodeAsync(normalizedTenantCode, cancellationToken);
        if (tenant is null || !tenant.IsActive)
        {
            logger.LogWarning(
                "Login rejected: tenant {TenantCode} not found or inactive for {Email}",
                normalizedTenantCode, normalizedEmail);
            return InvalidCredentialsError;
        }

        var loginResult = await identityProviderService.LoginAsync(
            tenant.Code, normalizedEmail, request.Password, cancellationToken);

        if (loginResult.IsFailure)
        {
            logger.LogWarning(
                "Login failed for {Email} in tenant {TenantCode} ({TenantId}) | ErrorCode={ErrorCode}",
                normalizedEmail, tenant.Code, tenant.Id, loginResult.Error.Code);
            return loginResult.Error;
        }

        var identity = loginResult.Value;
        if (identity.TenantId != tenant.Id)
        {
            logger.LogWarning(
                "Login rejected due to tenant mismatch for {Email}: requested {RequestedTenantId}, token had {TokenTenantId}",
                normalizedEmail, tenant.Id, identity.TenantId);
            return InvalidCredentialsError;
        }

        logger.LogInformation(
            "User {UserId} ({Email}) authenticated in tenant {TenantCode} ({TenantId}) with roles {Roles}",
            identity.UserId, identity.Email, tenant.Code, tenant.Id, identity.Roles);

        return new LoginResponse(
            identity.AccessToken,
            identity.UserId,
            tenant.Id,
            tenant.Code,
            identity.FullName,
            identity.Email,
            identity.Roles,
            identity.RefreshToken,
            identity.ExpiresIn);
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
