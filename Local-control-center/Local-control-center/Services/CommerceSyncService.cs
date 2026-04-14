using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class CommerceSyncService
    {
        private readonly Initializer _initializer;
        private readonly WooCommerceApiClient _wooClient;
        private readonly AimsCoreClient _aimsCoreClient;
        private readonly AimsLaserBatchService _aimsLaserBatchService;
        private readonly LocalIntegrationSettingsService _settingsService;
        private readonly ILogger<CommerceSyncService> _logger;

        public CommerceSyncService(
            Initializer initializer,
            WooCommerceApiClient wooClient,
            AimsCoreClient aimsCoreClient,
            AimsLaserBatchService aimsLaserBatchService,
            LocalIntegrationSettingsService settingsService,
            ILogger<CommerceSyncService> logger)
        {
            _initializer = initializer;
            _wooClient = wooClient;
            _aimsCoreClient = aimsCoreClient;
            _aimsLaserBatchService = aimsLaserBatchService;
            _settingsService = settingsService;
            _logger = logger;
        }

        public async Task<CommerceSyncSnapshot> GetSnapshotAsync()
        {
            var wooOptions = await _settingsService.GetWooOptionsAsync();
            var aimsOptions = await _settingsService.GetAimsOptionsAsync();
            var snapshot = new CommerceSyncSnapshot
            {
                WooConfigured = wooOptions.IsConfigured,
                AimsConfigured = aimsOptions.IsConfigured
            };

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();

            snapshot.CatalogCount = await ExecuteScalarIntAsync(conn, "SELECT COUNT(*) FROM ProducedProduct");
            snapshot.LinkedMachineFileCount = await ExecuteScalarIntAsync(conn, "SELECT COUNT(*) FROM ManufacturingFiles WHERE Active = 1 AND IsDefaultForCatalogItem = 1 AND StoredRelativePath IS NOT NULL AND TRIM(StoredRelativePath) <> ''");
            snapshot.AimsSalesCount = await ExecuteScalarIntAsync(conn, "SELECT COUNT(*) FROM AimsSalesCache");
            snapshot.LastAimsSaleUtc = await ExecuteScalarDateTimeAsync(conn, "SELECT MAX(OccurredAtUtc) FROM AimsSalesCache");
            snapshot.LastWooSyncUtc = await ExecuteScalarDateTimeAsync(conn, "SELECT CompletedAtUtc FROM SyncRuns WHERE SyncType='WooCatalog' AND Succeeded=1 ORDER BY StartedAtUtc DESC LIMIT 1");
            snapshot.LastAimsSyncUtc = await ExecuteScalarDateTimeAsync(conn, "SELECT CompletedAtUtc FROM SyncRuns WHERE SyncType='AimsSales' AND Succeeded=1 ORDER BY StartedAtUtc DESC LIMIT 1");
            snapshot.RecentSales = await GetRecentSalesAsync(conn, 10);
            snapshot.RecentRuns = await GetRecentRunsAsync(conn, 8);

            if (snapshot.AimsConfigured)
            {
                try
                {
                    var health = await _aimsCoreClient.GetHealthAsync();
                    snapshot.AimsCoreHealthy = string.Equals(health.Status, "ok", StringComparison.OrdinalIgnoreCase);
                    snapshot.AimsCoreStatus = health.Status;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unable to query AIMS core health.");
                    snapshot.AimsCoreHealthy = false;
                    snapshot.AimsCoreStatus = "unreachable";
                }

                try
                {
                    snapshot.RecentLaserBatches = (await _aimsLaserBatchService.GetRecentBatchesAsync(10)).ToList();
                    snapshot.LastLaserBatchUtc = snapshot.RecentLaserBatches
                        .Where(batch => batch.ReceivedAtUtc.HasValue)
                        .Select(batch => batch.ReceivedAtUtc!.Value.UtcDateTime)
                        .DefaultIfEmpty()
                        .Max();

                    if (snapshot.LastLaserBatchUtc == default)
                    {
                        snapshot.LastLaserBatchUtc = null;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Unable to query recent AIMS laser batches.");
                }
            }

            return snapshot;
        }

        public async Task<IReadOnlyList<SyncExecutionResult>> RunManualSyncAsync(CancellationToken cancellationToken = default)
        {
            var results = new List<SyncExecutionResult>
            {
                await SyncWooCatalogAsync(cancellationToken),
                await SyncAimsSalesAsync(cancellationToken)
            };

            return results;
        }

        public async Task<SyncExecutionResult> SyncWooCatalogAsync(CancellationToken cancellationToken = default)
        {
            var startedAt = DateTime.UtcNow;
            var options = await _settingsService.GetWooOptionsAsync(cancellationToken);
            var baseUrl = options.BaseUrl;
            var key = options.Key;
            var secret = options.Secret;

            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                return await RecordRunAsync("WooCatalog", startedAt, false, 0, "WooApi:BaseUrl is not configured.", null);
            }

            try
            {
                var products = await _wooClient.GetAllProductsAsync(baseUrl, key, secret);

                await using var conn = new SqliteConnection(_initializer.GetConnectionString());
                await conn.OpenAsync(cancellationToken);
                await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

                foreach (var product in products)
                {
                    await using var updateCmd = conn.CreateCommand();
                    updateCmd.Transaction = tx;
                    updateCmd.CommandText = @"
UPDATE ProducedProduct
SET Sku=@Sku,
    Name=@Name,
    Type=@Type,
    Status=@Status,
    Description=@Description,
    ShortDescription=@ShortDescription,
    Price=@Price,
    RegularPrice=@RegularPrice,
    SalePrice=@SalePrice,
    StockQuantity=@StockQuantity,
    ManageStock=@ManageStock,
    Categories=@Categories,
    Images=@Images,
    UpdatedAt=@UpdatedAt
WHERE WooId=@WooId
   OR (@Sku IS NOT NULL AND TRIM(@Sku) <> '' AND Sku=@Sku);";
                    AddProductParameters(updateCmd, product);
                    var updated = await updateCmd.ExecuteNonQueryAsync(cancellationToken);

                    if (updated > 0)
                    {
                        continue;
                    }

                    await using var insertCmd = conn.CreateCommand();
                    insertCmd.Transaction = tx;
                    insertCmd.CommandText = @"
INSERT INTO ProducedProduct (
    WooId, Sku, Name, Type, Status, Description, ShortDescription,
    Price, RegularPrice, SalePrice, StockQuantity, ManageStock,
    Categories, Images, TimeCreated, CreatedAt, UpdatedAt)
VALUES (
    @WooId, @Sku, @Name, @Type, @Status, @Description, @ShortDescription,
    @Price, @RegularPrice, @SalePrice, @StockQuantity, @ManageStock,
    @Categories, @Images, @TimeCreated, @CreatedAt, @UpdatedAt);";
                    AddProductParameters(insertCmd, product);
                    await insertCmd.ExecuteNonQueryAsync(cancellationToken);
                }

                await tx.CommitAsync(cancellationToken);
                return await RecordRunAsync("WooCatalog", startedAt, true, products.Count, $"Woo catalog synced: {products.Count} product(s).", null);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Woo catalog sync failed.");
                return await RecordRunAsync("WooCatalog", startedAt, false, 0, ex.Message, JsonSerializer.Serialize(new { ex.StackTrace }));
            }
        }

        public async Task<SyncExecutionResult> SyncAimsSalesAsync(CancellationToken cancellationToken = default)
        {
            var startedAt = DateTime.UtcNow;
            var options = await _settingsService.GetAimsOptionsAsync(cancellationToken);
            var lookbackHours = Math.Max(1, options.LookbackHours);

            if (!options.IsConfigured)
            {
                return await RecordRunAsync("AimsSales", startedAt, false, 0, "AimsApi:BaseUrl and AimsApi:Token must be configured.", null);
            }

            try
            {
                var endUtc = DateTimeOffset.UtcNow;
                var beginUtc = endUtc.AddHours(-lookbackHours);
                var result = await _aimsCoreClient.GetSalesWindowAsync(beginUtc, endUtc, options.LocationIds, cancellationToken: cancellationToken);

                await using var conn = new SqliteConnection(_initializer.GetConnectionString());
                await conn.OpenAsync(cancellationToken);
                await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(cancellationToken);

                foreach (var record in result.Records)
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = @"
INSERT INTO AimsSalesCache (
    ExternalId, OrderId, Source, OccurredAtUtc, GrossAmount, Currency,
    Status, SkuSummary, RawJson, SyncedAtUtc)
VALUES (
    @ExternalId, @OrderId, @Source, @OccurredAtUtc, @GrossAmount, @Currency,
    @Status, @SkuSummary, @RawJson, @SyncedAtUtc)
ON CONFLICT(ExternalId) DO UPDATE SET
    OrderId=excluded.OrderId,
    Source=excluded.Source,
    OccurredAtUtc=excluded.OccurredAtUtc,
    GrossAmount=excluded.GrossAmount,
    Currency=excluded.Currency,
    Status=excluded.Status,
    SkuSummary=excluded.SkuSummary,
    RawJson=excluded.RawJson,
    SyncedAtUtc=excluded.SyncedAtUtc;";
                    cmd.Parameters.AddWithValue("@ExternalId", record.ExternalId);
                    cmd.Parameters.AddWithValue("@OrderId", (object?)record.OrderId ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Source", record.Source);
                    cmd.Parameters.AddWithValue("@OccurredAtUtc", (object?)record.OccurredAtUtc?.UtcDateTime.ToString("O") ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@GrossAmount", (object?)record.GrossAmount ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Currency", (object?)record.Currency ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@Status", (object?)record.Status ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@SkuSummary", (object?)record.SkuSummary ?? DBNull.Value);
                    cmd.Parameters.AddWithValue("@RawJson", record.RawJson);
                    cmd.Parameters.AddWithValue("@SyncedAtUtc", DateTime.UtcNow.ToString("O"));
                    await cmd.ExecuteNonQueryAsync(cancellationToken);
                }

                await tx.CommitAsync(cancellationToken);
                return await RecordRunAsync("AimsSales", startedAt, true, result.Records.Count, $"AIMS sales synced: {result.Records.Count} record(s).", result.RawJson);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "AIMS sales sync failed.");
                return await RecordRunAsync("AimsSales", startedAt, false, 0, ex.Message, JsonSerializer.Serialize(new { ex.StackTrace }));
            }
        }

        private static void AddProductParameters(SqliteCommand cmd, ProductDto product)
        {
            var now = DateTime.UtcNow.ToString("O");
            cmd.Parameters.AddWithValue("@WooId", product.Id);
            cmd.Parameters.AddWithValue("@Sku", (object?)product.Sku ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Name", product.Name ?? string.Empty);
            cmd.Parameters.AddWithValue("@Type", DBNull.Value);
            cmd.Parameters.AddWithValue("@Status", (object?)product.Status ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Description", (object?)product.Description ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ShortDescription", (object?)product.ShortDescription ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Price", (object?)product.Price ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@RegularPrice", (object?)product.RegularPrice ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@SalePrice", (object?)product.SalePrice ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@StockQuantity", (object?)product.StockQuantity ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ManageStock", product.ManageStock ? 1 : 0);
            cmd.Parameters.AddWithValue("@Categories", (object?)product.Categories ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@Images", (object?)product.Images ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@TimeCreated", now);
            cmd.Parameters.AddWithValue("@CreatedAt", now);
            cmd.Parameters.AddWithValue("@UpdatedAt", now);
        }

        private async Task<SyncExecutionResult> RecordRunAsync(string syncType, DateTime startedAt, bool succeeded, int itemCount, string message, string? detailsJson)
        {
            var completedAt = DateTime.UtcNow;

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT INTO SyncRuns (SyncType, StartedAtUtc, CompletedAtUtc, Succeeded, ItemCount, Message, DetailsJson)
VALUES (@SyncType, @StartedAtUtc, @CompletedAtUtc, @Succeeded, @ItemCount, @Message, @DetailsJson);";
            cmd.Parameters.AddWithValue("@SyncType", syncType);
            cmd.Parameters.AddWithValue("@StartedAtUtc", startedAt.ToString("O"));
            cmd.Parameters.AddWithValue("@CompletedAtUtc", completedAt.ToString("O"));
            cmd.Parameters.AddWithValue("@Succeeded", succeeded ? 1 : 0);
            cmd.Parameters.AddWithValue("@ItemCount", itemCount);
            cmd.Parameters.AddWithValue("@Message", message);
            cmd.Parameters.AddWithValue("@DetailsJson", (object?)detailsJson ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();

            return new SyncExecutionResult
            {
                SyncType = syncType,
                Succeeded = succeeded,
                ItemCount = itemCount,
                Message = message,
                StartedAtUtc = startedAt,
                CompletedAtUtc = completedAt
            };
        }

        private static async Task<int> ExecuteScalarIntAsync(SqliteConnection conn, string sql)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var value = await cmd.ExecuteScalarAsync();
            return value == null || value == DBNull.Value ? 0 : Convert.ToInt32(value);
        }

        private static async Task<DateTime?> ExecuteScalarDateTimeAsync(SqliteConnection conn, string sql)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            var value = await cmd.ExecuteScalarAsync();
            if (value == null || value == DBNull.Value)
            {
                return null;
            }

            return DateTime.TryParse(Convert.ToString(value), out var parsed) ? parsed : null;
        }

        private static async Task<List<AimsSalesSummary>> GetRecentSalesAsync(SqliteConnection conn, int limit)
        {
            var result = new List<AimsSalesSummary>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT ExternalId, OrderId, Source, OccurredAtUtc, GrossAmount, Currency, Status, SkuSummary
FROM AimsSalesCache
ORDER BY COALESCE(OccurredAtUtc, SyncedAtUtc) DESC
LIMIT @limit";
            cmd.Parameters.AddWithValue("@limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new AimsSalesSummary
                {
                    ExternalId = reader.GetString(0),
                    OrderId = reader.IsDBNull(1) ? null : reader.GetString(1),
                    Source = reader.GetString(2),
                    OccurredAtUtc = reader.IsDBNull(3) ? null : DateTime.Parse(reader.GetString(3)),
                    GrossAmount = reader.IsDBNull(4) ? null : Convert.ToDecimal(reader.GetValue(4)),
                    Currency = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Status = reader.IsDBNull(6) ? null : reader.GetString(6),
                    SkuSummary = reader.IsDBNull(7) ? null : reader.GetString(7)
                });
            }

            return result;
        }

        private static async Task<List<SyncExecutionResult>> GetRecentRunsAsync(SqliteConnection conn, int limit)
        {
            var result = new List<SyncExecutionResult>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT SyncType, StartedAtUtc, CompletedAtUtc, Succeeded, ItemCount, Message
FROM SyncRuns
ORDER BY StartedAtUtc DESC
LIMIT @limit";
            cmd.Parameters.AddWithValue("@limit", limit);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                result.Add(new SyncExecutionResult
                {
                    SyncType = reader.GetString(0),
                    StartedAtUtc = DateTime.Parse(reader.GetString(1)),
                    CompletedAtUtc = reader.IsDBNull(2) ? null : DateTime.Parse(reader.GetString(2)),
                    Succeeded = !reader.IsDBNull(3) && reader.GetInt32(3) == 1,
                    ItemCount = reader.IsDBNull(4) ? 0 : reader.GetInt32(4),
                    Message = reader.IsDBNull(5) ? string.Empty : reader.GetString(5)
                });
            }

            return result;
        }
    }

    public sealed class CommerceSyncSnapshot
    {
        public bool WooConfigured { get; set; }
        public bool AimsConfigured { get; set; }
        public bool AimsCoreHealthy { get; set; }
        public string? AimsCoreStatus { get; set; }
        public int CatalogCount { get; set; }
        public int LinkedMachineFileCount { get; set; }
        public int AimsSalesCount { get; set; }
        public DateTime? LastWooSyncUtc { get; set; }
        public DateTime? LastAimsSyncUtc { get; set; }
        public DateTime? LastAimsSaleUtc { get; set; }
        public DateTime? LastLaserBatchUtc { get; set; }
        public List<AimsSalesSummary> RecentSales { get; set; } = new();
        public List<AimsLaserBatchSummary> RecentLaserBatches { get; set; } = new();
        public List<SyncExecutionResult> RecentRuns { get; set; } = new();
    }

    public sealed class AimsSalesSummary
    {
        public string ExternalId { get; set; } = string.Empty;
        public string? OrderId { get; set; }
        public string Source { get; set; } = string.Empty;
        public DateTime? OccurredAtUtc { get; set; }
        public decimal? GrossAmount { get; set; }
        public string? Currency { get; set; }
        public string? Status { get; set; }
        public string? SkuSummary { get; set; }
    }

    public sealed class SyncExecutionResult
    {
        public string SyncType { get; set; } = string.Empty;
        public DateTime StartedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public bool Succeeded { get; set; }
        public int ItemCount { get; set; }
        public string Message { get; set; } = string.Empty;
    }
}
