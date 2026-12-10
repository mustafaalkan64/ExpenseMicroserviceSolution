namespace BuildingBlocks.Application.Security;

public static class StaticRoles
{
    public const string Admin = "Admin";
    public const string HR = "HR";
    public const string Personel = "Personel";

    public static readonly IReadOnlyList<string> All = [Admin, HR, Personel];
}

public static class CustomClaimTypes
{
    public const string UserId = "user_id";
    public const string TenantId = "tenant_id";
    public const string TenantCode = "tenant_code";
}

public static class AuthorizationPolicies
{
    public const string AdminOnly = "AdminOnly";
    public const string HrOrAdmin = "HrOrAdmin";
    public const string PersonelOnly = "PersonelOnly";
    public const string PersonelOrAdmin = "PersonelOrAdmin";
    public const string AuthenticatedUser = "AuthenticatedUser";
}
