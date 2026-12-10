using Microsoft.AspNetCore.Routing;

namespace BuildingBlocks.Application.Abstractions;

public interface ITenantContext
{
    Guid? TenantId { get; }
    bool HasTenant => TenantId.HasValue && TenantId.Value != Guid.Empty;
    void SetTenant(Guid tenantId);
}

public interface ICurrentUserService
{
    Guid? UserId { get; }
    Guid? TenantId { get; }
    string? Email { get; }
    string? FullName { get; }
    IReadOnlyCollection<string> Roles { get; }
    bool IsAuthenticated { get; }
    bool IsInRole(string role);
}

public interface ICorrelationContext
{
    string CorrelationId { get; }
    void SetCorrelationId(string correlationId);
}

public interface IDateTimeProvider
{
    DateTime UtcNow { get; }
}

public interface IEndpoint
{
    void MapEndpoint(IEndpointRouteBuilder app);
}
