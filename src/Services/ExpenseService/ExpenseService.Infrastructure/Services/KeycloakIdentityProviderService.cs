using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using BuildingBlocks.Infrastructure.Security;
using ExpenseService.Domain.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly.CircuitBreaker;
using Polly.Timeout;

namespace ExpenseService.Infrastructure.Services;

public sealed class KeycloakIdentityProviderService(
    HttpClient httpClient,
    IOptions<KeycloakSettings> options,
    ILogger<KeycloakIdentityProviderService> logger) : IIdentityProviderService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly KeycloakSettings _settings = options.Value;

    public static string BuildUsername(string tenantCode, string email) =>
        $"{tenantCode.Trim().ToLowerInvariant()}:{email.Trim().ToLowerInvariant()}";

    public static bool IsNonIdempotentUserCreation(HttpRequestMessage? request) =>
        request is not null &&
        request.Method == HttpMethod.Post &&
        request.RequestUri is not null &&
        request.RequestUri.AbsolutePath.TrimEnd('/').EndsWith("/users", StringComparison.OrdinalIgnoreCase);

    public async Task<Result<IdentityLoginResult>> LoginAsync(
        string tenantCode,
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        var tokenUrl = $"{_settings.Authority.TrimEnd('/')}/protocol/openid-connect/token";
        var username = BuildUsername(tenantCode, email);

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["client_id"] = _settings.ClientId,
            ["client_secret"] = _settings.ClientSecret,
            ["username"] = username,
            ["password"] = password,
            ["scope"] = "openid profile email"
        });

        try
        {
            using var response = await httpClient.PostAsync(tokenUrl, form, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest)
            {
                return Error.Unauthorized("Geçersiz tenant kodu, e-posta veya şifre.", "invalid_credentials");
            }

            if (!response.IsSuccessStatusCode)
            {
                var errBody = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak login failed with {StatusCode}: {Body}", response.StatusCode, errBody);
                return Error.Failure("identity_provider_error", "Kimlik doğrulama servisi (Keycloak) isteği reddetti.");
            }

            var payload = await response.Content.ReadFromJsonAsync<KeycloakTokenPayload>(JsonOptions, cancellationToken);
            if (payload is null || string.IsNullOrWhiteSpace(payload.AccessToken))
            {
                return Error.Failure("identity_provider_error", "Keycloak geçerli bir erişim tokenı döndürmedi.");
            }

            var decoded = ParseJwtClaims(payload.AccessToken, tenantCode, email);
            if (decoded.IsFailure)
                return decoded.Error;

            var claims = decoded.Value;
            return new IdentityLoginResult(
                payload.AccessToken,
                claims.UserId,
                claims.TenantId,
                claims.TenantCode,
                claims.FullName,
                claims.Email,
                claims.Roles,
                payload.RefreshToken,
                payload.ExpiresIn,
                payload.TokenType ?? "Bearer");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogError(ex, "Unable to reach Keycloak token endpoint at {TokenUrl}", tokenUrl);
            return Error.Failure("identity_provider_unavailable", "Kimlik doğrulama servisine (Keycloak) şu anda erişilemiyor.");
        }
    }

    public async Task<Result<IReadOnlyList<IdentityUserInfo>>> GetUsersByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
            return Error.Unauthorized("Tenant bilgisi bulunamadı.");

        var adminTokenResult = await GetServiceAccountTokenAsync(cancellationToken);
        if (adminTokenResult.IsFailure)
            return adminTokenResult.Error;

        var adminToken = adminTokenResult.Value;
        var query = Uri.EscapeDataString($"tenant_id:{tenantId}");
        var url = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users?q={query}&max=500";

        try
        {
            using var req = CreateAuthorizedRequest(HttpMethod.Get, url, adminToken);
            using var res = await httpClient.SendAsync(req, cancellationToken);
            if (!res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak GetUsersByTenant failed ({StatusCode}): {Body}", res.StatusCode, body);
                return Error.Failure("keycloak_get_users_failed", "Keycloak kullanıcı listesi alınamadı.");
            }

            var kcUsers = await res.Content.ReadFromJsonAsync<List<KeycloakUserRepresentation>>(JsonOptions, cancellationToken) ?? [];
            var result = new List<IdentityUserInfo>();

            foreach (var user in kcUsers)
            {
                // Fail-closed multi-tenancy + soft-delete (enabled=false) filtering
                if (!user.Enabled || !BelongsToTenant(user, tenantId))
                    continue;

                if (!Guid.TryParse(user.Id, out var userGuid))
                    continue;

                var roles = await GetUserStaticRolesAsync(user.Id, adminToken, cancellationToken);
                result.Add(ToIdentityUserInfo(user, userGuid, tenantId, roles));
            }

            IReadOnlyList<IdentityUserInfo> ordered = result
                .OrderBy(u => u.FullName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Result.Success(ordered);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogError(ex, "Keycloak Admin API unavailable during GetUsersByTenantAsync");
            return Error.Failure("identity_provider_unavailable", "Keycloak Admin API'ye erişilemiyor.");
        }
    }

    public async Task<Result<IdentityUserInfo>> CreateUserAsync(
        Guid tenantId,
        string tenantCode,
        string fullName,
        string email,
        string password,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var adminTokenResult = await GetServiceAccountTokenAsync(cancellationToken);
        if (adminTokenResult.IsFailure)
            return adminTokenResult.Error;

        var adminToken = adminTokenResult.Value;
        var normalizedEmail = email.Trim().ToLowerInvariant();
        var normalizedTenantCode = tenantCode.Trim().ToUpperInvariant();
        var username = BuildUsername(normalizedTenantCode, normalizedEmail);
        var (firstName, lastName) = SplitFullName(fullName);

        var usersEndpoint = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users";
        var createPayload = new
        {
            username,
            email = normalizedEmail,
            emailVerified = true,
            enabled = true,
            firstName,
            lastName,
            attributes = new Dictionary<string, string[]>
            {
                ["tenant_id"] = [tenantId.ToString()],
                ["tenant_code"] = [normalizedTenantCode]
            },
            credentials = new[]
            {
                new { type = "password", value = password, temporary = false }
            }
        };

        try
        {
            using var createRequest = CreateAuthorizedRequest(HttpMethod.Post, usersEndpoint, adminToken);
            createRequest.Content = JsonContent.Create(createPayload, options: JsonOptions);

            using var createResponse = await httpClient.SendAsync(createRequest, cancellationToken);
            if (createResponse.StatusCode == HttpStatusCode.Conflict)
            {
                return Error.Conflict($"'{normalizedEmail}' e-posta adresi bu tenant içinde zaten kayıtlı.", "email_already_exists");
            }

            if (!createResponse.IsSuccessStatusCode)
            {
                var body = await createResponse.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak CreateUser failed ({StatusCode}): {Body}", createResponse.StatusCode, body);
                return Error.Failure("keycloak_create_user_failed", "Kullanıcı Keycloak üzerinde oluşturulamadı.");
            }

            var kcUserId = ExtractUserIdFromLocation(createResponse.Headers.Location)
                           ?? await FindKeycloakUserIdAsync(username, adminToken, cancellationToken);

            if (string.IsNullOrWhiteSpace(kcUserId) || !Guid.TryParse(kcUserId, out var userGuid))
            {
                return Error.Failure("keycloak_user_not_found", "Keycloak üzerinde oluşturulan kullanıcı kimliği çözümlenemedi.");
            }

            var roleAssignResult = await AssignRolesCoreAsync(
                kcUserId, roles, adminToken, removeUnlistedStaticRoles: false, cancellationToken);

            if (roleAssignResult.IsFailure)
                return roleAssignResult.Error;

            var assignedRoles = NormalizeStaticRoles(roles);
            return new IdentityUserInfo(
                userGuid,
                tenantId,
                fullName.Trim(),
                normalizedEmail,
                true,
                assignedRoles,
                DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogError(ex, "Keycloak Admin API unavailable during CreateUserAsync");
            return Error.Failure("identity_provider_unavailable", "Keycloak Admin API'ye erişilemiyor.");
        }
    }

    public async Task<Result<IdentityUserInfo>> ReplaceUserRolesAsync(
        Guid userId,
        Guid tenantId,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var adminTokenResult = await GetServiceAccountTokenAsync(cancellationToken);
        if (adminTokenResult.IsFailure)
            return adminTokenResult.Error;

        var adminToken = adminTokenResult.Value;
        var kcUserId = userId.ToString();

        try
        {
            var user = await GetKeycloakUserByIdAsync(kcUserId, adminToken, cancellationToken);
            if (user is null || !user.Enabled || !BelongsToTenant(user, tenantId))
            {
                return Error.NotFound("User", userId);
            }

            var assignResult = await AssignRolesCoreAsync(
                kcUserId, roles, adminToken, removeUnlistedStaticRoles: true, cancellationToken);
            if (assignResult.IsFailure)
                return assignResult.Error;

            var updatedRoles = NormalizeStaticRoles(roles);
            return ToIdentityUserInfo(user, userId, tenantId, updatedRoles);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogError(ex, "Keycloak Admin API unavailable during ReplaceUserRolesAsync");
            return Error.Failure("identity_provider_unavailable", "Keycloak Admin API'ye erişilemiyor.");
        }
    }

    public async Task<Result> DisableUserAsync(
        Guid userId,
        Guid tenantId,
        Guid? deletedByUserId,
        DateTime deletedAtUtc,
        CancellationToken cancellationToken = default)
    {
        var adminTokenResult = await GetServiceAccountTokenAsync(cancellationToken);
        if (adminTokenResult.IsFailure)
            return adminTokenResult.Error;

        var adminToken = adminTokenResult.Value;
        var kcUserId = userId.ToString();

        try
        {
            var user = await GetKeycloakUserByIdAsync(kcUserId, adminToken, cancellationToken);
            if (user is null || !user.Enabled || !BelongsToTenant(user, tenantId))
            {
                return Error.NotFound("User", userId);
            }

            var attributes = user.Attributes is not null
                ? new Dictionary<string, string[]>(user.Attributes)
                : new Dictionary<string, string[]>();

            attributes["deleted_at"] = [deletedAtUtc.ToString("O")];
            if (deletedByUserId.HasValue)
            {
                attributes["deleted_by"] = [deletedByUserId.Value.ToString()];
            }

            var updatePayload = new
            {
                username = user.Username,
                email = user.Email,
                firstName = user.FirstName,
                lastName = user.LastName,
                emailVerified = user.EmailVerified,
                enabled = false,
                attributes
            };

            var userUrl = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users/{kcUserId}";
            using var request = CreateAuthorizedRequest(HttpMethod.Put, userUrl, adminToken);
            request.Content = JsonContent.Create(updatePayload, options: JsonOptions);

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak DisableUser failed ({StatusCode}): {Body}", response.StatusCode, body);
                return Error.Failure("keycloak_disable_user_failed", "Kullanıcı Keycloak üzerinde pasife alınamadı.");
            }

            return Result.Success();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogError(ex, "Keycloak Admin API unavailable during DisableUserAsync");
            return Error.Failure("identity_provider_unavailable", "Keycloak Admin API'ye erişilemiyor.");
        }
    }

    private async Task<Result<string>> GetServiceAccountTokenAsync(CancellationToken cancellationToken)
    {
        var tokenUrl = $"{_settings.Authority.TrimEnd('/')}/protocol/openid-connect/token";
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = _settings.ClientId,
            ["client_secret"] = _settings.ClientSecret
        });

        try
        {
            using var response = await httpClient.PostAsync(tokenUrl, form, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak client_credentials failed ({StatusCode}): {Body}", response.StatusCode, body);
                return Error.Failure("keycloak_admin_auth_failed", "Keycloak servis hesabı kimlik doğrulaması başarısız.");
            }

            var payload = await response.Content.ReadFromJsonAsync<KeycloakTokenPayload>(JsonOptions, cancellationToken);
            return string.IsNullOrWhiteSpace(payload?.AccessToken)
                ? Error.Failure("keycloak_admin_auth_failed", "Keycloak servis tokenı alınamadı.")
                : payload.AccessToken;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or BrokenCircuitException or TimeoutRejectedException)
        {
            logger.LogError(ex, "Unable to reach Keycloak token endpoint for service account");
            return Error.Failure("identity_provider_unavailable", "Keycloak servisine erişilemiyor.");
        }
    }

    private async Task<KeycloakUserRepresentation?> GetKeycloakUserByIdAsync(
        string kcUserId,
        string adminToken,
        CancellationToken cancellationToken)
    {
        var url = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users/{kcUserId}";
        using var request = CreateAuthorizedRequest(HttpMethod.Get, url, adminToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        return await response.Content.ReadFromJsonAsync<KeycloakUserRepresentation>(JsonOptions, cancellationToken);
    }

    private async Task<string?> FindKeycloakUserIdAsync(string username, string adminToken, CancellationToken cancellationToken)
    {
        var url = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users?username={Uri.EscapeDataString(username)}&exact=true";
        using var request = CreateAuthorizedRequest(HttpMethod.Get, url, adminToken);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
            return null;

        var users = await response.Content.ReadFromJsonAsync<List<KeycloakUserRepresentation>>(JsonOptions, cancellationToken);
        return users?.FirstOrDefault(u => string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase))?.Id;
    }

    private async Task<IReadOnlyList<string>> GetUserStaticRolesAsync(
        string kcUserId,
        string adminToken,
        CancellationToken cancellationToken)
    {
        var url = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users/{kcUserId}/role-mappings/realm";
        using var req = CreateAuthorizedRequest(HttpMethod.Get, url, adminToken);
        using var res = await httpClient.SendAsync(req, cancellationToken);
        if (!res.IsSuccessStatusCode)
            return [];

        var roles = await res.Content.ReadFromJsonAsync<List<KeycloakRoleRepresentation>>(JsonOptions, cancellationToken) ?? [];
        return NormalizeStaticRoles(roles.Select(r => r.Name));
    }

    private async Task<Result> AssignRolesCoreAsync(
        string kcUserId,
        IReadOnlyCollection<string> targetRoleNames,
        string adminToken,
        bool removeUnlistedStaticRoles,
        CancellationToken cancellationToken)
    {
        var rolesBaseUrl = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/roles";
        var userRolesUrl = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users/{kcUserId}/role-mappings/realm";

        using var allRolesReq = CreateAuthorizedRequest(HttpMethod.Get, rolesBaseUrl, adminToken);
        using var allRolesRes = await httpClient.SendAsync(allRolesReq, cancellationToken);
        if (!allRolesRes.IsSuccessStatusCode)
            return Error.Failure("keycloak_roles_fetch_failed", "Keycloak realm rolleri alınamadı.");

        var realmRoles = await allRolesRes.Content.ReadFromJsonAsync<List<KeycloakRoleRepresentation>>(JsonOptions, cancellationToken) ?? [];
        var targetSet = targetRoleNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (removeUnlistedStaticRoles)
        {
            using var currentReq = CreateAuthorizedRequest(HttpMethod.Get, userRolesUrl, adminToken);
            using var currentRes = await httpClient.SendAsync(currentReq, cancellationToken);
            if (currentRes.IsSuccessStatusCode)
            {
                var currentRoles = await currentRes.Content.ReadFromJsonAsync<List<KeycloakRoleRepresentation>>(JsonOptions, cancellationToken) ?? [];
                var toRemove = currentRoles
                    .Where(r => StaticRoles.All.Contains(r.Name, StringComparer.OrdinalIgnoreCase) && !targetSet.Contains(r.Name))
                    .ToList();

                if (toRemove.Count > 0)
                {
                    using var deleteReq = CreateAuthorizedRequest(HttpMethod.Delete, userRolesUrl, adminToken);
                    deleteReq.Content = JsonContent.Create(toRemove, options: JsonOptions);
                    using var deleteRes = await httpClient.SendAsync(deleteReq, cancellationToken);
                    if (!deleteRes.IsSuccessStatusCode)
                        return Error.Failure("keycloak_role_remove_failed", "Keycloak eski rol atamaları kaldırılamadı.");
                }
            }
        }

        var toAssign = realmRoles.Where(r => targetSet.Contains(r.Name)).ToList();
        if (toAssign.Count == 0)
            return Error.Failure("keycloak_roles_not_found", "İstenen roller Keycloak realm içinde bulunamadı.");

        using var assignReq = CreateAuthorizedRequest(HttpMethod.Post, userRolesUrl, adminToken);
        assignReq.Content = JsonContent.Create(toAssign, options: JsonOptions);
        using var assignRes = await httpClient.SendAsync(assignReq, cancellationToken);
        if (!assignRes.IsSuccessStatusCode)
            return Error.Failure("keycloak_role_assign_failed", "Keycloak rol ataması başarısız oldu.");

        return Result.Success();
    }

    private static Result<DecodedTokenClaims> ParseJwtClaims(string accessToken, string fallbackTenantCode, string fallbackEmail)
    {
        var parts = accessToken.Split('.');
        if (parts.Length < 2)
            return Error.Failure("invalid_token", "Keycloak geçersiz JWT formatı döndürdü.");

        try
        {
            var payloadJson = Encoding.UTF8.GetString(DecodeBase64Url(parts[1]));
            using var doc = JsonDocument.Parse(payloadJson);
            var root = doc.RootElement;

            var subStr = root.TryGetProperty("sub", out var subEl) ? subEl.GetString() : null;
            if (!Guid.TryParse(subStr, out var userId))
                return Error.Failure("invalid_token", "JWT içinde geçerli 'sub' kullanıcı kimliği bulunamadı.");

            var tenantIdStr = root.TryGetProperty(CustomClaimTypes.TenantId, out var tidEl) ? tidEl.GetString() : null;
            if (!Guid.TryParse(tenantIdStr, out var tenantId))
                return Error.Failure("invalid_token", "JWT içinde geçerli 'tenant_id' bilgisi bulunamadı.");

            var tenantCode = root.TryGetProperty(CustomClaimTypes.TenantCode, out var tcEl) && !string.IsNullOrWhiteSpace(tcEl.GetString())
                ? tcEl.GetString()!
                : fallbackTenantCode.Trim().ToUpperInvariant();

            var fullName = root.TryGetProperty("name", out var nameEl) && !string.IsNullOrWhiteSpace(nameEl.GetString())
                ? nameEl.GetString()!
                : fallbackEmail;

            var email = root.TryGetProperty("email", out var emailEl) && !string.IsNullOrWhiteSpace(emailEl.GetString())
                ? emailEl.GetString()!
                : fallbackEmail.Trim().ToLowerInvariant();

            var rawRoles = new List<string>();
            if (root.TryGetProperty("realm_access", out var realmAccess) &&
                realmAccess.TryGetProperty("roles", out var rolesEl) &&
                rolesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var role in rolesEl.EnumerateArray())
                {
                    var val = role.GetString();
                    if (!string.IsNullOrWhiteSpace(val))
                        rawRoles.Add(val);
                }
            }

            return new DecodedTokenClaims(userId, tenantId, tenantCode, fullName, email, NormalizeStaticRoles(rawRoles));
        }
        catch (Exception)
        {
            return Error.Failure("invalid_token", "Keycloak JWT içeriği çözümlenemedi.");
        }
    }

    private static byte[] DecodeBase64Url(string input)
    {
        var output = input.Replace('-', '+').Replace('_', '/');
        output = (output.Length % 4) switch
        {
            2 => output + "==",
            3 => output + "=",
            _ => output
        };
        return Convert.FromBase64String(output);
    }

    private static bool BelongsToTenant(KeycloakUserRepresentation user, Guid tenantId)
    {
        if (user.Attributes is null || !user.Attributes.TryGetValue(CustomClaimTypes.TenantId, out var values))
            return false;

        return values.Any(v => Guid.TryParse(v, out var parsed) && parsed == tenantId);
    }

    private static IdentityUserInfo ToIdentityUserInfo(
        KeycloakUserRepresentation user,
        Guid userId,
        Guid tenantId,
        IReadOnlyList<string> roles)
    {
        var fullName = string.Join(' ', new[] { user.FirstName, user.LastName }
            .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
        if (string.IsNullOrWhiteSpace(fullName))
            fullName = user.Email ?? user.Username;

        var createdAt = user.CreatedTimestamp > 0
            ? DateTimeOffset.FromUnixTimeMilliseconds(user.CreatedTimestamp).UtcDateTime
            : DateTime.UtcNow;

        return new IdentityUserInfo(
            userId,
            tenantId,
            fullName,
            user.Email ?? string.Empty,
            user.Enabled,
            roles,
            createdAt);
    }

    private static IReadOnlyList<string> NormalizeStaticRoles(IEnumerable<string> roles) =>
        roles
            .Select(r => StaticRoles.All.FirstOrDefault(s => string.Equals(s, r, StringComparison.OrdinalIgnoreCase)))
            .Where(r => r is not null)
            .Select(r => r!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static HttpRequestMessage CreateAuthorizedRequest(HttpMethod method, string url, string bearerToken)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        return req;
    }

    private static string? ExtractUserIdFromLocation(Uri? location)
    {
        if (location is null) return null;
        var path = location.ToString().TrimEnd('/');
        var lastSlash = path.LastIndexOf('/');
        return lastSlash >= 0 && lastSlash < path.Length - 1 ? path[(lastSlash + 1)..] : null;
    }

    private static (string FirstName, string LastName) SplitFullName(string fullName)
    {
        var trimmed = fullName.Trim();
        var spaceIdx = trimmed.IndexOf(' ');
        if (spaceIdx <= 0)
            return (trimmed, trimmed);

        return (trimmed[..spaceIdx].Trim(), trimmed[(spaceIdx + 1)..].Trim());
    }

    private sealed record DecodedTokenClaims(
        Guid UserId,
        Guid TenantId,
        string TenantCode,
        string FullName,
        string Email,
        IReadOnlyList<string> Roles);

    private sealed class KeycloakTokenPayload
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; init; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string? RefreshToken { get; init; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; init; }

        [JsonPropertyName("token_type")]
        public string? TokenType { get; init; }
    }

    private sealed class KeycloakUserRepresentation
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("username")]
        public string Username { get; init; } = string.Empty;

        [JsonPropertyName("email")]
        public string? Email { get; init; }

        [JsonPropertyName("emailVerified")]
        public bool EmailVerified { get; init; }

        [JsonPropertyName("firstName")]
        public string? FirstName { get; init; }

        [JsonPropertyName("lastName")]
        public string? LastName { get; init; }

        [JsonPropertyName("enabled")]
        public bool Enabled { get; init; }

        [JsonPropertyName("createdTimestamp")]
        public long CreatedTimestamp { get; init; }

        [JsonPropertyName("attributes")]
        public Dictionary<string, string[]>? Attributes { get; init; }
    }

    private sealed class KeycloakRoleRepresentation
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;
    }
}
