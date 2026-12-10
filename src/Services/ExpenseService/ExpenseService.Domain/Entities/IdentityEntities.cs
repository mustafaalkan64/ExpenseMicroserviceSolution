using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;

namespace ExpenseService.Domain.Entities;

public sealed class Tenant : GlobalAggregateRoot
{
    public string Name { get; private set; } = string.Empty;
    public string Code { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;

    private Tenant() { }

    private Tenant(Guid id, string name, string code) : base(id)
    {
        Name = name;
        Code = code;
        IsActive = true;
    }

    public static Tenant Create(string name, string code, Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("Tenant adı boş olamaz.");

        if (string.IsNullOrWhiteSpace(code))
            throw new DomainException("Tenant kodu boş olamaz.");

        return new Tenant(id ?? Guid.NewGuid(), name.Trim(), code.Trim().ToUpperInvariant());
    }
}
