using System.Net.Http;
using System.Text.Json;
using LaserControl.Security;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class AimsAccountRegistryService
    {
        private const string SetupAdminAccountKey = "setup-admin";

        private readonly Initializer _initializer;
        private readonly HttpClient _httpClient;
        private readonly LocalIntegrationSettingsService _settingsService;
        private readonly AimsRoleRegistryService _roleRegistryService;

        public AimsAccountRegistryService(
            Initializer initializer,
            HttpClient httpClient,
            LocalIntegrationSettingsService settingsService,
            AimsRoleRegistryService roleRegistryService)
        {
            _initializer = initializer;
            _httpClient = httpClient;
            _settingsService = settingsService;
            _roleRegistryService = roleRegistryService;
        }

        public async Task SyncAccountsAsync(CancellationToken cancellationToken = default)
        {
            var accounts = await TryFetchRemoteAccountsAsync(cancellationToken) ?? new List<LocalAimsAccount>();
            accounts = MergeSetupAdminAccount(accounts);
            await UpsertAccountsAsync(accounts, cancellationToken);
        }

        public async Task<IReadOnlyList<LocalAimsAccount>> GetAccountsAsync(CancellationToken cancellationToken = default)
        {
            var accounts = new List<LocalAimsAccount>();

            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT AccountKey, DisplayName, UserName, Email, PrimaryRoleSlug, RolesJson, Source, SyncedAtUtc, RemoteUserId, IsSetupAccount
FROM LocalAuthAccounts
ORDER BY IsSetupAccount DESC, DisplayName, UserName, Email";

            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                accounts.Add(new LocalAimsAccount
                {
                    AccountKey = reader.GetString(0),
                    DisplayName = reader.GetString(1),
                    UserName = reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Email = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    PrimaryRoleSlug = reader.GetString(4),
                    Roles = ParseRoles(reader.IsDBNull(5) ? "[]" : reader.GetString(5)),
                    Source = reader.IsDBNull(6) ? "local" : reader.GetString(6),
                    SyncedAtUtc = reader.IsDBNull(7) ? null : DateTimeOffset.Parse(reader.GetString(7)),
                    RemoteUserId = reader.IsDBNull(8) ? null : reader.GetInt32(8),
                    IsSetupAccount = !reader.IsDBNull(9) && reader.GetInt32(9) != 0
                });
            }

            if (accounts.Count == 0)
            {
                accounts.AddRange(MergeSetupAdminAccount(Array.Empty<LocalAimsAccount>()));
                await UpsertAccountsAsync(accounts, cancellationToken);
            }

            return accounts;
        }

        public async Task<LocalAimsAccount> ResolveAccountAsync(string? accountKey, CancellationToken cancellationToken = default)
        {
            var accounts = await GetAccountsAsync(cancellationToken);
            var resolved = accounts.FirstOrDefault(account => string.Equals(account.AccountKey, accountKey, StringComparison.OrdinalIgnoreCase));
            return resolved
                ?? accounts.FirstOrDefault(account => account.IsSetupAccount)
                ?? CreateSetupAdminAccount();
        }

        private async Task UpsertAccountsAsync(IEnumerable<LocalAimsAccount> accounts, CancellationToken cancellationToken)
        {
            var syncedAt = DateTimeOffset.UtcNow.ToString("O");

            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            foreach (var account in accounts)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = @"
INSERT INTO LocalAuthAccounts (AccountKey, DisplayName, UserName, Email, PrimaryRoleSlug, RolesJson, Source, SyncedAtUtc, RemoteUserId, IsSetupAccount)
VALUES (@accountKey, @displayName, @userName, @email, @primaryRoleSlug, @rolesJson, @source, @syncedAtUtc, @remoteUserId, @isSetupAccount)
ON CONFLICT(AccountKey) DO UPDATE SET
    DisplayName = excluded.DisplayName,
    UserName = excluded.UserName,
    Email = excluded.Email,
    PrimaryRoleSlug = excluded.PrimaryRoleSlug,
    RolesJson = excluded.RolesJson,
    Source = excluded.Source,
    SyncedAtUtc = excluded.SyncedAtUtc,
    RemoteUserId = excluded.RemoteUserId,
    IsSetupAccount = excluded.IsSetupAccount;";
                command.Parameters.AddWithValue("@accountKey", account.AccountKey);
                command.Parameters.AddWithValue("@displayName", account.DisplayName);
                command.Parameters.AddWithValue("@userName", account.UserName);
                command.Parameters.AddWithValue("@email", account.Email);
                command.Parameters.AddWithValue("@primaryRoleSlug", account.PrimaryRoleSlug);
                command.Parameters.AddWithValue("@rolesJson", JsonSerializer.Serialize(account.Roles));
                command.Parameters.AddWithValue("@source", account.Source);
                command.Parameters.AddWithValue("@syncedAtUtc", syncedAt);
                command.Parameters.AddWithValue("@remoteUserId", account.RemoteUserId.HasValue ? account.RemoteUserId.Value : DBNull.Value);
                command.Parameters.AddWithValue("@isSetupAccount", account.IsSetupAccount ? 1 : 0);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        private async Task<List<LocalAimsAccount>?> TryFetchRemoteAccountsAsync(CancellationToken cancellationToken)
        {
            var options = await _settingsService.GetAimsOptionsAsync(cancellationToken);
            var roles = await _roleRegistryService.GetRolesAsync(cancellationToken);
            var roleSlugs = roles
                .Where(role => !string.Equals(role.RoleSlug, AimsRbac.RoleAdminUser, StringComparison.OrdinalIgnoreCase))
                .Select(role => role.RoleSlug.Trim())
                .Where(static roleSlug => !string.IsNullOrWhiteSpace(roleSlug))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (roleSlugs.Count == 0)
            {
                return null;
            }

            var urls = GetCandidateUrls(options, roleSlugs);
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
                    var accounts = ParseRemoteAccounts(json);
                    if (accounts.Count > 0)
                    {
                        return accounts;
                    }
                }
                catch
                {
                }
            }

            return null;
        }

        private static List<string> GetCandidateUrls(AimsApiOptions options, IReadOnlyCollection<string> roleSlugs)
        {
            var urls = new List<string>();
            var encodedRoles = Uri.EscapeDataString(string.Join(",", roleSlugs));

            if (!string.IsNullOrWhiteSpace(options.RoleAccountsUrl))
            {
                urls.Add(AppendRolesQuery(options.RoleAccountsUrl.Trim(), encodedRoles));
            }

            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                var baseUrl = options.BaseUrl.TrimEnd('/');
                urls.Add(baseUrl + "/wp-json/aims/v1/integrations/role-accounts?roles=" + encodedRoles);
                urls.Add(baseUrl + "/aims/v1/integrations/role-accounts?roles=" + encodedRoles);
            }

            return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string AppendRolesQuery(string url, string encodedRoles)
        {
            return url.Contains('?', StringComparison.Ordinal)
                ? url + "&roles=" + encodedRoles
                : url + "?roles=" + encodedRoles;
        }

        private static List<LocalAimsAccount> ParseRemoteAccounts(string json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            if (root.TryGetProperty("accounts", out var accountsNode) && accountsNode.ValueKind == JsonValueKind.Array)
            {
                return ParseAccountArray(accountsNode, "aims_accounts");
            }

            if (root.TryGetProperty("account", out var accountNode) && accountNode.ValueKind == JsonValueKind.Object)
            {
                var account = ParseAccountElement(accountNode, "aims_account");
                return account == null ? new List<LocalAimsAccount>() : new List<LocalAimsAccount> { account };
            }

            if (root.ValueKind == JsonValueKind.Array)
            {
                return ParseAccountArray(root, "aims_accounts");
            }

            return new List<LocalAimsAccount>();
        }

        private static List<LocalAimsAccount> ParseAccountArray(JsonElement array, string source)
        {
            var accounts = new List<LocalAimsAccount>();
            foreach (var item in array.EnumerateArray())
            {
                var account = ParseAccountElement(item, source);
                if (account != null)
                {
                    accounts.Add(account);
                }
            }

            return accounts
                .GroupBy(account => account.AccountKey, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .OrderByDescending(account => account.IsSetupAccount)
                .ThenBy(account => account.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(account => account.UserName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static LocalAimsAccount? ParseAccountElement(JsonElement element, string source)
        {
            var roles = ReadStringArray(element, "roles");
            var primaryRoleSlug = roles.FirstOrDefault()
                ?? GetString(element, "primary_role_slug")
                ?? string.Empty;
            var accountKey = GetString(element, "local_key")
                ?? GetString(element, "account_key")
                ?? GetString(element, "username")
                ?? GetString(element, "email");

            if (string.IsNullOrWhiteSpace(accountKey) || string.IsNullOrWhiteSpace(primaryRoleSlug))
            {
                return null;
            }

            var displayName = GetString(element, "display_name")
                ?? GetString(element, "username")
                ?? accountKey;

            return new LocalAimsAccount
            {
                AccountKey = accountKey.Trim(),
                DisplayName = displayName.Trim(),
                UserName = GetString(element, "username")?.Trim() ?? string.Empty,
                Email = GetString(element, "email")?.Trim() ?? string.Empty,
                PrimaryRoleSlug = primaryRoleSlug.Trim(),
                Roles = roles.Count == 0 ? new List<string> { primaryRoleSlug.Trim() } : roles,
                Source = source,
                SyncedAtUtc = DateTimeOffset.UtcNow,
                RemoteUserId = GetInt(element, "user_id"),
                IsSetupAccount = false
            };
        }

        private static List<LocalAimsAccount> MergeSetupAdminAccount(IEnumerable<LocalAimsAccount> accounts)
        {
            var merged = accounts
                .GroupBy(account => account.AccountKey, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .ToList();

            if (merged.Any(account => account.IsSetupAccount || string.Equals(account.AccountKey, SetupAdminAccountKey, StringComparison.OrdinalIgnoreCase)))
            {
                return merged
                    .OrderByDescending(account => account.IsSetupAccount)
                    .ThenBy(account => account.DisplayName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            merged.Insert(0, CreateSetupAdminAccount());
            return merged;
        }

        private static LocalAimsAccount CreateSetupAdminAccount()
        {
            return new LocalAimsAccount
            {
                AccountKey = SetupAdminAccountKey,
                DisplayName = "Setup Admin",
                UserName = "admin",
                Email = string.Empty,
                PrimaryRoleSlug = AimsRbac.RoleAdminUser,
                Roles = new List<string> { AimsRbac.RoleAdminUser },
                Source = "local_setup",
                SyncedAtUtc = DateTimeOffset.UtcNow,
                RemoteUserId = null,
                IsSetupAccount = true
            };
        }

        private static List<string> ParseRoles(string json)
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

        private static List<string> ReadStringArray(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Array)
            {
                return new List<string>();
            }

            return value.EnumerateArray()
                .Where(static item => item.ValueKind == JsonValueKind.String)
                .Select(static item => item.GetString() ?? string.Empty)
                .Where(static item => !string.IsNullOrWhiteSpace(item))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static string? GetString(JsonElement element, string propertyName)
        {
            return element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }

        private static int? GetInt(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetInt32(out var number) => number,
                JsonValueKind.String when int.TryParse(value.GetString(), out var number) => number,
                _ => null
            };
        }
    }

    public sealed class LocalAimsAccount
    {
        public string AccountKey { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public string UserName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string PrimaryRoleSlug { get; set; } = string.Empty;
        public List<string> Roles { get; set; } = new();
        public string Source { get; set; } = string.Empty;
        public DateTimeOffset? SyncedAtUtc { get; set; }
        public int? RemoteUserId { get; set; }
        public bool IsSetupAccount { get; set; }

        public string DropdownLabel
        {
            get
            {
                var suffix = !string.IsNullOrWhiteSpace(Email)
                    ? Email
                    : !string.IsNullOrWhiteSpace(UserName)
                        ? UserName
                        : PrimaryRoleSlug;

                return IsSetupAccount
                    ? $"{DisplayName} (local setup)"
                    : $"{DisplayName} ({suffix})";
            }
        }
    }
}
