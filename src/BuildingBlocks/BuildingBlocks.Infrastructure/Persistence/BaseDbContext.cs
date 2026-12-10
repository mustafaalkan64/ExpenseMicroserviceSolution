using System.Linq.Expressions;
using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Infrastructure.Persistence;

public abstract class BaseDbContext(
    DbContextOptions options,
    ITenantContext tenantContext) : DbContext(options)
{
    // Evaluated dynamically by EF Core per query execution (fail-closed when no tenant is set).
    public Guid CurrentTenantId => tenantContext.TenantId ?? Guid.Empty;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        ApplyGlobalQueryFilters(modelBuilder);
    }

    private void ApplyGlobalQueryFilters(ModelBuilder modelBuilder)
    {
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (entityType.BaseType is not null || entityType.IsOwned())
                continue;

            var clrType = entityType.ClrType;
            var isTenant = typeof(ITenantEntity).IsAssignableFrom(clrType);
            var isSoftDeletable = typeof(ISoftDeletable).IsAssignableFrom(clrType);

            if (!isTenant && !isSoftDeletable)
                continue;

            var parameter = Expression.Parameter(clrType, "e");
            Expression? filterBody = null;

            if (isSoftDeletable)
            {
                var isDeletedProp = Expression.Property(parameter, nameof(ISoftDeletable.IsDeleted));
                filterBody = Expression.Equal(isDeletedProp, Expression.Constant(false));
            }

            if (isTenant)
            {
                var tenantIdProp = Expression.Property(parameter, nameof(ITenantEntity.TenantId));
                var currentTenantExpr = Expression.Property(Expression.Constant(this), nameof(CurrentTenantId));
                var tenantFilter = Expression.Equal(tenantIdProp, currentTenantExpr);

                filterBody = filterBody is null
                    ? tenantFilter
                    : Expression.AndAlso(filterBody, tenantFilter);
            }

            if (filterBody is not null)
            {
                var lambda = Expression.Lambda(filterBody, parameter);
                modelBuilder.Entity(clrType).HasQueryFilter(lambda);
            }
        }
    }
}
