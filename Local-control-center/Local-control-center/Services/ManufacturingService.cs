using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class ManufacturingService
    {
        private readonly Initializer _initializer;
        private readonly ActivityLogService _activityLog;
        private readonly MachineFileService _machineFileService;

        public ManufacturingService(
            Initializer initializer,
            ActivityLogService activityLog,
            MachineFileService machineFileService)
        {
            _initializer = initializer;
            _activityLog = activityLog;
            _machineFileService = machineFileService;
        }

        public async Task<List<ManufacturingFile>> GetFilesAsync(CancellationToken cancellationToken = default)
        {
            var files = new List<ManufacturingFile>();

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT mf.Id, mf.LogicalName, mf.SourcePath, mf.CatalogSku, mf.WooId,
                                       mf.StoredRelativePath, mf.Revision, mf.IsDefaultForCatalogItem,
                                       mf.Active, mf.CreatedAtUtc,
                                       (SELECT GROUP_CONCAT(InputSku || ' × ' || QtyPerRun, ', ')
                                          FROM ManufacturingFileInputs fi
                                         WHERE fi.ManufacturingFileId = mf.Id) AS ExpectedInputs,
                                       (SELECT GROUP_CONCAT(OutputSku || ' × ' || QtyPerRun, ', ')
                                          FROM ManufacturingFileOutputs fo
                                         WHERE fo.ManufacturingFileId = mf.Id) AS ExpectedOutputs
                                FROM ManufacturingFiles mf
                                ORDER BY COALESCE(mf.CatalogSku, mf.LogicalName), mf.Revision DESC, mf.LogicalName";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                files.Add(new ManufacturingFile
                {
                    Id = reader.GetInt32(0),
                    LogicalName = reader.GetString(1),
                    SourcePath = reader.IsDBNull(2) ? null : reader.GetString(2),
                    CatalogSku = reader.IsDBNull(3) ? null : reader.GetString(3),
                    WooId = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                    StoredRelativePath = reader.IsDBNull(5) ? null : reader.GetString(5),
                    Revision = reader.IsDBNull(6) ? 1 : reader.GetInt32(6),
                    IsDefaultForCatalogItem = !reader.IsDBNull(7) && reader.GetInt32(7) == 1,
                    Active = reader.GetInt32(8) == 1,
                    CreatedAtUtc = DateTime.Parse(reader.GetString(9)),
                    ExpectedInputsSummary = reader.IsDBNull(10) ? null : reader.GetString(10),
                    ExpectedOutputsSummary = reader.IsDBNull(11) ? null : reader.GetString(11)
                });
            }

            return files;
        }

        public async Task<ManufacturingFile> GetFileAsync(int? id, CancellationToken cancellationToken = default)
        {
            var file = new ManufacturingFile();
            if (!id.HasValue || id.Value <= 0)
            {
                return file;
            }

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT Id, LogicalName, SourcePath, FileHash, CatalogSku, WooId,
                                           StoredRelativePath, OriginalFileName, FileSizeBytes, Revision,
                                           IsDefaultForCatalogItem, Active, CreatedAtUtc, UpdatedAtUtc
                                    FROM ManufacturingFiles
                                    WHERE Id=@id";
                cmd.Parameters.AddWithValue("@id", id.Value);
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
                if (await reader.ReadAsync(cancellationToken))
                {
                    file = new ManufacturingFile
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
                        Active = reader.GetInt32(11) == 1,
                        CreatedAtUtc = DateTime.Parse(reader.GetString(12)),
                        UpdatedAtUtc = reader.IsDBNull(13) ? null : DateTime.Parse(reader.GetString(13))
                    };
                }
            }

            if (file.Id > 0)
            {
                file.Inputs = await LoadInputsAsync(conn, file.Id, cancellationToken);
                file.Outputs = await LoadOutputsAsync(conn, file.Id, cancellationToken);
            }

            return file;
        }

        public async Task<int> SaveFileAsync(ManufacturingFile file, string? userName, string? remoteIp, CancellationToken cancellationToken = default)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            if (file.Id > 0)
            {
                await LoadExistingMetadataAsync(conn, file, file.Id, cancellationToken);
            }

            file.CatalogSku = string.IsNullOrWhiteSpace(file.CatalogSku)
                ? file.Outputs.FirstOrDefault(o => !string.IsNullOrWhiteSpace(o.OutputSku))?.OutputSku?.Trim()
                : file.CatalogSku.Trim();
            file.Revision = file.Revision <= 0 ? 1 : file.Revision;

            if (!string.IsNullOrWhiteSpace(file.SourcePath))
            {
                var managedFile = await _machineFileService.ImportFromPathAsync(file.SourcePath, file.CatalogSku, file.Revision, cancellationToken);
                if (managedFile == null && string.IsNullOrWhiteSpace(file.StoredRelativePath))
                {
                    throw new InvalidOperationException("The source file could not be found from this machine. Provide a reachable local path or clear the field.");
                }

                if (managedFile != null)
                {
                    file.StoredRelativePath = managedFile.StoredRelativePath;
                    file.OriginalFileName = managedFile.OriginalFileName;
                    file.FileHash = managedFile.FileHash;
                    file.FileSizeBytes = managedFile.FileSizeBytes;
                }
            }

            var now = DateTime.UtcNow.ToString("o");
            int fileId;
            if (file.Id == 0)
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"INSERT INTO ManufacturingFiles (
                                        LogicalName, SourcePath, FileHash, CatalogSku, WooId,
                                        StoredRelativePath, OriginalFileName, FileSizeBytes, Revision,
                                        IsDefaultForCatalogItem, Active, CreatedAtUtc, UpdatedAtUtc)
                                    VALUES (
                                        @name, @path, @hash, @catalogSku, @wooId,
                                        @storedPath, @originalFileName, @fileSizeBytes, @revision,
                                        @isDefault, 1, @createdAt, @updatedAt);
                                    SELECT last_insert_rowid();";
                AddHeaderParameters(cmd, file, now);
                fileId = Convert.ToInt32(await cmd.ExecuteScalarAsync(cancellationToken));
            }
            else
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"UPDATE ManufacturingFiles
                                    SET LogicalName=@name,
                                        SourcePath=@path,
                                        FileHash=@hash,
                                        CatalogSku=@catalogSku,
                                        WooId=@wooId,
                                        StoredRelativePath=@storedPath,
                                        OriginalFileName=@originalFileName,
                                        FileSizeBytes=@fileSizeBytes,
                                        Revision=@revision,
                                        IsDefaultForCatalogItem=@isDefault,
                                        Active=@active,
                                        UpdatedAtUtc=@updatedAt
                                    WHERE Id=@id";
                AddHeaderParameters(cmd, file, now);
                cmd.Parameters.AddWithValue("@active", file.Active ? 1 : 0);
                cmd.Parameters.AddWithValue("@id", file.Id);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
                fileId = file.Id;

                await using (var delIn = conn.CreateCommand())
                {
                    delIn.CommandText = "DELETE FROM ManufacturingFileInputs WHERE ManufacturingFileId=@id";
                    delIn.Parameters.AddWithValue("@id", fileId);
                    await delIn.ExecuteNonQueryAsync(cancellationToken);
                }

                await using (var delOut = conn.CreateCommand())
                {
                    delOut.CommandText = "DELETE FROM ManufacturingFileOutputs WHERE ManufacturingFileId=@id";
                    delOut.Parameters.AddWithValue("@id", fileId);
                    await delOut.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            foreach (var input in file.Inputs.Where(i => !string.IsNullOrWhiteSpace(i.InputSku)))
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO ManufacturingFileInputs (ManufacturingFileId, InputSku, QtyPerRun, Notes) VALUES (@fid, @sku, @qty, @notes)";
                cmd.Parameters.AddWithValue("@fid", fileId);
                cmd.Parameters.AddWithValue("@sku", input.InputSku.Trim());
                cmd.Parameters.AddWithValue("@qty", input.QtyPerRun);
                cmd.Parameters.AddWithValue("@notes", (object?)input.Notes ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var output in file.Outputs.Where(o => !string.IsNullOrWhiteSpace(o.OutputSku)))
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "INSERT INTO ManufacturingFileOutputs (ManufacturingFileId, OutputSku, QtyPerRun, Notes) VALUES (@fid, @sku, @qty, @notes)";
                cmd.Parameters.AddWithValue("@fid", fileId);
                cmd.Parameters.AddWithValue("@sku", output.OutputSku.Trim());
                cmd.Parameters.AddWithValue("@qty", output.QtyPerRun);
                cmd.Parameters.AddWithValue("@notes", (object?)output.Notes ?? DBNull.Value);
                await cmd.ExecuteNonQueryAsync(cancellationToken);
            }

            if (file.IsDefaultForCatalogItem && !string.IsNullOrWhiteSpace(file.CatalogSku))
            {
                await using var defaultCmd = conn.CreateCommand();
                defaultCmd.CommandText = @"UPDATE ManufacturingFiles
                                          SET IsDefaultForCatalogItem = CASE WHEN Id=@id THEN 1 ELSE 0 END
                                          WHERE CatalogSku=@catalogSku";
                defaultCmd.Parameters.AddWithValue("@id", fileId);
                defaultCmd.Parameters.AddWithValue("@catalogSku", file.CatalogSku);
                await defaultCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            if (file.IsDefaultForCatalogItem)
            {
                await UpdateProducedProductLinkAsync(conn, file.CatalogSku, file.WooId, file.StoredRelativePath ?? file.SourcePath, cancellationToken);
            }

            await _activityLog.LogAsync(
                "ManufacturingFileSaved",
                $"File '{file.LogicalName}' saved (id={fileId}, sku={file.CatalogSku ?? "unlinked"}, managed={(file.HasManagedFile ? "yes" : "no")})",
                userName,
                remoteIp);

            return fileId;
        }

        public async Task DeactivateFileAsync(int id, string? userName, string? remoteIp, CancellationToken cancellationToken = default)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE ManufacturingFiles SET Active=0 WHERE Id=@id";
            cmd.Parameters.AddWithValue("@id", id);
            await cmd.ExecuteNonQueryAsync(cancellationToken);
            await _activityLog.LogAsync("ManufacturingFileDeleted", $"File {id} deactivated", userName, remoteIp);
        }

        private static void AddHeaderParameters(SqliteCommand cmd, ManufacturingFile file, string now)
        {
            cmd.Parameters.AddWithValue("@name", file.LogicalName.Trim());
            cmd.Parameters.AddWithValue("@path", (object?)file.SourcePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@hash", (object?)file.FileHash ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@catalogSku", (object?)file.CatalogSku ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@wooId", (object?)file.WooId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@storedPath", (object?)file.StoredRelativePath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@originalFileName", (object?)file.OriginalFileName ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@fileSizeBytes", (object?)file.FileSizeBytes ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@revision", file.Revision);
            cmd.Parameters.AddWithValue("@isDefault", file.IsDefaultForCatalogItem ? 1 : 0);
            cmd.Parameters.AddWithValue("@createdAt", file.CreatedAtUtc == default ? now : file.CreatedAtUtc.ToString("o"));
            cmd.Parameters.AddWithValue("@updatedAt", now);
        }

        private static async Task LoadExistingMetadataAsync(SqliteConnection conn, ManufacturingFile file, int id, CancellationToken cancellationToken)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT SourcePath, FileHash, CatalogSku, WooId, StoredRelativePath, OriginalFileName,
                                       FileSizeBytes, Revision, IsDefaultForCatalogItem, Active, CreatedAtUtc
                                FROM ManufacturingFiles WHERE Id=@id";
            cmd.Parameters.AddWithValue("@id", id);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return;
            }

            file.SourcePath ??= reader.IsDBNull(0) ? null : reader.GetString(0);
            file.FileHash ??= reader.IsDBNull(1) ? null : reader.GetString(1);
            file.CatalogSku ??= reader.IsDBNull(2) ? null : reader.GetString(2);
            file.WooId ??= reader.IsDBNull(3) ? null : reader.GetInt32(3);
            file.StoredRelativePath ??= reader.IsDBNull(4) ? null : reader.GetString(4);
            file.OriginalFileName ??= reader.IsDBNull(5) ? null : reader.GetString(5);
            file.FileSizeBytes ??= reader.IsDBNull(6) ? null : reader.GetInt64(6);
            if (file.Revision <= 0 && !reader.IsDBNull(7))
            {
                file.Revision = reader.GetInt32(7);
            }

            if (!reader.IsDBNull(8))
            {
                file.IsDefaultForCatalogItem = reader.GetInt32(8) == 1;
            }

            file.Active = !reader.IsDBNull(9) && reader.GetInt32(9) == 1;
            if (file.CreatedAtUtc == default && !reader.IsDBNull(10))
            {
                file.CreatedAtUtc = DateTime.Parse(reader.GetString(10));
            }
        }

        private static async Task<List<ManufacturingFileInput>> LoadInputsAsync(SqliteConnection conn, int fileId, CancellationToken cancellationToken)
        {
            var inputs = new List<ManufacturingFileInput>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, InputSku, QtyPerRun, Notes FROM ManufacturingFileInputs WHERE ManufacturingFileId=@id";
            cmd.Parameters.AddWithValue("@id", fileId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                inputs.Add(new ManufacturingFileInput
                {
                    Id = reader.GetInt32(0),
                    ManufacturingFileId = fileId,
                    InputSku = reader.GetString(1),
                    QtyPerRun = reader.GetDecimal(2),
                    Notes = reader.IsDBNull(3) ? null : reader.GetString(3)
                });
            }

            return inputs;
        }

        private static async Task<List<ManufacturingFileOutput>> LoadOutputsAsync(SqliteConnection conn, int fileId, CancellationToken cancellationToken)
        {
            var outputs = new List<ManufacturingFileOutput>();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, OutputSku, QtyPerRun, Notes FROM ManufacturingFileOutputs WHERE ManufacturingFileId=@id";
            cmd.Parameters.AddWithValue("@id", fileId);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                outputs.Add(new ManufacturingFileOutput
                {
                    Id = reader.GetInt32(0),
                    ManufacturingFileId = fileId,
                    OutputSku = reader.GetString(1),
                    QtyPerRun = reader.GetDecimal(2),
                    Notes = reader.IsDBNull(3) ? null : reader.GetString(3)
                });
            }

            return outputs;
        }

        private static async Task UpdateProducedProductLinkAsync(SqliteConnection conn, string? catalogSku, int? wooId, string? productionFile, CancellationToken cancellationToken)
        {
            var clauses = new List<string>();
            await using var cmd = conn.CreateCommand();

            if (!string.IsNullOrWhiteSpace(catalogSku))
            {
                clauses.Add("Sku=@sku");
                cmd.Parameters.AddWithValue("@sku", catalogSku);
            }

            if (wooId.HasValue)
            {
                clauses.Add("WooId=@wooId");
                cmd.Parameters.AddWithValue("@wooId", wooId.Value);
            }

            if (clauses.Count == 0)
            {
                return;
            }

            cmd.CommandText = $@"UPDATE ProducedProduct
                                 SET ProductionFile=@productionFile,
                                     UpdatedAt=@updatedAt
                                 WHERE {string.Join(" OR ", clauses)}";
            cmd.Parameters.AddWithValue("@productionFile", (object?)productionFile ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@updatedAt", DateTime.UtcNow.ToString("o"));
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }
    }
}
