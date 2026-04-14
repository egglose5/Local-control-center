using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public class ActivityLogService
    {
        private readonly Initializer _initializer;

        public ActivityLogService(Initializer initializer) { _initializer = initializer; }

        public async Task LogAsync(string action, string details, string? userName = null, string? remoteIp = null)
        {
            try
            {
                await using var conn = new SqliteConnection(_initializer.GetConnectionString());
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"INSERT INTO ActivityLogs (Action, Details, UserName, RemoteIp, TimestampUtc)
                                    VALUES (@action, @details, @user, @ip, @ts)";
                cmd.Parameters.AddWithValue("@action", action);
                cmd.Parameters.AddWithValue("@details", details);
                cmd.Parameters.AddWithValue("@user", (object?)userName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ip", (object?)remoteIp ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@ts", DateTime.UtcNow.ToString("o"));
                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                // Best-effort logging — do not throw to avoid disrupting the calling operation
                System.Diagnostics.Debug.WriteLine($"[ActivityLogService.LogAsync] {ex.Message}");
            }
        }

        public async Task<List<ActivityLog>> GetRecentAsync(int limit = 50)
        {
            var result = new List<ActivityLog>();
            try
            {
                await using var conn = new SqliteConnection(_initializer.GetConnectionString());
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT Id, Action, Details, UserName, RemoteIp, TimestampUtc
                                    FROM ActivityLogs ORDER BY TimestampUtc DESC LIMIT @limit";
                cmd.Parameters.AddWithValue("@limit", limit);
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                {
                    result.Add(new ActivityLog
                    {
                        Id = r.GetInt32(0),
                        Action = r.GetString(1),
                        Details = r.GetString(2),
                        UserName = r.IsDBNull(3) ? null : r.GetString(3),
                        RemoteIp = r.IsDBNull(4) ? null : r.GetString(4),
                        TimestampUtc = DateTime.Parse(r.GetString(5))
                    });
                }
            }
            catch (Exception ex)
            {
                // Best-effort — return whatever was collected before the error
                System.Diagnostics.Debug.WriteLine($"[ActivityLogService.GetRecentAsync] {ex.Message}");
            }
            return result;
        }
    }
}
