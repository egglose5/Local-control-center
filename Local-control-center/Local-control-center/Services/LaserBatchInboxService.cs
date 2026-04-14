using System.Text.Json;
using System.Text.Json.Nodes;

namespace LaserControl.Services
{
    public sealed class LaserBatchInboxService
    {
        private static readonly JsonSerializerOptions RecordJsonOptions = new()
        {
            WriteIndented = true
        };

        private readonly string _sinkRoot;

        public LaserBatchInboxService()
        {
            _sinkRoot = Path.Combine(AppContext.BaseDirectory, "Data", "sink");
        }

        public async Task<LaserBatchAcceptanceResult> AcceptBatchAsync(
            JsonElement payloadElement,
            LaserBatchRequestContext? context = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var payload = JsonNode.Parse(payloadElement.GetRawText()) as JsonObject ?? new JsonObject();
            var lineCount = ExtractBatchRowCount(payload);
            if (lineCount <= 0)
            {
                throw new InvalidOperationException("Laser batch payload must include items, operations, or commands.");
            }

            var batchId = ResolveBatchId(payload);
            var receivedAtUtc = DateTimeOffset.UtcNow;
            var inboxDirectory = EnsureInboxDirectory();
            var fileName = $"{receivedAtUtc:yyyyMMdd_HHmmss}-{batchId}.json";
            var targetPath = Path.Combine(inboxDirectory, fileName);

            var record = new JsonObject
            {
                ["batch_id"] = batchId,
                ["status"] = "accepted",
                ["source"] = ResolveSource(payload, context),
                ["machine_id"] = ResolveString(payload, "machine_id") ?? ResolveString(payload, "laser_id") ?? string.Empty,
                ["stitch_job_id"] = ResolveInt(payload, "stitch_job_id") ?? 0,
                ["event_id"] = ResolveInt(payload, "event_id") ?? 0,
                ["line_count"] = lineCount,
                ["received_at"] = receivedAtUtc.ToString("O"),
                ["received_from"] = context?.ReceivedFrom ?? string.Empty,
                ["user_agent"] = context?.UserAgent ?? string.Empty,
                ["payload"] = payload.DeepClone()
            };

            await File.WriteAllTextAsync(
                targetPath,
                record.ToJsonString(RecordJsonOptions) + Environment.NewLine,
                cancellationToken);

            return new LaserBatchAcceptanceResult
            {
                BatchId = batchId,
                Status = "accepted",
                Source = ResolveString(record, "source") ?? string.Empty,
                MachineId = ResolveString(record, "machine_id"),
                StitchJobId = ResolveInt(record, "stitch_job_id") ?? 0,
                EventId = ResolveInt(record, "event_id") ?? 0,
                LineCount = lineCount,
                ReceivedAtUtc = receivedAtUtc,
                ReceivedFrom = context?.ReceivedFrom,
                UserAgent = context?.UserAgent,
                TargetPath = targetPath
            };
        }

        public async Task<LaserBatchAcceptanceResult> AcceptDispatchPackageAsync(
            int runId,
            int manufacturingFileId,
            int runCount,
            PreparedProductionTarget preparedTarget,
            CancellationToken cancellationToken = default)
        {
            var payload = new JsonObject
            {
                ["batch_id"] = $"laser-run-{runId:D6}",
                ["source"] = "laser_control_app",
                ["machine_id"] = preparedTarget.LaserName,
                ["commands"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "dispatch_package",
                        ["run_id"] = runId,
                        ["run_count"] = Math.Max(1, runCount),
                        ["manufacturing_file_id"] = manufacturingFileId,
                        ["manufacturing_file_name"] = preparedTarget.ManufacturingFileName,
                        ["laser_id"] = preparedTarget.LaserId,
                        ["laser_name"] = preparedTarget.LaserName,
                        ["endpoint"] = preparedTarget.Endpoint,
                        ["managed_source_path"] = preparedTarget.ManagedSourcePath,
                        ["queued_file_path"] = preparedTarget.QueuedFilePath,
                        ["manifest_path"] = preparedTarget.ManifestPath
                    }
                }
            };

            using var document = JsonDocument.Parse(payload.ToJsonString());
            return await AcceptBatchAsync(
                document.RootElement.Clone(),
                new LaserBatchRequestContext
                {
                    Source = "laser_control_app",
                    ReceivedFrom = "lasercontrol://production-control"
                },
                cancellationToken);
        }

        public async Task<IReadOnlyList<LaserBatchSummary>> ListRecentBatchesAsync(
            int limit = 20,
            CancellationToken cancellationToken = default)
        {
            var directory = EnsureInboxDirectory();
            var files = Directory.Exists(directory)
                ? Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                    .Take(Math.Clamp(limit, 1, 100))
                    .ToArray()
                : Array.Empty<string>();

            var result = new List<LaserBatchSummary>(files.Length);
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var json = await File.ReadAllTextAsync(file, cancellationToken);
                using var document = JsonDocument.Parse(json);
                var root = document.RootElement;

                result.Add(new LaserBatchSummary
                {
                    BatchId = GetString(root, "batch_id") ?? string.Empty,
                    Status = GetString(root, "status") ?? "accepted",
                    Source = GetString(root, "source") ?? string.Empty,
                    MachineId = GetString(root, "machine_id"),
                    StitchJobId = GetInt(root, "stitch_job_id") ?? 0,
                    EventId = GetInt(root, "event_id") ?? 0,
                    LineCount = GetInt(root, "line_count") ?? 0,
                    ReceivedAtUtc = ParseDateTimeOffset(GetString(root, "received_at")),
                    TargetPath = file
                });
            }

            return result;
        }

        private string EnsureInboxDirectory()
        {
            var path = Path.Combine(_sinkRoot, "laser-batches");
            Directory.CreateDirectory(path);
            return path;
        }

        private static int ExtractBatchRowCount(JsonObject payload)
        {
            foreach (var key in new[] { "items", "operations", "commands" })
            {
                if (payload[key] is not JsonArray array)
                {
                    continue;
                }

                var count = array.Count(node => node is JsonObject);
                if (count > 0)
                {
                    return count;
                }
            }

            return 0;
        }

        private static string ResolveBatchId(JsonObject payload)
        {
            var candidate = ResolveString(payload, "batch_id")
                ?? ResolveString(payload, "batch_uuid")
                ?? ResolveString(payload, "job_id")
                ?? string.Empty;

            if (string.IsNullOrWhiteSpace(candidate))
            {
                candidate = $"laser-batch-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            }

            var sanitized = new string(candidate
                .Trim()
                .Select(ch => char.IsLetterOrDigit(ch) || ch is '.' or '_' or '-' ? ch : '-')
                .ToArray())
                .Trim('-', '.', '_');

            return string.IsNullOrWhiteSpace(sanitized)
                ? $"laser-batch-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}"
                : sanitized;
        }

        private static string ResolveSource(JsonObject payload, LaserBatchRequestContext? context)
        {
            var source = ResolveString(payload, "source")
                ?? context?.Source
                ?? "laser_control_docker";

            return string.IsNullOrWhiteSpace(source) ? "laser_control_docker" : source.Trim();
        }

        private static string? ResolveString(JsonObject payload, string propertyName)
        {
            return payload.TryGetPropertyValue(propertyName, out var value)
                ? NodeToString(value)
                : null;
        }

        private static int? ResolveInt(JsonObject payload, string propertyName)
        {
            if (!payload.TryGetPropertyValue(propertyName, out var value) || value == null)
            {
                return null;
            }

            return value switch
            {
                JsonValue jsonValue when jsonValue.TryGetValue<int>(out var intValue) => intValue,
                JsonValue jsonValue when jsonValue.TryGetValue<string>(out var stringValue) && int.TryParse(stringValue, out var parsed) => parsed,
                _ => null
            };
        }

        private static string? NodeToString(JsonNode? value)
        {
            return value switch
            {
                null => null,
                JsonValue jsonValue when jsonValue.TryGetValue<string>(out var stringValue) => stringValue,
                JsonValue jsonValue when jsonValue.TryGetValue<int>(out var intValue) => intValue.ToString(),
                JsonValue jsonValue when jsonValue.TryGetValue<long>(out var longValue) => longValue.ToString(),
                JsonValue jsonValue when jsonValue.TryGetValue<decimal>(out var decimalValue) => decimalValue.ToString(),
                JsonValue jsonValue when jsonValue.TryGetValue<bool>(out var boolValue) => boolValue.ToString(),
                _ => value.ToJsonString()
            };
        }

        private static string? GetString(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number => value.GetRawText(),
                JsonValueKind.True => bool.TrueString,
                JsonValueKind.False => bool.FalseString,
                _ => null
            };
        }

        private static int? GetInt(JsonElement element, string propertyName)
        {
            if (!element.TryGetProperty(propertyName, out var value))
            {
                return null;
            }

            return value.ValueKind switch
            {
                JsonValueKind.Number when value.TryGetInt32(out var intValue) => intValue,
                JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
                _ => null
            };
        }

        private static DateTimeOffset? ParseDateTimeOffset(string? value)
        {
            return DateTimeOffset.TryParse(value, out var parsed)
                ? parsed.ToUniversalTime()
                : null;
        }
    }

    public sealed class LaserBatchRequestContext
    {
        public string? Source { get; set; }
        public string? ReceivedFrom { get; set; }
        public string? UserAgent { get; set; }
    }

    public sealed class LaserBatchAcceptanceResult
    {
        public string BatchId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string? MachineId { get; set; }
        public int StitchJobId { get; set; }
        public int EventId { get; set; }
        public int LineCount { get; set; }
        public DateTimeOffset ReceivedAtUtc { get; set; }
        public string? ReceivedFrom { get; set; }
        public string? UserAgent { get; set; }
        public string TargetPath { get; set; } = string.Empty;
    }

    public sealed class LaserBatchSummary
    {
        public string BatchId { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public string Source { get; set; } = string.Empty;
        public string? MachineId { get; set; }
        public int StitchJobId { get; set; }
        public int EventId { get; set; }
        public int LineCount { get; set; }
        public DateTimeOffset? ReceivedAtUtc { get; set; }
        public string TargetPath { get; set; } = string.Empty;
    }
}
