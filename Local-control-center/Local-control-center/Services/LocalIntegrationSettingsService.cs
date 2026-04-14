using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace LaserControl.Services
{
    public sealed class LocalIntegrationSettingsService
    {
        private const string AimsSection = "AimsApi";
        private const string WooSection = "WooApi";

        private readonly Initializer _initializer;
        private readonly IOptionsMonitor<AimsApiOptions> _aimsDefaults;
        private readonly IOptionsMonitor<WooApiOptions> _wooDefaults;

        public LocalIntegrationSettingsService(
            Initializer initializer,
            IOptionsMonitor<AimsApiOptions> aimsDefaults,
            IOptionsMonitor<WooApiOptions> wooDefaults)
        {
            _initializer = initializer;
            _aimsDefaults = aimsDefaults;
            _wooDefaults = wooDefaults;
        }

        public async Task<AimsApiOptions> GetAimsOptionsAsync(CancellationToken cancellationToken = default)
        {
            var stored = await ReadSectionAsync<AimsApiOptions>(AimsSection, cancellationToken);
            return MergeAimsOptions(stored, _aimsDefaults.CurrentValue);
        }

        public async Task SaveAimsOptionsAsync(AimsApiOptions options, CancellationToken cancellationToken = default)
        {
            await SaveSectionAsync(AimsSection, Normalize(options), cancellationToken);
        }

        public async Task<WooApiOptions> GetWooOptionsAsync(CancellationToken cancellationToken = default)
        {
            var stored = await ReadSectionAsync<WooApiOptions>(WooSection, cancellationToken);
            return MergeWooOptions(stored, _wooDefaults.CurrentValue);
        }

        public async Task SaveWooOptionsAsync(WooApiOptions options, CancellationToken cancellationToken = default)
        {
            await SaveSectionAsync(WooSection, Normalize(options), cancellationToken);
        }

        public async Task<LocalIntegrationSettingsSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            return new LocalIntegrationSettingsSnapshot
            {
                Aims = await GetAimsOptionsAsync(cancellationToken),
                Woo = await GetWooOptionsAsync(cancellationToken)
            };
        }

        private async Task<T?> ReadSectionAsync<T>(string section, CancellationToken cancellationToken)
        {
            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT JsonValue
FROM LocalIntegrationSettings
WHERE Section = @section
LIMIT 1;";
            command.Parameters.AddWithValue("@section", section);

            var value = await command.ExecuteScalarAsync(cancellationToken);
            if (value == null || value == DBNull.Value)
            {
                return default;
            }

            try
            {
                return JsonSerializer.Deserialize<T>(Convert.ToString(value)!);
            }
            catch
            {
                return default;
            }
        }

        private async Task SaveSectionAsync<T>(string section, T options, CancellationToken cancellationToken)
        {
            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            await using var command = connection.CreateCommand();
            command.CommandText = @"
INSERT INTO LocalIntegrationSettings (Section, JsonValue, UpdatedAtUtc)
VALUES (@section, @jsonValue, @updatedAtUtc)
ON CONFLICT(Section) DO UPDATE SET
    JsonValue = excluded.JsonValue,
    UpdatedAtUtc = excluded.UpdatedAtUtc;";
            command.Parameters.AddWithValue("@section", section);
            command.Parameters.AddWithValue("@jsonValue", JsonSerializer.Serialize(options));
            command.Parameters.AddWithValue("@updatedAtUtc", DateTimeOffset.UtcNow.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private static AimsApiOptions MergeAimsOptions(AimsApiOptions? stored, AimsApiOptions defaults)
        {
            defaults ??= new AimsApiOptions();
            if (stored == null)
            {
                return new AimsApiOptions
                {
                    BaseUrl = defaults.BaseUrl,
                    Token = defaults.Token,
                    RolesUrl = defaults.RolesUrl,
                    AccountsUrl = defaults.AccountsUrl,
                    RoleAccountsUrl = defaults.RoleAccountsUrl,
                    LocationIds = defaults.LocationIds,
                    LookbackHours = defaults.LookbackHours,
                    EnableLaserBatchIngress = defaults.EnableLaserBatchIngress
                };
            }

            return new AimsApiOptions
            {
                BaseUrl = Choose(stored.BaseUrl, defaults.BaseUrl),
                Token = Choose(stored.Token, defaults.Token),
                RolesUrl = Choose(stored.RolesUrl, defaults.RolesUrl),
                AccountsUrl = Choose(stored.AccountsUrl, defaults.AccountsUrl),
                RoleAccountsUrl = Choose(stored.RoleAccountsUrl, defaults.RoleAccountsUrl),
                LocationIds = Choose(stored.LocationIds, defaults.LocationIds),
                LookbackHours = stored.LookbackHours > 0 ? stored.LookbackHours : defaults.LookbackHours,
                EnableLaserBatchIngress = stored.EnableLaserBatchIngress || defaults.EnableLaserBatchIngress
            };
        }

        private static WooApiOptions MergeWooOptions(WooApiOptions? stored, WooApiOptions defaults)
        {
            defaults ??= new WooApiOptions();
            if (stored == null)
            {
                return new WooApiOptions
                {
                    BaseUrl = defaults.BaseUrl,
                    Key = defaults.Key,
                    Secret = defaults.Secret
                };
            }

            return new WooApiOptions
            {
                BaseUrl = Choose(stored.BaseUrl, defaults.BaseUrl),
                Key = Choose(stored.Key, defaults.Key),
                Secret = Choose(stored.Secret, defaults.Secret)
            };
        }

        private static AimsApiOptions Normalize(AimsApiOptions options)
        {
            return new AimsApiOptions
            {
                BaseUrl = options.BaseUrl?.Trim() ?? string.Empty,
                Token = options.Token?.Trim() ?? string.Empty,
                RolesUrl = NullIfWhiteSpace(options.RolesUrl),
                AccountsUrl = NullIfWhiteSpace(options.AccountsUrl),
                RoleAccountsUrl = NullIfWhiteSpace(options.RoleAccountsUrl),
                LocationIds = NullIfWhiteSpace(options.LocationIds),
                LookbackHours = Math.Max(1, options.LookbackHours),
                EnableLaserBatchIngress = options.EnableLaserBatchIngress
            };
        }

        private static WooApiOptions Normalize(WooApiOptions options)
        {
            return new WooApiOptions
            {
                BaseUrl = options.BaseUrl?.Trim() ?? string.Empty,
                Key = NullIfWhiteSpace(options.Key),
                Secret = NullIfWhiteSpace(options.Secret)
            };
        }

        private static string Choose(string? primary, string? fallback)
        {
            return !string.IsNullOrWhiteSpace(primary)
                ? primary.Trim()
                : fallback?.Trim() ?? string.Empty;
        }

        private static string? NullIfWhiteSpace(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }

    public sealed class LocalIntegrationSettingsSnapshot
    {
        public AimsApiOptions Aims { get; set; } = new();
        public WooApiOptions Woo { get; set; } = new();
    }
}
