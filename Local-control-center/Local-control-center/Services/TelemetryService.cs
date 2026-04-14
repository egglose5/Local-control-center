using LaserControl.Models;

namespace LaserControl.Services
{
    public sealed class TelemetryService
    {
        private readonly CommerceSyncService _commerceSyncService;
        private readonly ActivityLogService _activityLogService;
        private readonly InventoryService _inventoryService;
        private readonly OperatorContextService _operatorContextService;

        public TelemetryService(
            CommerceSyncService commerceSyncService,
            ActivityLogService activityLogService,
            InventoryService inventoryService,
            OperatorContextService operatorContextService)
        {
            _commerceSyncService = commerceSyncService;
            _activityLogService = activityLogService;
            _inventoryService = inventoryService;
            _operatorContextService = operatorContextService;
        }

        public async Task<TelemetryViewModel> GetViewModelAsync()
        {
            return new TelemetryViewModel
            {
                Snapshot = await _commerceSyncService.GetSnapshotAsync(),
                Logs = await _activityLogService.GetRecentAsync(100),
                Transactions = await _inventoryService.GetTransactionsAsync(null, 50)
            };
        }

        public async Task<WorkflowResult> RunManualSyncAsync()
        {
            var results = await _commerceSyncService.RunManualSyncAsync();
            var summary = string.Join(" | ", results.Select(r => $"{r.SyncType}: {(r.Succeeded ? "ok" : "failed")} ({r.ItemCount})"));
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _activityLogService.LogAsync("ManualSync.Blazor", summary, operatorContext.UserName, operatorContext.RemoteIp);

            return results.All(r => r.Succeeded)
                ? WorkflowResult.Ok(summary)
                : WorkflowResult.Fail(summary);
        }
    }

    public sealed class TelemetryViewModel
    {
        public CommerceSyncSnapshot Snapshot { get; set; } = new();
        public List<ActivityLog> Logs { get; set; } = new();
        public List<InventoryTransaction> Transactions { get; set; } = new();
    }
}
