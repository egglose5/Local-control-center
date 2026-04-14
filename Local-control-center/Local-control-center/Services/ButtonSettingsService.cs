using LaserControl.Models;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public class ButtonSettingsService
    {
        private readonly Initializer _initializer;

        public ButtonSettingsService(Initializer initializer) { _initializer = initializer; }

        public async Task<ButtonSettings> GetAsync()
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Id, ButtonText, ConfirmPhrase, HoldToFireMs, BgColor, TextColor, BorderColor, ButtonSize, ArmTtlSeconds, RequireConfirmPhrase FROM ButtonSettings LIMIT 1";
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                return new ButtonSettings
                {
                    Id = r.GetInt32(0),
                    ButtonText = r.GetString(1),
                    ConfirmPhrase = r.GetString(2),
                    HoldToFireMs = r.GetInt32(3),
                    BgColor = r.GetString(4),
                    TextColor = r.GetString(5),
                    BorderColor = r.GetString(6),
                    ButtonSize = r.GetString(7),
                    ArmTtlSeconds = r.GetInt32(8),
                    RequireConfirmPhrase = r.GetInt32(9) == 1
                };
            }
            return new ButtonSettings();
        }

        public async Task SaveAsync(ButtonSettings s)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT OR REPLACE INTO ButtonSettings 
                (Id, ButtonText, ConfirmPhrase, HoldToFireMs, BgColor, TextColor, BorderColor, ButtonSize, ArmTtlSeconds, RequireConfirmPhrase)
                VALUES (1, @bt, @cp, @hf, @bg, @tc, @bc, @bs, @ttl, @rcp)";
            cmd.Parameters.AddWithValue("@bt", s.ButtonText);
            cmd.Parameters.AddWithValue("@cp", s.ConfirmPhrase);
            cmd.Parameters.AddWithValue("@hf", s.HoldToFireMs);
            cmd.Parameters.AddWithValue("@bg", s.BgColor);
            cmd.Parameters.AddWithValue("@tc", s.TextColor);
            cmd.Parameters.AddWithValue("@bc", s.BorderColor);
            cmd.Parameters.AddWithValue("@bs", s.ButtonSize);
            cmd.Parameters.AddWithValue("@ttl", s.ArmTtlSeconds);
            cmd.Parameters.AddWithValue("@rcp", s.RequireConfirmPhrase ? 1 : 0);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
