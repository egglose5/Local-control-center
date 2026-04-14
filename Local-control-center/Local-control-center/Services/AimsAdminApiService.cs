using System.Net.Http;
using System.Text;
using System.Text.Json;
using LaserControl.Models;

namespace LaserControl.Services
{
    public sealed class AimsAdminApiService
    {
        private readonly HttpClient _httpClient;
        private readonly LocalIntegrationSettingsService _settingsService;
        private readonly AimsRoleRegistryService _roleRegistryService;
        private readonly AimsAccountRegistryService _accountRegistryService;

        public AimsAdminApiService(
            HttpClient httpClient,
            LocalIntegrationSettingsService settingsService,
            AimsRoleRegistryService roleRegistryService,
            AimsAccountRegistryService accountRegistryService)
        {
            _httpClient = httpClient;
            _settingsService = settingsService;
            _roleRegistryService = roleRegistryService;
            _accountRegistryService = accountRegistryService;
        }

        public Task<ApiWorkbenchResult> GetRolesCatalogAsync(CancellationToken cancellationToken = default)
        {
            return SendAsync(HttpMethod.Get, BuildRolesUrl, null, cancellationToken);
        }

        public async Task<ApiWorkbenchResult> GetRoleAccountsAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                var roles = await _roleRegistryService.GetRolesAsync(cancellationToken);
                var roleList = roles
                    .Select(role => role.RoleSlug)
                    .Where(role => !string.IsNullOrWhiteSpace(role))
                    .Where(role => !string.Equals(role, LaserControl.Security.AimsRbac.RoleAdminUser, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return await SendAsync(
                    HttpMethod.Get,
                    options => BuildRoleAccountsUrl(options, roleList),
                    null,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                return FailureResult(HttpMethod.Get.Method, string.Empty, ex.Message);
            }
        }

        public Task<ApiWorkbenchResult> GetUpdatesFeedAsync(string? since = null, int limit = 50, CancellationToken cancellationToken = default)
        {
            return SendAsync(
                HttpMethod.Get,
                options => BuildUpdatesUrl(options, since, limit),
                null,
                cancellationToken);
        }

        public Task<ApiWorkbenchResult> GetLaserBatchesAsync(int limit = 20, CancellationToken cancellationToken = default)
        {
            return SendAsync(
                HttpMethod.Get,
                options => BuildLaserBatchesUrl(options, limit),
                null,
                cancellationToken);
        }

        public Task<ApiWorkbenchResult> GetAccountSnapshotAsync(string lookup, CancellationToken cancellationToken = default)
        {
            return SendAsync(
                HttpMethod.Get,
                options => BuildAccountUrl(options, lookup),
                null,
                cancellationToken);
        }

        public Task<ApiWorkbenchResult> PostInventoryUpdatesAsync(JsonElement payload, CancellationToken cancellationToken = default)
        {
            return SendAsync(
                HttpMethod.Post,
                BuildInventoryUrl,
                payload,
                cancellationToken);
        }

        public Task<ApiWorkbenchResult> PostLaserBatchAsync(JsonElement payload, CancellationToken cancellationToken = default)
        {
            return SendAsync(
                HttpMethod.Post,
                options => BuildLaserBatchesUrl(options, null),
                payload,
                cancellationToken);
        }

        public async Task<WorkflowResult> SyncDirectoryAsync(CancellationToken cancellationToken = default)
        {
            try
            {
                await _roleRegistryService.SyncRolesAsync(cancellationToken);
                await _accountRegistryService.SyncAccountsAsync(cancellationToken);
                return WorkflowResult.Ok("AIMS roles and accounts were synced into the local registry.");
            }
            catch (Exception ex)
            {
                return WorkflowResult.Fail("AIMS directory sync failed: " + ex.Message);
            }
        }

        private async Task<ApiWorkbenchResult> SendAsync(
            HttpMethod method,
            Func<AimsApiOptions, string> urlFactory,
            JsonElement? payload,
            CancellationToken cancellationToken)
        {
            var options = await _settingsService.GetAimsOptionsAsync(cancellationToken);
            if (!options.IsConfigured)
            {
                return new ApiWorkbenchResult
                {
                    Success = false,
                    StatusCode = 0,
                    Method = method.Method,
                    Url = string.Empty,
                    ErrorMessage = "AIMS base URL and token must be configured first."
                };
            }

            var url = urlFactory(options);
            if (string.IsNullOrWhiteSpace(url))
            {
                return new ApiWorkbenchResult
                {
                    Success = false,
                    StatusCode = 0,
                    Method = method.Method,
                    Url = string.Empty,
                    ErrorMessage = "The target URL could not be resolved from the current settings."
                };
            }

            try
            {
                using var request = new HttpRequestMessage(method, url);
                request.Headers.Add("X-Ames-Token", options.Token);
                request.Headers.Accept.ParseAdd("application/json");

                if (payload.HasValue)
                {
                    request.Content = new StringContent(payload.Value.GetRawText(), Encoding.UTF8, "application/json");
                }

                using var response = await _httpClient.SendAsync(request, cancellationToken);
                var body = await response.Content.ReadAsStringAsync(cancellationToken);

                return new ApiWorkbenchResult
                {
                    Success = response.IsSuccessStatusCode,
                    StatusCode = (int)response.StatusCode,
                    Method = method.Method,
                    Url = url,
                    Body = PrettyPrintJson(body),
                    ErrorMessage = response.IsSuccessStatusCode ? null : response.ReasonPhrase
                };
            }
            catch (Exception ex)
            {
                return FailureResult(method.Method, url, ex.Message);
            }
        }

        private static ApiWorkbenchResult FailureResult(string method, string url, string message)
        {
            return new ApiWorkbenchResult
            {
                Success = false,
                StatusCode = 0,
                Method = method,
                Url = url,
                ErrorMessage = message
            };
        }

        private static string BuildRolesUrl(AimsApiOptions options)
        {
            if (!string.IsNullOrWhiteSpace(options.RolesUrl))
            {
                return options.RolesUrl.Trim();
            }

            return options.BaseUrl.TrimEnd('/') + "/wp-json/aims/v1/integrations/roles";
        }

        private static string BuildAccountUrl(AimsApiOptions options, string lookup)
        {
            if (string.IsNullOrWhiteSpace(lookup))
            {
                return string.Empty;
            }

            var baseUrl = !string.IsNullOrWhiteSpace(options.AccountsUrl)
                ? options.AccountsUrl.Trim()
                : options.BaseUrl.TrimEnd('/') + "/wp-json/aims/v1/integrations/accounts";

            var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            return baseUrl + separator + "username=" + Uri.EscapeDataString(lookup.Trim());
        }

        private static string BuildRoleAccountsUrl(AimsApiOptions options, IReadOnlyCollection<string> roles)
        {
            if (roles.Count == 0)
            {
                return string.Empty;
            }

            var baseUrl = !string.IsNullOrWhiteSpace(options.RoleAccountsUrl)
                ? options.RoleAccountsUrl.Trim()
                : options.BaseUrl.TrimEnd('/') + "/wp-json/aims/v1/integrations/role-accounts";

            var separator = baseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
            return baseUrl + separator + "roles=" + Uri.EscapeDataString(string.Join(",", roles));
        }

        private static string BuildUpdatesUrl(AimsApiOptions options, string? since, int limit)
        {
            var url = options.BaseUrl.TrimEnd('/') + "/wp-json/aims/v1/integrations/updates?limit=" + Math.Clamp(limit, 1, 500);
            if (!string.IsNullOrWhiteSpace(since))
            {
                url += "&since=" + Uri.EscapeDataString(since.Trim());
            }

            return url;
        }

        private static string BuildInventoryUrl(AimsApiOptions options)
        {
            return options.BaseUrl.TrimEnd('/') + "/wp-json/aims/v1/integrations/inventory";
        }

        private static string BuildLaserBatchesUrl(AimsApiOptions options, int? limit)
        {
            var url = options.BaseUrl.TrimEnd('/') + "/internal/laser/batches";
            if (limit.HasValue)
            {
                url += "?limit=" + Math.Clamp(limit.Value, 1, 100);
            }

            return url;
        }

        private static string PrettyPrintJson(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return string.Empty;
            }

            try
            {
                using var document = JsonDocument.Parse(body);
                return JsonSerializer.Serialize(document.RootElement, new JsonSerializerOptions { WriteIndented = true });
            }
            catch
            {
                return body;
            }
        }
    }

    public sealed class ApiWorkbenchResult
    {
        public bool Success { get; set; }
        public int StatusCode { get; set; }
        public string Method { get; set; } = string.Empty;
        public string Url { get; set; } = string.Empty;
        public string Body { get; set; } = string.Empty;
        public string? ErrorMessage { get; set; }
    }
}
