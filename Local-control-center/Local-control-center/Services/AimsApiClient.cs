using System.Globalization;
using System.Text.Json;

namespace LaserControl.Services
{
    public sealed class AimsApiClient
    {
        private readonly HttpClient _http;

        public AimsApiClient(HttpClient http)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
        }

        public async Task<AimsSalesPullResult> GetSalesWindowAsync(
            string apiBaseUrl,
            string token,
            DateTimeOffset beginUtc,
            DateTimeOffset endUtc,
            string? locationIds = null,
            int limit = 100,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(apiBaseUrl))
                throw new ArgumentException("AIMS API base URL is required.", nameof(apiBaseUrl));
            if (string.IsNullOrWhiteSpace(token))
                throw new ArgumentException("AIMS API token is required.", nameof(token));

            var url = BuildSalesWindowUrl(apiBaseUrl, beginUtc, endUtc, locationIds, limit);
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Remove("X-Ames-Token");
            request.Headers.Add("X-Ames-Token", token);

            using var response = await _http.SendAsync(request, cancellationToken);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            response.EnsureSuccessStatusCode();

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

        public async Task<string> GetHealthAsync(string apiBaseUrl, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(apiBaseUrl))
                throw new ArgumentException("AIMS API base URL is required.", nameof(apiBaseUrl));

            var url = apiBaseUrl.TrimEnd('/') + "/health";
            using var response = await _http.GetAsync(url, cancellationToken);
            var json = await response.Content.ReadAsStringAsync(cancellationToken);
            response.EnsureSuccessStatusCode();
            return json;
        }

        private static string BuildSalesWindowUrl(string apiBaseUrl, DateTimeOffset beginUtc, DateTimeOffset endUtc, string? locationIds, int limit)
        {
            var query = new List<string>
            {
                $"begin_time={Uri.EscapeDataString(beginUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}",
                $"end_time={Uri.EscapeDataString(endUtc.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))}",
                $"limit={Math.Max(1, limit)}"
            };

            if (!string.IsNullOrWhiteSpace(locationIds))
            {
                query.Add($"location_ids={Uri.EscapeDataString(locationIds)}");
            }

            return apiBaseUrl.TrimEnd('/') + "/internal/square/pull?" + string.Join("&", query);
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
            if (!el.TryGetProperty(name, out var prop)) return null;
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
            if (!el.TryGetProperty(name, out var prop)) return null;
            return prop.ValueKind switch
            {
                JsonValueKind.Number when prop.TryGetInt32(out var i) => i,
                JsonValueKind.String when int.TryParse(prop.GetString(), out var i) => i,
                _ => null
            };
        }

        private static decimal? GetDecimal(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return null;
            return prop.ValueKind switch
            {
                JsonValueKind.Number when prop.TryGetDecimal(out var d) => d,
                JsonValueKind.String when decimal.TryParse(prop.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
                _ => null
            };
        }

        private static bool? GetBool(JsonElement el, string name)
        {
            if (!el.TryGetProperty(name, out var prop)) return null;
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

    public sealed class AimsSalesPullResult
    {
        public bool Ok { get; set; }
        public int PulledCount { get; set; }
        public string RawJson { get; set; } = string.Empty;
        public List<AimsSalesRecord> Records { get; set; } = new();
    }

    public sealed class AimsSalesRecord
    {
        public string ExternalId { get; set; } = string.Empty;
        public string? OrderId { get; set; }
        public string Source { get; set; } = "sale";
        public DateTimeOffset? OccurredAtUtc { get; set; }
        public decimal? GrossAmount { get; set; }
        public string? Currency { get; set; }
        public string? Status { get; set; }
        public string? SkuSummary { get; set; }
        public string RawJson { get; set; } = string.Empty;
    }
}
