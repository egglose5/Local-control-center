using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace LaserControl.Services
{
    public sealed class CatalogPersistenceService
    {
        private readonly Initializer _initializer;
        private readonly StorageService _storageService;
        private readonly HttpClient _httpClient;
        private readonly LocalIntegrationSettingsService _settingsService;
        private readonly WooCommerceApiClient _wooClient;

        public CatalogPersistenceService(
            Initializer initializer,
            StorageService storageService,
            HttpClient httpClient,
            LocalIntegrationSettingsService settingsService,
            WooCommerceApiClient wooClient)
        {
            _initializer = initializer;
            _storageService = storageService;
            _httpClient = httpClient;
            _settingsService = settingsService;
            _wooClient = wooClient;
        }

        public async Task ExportToCsvAsync(CancellationToken cancellationToken = default)
        {
            var filePath = Path.Combine(_storageService.CatalogRoot, "products.csv");
            using var writer = new StreamWriter(filePath, false, Encoding.UTF8);

            // Header
            await writer.WriteLineAsync("Sku,Name,Price,Status,StockQuantity,ProductionFile,Description,ShortDescription");

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Sku, Name, Price, Status, StockQuantity, ProductionFile, Description, ShortDescription FROM ProducedProduct ORDER BY Sku";

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var sku = reader.IsDBNull(0) ? "" : reader.GetString(0);
                var name = reader.IsDBNull(1) ? "" : reader.GetString(1);
                var price = reader.IsDBNull(2) ? "" : reader.GetDouble(2).ToString(CultureInfo.InvariantCulture);
                var status = reader.IsDBNull(3) ? "" : reader.GetString(3);
                var stock = reader.IsDBNull(4) ? "" : reader.GetInt32(4).ToString();
                var prodFile = reader.IsDBNull(5) ? "" : reader.GetString(5);
                var desc = reader.IsDBNull(6) ? "" : reader.GetString(6);
                var shortDesc = reader.IsDBNull(7) ? "" : reader.GetString(7);

                await writer.WriteLineAsync($"{EscapeCsv(sku)},{EscapeCsv(name)},{price},{EscapeCsv(status)},{stock},{EscapeCsv(prodFile)},{EscapeCsv(desc)},{EscapeCsv(shortDesc)}");
            }
        }

        public async Task ImportFromCsvAsync(CancellationToken cancellationToken = default)
        {
            var filePath = Path.Combine(_storageService.CatalogRoot, "products.csv");
            if (!File.Exists(filePath)) return;

            using var reader = new StreamReader(filePath, Encoding.UTF8);
            await reader.ReadLineAsync(); // Skip header

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);

            string? line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                var parts = ParseCsvLine(line);
                if (parts.Count < 8) continue;

                var sku = parts[0];
                var name = parts[1];
                var price = double.TryParse(parts[2], NumberStyles.Any, CultureInfo.InvariantCulture, out var p) ? (double?)p : null;
                var status = parts[3];
                var stock = int.TryParse(parts[4], out var s) ? (int?)s : null;
                var prodFile = parts[5];
                var desc = parts[6];
                var shortDesc = parts[7];

                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
UPDATE ProducedProduct
SET Name=@name, Price=@price, Status=@status, StockQuantity=@stock, ProductionFile=@prodFile, Description=@desc, ShortDescription=@shortDesc, UpdatedAt=@now
WHERE Sku=@sku";
                cmd.Parameters.AddWithValue("@sku", sku);
                cmd.Parameters.AddWithValue("@name", name);
                cmd.Parameters.AddWithValue("@price", (object?)price ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@status", status);
                cmd.Parameters.AddWithValue("@stock", (object?)stock ?? DBNull.Value);
                cmd.Parameters.AddWithValue("@prodFile", prodFile);
                cmd.Parameters.AddWithValue("@desc", desc);
                cmd.Parameters.AddWithValue("@shortDesc", shortDesc);
                cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));

                var affected = await cmd.ExecuteNonQueryAsync(cancellationToken);
                if (affected == 0)
                {
                    await using var insertCmd = conn.CreateCommand();
                    insertCmd.CommandText = @"
INSERT INTO ProducedProduct (Sku, Name, Price, Status, StockQuantity, ProductionFile, Description, ShortDescription, CreatedAt, UpdatedAt)
VALUES (@sku, @name, @price, @status, @stock, @prodFile, @desc, @shortDesc, @now, @now)";
                    insertCmd.Parameters.AddWithValue("@sku", sku);
                    insertCmd.Parameters.AddWithValue("@name", name);
                    insertCmd.Parameters.AddWithValue("@price", (object?)price ?? DBNull.Value);
                    insertCmd.Parameters.AddWithValue("@status", status);
                    insertCmd.Parameters.AddWithValue("@stock", (object?)stock ?? DBNull.Value);
                    insertCmd.Parameters.AddWithValue("@prodFile", prodFile);
                    insertCmd.Parameters.AddWithValue("@desc", desc);
                    insertCmd.Parameters.AddWithValue("@shortDesc", shortDesc);
                    insertCmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("o"));
                    await insertCmd.ExecuteNonQueryAsync(cancellationToken);
                }
            }
        }

        public async Task PushToApiAsync(CancellationToken cancellationToken = default)
        {
            var options = await _settingsService.GetWooOptionsAsync(cancellationToken);
            if (!options.IsConfigured) return;

            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT WooId, Price, StockQuantity, Status FROM ProducedProduct WHERE WooId IS NOT NULL";

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var wooId = reader.GetInt32(0);
                var price = reader.IsDBNull(1) ? null : (decimal?)reader.GetDecimal(1);
                var stock = reader.IsDBNull(2) ? null : (int?)reader.GetInt32(2);
                var status = reader.IsDBNull(3) ? null : reader.GetString(3);

                var payload = new
                {
                    regular_price = price?.ToString(CultureInfo.InvariantCulture),
                    stock_quantity = stock,
                    status = status
                };

                try
                {
                    await _wooClient.UpdateProductAsync(options.BaseUrl, wooId, payload, options.Key, options.Secret);
                }
                catch
                {
                    // Skip or log failure
                }
            }
        }

        public async Task ConsolidateImagesAsync(CancellationToken cancellationToken = default)
        {
            await using var conn = new SqliteConnection(_initializer.GetConnectionString());
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT Sku, Images FROM ProducedProduct WHERE Images IS NOT NULL AND Sku IS NOT NULL";

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var sku = reader.GetString(0);
                var imagesJson = reader.GetString(1);

                try
                {
                    using var doc = JsonDocument.Parse(imagesJson);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
                    {
                        var firstImage = doc.RootElement[0];
                        if (firstImage.TryGetProperty("src", out var srcProp))
                        {
                            var imageUrl = srcProp.GetString();
                            if (!string.IsNullOrWhiteSpace(imageUrl))
                            {
                                await DownloadImageAsync(sku, imageUrl, cancellationToken);
                            }
                        }
                    }
                }
                catch
                {
                    // Skip invalid JSON
                }
            }
        }

        private async Task DownloadImageAsync(string sku, string url, CancellationToken cancellationToken)
        {
            try
            {
                var extension = Path.GetExtension(new Uri(url).AbsolutePath);
                if (string.IsNullOrWhiteSpace(extension)) extension = ".jpg";

                var fileName = $"{sku}{extension}";
                var filePath = Path.Combine(_storageService.ProductPicturesRoot, fileName);

                if (File.Exists(filePath)) return;

                var bytes = await _httpClient.GetByteArrayAsync(url, cancellationToken);
                await File.WriteAllBytesAsync(filePath, bytes, cancellationToken);
            }
            catch
            {
                // Log failure or skip
            }
        }

        private string EscapeCsv(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value.Contains(",") || value.Contains("\"") || value.Contains("\n") || value.Contains("\r"))
            {
                return "\"" + value.Replace("\"", "\"\"") + "\"";
            }
            return value;
        }

        private List<string> ParseCsvLine(string line)
        {
            var result = new List<string>();
            var current = new StringBuilder();
            bool inQuotes = false;

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '\"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '\"')
                        {
                            current.Append('\"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else
                {
                    if (c == '\"')
                    {
                        inQuotes = true;
                    }
                    else if (c == ',')
                    {
                        result.Add(current.ToString());
                        current.Clear();
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
            }
            result.Add(current.ToString());
            return result;
        }
    }
}
