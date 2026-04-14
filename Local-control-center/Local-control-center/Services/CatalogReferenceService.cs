using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class CatalogReferenceService
    {
        private readonly Initializer _initializer;

        public CatalogReferenceService(Initializer initializer)
        {
            _initializer = initializer;
        }

        public async Task<List<CatalogReferenceItem>> GetItemsAsync(int limit = 250, CancellationToken cancellationToken = default)
        {
            var items = new List<CatalogReferenceItem>();

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT p.Id,
                       p.WooId,
                       p.Sku,
                       p.Name,
                       p.Price,
                       p.Status,
                       p.StockQuantity,
                       p.ProductionFile,
                       COUNT(mf.Id) AS LinkedFileCount,
                       COALESCE(MAX(mf.Revision), 0) AS LatestRevision,
                       COALESCE(MAX(CASE WHEN mf.IsDefaultForCatalogItem = 1 THEN 1 ELSE 0 END), 0) AS HasDefaultFile
                FROM ProducedProduct p
                LEFT JOIN ManufacturingFiles mf ON mf.CatalogSku = p.Sku AND mf.Active = 1
                GROUP BY p.Id, p.WooId, p.Sku, p.Name, p.Price, p.Status, p.StockQuantity, p.ProductionFile
                ORDER BY p.TimeCreated DESC, p.Name ASC
                LIMIT @limit";
            cmd.Parameters.AddWithValue("@limit", limit);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                items.Add(new CatalogReferenceItem
                {
                    Id = reader.GetInt32(0),
                    WooId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                    Sku = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Name = reader.IsDBNull(3) ? "Unnamed product" : reader.GetString(3),
                    Price = reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                    Status = reader.IsDBNull(5) ? null : reader.GetString(5),
                    StockQuantity = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    ProductionFile = reader.IsDBNull(7) ? null : reader.GetString(7),
                    LinkedFileCount = reader.IsDBNull(8) ? 0 : reader.GetInt32(8),
                    LatestRevision = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
                    HasDefaultFile = !reader.IsDBNull(10) && reader.GetInt32(10) == 1
                });
            }

            return items;
        }
    }

    public sealed class CatalogReferenceItem
    {
        public int Id { get; set; }
        public int? WooId { get; set; }
        public string? Sku { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal? Price { get; set; }
        public string? Status { get; set; }
        public int? StockQuantity { get; set; }
        public string? ProductionFile { get; set; }
        public int LinkedFileCount { get; set; }
        public int LatestRevision { get; set; }
        public bool HasDefaultFile { get; set; }
    }
}
