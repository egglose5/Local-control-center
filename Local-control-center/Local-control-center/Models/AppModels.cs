namespace LaserControl.Models
{
    public class Laser
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string IpAddress { get; set; } = string.Empty;
        public int Port { get; set; }
        public bool InUse { get; set; }
        public string ControllerType { get; set; } = "Generic";
        public string MachineVendor { get; set; } = string.Empty;
        public string? MachineModel { get; set; }
        public string? Notes { get; set; }
        public bool RequiresManagedFile { get; set; } = true;
    }

    public class ActivityLog
    {
        public int Id { get; set; }
        public string Action { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
        public string? UserName { get; set; }
        public string? RemoteIp { get; set; }
        public DateTime TimestampUtc { get; set; }
    }

    public class ButtonSettings
    {
        public int Id { get; set; }
        public string ButtonText { get; set; } = "I'M FIRING MY LAYYYYYSSSSOOOORRR";
        public string ConfirmPhrase { get; set; } = "FIRE";
        public int HoldToFireMs { get; set; } = 0;
        public string BgColor { get; set; } = "#dc3545";
        public string TextColor { get; set; } = "#ffffff";
        public string BorderColor { get; set; } = "#a71d2a";
        public string ButtonSize { get; set; } = "xl";
        public int ArmTtlSeconds { get; set; } = 60;
        public bool RequireConfirmPhrase { get; set; } = true;
    }

    public class ManufacturingFile
    {
        public int Id { get; set; }
        public string LogicalName { get; set; } = string.Empty;
        public string? SourcePath { get; set; }
        public string? FileHash { get; set; }
        public string? CatalogSku { get; set; }
        public int? WooId { get; set; }
        public string? StoredRelativePath { get; set; }
        public string? OriginalFileName { get; set; }
        public long? FileSizeBytes { get; set; }
        public int Revision { get; set; } = 1;
        public bool IsDefaultForCatalogItem { get; set; } = true;
        public bool Active { get; set; } = true;
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public string? ExpectedInputsSummary { get; set; }
        public string? ExpectedOutputsSummary { get; set; }
        public bool HasManagedFile => !string.IsNullOrWhiteSpace(StoredRelativePath);
        public List<ManufacturingFileInput> Inputs { get; set; } = new();
        public List<ManufacturingFileOutput> Outputs { get; set; } = new();
    }

    public class ManufacturingFileInput
    {
        public int Id { get; set; }
        public int ManufacturingFileId { get; set; }
        public string InputSku { get; set; } = string.Empty;
        public decimal QtyPerRun { get; set; }
        public string? Notes { get; set; }
    }

    public class ManufacturingFileOutput
    {
        public int Id { get; set; }
        public int ManufacturingFileId { get; set; }
        public string OutputSku { get; set; } = string.Empty;
        public decimal QtyPerRun { get; set; }
        public string? Notes { get; set; }
    }

    public class Supplier
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string? ContactName { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Notes { get; set; }
        public bool Active { get; set; } = true;
    }

    public class InventoryItem
    {
        public int Id { get; set; }
        public string Sku { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string ItemType { get; set; } = "RawMaterial";
        public string Uom { get; set; } = "ea";
        public decimal? ReorderPoint { get; set; }
        public int? PreferredSupplierId { get; set; }
        public string? PreferredSupplierName { get; set; }
        public string? SupplierSku { get; set; }
        public decimal? UnitCost { get; set; }
        public string? Notes { get; set; }
        public bool Active { get; set; } = true;
        public decimal OnHand { get; set; }
    }

    public class ProductComponent
    {
        public int Id { get; set; }
        public string ParentCatalogSku { get; set; } = string.Empty;
        public string ComponentSku { get; set; } = string.Empty;
        public string ComponentName { get; set; } = string.Empty;
        public string ComponentType { get; set; } = "Component";
        public decimal QtyPerParent { get; set; } = 1;
        public string? Notes { get; set; }
        public bool Active { get; set; } = true;
    }

    public class InventoryTransaction
    {
        public int Id { get; set; }
        public DateTime TimestampUtc { get; set; }
        public string Sku { get; set; } = string.Empty;
        public decimal QuantityDelta { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string? ReferenceType { get; set; }
        public int? ReferenceId { get; set; }
        public string? Notes { get; set; }
        public string? UserName { get; set; }
    }

    public class Run
    {
        public int Id { get; set; }
        public int ManufacturingFileId { get; set; }
        public int? LaserId { get; set; }
        public int RunCountPlanned { get; set; } = 1;
        public int RunCountActual { get; set; } = 0;
        public string Status { get; set; } = "Pending";
        public DateTime CreatedAtUtc { get; set; }
        public DateTime? StartedAtUtc { get; set; }
        public DateTime? CompletedAtUtc { get; set; }
        public string? Operator { get; set; }
        public string? Notes { get; set; }
        public string? ManufacturingFileName { get; set; }
        public string? LaserName { get; set; }
    }

    public class InventoryOnHand
    {
        public string Sku { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string ItemType { get; set; } = string.Empty;
        public string Uom { get; set; } = string.Empty;
        public decimal OnHand { get; set; }
        public decimal? ReorderPoint { get; set; }
        public string? PreferredSupplierName { get; set; }
        public string? SupplierSku { get; set; }
        public decimal? UnitCost { get; set; }
        public string? Notes { get; set; }
    }
}
