namespace LaserControl.Services
{
    public sealed class AimsLaserBatchService
    {
        private readonly AimsCoreClient _aimsCoreClient;
        private readonly LocalIntegrationSettingsService _settingsService;

        public AimsLaserBatchService(AimsCoreClient aimsCoreClient, LocalIntegrationSettingsService settingsService)
        {
            _aimsCoreClient = aimsCoreClient;
            _settingsService = settingsService;
        }

        public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
        {
            var options = await _settingsService.GetAimsOptionsAsync(cancellationToken);
            return options.EnableLaserBatchIngress && await _aimsCoreClient.IsConfiguredAsync(cancellationToken);
        }

        public Task<IReadOnlyList<AimsLaserBatchSummary>> GetRecentBatchesAsync(int limit = 20, CancellationToken cancellationToken = default)
        {
            return _aimsCoreClient.GetLaserBatchesAsync(limit, cancellationToken);
        }

        public Task<AimsLaserBatchPushResult?> PushPreparedTargetAsync(
            int runId,
            int manufacturingFileId,
            int runCount,
            PreparedProductionTarget? preparedTarget,
            CancellationToken cancellationToken = default)
        {
            return PushPreparedTargetCoreAsync(runId, manufacturingFileId, runCount, preparedTarget, cancellationToken);
        }

        private async Task<AimsLaserBatchPushResult?> PushPreparedTargetCoreAsync(
            int runId,
            int manufacturingFileId,
            int runCount,
            PreparedProductionTarget? preparedTarget,
            CancellationToken cancellationToken)
        {
            if (preparedTarget == null || !await IsEnabledAsync(cancellationToken))
            {
                return null;
            }

            var payload = new AimsLaserBatchPayload
            {
                BatchId = $"laser-run-{runId:D6}",
                Source = "laser_control_app",
                MachineId = preparedTarget.LaserName,
                Commands =
                {
                    new AimsLaserBatchCommand
                    {
                        RunId = runId,
                        RunCount = Math.Max(1, runCount),
                        ManufacturingFileId = manufacturingFileId,
                        ManufacturingFileName = preparedTarget.ManufacturingFileName,
                        LaserId = preparedTarget.LaserId,
                        LaserName = preparedTarget.LaserName,
                        Endpoint = preparedTarget.Endpoint,
                        ManagedSourcePath = preparedTarget.ManagedSourcePath,
                        QueuedFilePath = preparedTarget.QueuedFilePath,
                        ManifestPath = preparedTarget.ManifestPath
                    }
                }
            };

            return await PushAsync(payload, cancellationToken);
        }

        public async Task<AimsLaserBatchPushResult?> PushAsync(
            AimsLaserBatchPayload payload,
            CancellationToken cancellationToken = default)
        {
            if (!await IsEnabledAsync(cancellationToken))
            {
                return null;
            }

            return await _aimsCoreClient.PushLaserBatchAsync(payload, cancellationToken);
        }
    }
}
