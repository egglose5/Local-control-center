using LaserControl.Models;

namespace LaserControl.Services
{
    public sealed class InventoryWorkflowService
    {
        private readonly InventoryService _inventoryService;
        private readonly ActivityLogService _activityLogService;
        private readonly OperatorContextService _operatorContextService;

        public InventoryWorkflowService(
            InventoryService inventoryService,
            ActivityLogService activityLogService,
            OperatorContextService operatorContextService)
        {
            _inventoryService = inventoryService;
            _activityLogService = activityLogService;
            _operatorContextService = operatorContextService;
        }

        public async Task<WorkflowResult> SaveItemAsync(InventoryItem item)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _inventoryService.SaveItemAsync(item);
            await _activityLogService.LogAsync("InventoryItemSaved", $"Inventory item '{item.Sku}' saved", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok("Inventory item saved.");
        }

        public async Task<WorkflowResult> SaveSupplierAsync(Supplier supplier)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _inventoryService.SaveSupplierAsync(supplier);
            await _activityLogService.LogAsync("SupplierSaved", $"Supplier '{supplier.Name}' saved", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok("Supplier saved.");
        }

        public async Task<WorkflowResult> SaveProductComponentAsync(ProductComponent component)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _inventoryService.SaveProductComponentAsync(component);
            await _activityLogService.LogAsync(
                "ProductComponentSaved",
                $"Component '{component.ComponentSku}' saved for parent '{component.ParentCatalogSku}'",
                operatorContext.UserName,
                operatorContext.RemoteIp);
            return WorkflowResult.Ok("Component saved.");
        }

        public async Task<WorkflowResult> ReceiveAsync(string sku, string itemName, decimal quantity, string? notes)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _inventoryService.EnsureItemExistsAsync(sku, itemName, "RawMaterial");
            await _inventoryService.PostTransactionAsync(sku, quantity, "Receive", null, null, notes, operatorContext.UserName);
            await _activityLogService.LogAsync("InventoryReceived", $"Received {quantity} of {sku}", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok($"Received {quantity} of {sku}.");
        }

        public async Task<WorkflowResult> AdjustAsync(string sku, decimal delta, string? notes)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _inventoryService.EnsureItemExistsAsync(sku);
            await _inventoryService.PostTransactionAsync(sku, delta, "Adjust", null, null, notes, operatorContext.UserName);
            await _activityLogService.LogAsync("InventoryAdjusted", $"Adjusted {sku} by {delta:+0.##;-0.##}", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok($"Adjusted {sku} by {delta:+0.##;-0.##}.");
        }

        public async Task<WorkflowResult> TransformAsync(string fromSku, decimal fromQty, string toSku, string toSkuName, decimal toQty, string? notes)
        {
            var operatorContext = await _operatorContextService.GetCurrentAsync();
            await _inventoryService.EnsureItemExistsAsync(fromSku);
            await _inventoryService.EnsureItemExistsAsync(toSku, toSkuName);
            await _inventoryService.PostTransactionAsync(fromSku, -fromQty, "TransformOut", null, null, notes, operatorContext.UserName);
            await _inventoryService.PostTransactionAsync(toSku, toQty, "TransformIn", null, null, notes, operatorContext.UserName);
            await _activityLogService.LogAsync("InventoryTransformed", $"Transform {fromQty} {fromSku} -> {toQty} {toSku}", operatorContext.UserName, operatorContext.RemoteIp);
            return WorkflowResult.Ok($"Transformed {fromQty} {fromSku} -> {toQty} {toSku}.");
        }
    }
}
