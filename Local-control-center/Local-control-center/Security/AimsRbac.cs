using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;

namespace LaserControl.Security
{
    public static class AimsRbac
    {
        public const string CapabilityClaimType = "aims_cap";
        public const string RoleSlugClaimType = "aims_role";
        public const string RoleNameClaimType = "aims_role_name";

        public const string RoleVendorUser = "aims_vendor_user";
        public const string RoleStitchUser = "aims_stitch_user";
        public const string RoleWarehouseUser = "aims_warehouse_user";
        public const string RoleSupervisorUser = "aims_supervisor_user";
        public const string RoleManagerUser = "aims_manager_user";
        public const string RoleAdminUser = "aims_admin_user";

        public const string CapManage = "manage_aims";
        public const string CapManageEvents = "manage_aims_events";
        public const string CapManageEventPlanning = "manage_aims_event_planning";
        public const string CapManageStitch = "manage_aims_stitch";
        public const string CapManageStitchOrders = "manage_aims_stitch_orders";
        public const string CapViewEventsShell = "view_aims_events_shell";
        public const string CapViewInventoryShell = "view_aims_inventory_shell";
        public const string CapManageInventory = "manage_aims_inventory";
        public const string CapBypassInventoryTransferProtocol = "bypass_aims_inventory_transfer_protocol";
        public const string CapManageStorageLocations = "manage_aims_storage_locations";
        public const string CapManagePhysicalBuckets = "manage_aims_physical_buckets";
        public const string CapManageEventBuckets = "manage_aims_event_buckets";
        public const string CapViewBucketLedger = "view_aims_bucket_ledger";
        public const string CapManagePickPack = "manage_aims_pick_pack";
        public const string CapRunSync = "run_aims_sync";
        public const string CapViewReports = "view_aims_reports";
        public const string CapManageProduction = "manage_aims_production";
        public const string CapManageFulfillment = "manage_aims_fulfillment";
        public const string CapManageReports = "manage_aims_reports";
        public const string CapManageRbac = "manage_aims_rbac";
        public const string CapViewVendorPortal = "view_aims_vendor_portal";
        public const string CapViewStitchPortal = "view_aims_stitch_portal";
        public const string CapViewSupervisorPortal = "view_aims_supervisor_portal";
        public const string CapViewDashboard = "view_aims_dashboard";
        public const string CapRespSystemAdmin = "aims_resp_system_admin";
        public const string CapRespEventPlanningAccess = "aims_resp_event_planning_access";
        public const string CapRespEventPlanningMutate = "aims_resp_event_planning_mutate";
        public const string CapRespEventPlanningAll = "aims_resp_event_planning_all_events";
        public const string CapRespVendorSubmitCheckin = "aims_resp_vendor_submit_checkin";
        public const string CapRespReportsView = "aims_resp_reports_view";
        public const string CapRespStitchOrderManagement = "aims_resp_stitch_order_management";

        public const string PolicyAuthenticated = "aims.authenticated";
        public const string PolicyDashboardAccess = "aims.dashboard.access";
        public const string PolicyProductionManage = "aims.production.manage";
        public const string PolicyInventoryManage = "aims.inventory.manage";
        public const string PolicyPlanningAccess = "aims.planning.access";
        public const string PolicyReportsAccess = "aims.reports.access";
        public const string PolicySyncManage = "aims.sync.manage";
        public const string PolicyRbacManage = "aims.rbac.manage";

        public static IReadOnlyDictionary<string, AimsRoleDefinition> RoleDefinitions { get; } =
            new Dictionary<string, AimsRoleDefinition>(StringComparer.OrdinalIgnoreCase)
            {
                [RoleAdminUser] = new(
                    RoleAdminUser,
                    "AIMS Admin",
                    new[]
                    {
                        CapManage,
                        CapManageEvents,
                        CapManageEventPlanning,
                        CapManageStitch,
                        CapManageStitchOrders,
                        CapViewEventsShell,
                        CapViewInventoryShell,
                        CapManageInventory,
                        CapBypassInventoryTransferProtocol,
                        CapManageStorageLocations,
                        CapManagePhysicalBuckets,
                        CapManageEventBuckets,
                        CapViewBucketLedger,
                        CapManagePickPack,
                        CapRunSync,
                        CapViewReports,
                        CapManageProduction,
                        CapManageFulfillment,
                        CapManageReports,
                        CapManageRbac,
                        CapViewVendorPortal,
                        CapViewStitchPortal,
                        CapViewSupervisorPortal,
                        CapViewDashboard,
                        CapRespSystemAdmin,
                        CapRespEventPlanningAccess,
                        CapRespEventPlanningMutate,
                        CapRespEventPlanningAll,
                        CapRespVendorSubmitCheckin,
                        CapRespReportsView,
                        CapRespStitchOrderManagement
                    }),
                [RoleVendorUser] = new(
                    RoleVendorUser,
                    "AIMS Vendor User",
                    new[]
                    {
                        CapViewVendorPortal,
                        CapRespVendorSubmitCheckin
                    }),
                [RoleStitchUser] = new(
                    RoleStitchUser,
                    "AIMS Stitch User",
                    new[]
                    {
                        CapRespStitchOrderManagement,
                        CapViewStitchPortal,
                        CapManageStitch,
                        CapManageStitchOrders
                    }),
                [RoleWarehouseUser] = new(
                    RoleWarehouseUser,
                    "AIMS Main Warehouse Operator",
                    new[]
                    {
                        CapViewDashboard,
                        CapViewReports,
                        CapViewEventsShell,
                        CapViewInventoryShell,
                        CapManageInventory,
                        CapBypassInventoryTransferProtocol,
                        CapManageStorageLocations,
                        CapManagePhysicalBuckets,
                        CapManageEventBuckets,
                        CapViewBucketLedger,
                        CapManagePickPack,
                        CapManageFulfillment
                    }),
                [RoleSupervisorUser] = new(
                    RoleSupervisorUser,
                    "AIMS Supervisor User",
                    new[]
                    {
                        CapViewSupervisorPortal,
                        CapViewEventsShell,
                        CapManageEventPlanning,
                        CapViewInventoryShell,
                        CapRespEventPlanningAccess
                    }),
                [RoleManagerUser] = new(
                    RoleManagerUser,
                    "AIMS Manager User",
                    new[]
                    {
                        CapViewDashboard,
                        CapViewReports,
                        CapViewEventsShell,
                        CapManageEventPlanning,
                        CapViewInventoryShell,
                        CapRespEventPlanningAccess,
                        CapRespReportsView,
                        CapManageProduction,
                        CapRunSync,
                        CapManageReports,
                        CapManageRbac
                    })
            };

        public static void ConfigurePolicies(AuthorizationOptions options)
        {
            options.AddPolicy(PolicyAuthenticated, policy => policy.RequireAuthenticatedUser());
            options.AddPolicy(PolicyDashboardAccess, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapViewDashboard)));
            options.AddPolicy(PolicyProductionManage, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapManageProduction, CapManageStitch, CapManageStitchOrders, CapRespStitchOrderManagement)));
            options.AddPolicy(PolicyInventoryManage, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapManageProduction, CapManageInventory, CapManageStorageLocations, CapManagePhysicalBuckets, CapManageEventBuckets)));
            options.AddPolicy(PolicyPlanningAccess, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapManageEvents, CapManageEventPlanning, CapRespEventPlanningAccess, CapRespEventPlanningMutate, CapRespEventPlanningAll)));
            options.AddPolicy(PolicyReportsAccess, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapViewReports, CapManageReports, CapRespReportsView, CapRunSync)));
            options.AddPolicy(PolicySyncManage, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapRunSync, CapManageReports)));
            options.AddPolicy(PolicyRbacManage, policy => policy.RequireAuthenticatedUser().AddRequirements(
                new AnyCapabilityRequirement(CapManage, CapManageRbac)));
        }

        public static bool TryGetRoleDefinition(string? roleSlug, out AimsRoleDefinition definition)
        {
            if (!string.IsNullOrWhiteSpace(roleSlug) && RoleDefinitions.TryGetValue(roleSlug.Trim(), out definition!))
            {
                return true;
            }

            definition = RoleDefinitions[RoleManagerUser];
            return false;
        }

        public static IEnumerable<Claim> CreateClaimsForRole(string roleSlug, string roleName, IEnumerable<string> capabilities, string userName)
        {
            yield return new Claim(ClaimTypes.Name, userName);
            yield return new Claim(ClaimTypes.Role, roleSlug);
            yield return new Claim(RoleSlugClaimType, roleSlug);
            yield return new Claim(RoleNameClaimType, roleName);

            foreach (var capability in capabilities.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                yield return new Claim(CapabilityClaimType, capability);
            }
        }
    }

    public sealed record AimsRoleDefinition(string RoleSlug, string RoleName, IReadOnlyCollection<string> Capabilities);

    public sealed class AnyCapabilityRequirement : IAuthorizationRequirement
    {
        public AnyCapabilityRequirement(params string[] capabilities)
        {
            Capabilities = capabilities
                .Where(static capability => !string.IsNullOrWhiteSpace(capability))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public IReadOnlyCollection<string> Capabilities { get; }
    }

    public sealed class AnyCapabilityHandler : AuthorizationHandler<AnyCapabilityRequirement>
    {
        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, AnyCapabilityRequirement requirement)
        {
            if (context.User?.Identity?.IsAuthenticated != true)
            {
                return Task.CompletedTask;
            }

            var grantedCaps = context.User.FindAll(AimsRbac.CapabilityClaimType)
                .Select(static claim => claim.Value)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (grantedCaps.Contains(AimsRbac.CapManage) || requirement.Capabilities.Any(grantedCaps.Contains))
            {
                context.Succeed(requirement);
            }

            return Task.CompletedTask;
        }
    }
}
