using System;
using System.Net.Http;
using System.Threading.Tasks;
using LaserControl.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using System.IO;
using LaserControl.Models;
using Microsoft.Extensions.Options;

namespace TestApp
{
    class Program
    {
        static async Task Main(string[] args)
        {
            var services = new ServiceCollection();
            services.AddOptions();
            services.AddSingleton<StorageService>();
            services.AddSingleton<Initializer>();
            services.AddSingleton<HttpClient>();
            services.AddSingleton<LocalIntegrationSettingsService>();
            services.AddSingleton<WooCommerceApiClient>();
            services.AddSingleton<CatalogPersistenceService>();

            services.Configure<WooApiOptions>(options => {});
            services.Configure<AimsApiOptions>(options => {});

            var sp = services.BuildServiceProvider();

            var initializer = sp.GetRequiredService<Initializer>();
            await initializer.InitializeTablesAsync();

            await SeedData(initializer.GetConnectionString());

            var persistence = sp.GetRequiredService<CatalogPersistenceService>();

            Console.WriteLine("Consolidating images...");
            await persistence.ConsolidateImagesAsync();

            var storage = sp.GetRequiredService<StorageService>();
            var images = Directory.GetFiles(storage.ProductPicturesRoot);
            Console.WriteLine($"Images found: {images.Length}");
            foreach(var img in images) Console.WriteLine($" - {Path.GetFileName(img)}");

            Console.WriteLine("Exporting CSV...");
            await persistence.ExportToCsvAsync();
            Console.WriteLine("CSV exported.");
        }

        static async Task SeedData(string connectionString)
        {
            await using var conn = new SqliteConnection(connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
INSERT OR IGNORE INTO ProducedProduct (Sku, Name, Price, Status, StockQuantity, Images)
VALUES ('SKU123', 'Test Product', 19.99, 'publish', 10, '[{""src"": ""https://www.google.com/images/branding/googlelogo/1x/googlelogo_color_272x92dp.png""}]')";
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
