using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public class Initializer
    {
        private readonly string _markerFilePath;
        private readonly string _dbFilePath;

        public Initializer(string? markerFilePath = null, string? dbFilePath = null)
        {
            var baseDir = AppContext.BaseDirectory;
            _markerFilePath = markerFilePath ?? Path.Combine(baseDir, "first-run.marker");
            _dbFilePath = dbFilePath ?? Path.Combine(baseDir, "Data", "app.db");
        }

        public string GetConnectionString() => $"Data Source={_dbFilePath}";

        public Task EnsureDatabaseFileAsync()
        {
            var dir = Path.GetDirectoryName(_dbFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                Directory.CreateDirectory(dir);
            if (!File.Exists(_dbFilePath))
            { using var s = File.Create(_dbFilePath); }
            return Task.CompletedTask;
        }

        public async Task InitializeTablesAsync(Func<string, Task>? additionalInitializer = null)
        {
            await EnsureDatabaseFileAsync();
            await using var connection = new SqliteConnection(GetConnectionString());
            await connection.OpenAsync();

            var ddl = @"
CREATE TABLE IF NOT EXISTS Lasers (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL,
    IpAddress TEXT NOT NULL,
    Port INTEGER NOT NULL,
    InUse INTEGER NOT NULL DEFAULT 0,
    ControllerType TEXT NOT NULL DEFAULT 'Generic',
    MachineVendor TEXT,
    MachineModel TEXT,
    Notes TEXT,
    RequiresManagedFile INTEGER NOT NULL DEFAULT 1
);

CREATE TABLE IF NOT EXISTS ProducedProduct (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    WooId INTEGER,
    Sku TEXT,
    Name TEXT,
    Type TEXT,
    Status TEXT,
    Description TEXT,
    ShortDescription TEXT,
    Price REAL,
    RegularPrice REAL,
    SalePrice REAL,
    StockQuantity INTEGER,
    ManageStock INTEGER,
    Categories TEXT,
    Images TEXT,
    Attributes TEXT,
    MetaData TEXT,
    ProductionQuantity INTEGER,
    ProductionFile TEXT,
    TimeCreated TEXT,
    CreatedAt TEXT,
    UpdatedAt TEXT
);

CREATE TABLE IF NOT EXISTS ActivityLogs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Action TEXT NOT NULL,
    Details TEXT NOT NULL DEFAULT '',
    UserName TEXT,
    RemoteIp TEXT,
    TimestampUtc TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS ButtonSettings (
    Id INTEGER PRIMARY KEY,
    ButtonText TEXT NOT NULL DEFAULT 'I''M FIRING MY LAYYYYYSSSSOOOORRR',
    ConfirmPhrase TEXT NOT NULL DEFAULT 'FIRE',
    HoldToFireMs INTEGER NOT NULL DEFAULT 0,
    BgColor TEXT NOT NULL DEFAULT '#dc3545',
    TextColor TEXT NOT NULL DEFAULT '#ffffff',
    BorderColor TEXT NOT NULL DEFAULT '#a71d2a',
    ButtonSize TEXT NOT NULL DEFAULT 'xl',
    ArmTtlSeconds INTEGER NOT NULL DEFAULT 60,
    RequireConfirmPhrase INTEGER NOT NULL DEFAULT 1
);

INSERT OR IGNORE INTO ButtonSettings (Id) VALUES (1);

CREATE TABLE IF NOT EXISTS ManufacturingFiles (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    LogicalName TEXT NOT NULL,
    SourcePath TEXT,
    FileHash TEXT,
    CatalogSku TEXT,
    WooId INTEGER,
    StoredRelativePath TEXT,
    OriginalFileName TEXT,
    FileSizeBytes INTEGER,
    Revision INTEGER NOT NULL DEFAULT 1,
    IsDefaultForCatalogItem INTEGER NOT NULL DEFAULT 1,
    Active INTEGER NOT NULL DEFAULT 1,
    CreatedAtUtc TEXT NOT NULL,
    UpdatedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS ManufacturingFileInputs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ManufacturingFileId INTEGER NOT NULL,
    InputSku TEXT NOT NULL,
    QtyPerRun REAL NOT NULL DEFAULT 1,
    Notes TEXT,
    FOREIGN KEY(ManufacturingFileId) REFERENCES ManufacturingFiles(Id)
);

CREATE TABLE IF NOT EXISTS ManufacturingFileOutputs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ManufacturingFileId INTEGER NOT NULL,
    OutputSku TEXT NOT NULL,
    QtyPerRun REAL NOT NULL DEFAULT 1,
    Notes TEXT,
    FOREIGN KEY(ManufacturingFileId) REFERENCES ManufacturingFiles(Id)
);

CREATE TABLE IF NOT EXISTS Runs (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ManufacturingFileId INTEGER NOT NULL,
    LaserId INTEGER,
    RunCountPlanned INTEGER NOT NULL DEFAULT 1,
    RunCountActual INTEGER NOT NULL DEFAULT 0,
    Status TEXT NOT NULL DEFAULT 'Pending',
    CreatedAtUtc TEXT NOT NULL,
    StartedAtUtc TEXT,
    CompletedAtUtc TEXT,
    Operator TEXT,
    Notes TEXT,
    FOREIGN KEY(ManufacturingFileId) REFERENCES ManufacturingFiles(Id),
    FOREIGN KEY(LaserId) REFERENCES Lasers(Id)
);

CREATE TABLE IF NOT EXISTS Suppliers (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Name TEXT NOT NULL,
    ContactName TEXT,
    Email TEXT,
    Phone TEXT,
    Notes TEXT,
    Active INTEGER NOT NULL DEFAULT 1
);

CREATE INDEX IF NOT EXISTS IX_Suppliers_Name ON Suppliers(Name);

CREATE TABLE IF NOT EXISTS InventoryItems (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    Sku TEXT NOT NULL UNIQUE,
    Name TEXT NOT NULL,
    ItemType TEXT NOT NULL DEFAULT 'FinishedGood',
    Uom TEXT NOT NULL DEFAULT 'ea',
    ReorderPoint REAL,
    PreferredSupplierId INTEGER,
    SupplierSku TEXT,
    UnitCost REAL,
    Notes TEXT,
    Active INTEGER NOT NULL DEFAULT 1,
    FOREIGN KEY(PreferredSupplierId) REFERENCES Suppliers(Id)
);

CREATE TABLE IF NOT EXISTS InventoryTransactions (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    TimestampUtc TEXT NOT NULL,
    Sku TEXT NOT NULL,
    QuantityDelta REAL NOT NULL,
    Reason TEXT NOT NULL,
    ReferenceType TEXT,
    ReferenceId INTEGER,
    Notes TEXT,
    UserName TEXT
);

CREATE TABLE IF NOT EXISTS ProductComponents (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ParentCatalogSku TEXT NOT NULL,
    ComponentSku TEXT NOT NULL,
    ComponentName TEXT NOT NULL,
    ComponentType TEXT NOT NULL DEFAULT 'Component',
    QtyPerParent REAL NOT NULL DEFAULT 1,
    Notes TEXT,
    Active INTEGER NOT NULL DEFAULT 1
);

CREATE INDEX IF NOT EXISTS IX_ProductComponents_ParentCatalogSku ON ProductComponents(ParentCatalogSku);
CREATE INDEX IF NOT EXISTS IX_ProductComponents_ComponentSku ON ProductComponents(ComponentSku);

CREATE TABLE IF NOT EXISTS AimsSalesCache (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    ExternalId TEXT NOT NULL UNIQUE,
    OrderId TEXT,
    Source TEXT NOT NULL,
    OccurredAtUtc TEXT,
    GrossAmount REAL,
    Currency TEXT,
    Status TEXT,
    SkuSummary TEXT,
    RawJson TEXT NOT NULL,
    SyncedAtUtc TEXT NOT NULL
);

CREATE INDEX IF NOT EXISTS IX_AimsSalesCache_OccurredAtUtc ON AimsSalesCache(OccurredAtUtc DESC);
CREATE INDEX IF NOT EXISTS IX_AimsSalesCache_OrderId ON AimsSalesCache(OrderId);

CREATE TABLE IF NOT EXISTS SyncRuns (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    SyncType TEXT NOT NULL,
    StartedAtUtc TEXT NOT NULL,
    CompletedAtUtc TEXT,
    Succeeded INTEGER NOT NULL DEFAULT 0,
    ItemCount INTEGER NOT NULL DEFAULT 0,
    Message TEXT,
    DetailsJson TEXT
);

CREATE INDEX IF NOT EXISTS IX_SyncRuns_SyncType_StartedAtUtc ON SyncRuns(SyncType, StartedAtUtc DESC);

CREATE TABLE IF NOT EXISTS LocalAuthRoles (
    RoleSlug TEXT PRIMARY KEY,
    RoleName TEXT NOT NULL,
    CapabilitiesJson TEXT NOT NULL DEFAULT '[]',
    Source TEXT,
    SyncedAtUtc TEXT
);

CREATE TABLE IF NOT EXISTS LocalAuthAccounts (
    AccountKey TEXT PRIMARY KEY,
    DisplayName TEXT NOT NULL,
    UserName TEXT,
    Email TEXT,
    PrimaryRoleSlug TEXT NOT NULL,
    RolesJson TEXT NOT NULL DEFAULT '[]',
    Source TEXT,
    SyncedAtUtc TEXT,
    RemoteUserId INTEGER,
    IsSetupAccount INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS LocalIntegrationSettings (
    Section TEXT PRIMARY KEY,
    JsonValue TEXT NOT NULL,
    UpdatedAtUtc TEXT NOT NULL
);
";
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = ddl;
            await cmd.ExecuteNonQueryAsync();

            await EnsureColumnExistsAsync(connection, "Lasers", "ControllerType", "TEXT NOT NULL DEFAULT 'Generic'");
            await EnsureColumnExistsAsync(connection, "Lasers", "MachineVendor", "TEXT");
            await EnsureColumnExistsAsync(connection, "Lasers", "MachineModel", "TEXT");
            await EnsureColumnExistsAsync(connection, "Lasers", "Notes", "TEXT");
            await EnsureColumnExistsAsync(connection, "Lasers", "RequiresManagedFile", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "CatalogSku", "TEXT");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "WooId", "INTEGER");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "StoredRelativePath", "TEXT");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "OriginalFileName", "TEXT");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "FileSizeBytes", "INTEGER");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "Revision", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "IsDefaultForCatalogItem", "INTEGER NOT NULL DEFAULT 1");
            await EnsureColumnExistsAsync(connection, "ManufacturingFiles", "UpdatedAtUtc", "TEXT");
            await EnsureColumnExistsAsync(connection, "InventoryItems", "PreferredSupplierId", "INTEGER");
            await EnsureColumnExistsAsync(connection, "InventoryItems", "SupplierSku", "TEXT");
            await EnsureColumnExistsAsync(connection, "InventoryItems", "UnitCost", "REAL");
            await EnsureColumnExistsAsync(connection, "InventoryItems", "Notes", "TEXT");

            await EnsureIndexExistsAsync(connection, "IX_ManufacturingFiles_CatalogSku", "ManufacturingFiles", "CatalogSku");
            await EnsureIndexExistsAsync(connection, "IX_ManufacturingFiles_WooId", "ManufacturingFiles", "WooId");
            await EnsureIndexExistsAsync(connection, "IX_InventoryItems_PreferredSupplierId", "InventoryItems", "PreferredSupplierId");
            await SeedDefaultProductionTargetAsync(connection);

            if (additionalInitializer != null)
                await additionalInitializer(GetConnectionString());
        }

        public async Task<bool> RunIfFirstTimeAsync(Func<string, Task>? additionalInitializer = null)
        {
            if (File.Exists(_markerFilePath)) return false;
            await InitializeTablesAsync(additionalInitializer);
            var markerDir = Path.GetDirectoryName(_markerFilePath);
            if (!string.IsNullOrEmpty(markerDir) && !Directory.Exists(markerDir))
                Directory.CreateDirectory(markerDir);
            await File.WriteAllTextAsync(_markerFilePath, DateTime.UtcNow.ToString("o"));
            return true;
        }

        private static async Task EnsureColumnExistsAsync(SqliteConnection connection, string tableName, string columnName, string columnDefinition)
        {
            await using var checkCmd = connection.CreateCommand();
            checkCmd.CommandText = $"PRAGMA table_info({tableName})";
            await using var reader = await checkCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }

            await using var alterCmd = connection.CreateCommand();
            alterCmd.CommandText = $"ALTER TABLE {tableName} ADD COLUMN {columnName} {columnDefinition}";
            await alterCmd.ExecuteNonQueryAsync();
        }

        private static async Task EnsureIndexExistsAsync(SqliteConnection connection, string indexName, string tableName, string columns)
        {
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = $"CREATE INDEX IF NOT EXISTS {indexName} ON {tableName}({columns})";
            await cmd.ExecuteNonQueryAsync();
        }

        private static async Task SeedDefaultProductionTargetAsync(SqliteConnection connection)
        {
            await using var countCmd = connection.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM Lasers";
            var existingCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync() ?? 0);

            if (existingCount == 0)
            {
                await using var insertCmd = connection.CreateCommand();
                insertCmd.CommandText = @"
INSERT INTO Lasers (Name, IpAddress, Port, InUse, ControllerType, MachineVendor, MachineModel, Notes, RequiresManagedFile)
VALUES (@name, @ipAddress, @port, 0, @controllerType, @machineVendor, @machineModel, @notes, @requiresManagedFile);";
                insertCmd.Parameters.AddWithValue("@name", "OMTech Production 1");
                insertCmd.Parameters.AddWithValue("@ipAddress", "192.168.1.100");
                insertCmd.Parameters.AddWithValue("@port", 50200);
                insertCmd.Parameters.AddWithValue("@controllerType", "Ruida");
                insertCmd.Parameters.AddWithValue("@machineVendor", "OMTech");
                insertCmd.Parameters.AddWithValue("@machineModel", "Ruida controller");
                insertCmd.Parameters.AddWithValue("@notes", "Seeded first production target for the OMTech / Ruida setup. Update the IP if needed.");
                insertCmd.Parameters.AddWithValue("@requiresManagedFile", 1);
                await insertCmd.ExecuteNonQueryAsync();
                return;
            }

            await using var normalizeCmd = connection.CreateCommand();
            normalizeCmd.CommandText = @"
UPDATE Lasers
SET ControllerType = CASE WHEN ControllerType IS NULL OR TRIM(ControllerType) = '' OR ControllerType = 'Generic' THEN 'Ruida' ELSE ControllerType END,
    MachineVendor = CASE WHEN MachineVendor IS NULL OR TRIM(MachineVendor) = '' THEN 'OMTech' ELSE MachineVendor END,
    MachineModel = CASE WHEN MachineModel IS NULL OR TRIM(MachineModel) = '' THEN 'Ruida controller' ELSE MachineModel END,
    RequiresManagedFile = 1,
    Notes = CASE WHEN Notes IS NULL OR TRIM(Notes) = '' THEN 'Prepared for the first OMTech / Ruida production target.' ELSE Notes END
WHERE Id = (SELECT Id FROM Lasers ORDER BY Id LIMIT 1);";
            await normalizeCmd.ExecuteNonQueryAsync();
        }
    }
}
