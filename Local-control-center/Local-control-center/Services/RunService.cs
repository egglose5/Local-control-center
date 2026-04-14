using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public class RunService
    {
        private readonly Initializer _initializer;
        private readonly InventoryService _inventory;
        private readonly ActivityLogService _activityLog;

        public RunService(Initializer initializer, InventoryService inventory, ActivityLogService activityLog)
        {
            _initializer = initializer;
            _inventory = inventory;
            _activityLog = activityLog;
        }

        public async Task<int> CreateRunAsync(int manufacturingFileId, int? laserId, int runCount, string? operatorName)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO Runs (ManufacturingFileId, LaserId, RunCountPlanned, RunCountActual, Status, CreatedAtUtc, Operator)
                                 VALUES (@mfid, @lid, @rcp, 0, 'Running', @ts, @op);
                                 SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("@mfid", manufacturingFileId);
            cmd.Parameters.AddWithValue("@lid", (object?)laserId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@rcp", runCount);
            cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
            cmd.Parameters.AddWithValue("@op", (object?)operatorName ?? DBNull.Value);
            var result = await cmd.ExecuteScalarAsync();
            var runId = Convert.ToInt32(result);

            if (laserId.HasValue)
            {
                await using var laserCmd = conn.CreateCommand();
                laserCmd.CommandText = "UPDATE Lasers SET InUse=1 WHERE Id=@id";
                laserCmd.Parameters.AddWithValue("@id", laserId.Value);
                await laserCmd.ExecuteNonQueryAsync();
            }

            return runId;
        }

        public async Task CompleteRunAsync(int runId, int actualCount, string? operatorName)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();

            await using var getCmd = conn.CreateCommand();
            getCmd.CommandText = "SELECT ManufacturingFileId, RunCountPlanned, LaserId FROM Runs WHERE Id = @id";
            getCmd.Parameters.AddWithValue("@id", runId);
            await using var r = await getCmd.ExecuteReaderAsync();
            if (!await r.ReadAsync()) return;
            int mfId = r.GetInt32(0);
            int planned = r.GetInt32(1);
            int? laserId = r.IsDBNull(2) ? null : r.GetInt32(2);
            r.Close();

            int finalCount = actualCount > 0 ? actualCount : planned;

            await PostInventoryForRunAsync(conn, runId, mfId, finalCount, operatorName);

            var completedAt = DateTime.UtcNow.ToString("o");
            await using var upd = conn.CreateCommand();
            upd.CommandText = @"UPDATE Runs
                               SET Status='Completed',
                                   RunCountActual=@ac,
                                   StartedAtUtc=COALESCE(StartedAtUtc, @ts),
                                   CompletedAtUtc=@ts
                               WHERE Id=@id";
            upd.Parameters.AddWithValue("@ac", finalCount);
            upd.Parameters.AddWithValue("@ts", completedAt);
            upd.Parameters.AddWithValue("@id", runId);
            await upd.ExecuteNonQueryAsync();

            if (laserId.HasValue)
            {
                await using var laserCmd = conn.CreateCommand();
                laserCmd.CommandText = "UPDATE Lasers SET InUse=0 WHERE Id=@id";
                laserCmd.Parameters.AddWithValue("@id", laserId.Value);
                await laserCmd.ExecuteNonQueryAsync();
            }

            await _activityLog.LogAsync("RunCompleted", $"Run {runId} completed with {finalCount} actual runs", operatorName);
        }

        public async Task FailRunAsync(int runId, string reason, string? operatorName)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();

            int? laserId = null;
            await using (var getCmd = conn.CreateCommand())
            {
                getCmd.CommandText = "SELECT LaserId FROM Runs WHERE Id = @id";
                getCmd.Parameters.AddWithValue("@id", runId);
                var value = await getCmd.ExecuteScalarAsync();
                if (value != null && value != DBNull.Value)
                {
                    laserId = Convert.ToInt32(value);
                }
            }

            var failedAt = DateTime.UtcNow.ToString("o");
            await using (var upd = conn.CreateCommand())
            {
                upd.CommandText = @"UPDATE Runs
                                   SET Status='Failed',
                                       StartedAtUtc=COALESCE(StartedAtUtc, @ts),
                                       CompletedAtUtc=@ts,
                                       Notes=@notes
                                   WHERE Id=@id";
                upd.Parameters.AddWithValue("@ts", failedAt);
                upd.Parameters.AddWithValue("@notes", reason);
                upd.Parameters.AddWithValue("@id", runId);
                await upd.ExecuteNonQueryAsync();
            }

            if (laserId.HasValue)
            {
                await using var laserCmd = conn.CreateCommand();
                laserCmd.CommandText = "UPDATE Lasers SET InUse=0 WHERE Id=@id";
                laserCmd.Parameters.AddWithValue("@id", laserId.Value);
                await laserCmd.ExecuteNonQueryAsync();
            }

            await _activityLog.LogAsync("RunFailed", $"Run {runId} failed: {reason}", operatorName);
        }

        private async Task PostInventoryForRunAsync(SqliteConnection conn, int runId, int mfId, int runCount, string? operatorName)
        {
            await using var inCmd = conn.CreateCommand();
            inCmd.CommandText = "SELECT InputSku, QtyPerRun FROM ManufacturingFileInputs WHERE ManufacturingFileId = @id";
            inCmd.Parameters.AddWithValue("@id", mfId);
            await using var inR = await inCmd.ExecuteReaderAsync();
            var inputs = new List<(string Sku, decimal Qty)>();
            while (await inR.ReadAsync())
                inputs.Add((inR.GetString(0), inR.GetDecimal(1)));
            inR.Close();

            await using var outCmd = conn.CreateCommand();
            outCmd.CommandText = "SELECT OutputSku, QtyPerRun FROM ManufacturingFileOutputs WHERE ManufacturingFileId = @id";
            outCmd.Parameters.AddWithValue("@id", mfId);
            await using var outR = await outCmd.ExecuteReaderAsync();
            var outputs = new List<(string Sku, decimal Qty)>();
            while (await outR.ReadAsync())
                outputs.Add((outR.GetString(0), outR.GetDecimal(1)));
            outR.Close();

            foreach (var (sku, qty) in inputs)
            {
                await _inventory.EnsureItemExistsAsync(sku);
                await _inventory.PostTransactionAsync(sku, -(qty * runCount), "Consume", "Run", runId, null, operatorName);
            }

            foreach (var (sku, qty) in outputs)
            {
                await _inventory.EnsureItemExistsAsync(sku);
                await _inventory.PostTransactionAsync(sku, qty * runCount, "Produce", "Run", runId, null, operatorName);
            }
        }

        public async Task<List<Run>> GetRecentRunsAsync(int limit = 20)
        {
            var result = new List<Run>();
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT r.Id, r.ManufacturingFileId, r.LaserId, r.RunCountPlanned, r.RunCountActual,
                       r.Status, r.CreatedAtUtc, r.StartedAtUtc, r.CompletedAtUtc, r.Operator,
                       mf.LogicalName, l.Name as LaserName
                FROM Runs r
                LEFT JOIN ManufacturingFiles mf ON mf.Id = r.ManufacturingFileId
                LEFT JOIN Lasers l ON l.Id = r.LaserId
                ORDER BY r.CreatedAtUtc DESC LIMIT @limit";
            cmd.Parameters.AddWithValue("@limit", limit);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                result.Add(new Run
                {
                    Id = r.GetInt32(0),
                    ManufacturingFileId = r.GetInt32(1),
                    LaserId = r.IsDBNull(2) ? null : r.GetInt32(2),
                    RunCountPlanned = r.GetInt32(3),
                    RunCountActual = r.GetInt32(4),
                    Status = r.GetString(5),
                    CreatedAtUtc = DateTime.Parse(r.GetString(6)),
                    StartedAtUtc = r.IsDBNull(7) ? null : DateTime.Parse(r.GetString(7)),
                    CompletedAtUtc = r.IsDBNull(8) ? null : DateTime.Parse(r.GetString(8)),
                    Operator = r.IsDBNull(9) ? null : r.GetString(9),
                    ManufacturingFileName = r.IsDBNull(10) ? null : r.GetString(10),
                    LaserName = r.IsDBNull(11) ? null : r.GetString(11)
                });
            }
            return result;
        }
    }
}
