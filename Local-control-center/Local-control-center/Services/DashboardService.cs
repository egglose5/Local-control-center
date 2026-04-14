using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class DashboardService
    {
        private readonly Initializer _initializer;
        private readonly ActivityLogService _activityLog;
        private readonly ButtonSettingsService _buttonSettings;
        private readonly RunService _runService;

        public DashboardService(
            Initializer initializer,
            ActivityLogService activityLog,
            ButtonSettingsService buttonSettings,
            RunService runService)
        {
            _initializer = initializer;
            _activityLog = activityLog;
            _buttonSettings = buttonSettings;
            _runService = runService;
        }

        public async Task<DashboardSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            var snapshot = new DashboardSnapshot
            {
                ButtonSettings = await _buttonSettings.GetAsync(),
                ActivityLogs = await _activityLog.GetRecentAsync(10),
                RecentRuns = await _runService.GetRecentRunsAsync(5)
            };

            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            snapshot.Lasers = await LoadLasersAsync(connection, cancellationToken);
            snapshot.Products = await LoadProductsAsync(connection, cancellationToken);
            snapshot.Stats = await LoadProductionStatsAsync(connection, cancellationToken);
            snapshot.ManufacturingFiles = await LoadManufacturingFilesAsync(connection, cancellationToken);

            return snapshot;
        }

        public async Task AddLaserAsync(NewLaserRequest request, string? userName, string? remoteIp, CancellationToken cancellationToken = default)
        {
            await using var connection = new SqliteConnection(_initializer.GetConnectionString());
            await connection.OpenAsync(cancellationToken);

            const string sql = @"INSERT INTO Lasers (Name, IpAddress, Port, InUse, ControllerType, MachineVendor, MachineModel, Notes, RequiresManagedFile)
                                 VALUES (@name, @ip, @port, 0, @controllerType, @machineVendor, @machineModel, @notes, @requiresManagedFile)";

            await using var cmd = new SqliteCommand(sql, connection);
            cmd.Parameters.AddWithValue("@name", request.Name.Trim());
            cmd.Parameters.AddWithValue("@ip", request.IpAddress.Trim());
            cmd.Parameters.AddWithValue("@port", request.Port);
            cmd.Parameters.AddWithValue("@controllerType", string.IsNullOrWhiteSpace(request.ControllerType) ? "Ruida" : request.ControllerType.Trim());
            cmd.Parameters.AddWithValue("@machineVendor", string.IsNullOrWhiteSpace(request.MachineVendor) ? "OMTech" : request.MachineVendor.Trim());
            cmd.Parameters.AddWithValue("@machineModel", string.IsNullOrWhiteSpace(request.MachineModel) ? DBNull.Value : request.MachineModel.Trim());
            cmd.Parameters.AddWithValue("@notes", string.IsNullOrWhiteSpace(request.Notes) ? DBNull.Value : request.Notes.Trim());
            cmd.Parameters.AddWithValue("@requiresManagedFile", request.RequiresManagedFile ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(cancellationToken);

            await _activityLog.LogAsync(
                "LaserAdded",
                $"Production target '{request.Name}' ({request.IpAddress}:{request.Port}, {request.MachineVendor} / {request.ControllerType}) added",
                userName,
                remoteIp);
        }

        private static async Task<List<Laser>> LoadLasersAsync(SqliteConnection connection, CancellationToken cancellationToken)
        {
            var result = new List<Laser>();
            const string sql = @"SELECT Id, Name, IpAddress, Port, InUse, ControllerType, MachineVendor, MachineModel, Notes, RequiresManagedFile
                                 FROM Lasers
                                 ORDER BY Name";

            await using var cmd = new SqliteCommand(sql, connection);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new Laser
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    IpAddress = reader.GetString(2),
                    Port = reader.GetInt32(3),
                    InUse = reader.GetInt32(4) == 1,
                    ControllerType = reader.IsDBNull(5) ? "Generic" : reader.GetString(5),
                    MachineVendor = reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    MachineModel = reader.IsDBNull(7) ? null : reader.GetString(7),
                    Notes = reader.IsDBNull(8) ? null : reader.GetString(8),
                    RequiresManagedFile = reader.IsDBNull(9) || reader.GetInt32(9) == 1
                });
            }

            return result;
        }

        private static async Task<List<DashboardCatalogProductSummary>> LoadProductsAsync(SqliteConnection connection, CancellationToken cancellationToken)
        {
            var result = new List<DashboardCatalogProductSummary>();
            const string sql = "SELECT Id, WooId, Sku, Name, Price, Status, StockQuantity, ManageStock, TimeCreated FROM ProducedProduct ORDER BY TimeCreated DESC LIMIT 50";

            await using var cmd = new SqliteCommand(sql, connection);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new DashboardCatalogProductSummary
                {
                    Id = reader.GetInt32(0),
                    WooId = reader.IsDBNull(1) ? null : reader.GetInt32(1),
                    Sku = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Name = reader.GetString(3),
                    Price = reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                    Status = reader.IsDBNull(5) ? null : reader.GetString(5),
                    StockQuantity = reader.IsDBNull(6) ? null : reader.GetInt32(6),
                    ManageStock = reader.GetInt32(7) == 1,
                    CreatedDate = reader.IsDBNull(8) ? null : DateTime.Parse(reader.GetString(8))
                });
            }

            return result;
        }

        private static async Task<DashboardStats> LoadProductionStatsAsync(SqliteConnection connection, CancellationToken cancellationToken)
        {
            const string sql = @"SELECT COUNT(*) as TotalProducts,
                COUNT(CASE WHEN Status = 'publish' THEN 1 END) as PublishedProducts,
                COUNT(CASE WHEN Status = 'draft' THEN 1 END) as DraftProducts,
                COUNT(CASE WHEN Status IS NULL OR Status = '' THEN 1 END) as NoStatusProducts,
                AVG(Price) as AvgPrice,
                SUM(StockQuantity) as TotalStock
                FROM ProducedProduct";

            await using var cmd = new SqliteCommand(sql, connection);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                return new DashboardStats
                {
                    TotalProducts = reader.GetInt32(0),
                    PublishedProducts = reader.GetInt32(1),
                    DraftProducts = reader.GetInt32(2),
                    NoStatusProducts = reader.GetInt32(3),
                    AvgPrice = reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                    TotalStock = reader.IsDBNull(5) ? null : reader.GetInt32(5)
                };
            }

            return new DashboardStats();
        }

        private static async Task<List<ManufacturingFile>> LoadManufacturingFilesAsync(SqliteConnection connection, CancellationToken cancellationToken)
        {
            var result = new List<ManufacturingFile>();
            await using var cmd = new SqliteCommand(
                "SELECT Id, LogicalName, StoredRelativePath FROM ManufacturingFiles WHERE Active=1 ORDER BY LogicalName",
                connection);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                result.Add(new ManufacturingFile
                {
                    Id = reader.GetInt32(0),
                    LogicalName = reader.GetString(1),
                    StoredRelativePath = reader.IsDBNull(2) ? null : reader.GetString(2)
                });
            }

            return result;
        }
    }

    public sealed class DashboardSnapshot
    {
        public List<Laser> Lasers { get; set; } = new();
        public List<DashboardCatalogProductSummary> Products { get; set; } = new();
        public DashboardStats Stats { get; set; } = new();
        public List<ActivityLog> ActivityLogs { get; set; } = new();
        public List<ManufacturingFile> ManufacturingFiles { get; set; } = new();
        public List<Run> RecentRuns { get; set; } = new();
        public ButtonSettings ButtonSettings { get; set; } = new();
    }

    public sealed class DashboardCatalogProductSummary
    {
        public int Id { get; set; }
        public int? WooId { get; set; }
        public string? Sku { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal? Price { get; set; }
        public string? Status { get; set; }
        public int? StockQuantity { get; set; }
        public bool ManageStock { get; set; }
        public DateTime? CreatedDate { get; set; }
    }

    public sealed class DashboardStats
    {
        public int TotalProducts { get; set; }
        public int PublishedProducts { get; set; }
        public int DraftProducts { get; set; }
        public int NoStatusProducts { get; set; }
        public decimal? AvgPrice { get; set; }
        public int? TotalStock { get; set; }
    }

    public sealed class NewLaserRequest
    {
        public string Name { get; set; } = "OMTech Production 1";
        public string IpAddress { get; set; } = "192.168.1.100";
        public int Port { get; set; } = 50200;
        public string ControllerType { get; set; } = "Ruida";
        public string MachineVendor { get; set; } = "OMTech";
        public string? MachineModel { get; set; } = "Ruida controller";
        public string? Notes { get; set; } = "Primary OMTech / Ruida production target";
        public bool RequiresManagedFile { get; set; } = true;
    }
}
