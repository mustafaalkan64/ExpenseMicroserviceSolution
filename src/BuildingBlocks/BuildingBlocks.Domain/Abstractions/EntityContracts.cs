namespace BuildingBlocks.Domain.Abstractions;

public interface ITenantEntity
{
    Guid TenantId { get; }
}

public interface ISoftDeletable
{
    bool IsDeleted { get; }
    DateTime? DeletedAt { get; }
    Guid? DeletedBy { get; }
    void SoftDelete(Guid? deletedBy, DateTime deletedAtUtc);
}

public interface IAuditableEntity
{
    DateTime CreatedAt { get; }
    Guid? CreatedBy { get; }
    DateTime? UpdatedAt { get; }
    Guid? UpdatedBy { get; }
    void SetCreatedAudit(Guid? createdBy, DateTime createdAtUtc);
    void SetUpdatedAudit(Guid? updatedBy, DateTime updatedAtUtc);
}
