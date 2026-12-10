using BuildingBlocks.Domain.Abstractions;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.ValueObjects;

namespace ExpenseService.Domain.Repositories;

public interface ICurrencyConverter
{
    decimal ConvertToTry(Money money);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string passwordHash);
}

public interface IJwtTokenGenerator
{
    string GenerateToken(User user, Tenant tenant, IReadOnlyCollection<string> roles);
}

public interface ITenantRepository : IGenericRepository<Tenant>
{
    Task<Tenant?> GetByCodeAsync(string code, CancellationToken cancellationToken = default);
}

public interface IRoleRepository : IGenericRepository<Role>
{
    Task<IReadOnlyList<Role>> GetByNamesAsync(IEnumerable<string> names, CancellationToken cancellationToken = default);
}

public interface IUserRepository : IGenericRepository<User>
{
    Task<User?> GetByIdWithRolesAsync(Guid id, CancellationToken cancellationToken = default);
    Task<User?> GetByEmailForTenantAsync(Guid tenantId, string normalizedEmail, CancellationToken cancellationToken = default);
    Task<bool> EmailExistsInTenantAsync(Guid tenantId, string normalizedEmail, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<User>> GetAllWithRolesAsync(CancellationToken cancellationToken = default);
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
