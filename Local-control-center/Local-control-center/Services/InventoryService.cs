using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public class InventoryService
    {
        private readonly Initializer _initializer;

        public InventoryService(Initializer initializer) { _initializer = initializer; }

        public async Task<List<InventoryOnHand>> GetOnHandAsync()
        {
            var result = new List<InventoryOnHand>();
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT i.Sku, i.Name, i.ItemType, i.Uom, i.ReorderPoint,
                       COALESCE(SUM(t.QuantityDelta), 0) as OnHand,
                       s.Name as PreferredSupplierName,
                       i.SupplierSku,
                       i.UnitCost,
                       i.Notes
                FROM InventoryItems i
                LEFT JOIN InventoryTransactions t ON t.Sku = i.Sku
                LEFT JOIN Suppliers s ON s.Id = i.PreferredSupplierId
                WHERE i.Active = 1
                GROUP BY i.Sku, i.Name, i.ItemType, i.Uom, i.ReorderPoint, s.Name, i.SupplierSku, i.UnitCost, i.Notes
                ORDER BY i.Name";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                result.Add(new InventoryOnHand
                {
                    Sku = r.GetString(0),
                    Name = r.GetString(1),
                    ItemType = r.GetString(2),
                    Uom = r.GetString(3),
                    ReorderPoint = GetNullableDecimal(r, 4),
                    OnHand = Convert.ToDecimal(r.GetValue(5)),
                    PreferredSupplierName = r.IsDBNull(6) ? null : r.GetString(6),
                    SupplierSku = r.IsDBNull(7) ? null : r.GetString(7),
                    UnitCost = GetNullableDecimal(r, 8),
                    Notes = r.IsDBNull(9) ? null : r.GetString(9)
                });
            }
            return result;
        }

        public async Task<List<InventoryItem>> GetItemsAsync()
        {
            var result = new List<InventoryItem>();
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT i.Id, i.Sku, i.Name, i.ItemType, i.Uom, i.ReorderPoint,
                       i.PreferredSupplierId, s.Name, i.SupplierSku, i.UnitCost, i.Notes,
                       i.Active
                FROM InventoryItems i
                LEFT JOIN Suppliers s ON s.Id = i.PreferredSupplierId
                ORDER BY i.Name";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                result.Add(new InventoryItem
                {
                    Id = r.GetInt32(0),
                    Sku = r.GetString(1),
                    Name = r.GetString(2),
                    ItemType = r.GetString(3),
                    Uom = r.GetString(4),
                    ReorderPoint = GetNullableDecimal(r, 5),
                    PreferredSupplierId = r.IsDBNull(6) ? null : r.GetInt32(6),
                    PreferredSupplierName = r.IsDBNull(7) ? null : r.GetString(7),
                    SupplierSku = r.IsDBNull(8) ? null : r.GetString(8),
                    UnitCost = GetNullableDecimal(r, 9),
                    Notes = r.IsDBNull(10) ? null : r.GetString(10),
                    Active = r.GetInt32(11) == 1
                });
            }
            return result;
        }

        public async Task<List<Supplier>> GetSuppliersAsync()
        {
            var result = new List<Supplier>();
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, Name, ContactName, Email, Phone, Notes, Active FROM Suppliers ORDER BY Name";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                result.Add(new Supplier
                {
                    Id = r.GetInt32(0),
                    Name = r.GetString(1),
                    ContactName = r.IsDBNull(2) ? null : r.GetString(2),
                    Email = r.IsDBNull(3) ? null : r.GetString(3),
                    Phone = r.IsDBNull(4) ? null : r.GetString(4),
                    Notes = r.IsDBNull(5) ? null : r.GetString(5),
                    Active = r.GetInt32(6) == 1
                });
            }
            return result;
        }

        public async Task SaveItemAsync(InventoryItem item)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();

            if (item.Id == 0)
            {
                cmd.CommandText = @"
INSERT INTO InventoryItems (Sku, Name, ItemType, Uom, ReorderPoint, PreferredSupplierId, SupplierSku, UnitCost, Notes, Active)
VALUES (@sku, @name, @itemType, @uom, @reorderPoint, @preferredSupplierId, @supplierSku, @unitCost, @notes, @active);";
            }
            else
            {
                cmd.CommandText = @"
UPDATE InventoryItems
SET Sku=@sku,
    Name=@name,
    ItemType=@itemType,
    Uom=@uom,
    ReorderPoint=@reorderPoint,
    PreferredSupplierId=@preferredSupplierId,
    SupplierSku=@supplierSku,
    UnitCost=@unitCost,
    Notes=@notes,
    Active=@active
WHERE Id=@id";
                cmd.Parameters.AddWithValue("@id", item.Id);
            }

            AddInventoryItemParameters(cmd, item);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task SaveSupplierAsync(Supplier supplier)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();

            if (supplier.Id == 0)
            {
                cmd.CommandText = @"
INSERT INTO Suppliers (Name, ContactName, Email, Phone, Notes, Active)
VALUES (@name, @contactName, @email, @phone, @notes, @active);";
            }
            else
            {
                cmd.CommandText = @"
UPDATE Suppliers
SET Name=@name,
    ContactName=@contactName,
    Email=@email,
    Phone=@phone,
    Notes=@notes,
    Active=@active
WHERE Id=@id";
                cmd.Parameters.AddWithValue("@id", supplier.Id);
            }

            cmd.Parameters.AddWithValue("@name", supplier.Name.Trim());
            cmd.Parameters.AddWithValue("@contactName", (object?)supplier.ContactName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@email", (object?)supplier.Email ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@phone", (object?)supplier.Phone ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@notes", (object?)supplier.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@active", supplier.Active ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<List<ProductComponent>> GetProductComponentsAsync()
        {
            var result = new List<ProductComponent>();
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, ParentCatalogSku, ComponentSku, ComponentName, ComponentType, QtyPerParent, Notes, Active
FROM ProductComponents
ORDER BY ParentCatalogSku, ComponentType, ComponentSku";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                result.Add(new ProductComponent
                {
                    Id = r.GetInt32(0),
                    ParentCatalogSku = r.GetString(1),
                    ComponentSku = r.GetString(2),
                    ComponentName = r.GetString(3),
                    ComponentType = r.GetString(4),
                    QtyPerParent = Convert.ToDecimal(r.GetValue(5)),
                    Notes = r.IsDBNull(6) ? null : r.GetString(6),
                    Active = r.GetInt32(7) == 1
                });
            }
            return result;
        }

        public async Task SaveProductComponentAsync(ProductComponent component)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();

            if (component.Id == 0)
            {
                cmd.CommandText = @"
INSERT INTO ProductComponents (ParentCatalogSku, ComponentSku, ComponentName, ComponentType, QtyPerParent, Notes, Active)
VALUES (@parentCatalogSku, @componentSku, @componentName, @componentType, @qtyPerParent, @notes, @active);";
            }
            else
            {
                cmd.CommandText = @"
UPDATE ProductComponents
SET ParentCatalogSku=@parentCatalogSku,
    ComponentSku=@componentSku,
    ComponentName=@componentName,
    ComponentType=@componentType,
    QtyPerParent=@qtyPerParent,
    Notes=@notes,
    Active=@active
WHERE Id=@id";
                cmd.Parameters.AddWithValue("@id", component.Id);
            }

            cmd.Parameters.AddWithValue("@parentCatalogSku", component.ParentCatalogSku.Trim());
            cmd.Parameters.AddWithValue("@componentSku", component.ComponentSku.Trim());
            cmd.Parameters.AddWithValue("@componentName", component.ComponentName.Trim());
            cmd.Parameters.AddWithValue("@componentType", component.ComponentType);
            cmd.Parameters.AddWithValue("@qtyPerParent", component.QtyPerParent <= 0 ? 1 : component.QtyPerParent);
            cmd.Parameters.AddWithValue("@notes", (object?)component.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@active", component.Active ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();

            await EnsureItemExistsAsync(component.ComponentSku, component.ComponentName, component.ComponentType, "ea");
        }

        public async Task PostTransactionAsync(string sku, decimal delta, string reason, string? refType = null, int? refId = null, string? notes = null, string? user = null)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO InventoryTransactions (TimestampUtc, Sku, QuantityDelta, Reason, ReferenceType, ReferenceId, Notes, UserName)
                                 VALUES (@ts, @sku, @delta, @reason, @rt, @ri, @notes, @user)";
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@sku", sku);
            cmd.Parameters.AddWithValue("@delta", delta);
            cmd.Parameters.AddWithValue("@reason", reason);
            cmd.Parameters.AddWithValue("@rt", (object?)refType ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@ri", (object?)refId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@notes", (object?)notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@user", (object?)user ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<List<InventoryTransaction>> GetTransactionsAsync(string? sku = null, int limit = 100)
        {
            var result = new List<InventoryTransaction>();
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            var where = sku != null ? "WHERE t.Sku = @sku" : "";
            cmd.CommandText = $@"SELECT Id, TimestampUtc, Sku, QuantityDelta, Reason, ReferenceType, ReferenceId, Notes, UserName
                                  FROM InventoryTransactions t {where}
                                  ORDER BY TimestampUtc DESC LIMIT @limit";
            if (sku != null) cmd.Parameters.AddWithValue("@sku", sku);
            cmd.Parameters.AddWithValue("@limit", limit);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                result.Add(new InventoryTransaction
                {
                    Id = r.GetInt32(0),
                    TimestampUtc = DateTime.Parse(r.GetString(1)),
                    Sku = r.GetString(2),
                    QuantityDelta = Convert.ToDecimal(r.GetValue(3)),
                    Reason = r.GetString(4),
                    ReferenceType = r.IsDBNull(5) ? null : r.GetString(5),
                    ReferenceId = r.IsDBNull(6) ? null : r.GetInt32(6),
                    Notes = r.IsDBNull(7) ? null : r.GetString(7),
                    UserName = r.IsDBNull(8) ? null : r.GetString(8)
                });
            }
            return result;
        }

        public async Task EnsureItemExistsAsync(string sku, string name = "", string itemType = "FinishedGood", string uom = "ea")
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT OR IGNORE INTO InventoryItems (Sku, Name, ItemType, Uom, Active)
                                 VALUES (@sku, @name, @type, @uom, 1)";
            cmd.Parameters.AddWithValue("@sku", sku);
            cmd.Parameters.AddWithValue("@name", string.IsNullOrEmpty(name) ? sku : name);
            cmd.Parameters.AddWithValue("@type", itemType);
            cmd.Parameters.AddWithValue("@uom", uom);
            await cmd.ExecuteNonQueryAsync();
        }

        private static void AddInventoryItemParameters(SqliteCommand cmd, InventoryItem item)
        {
            cmd.Parameters.AddWithValue("@sku", item.Sku.Trim());
            cmd.Parameters.AddWithValue("@name", item.Name.Trim());
            cmd.Parameters.AddWithValue("@itemType", item.ItemType);
            cmd.Parameters.AddWithValue("@uom", item.Uom);
            cmd.Parameters.AddWithValue("@reorderPoint", (object?)item.ReorderPoint ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@preferredSupplierId", (object?)item.PreferredSupplierId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@supplierSku", (object?)item.SupplierSku ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@unitCost", (object?)item.UnitCost ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@notes", (object?)item.Notes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@active", item.Active ? 1 : 0);
        }

        private static decimal? GetNullableDecimal(SqliteDataReader reader, int ordinal)
        {
            return reader.IsDBNull(ordinal) ? null : Convert.ToDecimal(reader.GetValue(ordinal));
        }
    }
}
