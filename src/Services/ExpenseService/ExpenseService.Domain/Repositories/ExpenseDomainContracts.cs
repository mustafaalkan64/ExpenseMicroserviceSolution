using BuildingBlocks.Domain.Abstractions;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.ValueObjects;

namespace ExpenseService.Domain.Repositories;

public interface ICurrencyConverter
{
    decimal ConvertToTry(Money money);
}

public sealed record IdentityUserInfo(
    Guid Id,
    Guid TenantId,
    string FullName,
    string Email,
    bool IsActive,
    IReadOnlyList<string> Roles,
    DateTime CreatedAt);

public sealed record IdentityLoginResult(
    string AccessToken,
    Guid UserId,
    Guid TenantId,
    string TenantCode,
    string FullName,
    string Email,
    IReadOnlyList<string> Roles,
    string? RefreshToken,
    int ExpiresIn,
    string TokenType);

public interface IIdentityProviderService
{
    Task<Result<IdentityLoginResult>> LoginAsync(
        string tenantCode,
        string email,
        string password,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<IdentityUserInfo>>> GetUsersByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default);

    Task<Result<IdentityUserInfo>> CreateUserAsync(
        Guid tenantId,
        string tenantCode,
        string fullName,
        string email,
        string password,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default);

    Task<Result<IdentityUserInfo>> ReplaceUserRolesAsync(
        Guid userId,
        Guid tenantId,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default);

    Task<Result> DisableUserAsync(
        Guid userId,
        Guid tenantId,
        Guid? deletedByUserId,
        DateTime deletedAtUtc,
        CancellationToken cancellationToken = default);
}

public interface ITenantRepository : IGenericRepository<Tenant>
{
    Task<Tenant?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);
}

public sealed record ExpenseQueryFilter(
    Guid? RequestedByUserId,
    Enums.ExpenseStatus? Status,
    Enums.ExpenseCategory? Category,
    DateTime? FromDateUtc,
    DateTime? ToDateUtc,
    int PageNumber,
    int PageSize);

public interface IExpenseRepository : IGenericRepository<ExpenseRequest>
{
    Task<ExpenseRequest?> GetByIdIgnoringTenantFilterAsync(Guid id, Guid tenantId, CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<ExpenseRequest> Items, int TotalCount)> GetPagedAsync(
        ExpenseQueryFilter filter,
        CancellationToken cancellationToken = default);
}
