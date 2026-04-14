namespace LaserControl.Services
{
    public sealed class ProductionControlService
    {
        private readonly DashboardService _dashboardService;
        private readonly ButtonSettingsService _buttonSettingsService;
        private readonly ActivityLogService _activityLog;
        private readonly ArmedStateService _armedState;
        private readonly RateLimiterService _rateLimiter;
        private readonly RunService _runService;
        private readonly ProductionTargetService _productionTargetService;
        private readonly LaserBatchInboxService _laserBatchInboxService;
        private readonly AimsLaserBatchService _aimsLaserBatchService;
        private readonly OperatorContextService _operatorContextService;

        public ProductionControlService(
            DashboardService dashboardService,
            ButtonSettingsService buttonSettingsService,
            ActivityLogService activityLog,
            ArmedStateService armedState,
            RateLimiterService rateLimiter,
            RunService runService,
            ProductionTargetService productionTargetService,
            LaserBatchInboxService laserBatchInboxService,
            AimsLaserBatchService aimsLaserBatchService,
            OperatorContextService operatorContextService)
        {
            _dashboardService = dashboardService;
            _buttonSettingsService = buttonSettingsService;
            _activityLog = activityLog;
            _armedState = armedState;
            _rateLimiter = rateLimiter;
            _runService = runService;
            _productionTargetService = productionTargetService;
            _laserBatchInboxService = laserBatchInboxService;
            _aimsLaserBatchService = aimsLaserBatchService;
            _operatorContextService = operatorContextService;
        }

        public async Task<WorkflowResult> ArmAsync()
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            if (!_rateLimiter.IsAllowed($"arm:{operatorContext.RemoteIp}"))
            {
                await _activityLog.LogAsync("ArmRateLimited", "Too many arm attempts", operatorContext.UserName, operatorContext.RemoteIp);
                return WorkflowResult.Fail("Too many attempts. Please wait.");
            }

            var settings = await _buttonSettingsService.GetAsync();
            _armedState.Arm(operatorContext.UserName, settings.ArmTtlSeconds);
            await _activityLog.LogAsync("Armed", $"System armed by {operatorContext.UserName} for {settings.ArmTtlSeconds}s TTL", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok($"System armed for {settings.ArmTtlSeconds} seconds.");
        }

        public async Task<WorkflowResult> DisarmAsync()
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            _armedState.TryDisarm();
            await _activityLog.LogAsync("Disarmed", $"System disarmed by {operatorContext.UserName}", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok("System disarmed.");
        }

        public async Task<WorkflowResult> AddLaserAsync(NewLaserRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.IpAddress))
            {
                return WorkflowResult.Fail("Name and IP address are required.");
            }

            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _dashboardService.AddLaserAsync(request, operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok("Production target saved.");
        }

        public async Task<WorkflowResult> FireAsync(FireProductionRequest request)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();

            if (!_rateLimiter.IsAllowed($"fire:{operatorContext.RemoteIp}"))
            {
                await _activityLog.LogAsync("FireRateLimited", "Too many fire attempts", operatorContext.UserName, operatorContext.RemoteIp);
                return WorkflowResult.Fail("Too many attempts. Please wait.");
            }

            if (!_armedState.IsArmed)
            {
                await _activityLog.LogAsync("FireDenied", "Fire attempted without armed state", operatorContext.UserName, operatorContext.RemoteIp);
                return WorkflowResult.Fail("System is not armed. Please arm first.");
            }

            var settings = await _buttonSettingsService.GetAsync();
            if (settings.RequireConfirmPhrase &&
                !string.Equals(request.ConfirmPhrase?.Trim(), settings.ConfirmPhrase, StringComparison.OrdinalIgnoreCase))
            {
                await _activityLog.LogAsync("FireDenied", "Incorrect confirmation phrase", operatorContext.UserName, operatorContext.RemoteIp);
                return WorkflowResult.Fail("Incorrect confirmation phrase.");
            }

            if (request.ManufacturingFileId <= 0)
            {
                return WorkflowResult.Fail("Please select a manufacturing file.");
            }

            if (request.LaserId <= 0)
            {
                return WorkflowResult.Fail("Please select a production target.");
            }

            _armedState.TryDisarm();

            var normalizedCount = request.RunCount > 0 ? request.RunCount : 1;
            var runId = await _runService.CreateRunAsync(request.ManufacturingFileId, request.LaserId, normalizedCount, operatorContext.UserName);

            try
            {
                var preparedTarget = await _productionTargetService.PrepareDispatchPackageAsync(
                    runId,
                    request.ManufacturingFileId,
                    request.LaserId,
                    normalizedCount,
                    operatorContext.UserName);

                LaserBatchAcceptanceResult? localBatch = null;
                if (preparedTarget != null)
                {
                    localBatch = await _laserBatchInboxService.AcceptDispatchPackageAsync(
                        runId,
                        request.ManufacturingFileId,
                        normalizedCount,
                        preparedTarget);
                }

                var aimsBatch = await _aimsLaserBatchService.PushPreparedTargetAsync(
                    runId,
                    request.ManufacturingFileId,
                    normalizedCount,
                    preparedTarget);

                await _activityLog.LogAsync(
                    "Fired",
                    $"Run {runId} started. MfFile={request.ManufacturingFileId}, Laser={request.LaserId}, Count={normalizedCount}, Target={(preparedTarget?.LaserName ?? "manual")}, LocalBatch={(localBatch?.BatchId ?? "n/a")}, AimsBatch={(aimsBatch?.BatchId ?? "disabled")}",
                    operatorContext.UserName,
                    operatorContext.RemoteIp);

                await _runService.CompleteRunAsync(runId, normalizedCount, operatorContext.UserName);

                var message = preparedTarget == null
                    ? $"Run #{runId} completed. Inventory updated."
                    : aimsBatch == null
                        ? $"Run #{runId} completed for {preparedTarget.LaserName}. Local batch '{localBatch?.BatchId ?? $"laser-run-{runId:D6}"}' accepted."
                        : $"Run #{runId} completed for {preparedTarget.LaserName}. Local batch '{localBatch?.BatchId ?? aimsBatch.BatchId}' accepted and AIMS batch '{aimsBatch.BatchId}' forwarded.";

                return WorkflowResult.Ok(message);
            }
            catch (Exception ex)
            {
                await _runService.FailRunAsync(runId, ex.Message, operatorContext.UserName);
                await _activityLog.LogAsync("FireDenied", $"Run {runId} failed during target prep: {ex.Message}", operatorContext.UserName, operatorContext.RemoteIp);
                return WorkflowResult.Fail(ex.Message);
            }
        }
    }

    public sealed class FireProductionRequest
    {
        public int LaserId { get; set; }
        public int ManufacturingFileId { get; set; }
        public int RunCount { get; set; } = 1;
        public string? ConfirmPhrase { get; set; }
    }

    public sealed class WorkflowResult
    {
        public bool Succeeded { get; set; }
        public string Message { get; set; } = string.Empty;

        public static WorkflowResult Ok(string message) => new() { Succeeded = true, Message = message };
        public static WorkflowResult Fail(string message) => new() { Succeeded = false, Message = message };
    }
}
