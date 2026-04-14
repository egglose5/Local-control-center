/*

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Configuration;
using LaserControl.Services;

namespace LaserControl.Services
{
    /// <summary>
    /// Hosted background service that runs initialization tasks after the application starts.
    /// - Ensures DB/tables are created (runs one-time initializer).
    /// - Optionally imports WooCommerce products if configured.
    /// </summary>
    public class InitializerBackgroundService : BackgroundService
    {
        private readonly Initializer _initializer;
        private readonly WooCommerceImporter _importer;
        private readonly ILogger<InitializerBackgroundService> _logger;
        private readonly IConfiguration _config;

        /// <summary>
        /// Constructor receives required services via dependency injection.
        /// </summary>
        public InitializerBackgroundService(
            Initializer initializer,
            WooCommerceImporter importer,
            ILogger<InitializerBackgroundService> logger,
            IConfiguration config)
        {
            _initializer = initializer ?? throw new ArgumentNullException(nameof(initializer));
            _importer = importer ?? throw new ArgumentNullException(nameof(importer));
            _logger = logger;
            _config = config;
        }

        /// <summary>
        /// Main background loop executed when the host starts. This implementation runs
        /// the initialization workflow once and then completes. It honors cancellation
        /// via the provided CancellationToken.
        /// </summary>
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                _logger.LogInformation("InitializerBackgroundService starting.");

                // Run one-time database and table creation. The initializer writes a marker
                // file to avoid re-running on subsequent restarts.
                var ran = await _initializer.RunIfFirstTimeAsync(null);
                if (ran)
                {
                    _logger.LogInformation("First-run initialization completed and marker written.");
                }
                else
                {
                    _logger.LogInformation("Initialization marker found; skipping one-time init.");
                }

                // Read WooCommerce config from IConfiguration. If any required value is missing
                // we skip the import step. Configuration keys are expected to be provided in
                // appsettings or environment variables (e.g. WooApi__BaseUrl).
                var apiBase = _config["WooApi:BaseUrl"];
                var key = _config["WooApi:Key"];
                var secret = _config["WooApi:Secret"];

                if (!string.IsNullOrWhiteSpace(apiBase) &&
                    !string.IsNullOrWhiteSpace(key) &&
                    !string.IsNullOrWhiteSpace(secret))
                {
                    _logger.LogInformation("Starting WooCommerce import.");

                    // The importer performs HTTP requests and writes into the sqlite DB.
                    // Pass the initializer's connection string so both components use the
                    // same database file.
                    await _importer.ImportAllProductsAsync(apiBase, key, secret, _initializer.GetConnectionString());
                    _logger.LogInformation("WooCommerce import finished.");
                }
                else
                {
                    // If configuration is incomplete, log and skip import. This allows the
                    // background service to run safely in environments where import is not desired.
                    _logger.LogInformation("WooCommerce import skipped (missing configuration).");
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Cancellation was requested; log and let the service stop gracefully.
                _logger.LogInformation("InitializerBackgroundService canceled.");
            }
            catch (Exception ex)
            {
                // Catch-all to prevent background exceptions from crashing the host.
                _logger.LogError(ex, "InitializerBackgroundService failed.");
            }
        }
    }
}

*/
