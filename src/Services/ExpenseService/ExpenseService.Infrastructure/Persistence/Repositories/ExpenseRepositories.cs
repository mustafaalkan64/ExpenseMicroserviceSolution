using BuildingBlocks.Infrastructure.Persistence;
using ExpenseService.Domain.Entities;
using ExpenseService.Domain.Repositories;
using ExpenseService.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace ExpenseService.Infrastructure.Persistence.Repositories;

public sealed class TenantRepository(ExpenseDbContext dbContext)
    : GenericRepository<Tenant, ExpenseDbContext>(dbContext), ITenantRepository
{
    public async Task<Tenant?> GetByCodeAsync(string code, CancellationToken cancellationToken = default) =>
        await DbSet.FirstOrDefaultAsync(t => t.Code == code, cancellationToken);
}

public sealed class RoleRepository(ExpenseDbContext dbContext)
    : GenericRepository<Role, ExpenseDbContext>(dbContext), IRoleRepository
{
    public async Task<IReadOnlyList<Role>> GetByNamesAsync(
        IEnumerable<string> names,
        CancellationToken cancellationToken = default)
    {
        var normalized = names.Select(n => n.Trim().ToLowerInvariant()).ToHashSet();
        var roles = await DbSet.ToListAsync(cancellationToken);
        return roles.Where(r => normalized.Contains(r.Name.ToLowerInvariant())).ToList();
    }
}

public sealed class UserRepository(ExpenseDbContext dbContext)
    : GenericRepository<User, ExpenseDbContext>(dbContext), IUserRepository
{
    public async Task<User?> GetByIdWithRolesAsync(Guid id, CancellationToken cancellationToken = default) =>
        await DbSet
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == id, cancellationToken);

    public async Task<User?> GetByEmailForTenantAsync(
        Guid tenantId,
        string normalizedEmail,
        CancellationToken cancellationToken = default)
    {
        var emailVo = EmailAddress.Create(normalizedEmail);
        return await DbSet
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.TenantId == tenantId && u.Email == emailVo, cancellationToken);
    }

    public async Task<bool> EmailExistsInTenantAsync(
        Guid tenantId,
        string normalizedEmail,
        CancellationToken cancellationToken = default)
    {
        var emailVo = EmailAddress.Create(normalizedEmail);
        return await DbSet.AnyAsync(u => u.TenantId == tenantId && u.Email == emailVo, cancellationToken);
    }

    public async Task<IReadOnlyList<User>> GetAllWithRolesAsync(CancellationToken cancellationToken = default) =>
        await DbSet
            .AsNoTracking()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .OrderBy(u => u.FullName)
            .ToListAsync(cancellationToken);
}

public sealed class ExpenseRepository(ExpenseDbContext dbContext)
    : GenericRepository<ExpenseRequest, ExpenseDbContext>(dbContext), IExpenseRepository
{
    public async Task<ExpenseRequest?> GetByIdIgnoringTenantFilterAsync(
        Guid id,
        Guid tenantId,
        CancellationToken cancellationToken = default) =>
        await DbSet
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(e => e.Id == id && e.TenantId == tenantId && !e.IsDeleted, cancellationToken);

    public async Task<(IReadOnlyList<ExpenseRequest> Items, int TotalCount)> GetPagedAsync(
        ExpenseQueryFilter filter,
        CancellationToken cancellationToken = default)
    {
        IQueryable<ExpenseRequest> query = DbSet.AsNoTracking();

        if (filter.RequestedByUserId.HasValue)
            query = query.Where(e => e.RequestedByUserId == filter.RequestedByUserId.Value);

        if (filter.Status.HasValue)
            query = query.Where(e => e.Status == filter.Status.Value);

        if (filter.Category.HasValue)
            query = query.Where(e => e.Category == filter.Category.Value);

        if (filter.FromDateUtc.HasValue)
            query = query.Where(e => e.CreatedAt >= filter.FromDateUtc.Value);

        if (filter.ToDateUtc.HasValue)
            query = query.Where(e => e.CreatedAt <= filter.ToDateUtc.Value);

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderByDescending(e => e.CreatedAt)
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }
}
