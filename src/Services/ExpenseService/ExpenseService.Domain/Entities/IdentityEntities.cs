using BuildingBlocks.Domain.Exceptions;
using BuildingBlocks.Domain.Primitives;
using BuildingBlocks.Domain.Results;
using ExpenseService.Domain.ValueObjects;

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

public sealed class Role : GlobalAggregateRoot
{
    public string Name { get; private set; } = string.Empty;
    public string Description { get; private set; } = string.Empty;

    private Role() { }

    private Role(Guid id, string name, string description) : base(id)
    {
        Name = name;
        Description = description;
    }

    public static Role Create(string name, string description, Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new DomainException("Rol adı boş olamaz.");

        return new Role(id ?? Guid.NewGuid(), name.Trim(), description?.Trim() ?? string.Empty);
    }
}

public sealed class User : AggregateRoot
{
    private readonly List<UserRole> _userRoles = [];

    public string FullName { get; private set; } = string.Empty;
    public EmailAddress Email { get; private set; } = null!;
    public string PasswordHash { get; private set; } = string.Empty;
    public bool IsActive { get; private set; } = true;
    public IReadOnlyCollection<UserRole> UserRoles => _userRoles.AsReadOnly();

    private User() { }

    private User(Guid id, Guid tenantId, string fullName, EmailAddress email, string passwordHash)
        : base(id, tenantId)
    {
        FullName = fullName;
        Email = email;
        PasswordHash = passwordHash;
        IsActive = true;
    }

    public static User Create(
        Guid tenantId,
        string fullName,
        EmailAddress email,
        string passwordHash,
        IEnumerable<Role> roles,
        Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new DomainException("Kullanıcı ad soyad bilgisi boş olamaz.");

        if (string.IsNullOrWhiteSpace(passwordHash))
            throw new DomainException("Şifre hash bilgisi boş olamaz.");

        var roleList = roles.DistinctBy(r => r.Id).ToList();
        if (roleList.Count == 0)
            throw new DomainException("Kullanıcıya en az bir rol atanmalıdır.");

        var user = new User(id ?? Guid.NewGuid(), tenantId, fullName.Trim(), email, passwordHash);
        foreach (var role in roleList)
        {
            user._userRoles.Add(UserRole.Create(tenantId, user.Id, role));
        }

        return user;
    }

    public Result ReplaceRoles(IEnumerable<Role> newRoles, Guid? actingUserId, DateTime nowUtc)
    {
        var roleList = newRoles.DistinctBy(r => r.Id).ToList();
        if (roleList.Count == 0)
            return Error.Failure("empty_roles", "Kullanıcı en az bir role sahip olmalıdır.");

        var newRoleIds = roleList.Select(r => r.Id).ToHashSet();

        // Soft-delete removed role assignments (no hard delete per TR-3)
        foreach (var existing in _userRoles.Where(ur => !ur.IsDeleted && !newRoleIds.Contains(ur.RoleId)))
        {
            existing.SoftDelete(actingUserId, nowUtc);
        }

        var activeRoleIds = _userRoles.Where(ur => !ur.IsDeleted).Select(ur => ur.RoleId).ToHashSet();
        foreach (var role in roleList.Where(r => !activeRoleIds.Contains(r.Id)))
        {
            _userRoles.Add(UserRole.Create(TenantId, Id, role));
        }

        return Result.Success();
    }

    public IReadOnlyList<string> GetActiveRoleNames() =>
        _userRoles
            .Where(ur => !ur.IsDeleted && ur.Role is not null)
            .Select(ur => ur.Role.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}

public sealed class UserRole : TenantEntity
{
    public Guid UserId { get; private set; }
    public Guid RoleId { get; private set; }
    public Role Role { get; private set; } = null!;

    private UserRole() { }

    private UserRole(Guid id, Guid tenantId, Guid userId, Role role) : base(id, tenantId)
    {
        UserId = userId;
        RoleId = role.Id;
        Role = role;
    }

    public static UserRole Create(Guid tenantId, Guid userId, Role role) =>
        new(Guid.NewGuid(), tenantId, userId, role);
}
