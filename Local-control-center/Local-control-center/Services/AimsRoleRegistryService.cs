using System.Net.Http.Json;
using System.Text.Json;
using LaserControl.Security;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class AimsRoleRegistryService
    {
        private readonly Initializer _initializer;
        private readonly HttpClient _httpClient;
        private readonly LocalIntegrationSettingsService _settingsService;

        public AimsRoleRegistryService(
            Initializer initializer,
            HttpClient httpClient,
            LocalIntegrationSettingsService settingsService)
        {
            _initializer = initializer;
            _httpClient = httpClient;
            _settingsService = settingsService;
        }

        public async Task SyncRolesAsync(CancellationToken cancellationToken = default)
        {
            var roles = await TryFetchRemoteRolesAsync(cancellationToken) ?? GetBuiltinRoles("builtin_fallback");
            roles = MergeBuiltinAdminRole(roles);
            await UpsertRolesAsync(roles, cancellationToken);
        }

        public async Task<IReadOnlyList<LocalAimsRole>> GetRolesAsync(CancellationToken cancellationToken = default)
        {
            var roles = new List<LocalAimsRole>();

            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT RoleSlug, RoleName, CapabilitiesJson, Source, SyncedAtUtc
FROM LocalAuthRoles
ORDER BY RoleName";

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                roles.Add(new LocalAimsRole
                {
                    RoleSlug = reader.GetString(0),
                    RoleName = reader.GetString(1),
                    Capabilities = ParseCapabilities(reader.IsDBNull(2) ? "[]" : reader.GetString(2)),
                    Source = reader.IsDBNull(3) ? "local" : reader.GetString(3),
                    SyncedAtUtc = reader.IsDBNull(4) ? null : DateTimeOffset.Parse(reader.GetString(4))
                });
            }

            if (roles.Count == 0)
            {
                roles.AddRange(GetBuiltinRoles("builtin_seed"));
                await UpsertRolesAsync(roles, cancellationToken);
            }

            return roles;
        }

        public async Task<LocalAimsRole> ResolveRoleAsync(string? roleSlug, CancellationToken cancellationToken = default)
        {
            var roles = await GetRolesAsync(cancellationToken);
            var resolved = roles.FirstOrDefault(role => string.Equals(role.RoleSlug, roleSlug, StringComparison.OrdinalIgnoreCase));
            return resolved ?? roles.FirstOrDefault(role => string.Equals(role.RoleSlug, AimsRbac.RoleManagerUser, StringComparison.OrdinalIgnoreCase))
                ?? GetBuiltinRoles("builtin_fallback").First(role => role.RoleSlug == AimsRbac.RoleManagerUser);
        }

        private async Task UpsertRolesAsync(IEnumerable<LocalAimsRole> roles, CancellationToken cancellationToken)
        {
            var syncedAt = DateTimeOffset.UtcNow.ToString("O");

            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            foreach (var role in roles)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = @"
INSERT INTO LocalAuthRoles (RoleSlug, RoleName, CapabilitiesJson, Source, SyncedAtUtc)
VALUES (@roleSlug, @roleName, @capabilitiesJson, @source, @syncedAtUtc)
ON CONFLICT(RoleSlug) DO UPDATE SET
    RoleName = excluded.RoleName,
    CapabilitiesJson = excluded.CapabilitiesJson,
    Source = excluded.Source,
    SyncedAtUtc = excluded.SyncedAtUtc;";
                command.Parameters.AddWithValue("@roleSlug", role.RoleSlug);
                command.Parameters.AddWithValue("@roleName", role.RoleName);
                command.Parameters.AddWithValue("@capabilitiesJson", JsonSerializer.Serialize(role.Capabilities));
                command.Parameters.AddWithValue("@source", role.Source);
                command.Parameters.AddWithValue("@syncedAtUtc", syncedAt);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        private async Task<List<LocalAimsRole>?> TryFetchRemoteRolesAsync(CancellationToken cancellationToken)
        {
            var options = await _settingsService.GetAimsOptionsAsync(cancellationToken);
            var urls = GetCandidateUrls(options);
            if (urls.Count == 0)
            {
                return null;
            }

            foreach (var url in urls)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    if (!string.IsNullOrWhiteSpace(options.Token))
                    {
                        request.Headers.Add("X-Ames-Token", options.Token);
                    }

                    using var response = await _httpClient.SendAsync(request, cancellationToken);
                    if (!response.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    var json = await response.Content.ReadAsStringAsync(cancellationToken);
                    var roles = ParseRemoteRoles(json);
                    if (roles.Count > 0)
                    {
                        return roles;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static List<string> GetCandidateUrls(AimsApiOptions options)
        {
            var urls = new List<string>();

            if (!string.IsNullOrWhiteSpace(options.RolesUrl))
            {
                urls.Add(options.RolesUrl.Trim());
            }

            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                var baseUrl = options.BaseUrl.TrimEnd('/');
                urls.Add(baseUrl + "/wp-json/aims/v1/integrations/roles");
                urls.Add(baseUrl + "/aims/v1/integrations/roles");
                urls.Add(baseUrl + "/internal/rbac/roles");
                urls.Add(baseUrl + "/internal/roles");
                urls.Add(baseUrl + "/rbac/roles");
            }

            return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<LocalAimsRole> ParseRemoteRoles(string json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.ValueKind == JsonValueKind.Array)
            {
                return ParseRoleArray(root, "aims_api");
            }

            if (root.TryGetProperty("roles", out var rolesNode) && rolesNode.ValueKind == JsonValueKind.Array)
            {
                return ParseRoleArray(rolesNode, "aims_api");
            }

            if (root.TryGetProperty("templates", out var templatesArrayNode) && templatesArrayNode.ValueKind == JsonValueKind.Array)
            {
                var roles = ParseRoleArray(templatesArrayNode, "aims_templates");
                if (root.TryGetProperty("runtime_roles", out var runtimeRolesNode) && runtimeRolesNode.ValueKind == JsonValueKind.Array)
                {
                    roles.AddRange(ParseRoleArray(runtimeRolesNode, "aims_runtime_roles"));
                }

                return roles;
            }

            if (root.TryGetProperty("custom_roles", out var customRolesNode) && customRolesNode.ValueKind == JsonValueKind.Object)
            {
                var roles = new List<LocalAimsRole>();
                if (root.TryGetProperty("templates", out var templatesNode) && templatesNode.ValueKind == JsonValueKind.Object)
                {
                    roles.AddRange(ParseRoleObjectMap(templatesNode, "aims_templates"));
                }

                roles.AddRange(ParseRoleObjectMap(customRolesNode, "aims_custom_roles"));
                return roles;
            }

            if (root.TryGetProperty("templates", out var templatesOnlyNode) && templatesOnlyNode.ValueKind == JsonValueKind.Object)
            {
                return ParseRoleObjectMap(templatesOnlyNode, "aims_templates");
            }

            return new List<LocalAimsRole>();
        }

        private static List<LocalAimsRole> ParseRoleArray(JsonElement array, string source)
        {
            var roles = new List<LocalAimsRole>();
            foreach (var item in array.EnumerateArray())
            {
                var role = ParseRoleElement(item, source);
                if (role != null)
                {
                    roles.Add(role);
                }
            }

            return roles;
        }

        private static List<LocalAimsRole> ParseRoleObjectMap(JsonElement objectMap, string source)
        {
            var roles = new List<LocalAimsRole>();
            foreach (var property in objectMap.EnumerateObject())
            {
                var role = ParseRoleElement(property.Value, source, property.Name);
                if (role != null)
                {
                    roles.Add(role);
                }
            }

            return roles;
        }

        private static LocalAimsRole? ParseRoleElement(JsonElement element, string source, string? fallbackRoleSlug = null)
        {
            var roleSlug = GetString(element, "role_slug") ?? fallbackRoleSlug;
            var roleName = GetString(element, "role_name") ?? roleSlug;
            if (string.IsNullOrWhiteSpace(roleSlug) || string.IsNullOrWhiteSpace(roleName))
            {
                return null;
            }

            var capabilities = new List<string>();
            if (element.TryGetProperty("capabilities", out var capabilitiesNode) && capabilitiesNode.ValueKind == JsonValueKind.Array)
            {
                capabilities.AddRange(capabilitiesNode.EnumerateArray()
                    .Where(static value => value.ValueKind == JsonValueKind.String)
                    .Select(static value => value.GetString() ?? string.Empty)
                    .Where(static value => !string.IsNullOrWhiteSpace(value)));
            }
            else if (element.TryGetProperty("caps", out var capsNode) && capsNode.ValueKind == JsonValueKind.Object)
            {
                capabilities.AddRange(capsNode.EnumerateObject()
                    .Where(static property => property.Value.ValueKind == JsonValueKind.True
                        || (property.Value.ValueKind == JsonValueKind.String && bool.TryParse(property.Value.GetString(), out var enabled) && enabled))
                    .Select(static property => property.Name));
            }

            return new LocalAimsRole
            {
                RoleSlug = roleSlug,
                RoleName = roleName,
                Capabilities = capabilities.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                Source = source,
                SyncedAtUtc = DateTimeOffset.UtcNow
            };
        }

        private static List<LocalAimsRole> GetBuiltinRoles(string source)
        {
            return AimsRbac.RoleDefinitions.Values
                .Select(role => new LocalAimsRole
                {
                    RoleSlug = role.RoleSlug,
                    RoleName = role.RoleName,
                    Capabilities = role.Capabilities.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                    Source = source,
                    SyncedAtUtc = DateTimeOffset.UtcNow
                })
                .ToList();
        }

        private static List<LocalAimsRole> MergeBuiltinAdminRole(IEnumerable<LocalAimsRole> roles)
        {
            var merged = roles
                .GroupBy(role => role.RoleSlug, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();

            if (merged.Any(role => string.Equals(role.RoleSlug, AimsRbac.RoleAdminUser, StringComparison.OrdinalIgnoreCase)))
            {
                return merged;
            }

            var adminRole = GetBuiltinRoles("builtin_admin")
                .First(role => string.Equals(role.RoleSlug, AimsRbac.RoleAdminUser, StringComparison.OrdinalIgnoreCase));
            merged.Insert(0, adminRole);
            return merged;
        }

        private static List<string> ParseCapabilities(string json)
        {
            try
            {
                return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            }
            catch
            {
                return new List<string>();
            }
        }

        private static string? GetString(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
    }

    public sealed class LocalAimsRole
    {
        public string RoleSlug { get; set; } = string.Empty;
        public string RoleName { get; set; } = string.Empty;
        public List<string> Capabilities { get; set; } = new();
        public string Source { get; set; } = string.Empty;
        public DateTimeOffset? SyncedAtUtc { get; set; }
    }
}
