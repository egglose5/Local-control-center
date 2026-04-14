using System.Text.Json;
using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class ProductionTargetService
    {
        private readonly Initializer _initializer;
        private readonly MachineFileService _machineFileService;

        public ProductionTargetService(Initializer initializer, MachineFileService machineFileService)
        {
            _initializer = initializer;
            _machineFileService = machineFileService;
        }

        public async Task<PreparedProductionTarget?> PrepareDispatchPackageAsync(
            int runId,
            int manufacturingFileId,
            int? laserId,
            int runCount,
            string? operatorName,
            CancellationToken cancellationToken = default)
        {
            if (!laserId.HasValue || laserId.Value <= 0)
            {
                return null;
            }

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            var laser = await LoadLaserAsync(conn, laserId.Value, cancellationToken)
                ?? throw new InvalidOperationException("The selected production target could not be found.");

            var file = await LoadManufacturingFileAsync(conn, manufacturingFileId, cancellationToken)
                ?? throw new InvalidOperationException("The selected manufacturing file could not be found.");

            var candidatePath = !string.IsNullOrWhiteSpace(file.StoredRelativePath)
                ? file.StoredRelativePath
                : file.SourcePath;

            if (laser.RequiresManagedFile && string.IsNullOrWhiteSpace(file.StoredRelativePath))
            {
                throw new InvalidOperationException($"{laser.Name} requires a stored managed machine file. Re-save the manufacturing file so the managed copy is available before firing.");
            }

            var resolvedPath = _machineFileService.TryResolveAbsolutePath(candidatePath);
            if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            {
                throw new InvalidOperationException($"The machine file for '{file.LogicalName}' is missing from local storage. Re-save the manufacturing job before firing this target.");
            }

            var queueRoot = Path.Combine(AppContext.BaseDirectory, "Data", "ProductionQueue");
            Directory.CreateDirectory(queueRoot);

            var dispatchDirectory = Path.Combine(queueRoot, $"run-{runId:D6}");
            Directory.CreateDirectory(dispatchDirectory);

            var queuedFileName = Path.GetFileName(resolvedPath);
            var queuedFilePath = Path.Combine(dispatchDirectory, queuedFileName);
            File.Copy(resolvedPath, queuedFilePath, overwrite: true);

            var manifestPath = Path.Combine(dispatchDirectory, "dispatch.json");
            var payload = new
            {
                runId,
                preparedAtUtc = DateTime.UtcNow.ToString("O"),
                operatorName,
                runCount = Math.Max(1, runCount),
                target = new
                {
                    laser.Id,
                    laser.Name,
                    laser.MachineVendor,
                    laser.MachineModel,
                    laser.ControllerType,
                    laser.IpAddress,
                    laser.Port,
                    laser.RequiresManagedFile
                },
                manufacturingFile = new
                {
                    file.Id,
                    file.LogicalName,
                    file.CatalogSku,
                    file.Revision,
                    file.StoredRelativePath,
                    file.OriginalFileName,
                    file.FileHash
                }
            };

            await File.WriteAllTextAsync(
                manifestPath,
                JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }),
                cancellationToken);

            return new PreparedProductionTarget
            {
                RunId = runId,
                LaserId = laser.Id,
                LaserName = laser.Name,
                MachineVendor = laser.MachineVendor,
                ControllerType = laser.ControllerType,
                Endpoint = $"{laser.IpAddress}:{laser.Port}",
                ManagedSourcePath = resolvedPath,
                QueuedFilePath = queuedFilePath,
                ManifestPath = manifestPath,
                ManufacturingFileName = file.LogicalName
            };
        }

        private static async Task<Laser?> LoadLaserAsync(SqliteConnection conn, int laserId, CancellationToken cancellationToken)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, Name, IpAddress, Port, InUse, ControllerType, MachineVendor, MachineModel, Notes, RequiresManagedFile
FROM Lasers
WHERE Id=@id";
            cmd.Parameters.AddWithValue("@id", laserId);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            return new Laser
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
            };
        }

        private static async Task<ManufacturingFile?> LoadManufacturingFileAsync(SqliteConnection conn, int manufacturingFileId, CancellationToken cancellationToken)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
SELECT Id, LogicalName, SourcePath, FileHash, CatalogSku, WooId,
       StoredRelativePath, OriginalFileName, FileSizeBytes, Revision,
       IsDefaultForCatalogItem, Active, CreatedAtUtc, UpdatedAtUtc
FROM ManufacturingFiles
WHERE Id=@id AND Active=1";
            cmd.Parameters.AddWithValue("@id", manufacturingFileId);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            return new ManufacturingFile
            {
                Id = reader.GetInt32(0),
                LogicalName = reader.GetString(1),
                SourcePath = reader.IsDBNull(2) ? null : reader.GetString(2),
                FileHash = reader.IsDBNull(3) ? null : reader.GetString(3),
                CatalogSku = reader.IsDBNull(4) ? null : reader.GetString(4),
                WooId = reader.IsDBNull(5) ? null : reader.GetInt32(5),
                StoredRelativePath = reader.IsDBNull(6) ? null : reader.GetString(6),
                OriginalFileName = reader.IsDBNull(7) ? null : reader.GetString(7),
                FileSizeBytes = reader.IsDBNull(8) ? null : reader.GetInt64(8),
                Revision = reader.IsDBNull(9) ? 1 : reader.GetInt32(9),
                IsDefaultForCatalogItem = !reader.IsDBNull(10) && reader.GetInt32(10) == 1,
                Active = !reader.IsDBNull(11) && reader.GetInt32(11) == 1,
                CreatedAtUtc = reader.IsDBNull(12) ? DateTime.UtcNow : DateTime.Parse(reader.GetString(12)),
                UpdatedAtUtc = reader.IsDBNull(13) ? null : DateTime.Parse(reader.GetString(13))
            };
        }
    }

    public sealed class PreparedProductionTarget
    {
        public int RunId { get; set; }
        public int LaserId { get; set; }
        public string LaserName { get; set; } = string.Empty;
        public string MachineVendor { get; set; } = string.Empty;
        public string ControllerType { get; set; } = string.Empty;
        public string Endpoint { get; set; } = string.Empty;
        public string ManagedSourcePath { get; set; } = string.Empty;
        public string QueuedFilePath { get; set; } = string.Empty;
        public string ManifestPath { get; set; } = string.Empty;
        public string ManufacturingFileName { get; set; } = string.Empty;
    }
}
