using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BuildingBlocks.Application.Security;
using BuildingBlocks.Domain.Results;
using BuildingBlocks.Infrastructure.Security;
using ExpenseService.Domain.Repositories;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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

    public async Task<Result<IdentityTokenResponse>> LoginAsync(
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

            return new IdentityTokenResponse(
                payload.AccessToken,
                payload.RefreshToken,
                payload.ExpiresIn,
                payload.TokenType ?? "Bearer");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Unable to reach Keycloak token endpoint at {TokenUrl}", tokenUrl);
            return Error.Failure("identity_provider_unavailable", "Kimlik doğrulama servisine (Keycloak) şu anda erişilemiyor.");
        }
    }

    public async Task<Result> CreateUserAsync(
        Guid userId,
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
        var username = BuildUsername(tenantCode, email);
        var (firstName, lastName) = SplitFullName(fullName);

        var usersEndpoint = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users";
        var createPayload = new
        {
            username,
            email = email.Trim().ToLowerInvariant(),
            emailVerified = true,
            enabled = true,
            firstName,
            lastName,
            attributes = new Dictionary<string, string[]>
            {
                ["tenant_id"] = [tenantId.ToString()],
                ["tenant_code"] = [tenantCode.Trim().ToUpperInvariant()],
                ["user_id"] = [userId.ToString()]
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
                return Error.Conflict($"'{email}' kullanıcısı Keycloak üzerinde zaten kayıtlı.", "keycloak_user_exists");
            }

            if (!createResponse.IsSuccessStatusCode)
            {
                var body = await createResponse.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak CreateUser failed ({StatusCode}): {Body}", createResponse.StatusCode, body);
                return Error.Failure("keycloak_create_user_failed", "Kullanıcı Keycloak üzerinde oluşturulamadı.");
            }

            var kcUserId = ExtractUserIdFromLocation(createResponse.Headers.Location)
                           ?? await FindKeycloakUserIdAsync(username, adminToken, cancellationToken);

            if (string.IsNullOrWhiteSpace(kcUserId))
            {
                return Error.Failure("keycloak_user_not_found", "Keycloak üzerinde oluşturulan kullanıcı kimliği çözümlenemedi.");
            }

            return await AssignRolesCoreAsync(kcUserId, roles, adminToken, removeUnlistedStaticRoles: false, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Keycloak Admin API unavailable during CreateUserAsync");
            return Error.Failure("identity_provider_unavailable", "Keycloak Admin API'ye erişilemiyor.");
        }
    }

    public async Task<Result> ReplaceUserRolesAsync(
        string tenantCode,
        string email,
        IReadOnlyCollection<string> roles,
        CancellationToken cancellationToken = default)
    {
        var adminTokenResult = await GetServiceAccountTokenAsync(cancellationToken);
        if (adminTokenResult.IsFailure)
            return adminTokenResult.Error;

        var adminToken = adminTokenResult.Value;
        var username = BuildUsername(tenantCode, email);

        try
        {
            var kcUserId = await FindKeycloakUserIdAsync(username, adminToken, cancellationToken);
            if (string.IsNullOrWhiteSpace(kcUserId))
            {
                return Error.NotFound("KeycloakUser", username);
            }

            return await AssignRolesCoreAsync(kcUserId, roles, adminToken, removeUnlistedStaticRoles: true, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Keycloak Admin API unavailable during ReplaceUserRolesAsync");
            return Error.Failure("identity_provider_unavailable", "Keycloak Admin API'ye erişilemiyor.");
        }
    }

    public async Task<Result> DisableUserAsync(
        string tenantCode,
        string email,
        CancellationToken cancellationToken = default)
    {
        var adminTokenResult = await GetServiceAccountTokenAsync(cancellationToken);
        if (adminTokenResult.IsFailure)
            return adminTokenResult.Error;

        var adminToken = adminTokenResult.Value;
        var username = BuildUsername(tenantCode, email);

        try
        {
            var kcUserId = await FindKeycloakUserIdAsync(username, adminToken, cancellationToken);
            if (string.IsNullOrWhiteSpace(kcUserId))
            {
                logger.LogWarning("Keycloak user {Username} not found during DisableUserAsync; continuing local soft-delete.", username);
                return Result.Success();
            }

            var userUrl = $"{_settings.AdminBaseUrl.TrimEnd('/')}/admin/realms/{_settings.Realm}/users/{kcUserId}";
            using var request = CreateAuthorizedRequest(HttpMethod.Put, userUrl, adminToken);
            request.Content = JsonContent.Create(new { enabled = false }, options: JsonOptions);

            using var response = await httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                logger.LogError("Keycloak DisableUser failed ({StatusCode}): {Body}", response.StatusCode, body);
                return Error.Failure("keycloak_disable_user_failed", "Kullanıcı Keycloak üzerinde pasife alınamadı.");
            }

            return Result.Success();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogError(ex, "Unable to reach Keycloak token endpoint for service account");
            return Error.Failure("identity_provider_unavailable", "Keycloak servisine erişilemiyor.");
        }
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
    }

    private sealed class KeycloakRoleRepresentation
    {
        [JsonPropertyName("id")]
        public string Id { get; init; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; init; } = string.Empty;
    }
}
