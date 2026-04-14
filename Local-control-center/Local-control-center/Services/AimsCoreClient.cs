using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace LaserControl.Services
{
    public sealed class AimsCoreClient
    {
        private readonly HttpClient _http;
        private readonly LocalIntegrationSettingsService _settingsService;

        public AimsCoreClient(HttpClient http, LocalIntegrationSettingsService settingsService)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        }

        public async Task<AimsApiOptions> GetCurrentOptionsAsync(CancellationToken cancellationToken = default)
        {
            return await _settingsService.GetAimsOptionsAsync(cancellationToken);
        }

        public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default)
        {
            var options = await GetCurrentOptionsAsync(cancellationToken);
            return options.IsConfigured;
        }

        public async Task<AimsCoreHealthResult> GetHealthAsync(CancellationToken cancellationToken = default)
        {
            await EnsureConfiguredAsync(cancellationToken);

            var attempts = new[]
            {
                "/health",
                "/status"
            };

            HttpRequestException? lastException = null;

            foreach (var route in attempts)
            {
                try
                {
                    var json = await SendForStringAsync(HttpMethod.Get, route, null, cancellationToken);
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;

                    return new AimsCoreHealthResult
                    {
                        Service = GetString(root, "service") ?? "AIMS Core",
                        Status = GetString(root, "status") ?? "ok",
                        RawJson = json,
                        RouteCount = root.TryGetProperty("routes", out var routes) && routes.ValueKind == JsonValueKind.Array
                            ? routes.GetArrayLength()
                            : 0
                    };
                }
                catch (HttpRequestException ex)
                {
                    lastException = ex;
                }
            }

            throw lastException ?? new HttpRequestException("Unable to reach the configured AIMS core health endpoint.");
        }

        public async Task<AimsSalesPullResult> GetSalesWindowAsync(
            DateTimeOffset beginUtc,
            DateTimeOffset endUtc,
            string? locationIds = null,
            int limit = 100,
            CancellationToken cancellationToken = default)
        {
            await EnsureConfiguredAsync(cancellationToken);

            var route = await BuildSquarePullRouteAsync(beginUtc, endUtc, locationIds, limit, cancellationToken);
            var json = await SendForStringAsync(HttpMethod.Get, route, null, cancellationToken);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var resultNode = root.TryGetProperty("result", out var resultEl) ? resultEl : root;
            var records = ParseSalesRecords(resultNode);

            return new AimsSalesPullResult
            {
                RawJson = json,
                Records = records,
                PulledCount = GetInt(root, "pulled_count")
                              ?? GetInt(resultNode, "pulled_count")
                              ?? records.Count,
                Ok = GetBool(root, "ok") ?? true
            };
        }

        public async Task<IReadOnlyList<AimsLaserBatchSummary>> GetLaserBatchesAsync(
            int limit = 20,
            CancellationToken cancellationToken = default)
        {
            await EnsureConfiguredAsync(cancellationToken);

            var route = $"/internal/laser/batches?limit={Math.Clamp(limit, 1, 100)}";
            var json = await SendForStringAsync(HttpMethod.Get, route, null, cancellationToken);

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("batches", out var batchesNode) || batchesNode.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<AimsLaserBatchSummary>();
            }

            var result = new List<AimsLaserBatchSummary>();
            foreach (var item in batchesNode.EnumerateArray())
            {
                result.Add(new AimsLaserBatchSummary
                {
                    BatchId = GetString(item, "batch_id") ?? string.Empty,
                    Status = GetString(item, "status") ?? "accepted",
                    Source = GetString(item, "source") ?? string.Empty,
                    MachineId = GetString(item, "machine_id"),
                    StitchJobId = GetInt(item, "stitch_job_id"),
                    EventId = GetInt(item, "event_id"),
                    LineCount = GetInt(item, "line_count") ?? 0,
                    ReceivedAtUtc = ParseDateTime(GetString(item, "received_at")),
                    TargetPath = GetString(item, "target_path")
                });
            }

            return result;
        }

        public async Task<AimsLaserBatchPushResult> PushLaserBatchAsync(
            AimsLaserBatchPayload payload,
            CancellationToken cancellationToken = default)
        {
            await EnsureConfiguredAsync(cancellationToken);

            if (payload == null)
            {
                throw new ArgumentNullException(nameof(payload));
            }

            var requestPayload = new
            {
                batch_id = payload.BatchId,
                source = payload.Source,
                machine_id = payload.MachineId,
                stitch_job_id = payload.StitchJobId,
                event_id = payload.EventId,
                commands = payload.Commands
            };

            var json = await SendForStringAsync(HttpMethod.Post, "/internal/laser/batches", requestPayload, cancellationToken);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var batchNode = root.TryGetProperty("batch", out var batch) ? batch : root;

            return new AimsLaserBatchPushResult
            {
                Ok = GetBool(root, "ok") ?? true,
                BatchId = GetString(batchNode, "batch_id") ?? payload.BatchId,
                Status = GetString(batchNode, "status") ?? "accepted",
                Source = GetString(batchNode, "source") ?? payload.Source,
                MachineId = GetString(batchNode, "machine_id") ?? payload.MachineId,
                LineCount = GetInt(batchNode, "line_count") ?? payload.Commands.Count,
                ReceivedAtUtc = ParseDateTime(GetString(batchNode, "received_at")),
                TargetPath = GetString(batchNode, "target_path"),
                RawJson = json
            };
        }

        private async Task EnsureConfiguredAsync(CancellationToken cancellationToken)
        {
            if (!await IsConfiguredAsync(cancellationToken))
            {
                throw new InvalidOperationException("AIMS API base URL and token must be configured.");
            }
        }

        private async Task<string> BuildSquarePullRouteAsync(DateTimeOffset beginUtc, DateTimeOffset endUtc, string? locationIds, int limit, CancellationToken cancellationToken)
        {
            var currentOptions = await GetCurrentOptionsAsync(cancellationToken);
            var resolvedLocationIds = string.IsNullOrWhiteSpace(locationIds)
                ? currentOptions.LocationIds
                : locationIds;

            var query = new List<string>
            {
                $"begin_time={Uri.EscapeDataString(beginUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}",
                $"end_time={Uri.EscapeDataString(endUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}",
                $"limit={Math.Max(1, limit)}"
            };

            if (!string.IsNullOrWhiteSpace(resolvedLocationIds))
            {
                query.Add($"location_ids={Uri.EscapeDataString(resolvedLocationIds)}");
            }

            return "/internal/square/pull?" + string.Join("&", query);
        }

        private async Task<string> SendForStringAsync(HttpMethod method, string relativeUrl, object? payload, CancellationToken cancellationToken)
        {
            var options = await GetCurrentOptionsAsync(cancellationToken);
            var requestUrl = options.BaseUrl.TrimEnd('/') + relativeUrl;
            using var request = new HttpRequestMessage(method, requestUrl);
            request.Headers.Remove("X-Ames-Token");
            request.Headers.Add("X-Ames-Token", options.Token);

            if (payload != null)
            {
                request.Content = JsonContent.Create(payload);
            }

            using var response = await _http.SendAsync(request, cancellationToken);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            response.EnsureSuccessStatusCode();
            return json;
        }

        private static List<AimsSalesRecord> ParseSalesRecords(JsonElement resultNode)
        {
            var records = new List<AimsSalesRecord>();
            AddArrayRecords(resultNode, "orders", "order", records);
            AddArrayRecords(resultNode, "payments", "payment", records);
            AddArrayRecords(resultNode, "sales", "sale", records);
            AddArrayRecords(resultNode, "tenders", "tender", records);

            if (records.Count == 0 && resultNode.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in resultNode.EnumerateArray())
                {
                    records.Add(ToRecord(item, "result"));
                }
            }

            return records;
        }

        private static void AddArrayRecords(JsonElement node, string propertyName, string source, List<AimsSalesRecord> target)
        {
            if (!node.TryGetProperty(propertyName, out var collection) || collection.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in collection.EnumerateArray())
            {
                target.Add(ToRecord(item, source));
            }
        }

        private static AimsSalesRecord ToRecord(JsonElement item, string source)
        {
            var externalId = GetString(item, "id")
                             ?? GetString(item, "payment_id")
                             ?? GetString(item, "order_id")
                             ?? $"{source}-{Guid.NewGuid():N}";

            var grossAmount = GetMoneyAmount(item, "total_money")
                              ?? GetMoneyAmount(item, "amount_money")
                              ?? GetDecimal(item, "total")
                              ?? GetDecimal(item, "gross_total")
                              ?? GetDecimal(item, "amount");

            var currency = GetMoneyCurrency(item, "total_money")
                           ?? GetMoneyCurrency(item, "amount_money")
                           ?? GetString(item, "currency");

            return new AimsSalesRecord
            {
                ExternalId = externalId,
                OrderId = GetString(item, "order_id") ?? externalId,
                Source = source,
                OccurredAtUtc = ParseDateTime(
                    GetString(item, "closed_at")
                    ?? GetString(item, "created_at")
                    ?? GetString(item, "updated_at")
                    ?? GetString(item, "occurred_at")),
                GrossAmount = grossAmount,
                Currency = currency,
                Status = GetString(item, "state") ?? GetString(item, "status"),
                SkuSummary = ExtractSkuSummary(item),
                RawJson = item.GetRawText()
            };
        }

        private static string? ExtractSkuSummary(JsonElement item)
        {
            if (!item.TryGetProperty("line_items", out var lineItems) || lineItems.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var values = new List<string>();
            foreach (var line in lineItems.EnumerateArray())
            {
                var value = GetString(line, "sku")
                            ?? GetString(line, "catalog_object_id")
                            ?? GetString(line, "name");
                if (!string.IsNullOrWhiteSpace(value))
                {
                    values.Add(value.Trim());
                }
            }

            return values.Count == 0 ? null : string.Join(", ", values.Distinct(StringComparer.OrdinalIgnoreCase).Take(10));
        }

        private static DateTimeOffset? ParseDateTime(string? value)
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                ? parsed.ToUniversalTime()
                : null;
        }

        private static string? GetString(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop))
            {
                return null;
            }

            return prop.ValueKind switch
            {
                JsonValueKind.String => prop.GetString(),
                JsonValueKind.Number => prop.GetRawText(),
                JsonValueKind.True => bool.TrueString,
                JsonValueKind.False => bool.FalseString,
                _ => null
            };
        }

        private static int? GetInt(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop))
            {
                return null;
            }

            return prop.ValueKind switch
            {
                JsonValueKind.Number when prop.TryGetInt32(out var i) => i,
                JsonValueKind.String when int.TryParse(prop.GetString(), out var i) => i,
                _ => null
            };
        }

        private static decimal? GetDecimal(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop))
            {
                return null;
            }

            return prop.ValueKind switch
            {
                JsonValueKind.Number when prop.TryGetDecimal(out var d) => d,
                JsonValueKind.String when decimal.TryParse(prop.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
                _ => null
            };
        }

        private static bool? GetBool(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop))
            {
                return null;
            }

            return prop.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String when bool.TryParse(prop.GetString(), out var b) => b,
                _ => null
            };
        }

        private static decimal? GetMoneyAmount(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var money) || money.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            if (!money.TryGetProperty("amount", out var amount))
            {
                return null;
            }

            if (amount.ValueKind == JsonValueKind.Number && amount.TryGetDecimal(out var number))
            {
                return number / 100m;
            }

            if (amount.ValueKind == JsonValueKind.String && decimal.TryParse(amount.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed / 100m;
            }

            return null;
        }

        private static string? GetMoneyCurrency(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var money) || money.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return GetString(money, "currency");
        }
    }

    public sealed class AimsCoreHealthResult
    {
        public string Service { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public int RouteCount { get; set; }
        public string RawJson { get; set; } = string.Empty;
    }

    public sealed class AimsLaserBatchPayload
    {
        public string BatchId { get; set; } = string.Empty;
        public string Source { get; set; } = "laser_control_app";
        public string? MachineId { get; set; }
        public int StitchJobId { get; set; }
        public int EventId { get; set; }
        public List<AimsLaserBatchCommand> Commands { get; set; } = new();
    }

    public sealed class AimsLaserBatchCommand
    {
        public string Type { get; set; } = "dispatch_package";
        public int RunId { get; set; }
        public int RunCount { get; set; }
        public int ManufacturingFileId { get; set; }
        public string ManufacturingFileName { get; set; } = string.Empty;
        public int LaserId { get; set; }
        public string LaserName { get; set; } = string.Empty;
        public string Endpoint { get; set; } = string.Empty;
        public string ManagedSourcePath { get; set; } = string.Empty;
        public string QueuedFilePath { get; set; } = string.Empty;
        public string ManifestPath { get; set; } = string.Empty;
    }

    public sealed class AimsLaserBatchPushResult
    {
        public bool Ok { get; set; }
        public string BatchId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string? Source { get; set; }
        public string? MachineId { get; set; }
        public int LineCount { get; set; }
        public DateTimeOffset? ReceivedAtUtc { get; set; }
        public string? TargetPath { get; set; }
        public string RawJson { get; set; } = string.Empty;
    }

    public sealed class AimsLaserBatchSummary
    {
        public string BatchId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string? MachineId { get; set; }
        public int? StitchJobId { get; set; }
        public int? EventId { get; set; }
        public int LineCount { get; set; }
        public DateTimeOffset? ReceivedAtUtc { get; set; }
        public string? TargetPath { get; set; }
    }
}
