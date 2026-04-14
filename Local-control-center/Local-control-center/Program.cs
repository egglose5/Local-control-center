using System.Security.Claims;
using System.Text.Json;
using LaserControl;
using LaserControl.Models;
using LaserControl.Security;
using LaserControl.Services;
using Local_control_center.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using MudBlazor.Services;
using SQLitePCL;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<WooApiOptions>(builder.Configuration.GetSection("WooApi"));
builder.Services.Configure<AimsApiOptions>(builder.Configuration.GetSection("AimsApi"));

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/";
        options.AccessDeniedPath = "/";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.Cookie.SameSite = SameSiteMode.Strict;
    });

builder.Services.AddSingleton<IAuthorizationHandler, AnyCapabilityHandler>();
builder.Services.AddAuthorization(AimsRbac.ConfigurePolicies);
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAntiforgery();
builder.Services.AddHttpContextAccessor();
builder.Services.AddMudServices();

var secretValue = "boop";
builder.Services.AddSingleton(new SecretOptions { Secret = secretValue });

builder.Services.AddSingleton<StorageService>();
builder.Services.AddSingleton<Initializer>();
builder.Services.AddSingleton<LocalIntegrationSettingsService>();
builder.Services.AddSingleton<ActivityLogService>();
builder.Services.AddSingleton<ArmedStateService>();
builder.Services.AddSingleton<RateLimiterService>();
builder.Services.AddSingleton<ButtonSettingsService>();
builder.Services.AddSingleton<InventoryService>();
builder.Services.AddSingleton<RunService>();
builder.Services.AddSingleton<MachineFileService>();
builder.Services.AddSingleton<ProductionTargetService>();
builder.Services.AddSingleton<LaserBatchInboxService>();
builder.Services.AddSingleton<DashboardService>();
builder.Services.AddSingleton<CatalogReferenceService>();
builder.Services.AddSingleton<CatalogPersistenceService>();
builder.Services.AddSingleton<ManufacturingService>();
builder.Services.AddScoped<OperatorContextService>();
builder.Services.AddScoped<ProductionControlService>();
builder.Services.AddScoped<InventoryWorkflowService>();
builder.Services.AddScoped<TelemetryService>();
builder.Services.AddScoped<ButtonSettingsWorkflowService>();
builder.Services.AddScoped<CommerceSyncService>();
builder.Services.AddScoped<AimsLaserBatchService>();
builder.Services.AddHttpClient<WooCommerceApiClient>();
builder.Services.AddHttpClient<AimsApiClient>();
builder.Services.AddHttpClient<AimsCoreClient>();
builder.Services.AddHttpClient<AimsRoleRegistryService>();
builder.Services.AddHttpClient<AimsAccountRegistryService>();
builder.Services.AddHttpClient<AimsAdminApiService>();
builder.Services.AddHttpClient<CatalogPersistenceService>();

var app = builder.Build();

SQLitePCL.Batteries.Init();

using (var scope = app.Services.CreateScope())
{
    var initializer = scope.ServiceProvider.GetRequiredService<Initializer>();
    await initializer.InitializeTablesAsync();

    var roleRegistry = scope.ServiceProvider.GetRequiredService<AimsRoleRegistryService>();
    await roleRegistry.SyncRolesAsync();

    var accountRegistry = scope.ServiceProvider.GetRequiredService<AimsAccountRegistryService>();
    await accountRegistry.SyncAccountsAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error");
}

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapPost("/auth/login", async (
    HttpContext httpContext,
    SecretOptions secretOptions,
    AimsRoleRegistryService roleRegistryService,
    AimsAccountRegistryService accountRegistryService,
    ActivityLogService activityLog,
    RateLimiterService rateLimiter) =>
{
    var form = await httpContext.Request.ReadFormAsync();
    var inputSecret = form["secret"].ToString().Trim();
    var returnUrl = form["returnUrl"].ToString();
    var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    if (!rateLimiter.IsAllowed($"login:{ip}"))
    {
        await activityLog.LogAsync("LoginRateLimited", "Too many login attempts", null, ip);
        return Results.LocalRedirect("/?error=" + Uri.EscapeDataString("Too many attempts. Please wait a moment."));
    }

    if (string.Equals(inputSecret, secretOptions.Secret, StringComparison.Ordinal))
    {
        var requestedAccount = form["account"].ToString().Trim();
        var account = await accountRegistryService.ResolveAccountAsync(requestedAccount);
        var roleDefinition = await roleRegistryService.ResolveRoleAsync(account.PrimaryRoleSlug);
        var operatorName = !string.IsNullOrWhiteSpace(account.DisplayName)
            ? account.DisplayName
            : !string.IsNullOrWhiteSpace(account.UserName)
                ? account.UserName
                : "Operator";
        var claims = AimsRbac.CreateClaimsForRole(roleDefinition.RoleSlug, roleDefinition.RoleName, roleDefinition.Capabilities, operatorName).ToList();
        claims.Add(new Claim("aims_account_key", account.AccountKey));
        claims.Add(new Claim("aims_account_source", account.Source));
        if (!string.IsNullOrWhiteSpace(account.Email))
        {
            claims.Add(new Claim(ClaimTypes.Email, account.Email));
        }

        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        var principal = new ClaimsPrincipal(identity);
        await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);
        await activityLog.LogAsync("LoginSuccess", $"{operatorName} logged in as {roleDefinition.RoleName}", operatorName, ip);

        var redirectTarget = string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith("/", StringComparison.Ordinal)
            ? "/Dashboard"
            : returnUrl;
        return Results.LocalRedirect(redirectTarget);
    }

    await activityLog.LogAsync("LoginFailed", "Incorrect secret", null, ip);
    return Results.LocalRedirect("/?error=" + Uri.EscapeDataString("Incorrect secret. Please try again."));
}).DisableAntiforgery();

app.MapPost("/auth/logout", async (HttpContext httpContext) =>
{
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.LocalRedirect("/");
}).DisableAntiforgery();

app.MapGet("/internal/laser/batches", async (
    HttpContext httpContext,
    SecretOptions secretOptions,
    LaserBatchInboxService laserBatchInboxService,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var token = httpContext.Request.Headers["X-Ames-Token"].ToString().Trim();
    if (!string.Equals(token, secretOptions.Secret, StringComparison.Ordinal))
    {
        return Results.Json(new { ok = false, message = "Invalid X-Ames-Token." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var batches = await laserBatchInboxService.ListRecentBatchesAsync(Math.Clamp(limit ?? 20, 1, 100), cancellationToken);
    return Results.Ok(new
    {
        ok = true,
        batches
    });
});

app.MapPost("/internal/laser/batches", async (
    HttpContext httpContext,
    SecretOptions secretOptions,
    LaserBatchInboxService laserBatchInboxService,
    JsonElement payload,
    CancellationToken cancellationToken) =>
{
    var token = httpContext.Request.Headers["X-Ames-Token"].ToString().Trim();
    if (!string.Equals(token, secretOptions.Secret, StringComparison.Ordinal))
    {
        return Results.Json(new { ok = false, message = "Invalid X-Ames-Token." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    try
    {
        var batch = await laserBatchInboxService.AcceptBatchAsync(
            payload,
            new LaserBatchRequestContext
            {
                ReceivedFrom = httpContext.Connection.RemoteIpAddress?.ToString(),
                UserAgent = httpContext.Request.Headers.UserAgent.ToString()
            },
            cancellationToken);

        return Results.Json(new
        {
            ok = true,
            batch = new
            {
                batch_id = batch.BatchId,
                status = batch.Status,
                source = batch.Source,
                machine_id = batch.MachineId,
                stitch_job_id = batch.StitchJobId,
                event_id = batch.EventId,
                line_count = batch.LineCount,
                received_at = batch.ReceivedAtUtc.ToString("O"),
                target_path = batch.TargetPath
            },
            message = "Laser batch accepted into the Local Control Center sink."
        }, statusCode: StatusCodes.Status202Accepted);
    }
    catch (InvalidOperationException ex)
    {
        return Results.BadRequest(new { ok = false, message = ex.Message });
    }
}).DisableAntiforgery();

var api = app.MapGroup("/api")
    .RequireAuthorization(AimsRbac.PolicyAuthenticated);

static IResult ApiFailure(string message, int statusCode = StatusCodes.Status500InternalServerError)
{
    return Results.Json(new { ok = false, message }, statusCode: statusCode);
}

api.MapGet("/dashboard", async (DashboardService dashboardService) =>
    Results.Ok(await dashboardService.GetSnapshotAsync()))
    .RequireAuthorization(AimsRbac.PolicyDashboardAccess);

api.MapGet("/catalog/references", async (CatalogReferenceService catalogReferenceService) =>
    Results.Ok(await catalogReferenceService.GetItemsAsync()))
    .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/catalog/export", async (CatalogPersistenceService catalogPersistenceService) =>
{
    await catalogPersistenceService.ExportToCsvAsync();
    return Results.Ok(new { ok = true, message = "Catalog exported to CSV." });
}).RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/catalog/import", async (CatalogPersistenceService catalogPersistenceService) =>
{
    await catalogPersistenceService.ImportFromCsvAsync();
    return Results.Ok(new { ok = true, message = "Catalog imported from CSV." });
}).RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/catalog/consolidate-images", async (CatalogPersistenceService catalogPersistenceService) =>
{
    await catalogPersistenceService.ConsolidateImagesAsync();
    return Results.Ok(new { ok = true, message = "Product images consolidation started." });
}).RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/catalog/push-to-api", async (CatalogPersistenceService catalogPersistenceService) =>
{
    await catalogPersistenceService.PushToApiAsync();
    return Results.Ok(new { ok = true, message = "Catalog updates pushed to API." });
}).RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapGet("/manufacturing/files", async (ManufacturingService manufacturingService) =>
    Results.Ok(await manufacturingService.GetFilesAsync()))
    .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapGet("/runs/recent", async (RunService runService, int? limit) =>
    Results.Ok(await runService.GetRecentRunsAsync(Math.Clamp(limit ?? 20, 1, 200))))
    .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapGet("/inventory/on-hand", async (InventoryService inventoryService) =>
    Results.Ok(await inventoryService.GetOnHandAsync()))
    .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapGet("/inventory/items", async (InventoryService inventoryService) =>
    Results.Ok(await inventoryService.GetItemsAsync()))
    .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapGet("/inventory/suppliers", async (InventoryService inventoryService) =>
    Results.Ok(await inventoryService.GetSuppliersAsync()))
    .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapGet("/inventory/components", async (InventoryService inventoryService) =>
    Results.Ok(await inventoryService.GetProductComponentsAsync()))
    .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapGet("/inventory/transactions", async (InventoryService inventoryService, string? sku, int? limit) =>
    Results.Ok(await inventoryService.GetTransactionsAsync(sku, Math.Clamp(limit ?? 100, 1, 500))))
    .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapGet("/laser/batches", async (LaserBatchInboxService laserBatchInboxService, int? limit, CancellationToken cancellationToken) =>
    Results.Ok(await laserBatchInboxService.ListRecentBatchesAsync(Math.Clamp(limit ?? 20, 1, 100), cancellationToken)))
    .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapGet("/telemetry/snapshot", async (CommerceSyncService commerceSyncService) =>
    Results.Ok(await commerceSyncService.GetSnapshotAsync()))
    .RequireAuthorization(AimsRbac.PolicyReportsAccess);

api.MapGet("/settings/button", async (ButtonSettingsWorkflowService buttonSettingsWorkflowService) =>
    Results.Ok(await buttonSettingsWorkflowService.GetAsync()))
    .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapGet("/aims/health", async (AimsCoreClient aimsCoreClient) =>
{
    try
    {
        if (!await aimsCoreClient.IsConfiguredAsync())
        {
            return Results.Ok(new { configured = false, status = "not_configured" });
        }

        var health = await aimsCoreClient.GetHealthAsync();
        return Results.Ok(new
        {
            configured = true,
            health.Service,
            health.Status,
            health.RouteCount
        });
    }
    catch (Exception ex)
    {
        return ApiFailure("Unable to reach the configured AIMS health endpoint: " + ex.Message, StatusCodes.Status502BadGateway);
    }
}).RequireAuthorization(AimsRbac.PolicyReportsAccess);

api.MapGet("/aims/laser-batches", async (AimsLaserBatchService aimsLaserBatchService, int? limit) =>
{
    try
    {
        return Results.Ok(await aimsLaserBatchService.GetRecentBatchesAsync(Math.Clamp(limit ?? 20, 1, 100)));
    }
    catch (Exception ex)
    {
        return ApiFailure("Unable to read AIMS laser batches: " + ex.Message, StatusCodes.Status502BadGateway);
    }
}).RequireAuthorization(AimsRbac.PolicyReportsAccess);

var adminApi = api.MapGroup("/admin")
    .RequireAuthorization(AimsRbac.PolicyRbacManage);

adminApi.MapGet("/integrations/settings", async (LocalIntegrationSettingsService settingsService) =>
{
    try
    {
        return Results.Ok(await settingsService.GetSnapshotAsync());
    }
    catch (Exception ex)
    {
        return ApiFailure("Unable to load integration settings: " + ex.Message);
    }
});

adminApi.MapPost("/integrations/settings/aims", async (
    LocalIntegrationSettingsService settingsService,
    AimsRoleRegistryService roleRegistryService,
    AimsAccountRegistryService accountRegistryService,
    AimsApiOptions options,
    CancellationToken cancellationToken) =>
{
    try
    {
        await settingsService.SaveAimsOptionsAsync(options, cancellationToken);
        await roleRegistryService.SyncRolesAsync(cancellationToken);
        await accountRegistryService.SyncAccountsAsync(cancellationToken);
        return Results.Ok(new { ok = true, message = "AIMS API settings saved and local roles/accounts resynced." });
    }
    catch (Exception ex)
    {
        return ApiFailure("Unable to save AIMS API settings: " + ex.Message);
    }
});

adminApi.MapPost("/integrations/settings/woo", async (
    LocalIntegrationSettingsService settingsService,
    WooApiOptions options,
    CancellationToken cancellationToken) =>
{
    try
    {
        await settingsService.SaveWooOptionsAsync(options, cancellationToken);
        return Results.Ok(new { ok = true, message = "WooCommerce API settings saved." });
    }
    catch (Exception ex)
    {
        return ApiFailure("Unable to save WooCommerce API settings: " + ex.Message);
    }
});

adminApi.MapPost("/aims/sync-directory", async (
    AimsAdminApiService adminApiService,
    CancellationToken cancellationToken) =>
{
    try
    {
        var result = await adminApiService.SyncDirectoryAsync(cancellationToken);
        return Results.Json(new { ok = result.Succeeded, message = result.Message }, statusCode: result.Succeeded ? StatusCodes.Status200OK : StatusCodes.Status502BadGateway);
    }
    catch (Exception ex)
    {
        return ApiFailure("Unable to sync the AIMS directory: " + ex.Message, StatusCodes.Status502BadGateway);
    }
});

adminApi.MapGet("/aims/roles", async (AimsAdminApiService adminApiService, CancellationToken cancellationToken) =>
{
    var result = await adminApiService.GetRolesCatalogAsync(cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
});

adminApi.MapGet("/aims/role-accounts", async (AimsAdminApiService adminApiService, CancellationToken cancellationToken) =>
{
    var result = await adminApiService.GetRoleAccountsAsync(cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
});

adminApi.MapGet("/aims/account", async (AimsAdminApiService adminApiService, string lookup, CancellationToken cancellationToken) =>
{
    var result = await adminApiService.GetAccountSnapshotAsync(lookup, cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
});

adminApi.MapGet("/aims/updates", async (
    AimsAdminApiService adminApiService,
    string? since,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var result = await adminApiService.GetUpdatesFeedAsync(since, Math.Clamp(limit ?? 50, 1, 500), cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
});

adminApi.MapGet("/aims/laser-batches", async (
    AimsAdminApiService adminApiService,
    int? limit,
    CancellationToken cancellationToken) =>
{
    var result = await adminApiService.GetLaserBatchesAsync(Math.Clamp(limit ?? 20, 1, 100), cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
});

adminApi.MapPost("/aims/inventory", async (
    AimsAdminApiService adminApiService,
    JsonElement payload,
    CancellationToken cancellationToken) =>
{
    var result = await adminApiService.PostInventoryUpdatesAsync(payload, cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
}).DisableAntiforgery();

adminApi.MapPost("/aims/laser-batches", async (
    AimsAdminApiService adminApiService,
    JsonElement payload,
    CancellationToken cancellationToken) =>
{
    var result = await adminApiService.PostLaserBatchAsync(payload, cancellationToken);
    return Results.Json(result, statusCode: result.StatusCode > 0 ? result.StatusCode : StatusCodes.Status400BadRequest);
}).DisableAntiforgery();

api.MapGet("/production/state", async (ArmedStateService armedStateService, ButtonSettingsService buttonSettingsService) =>
{
    var settings = await buttonSettingsService.GetAsync();
    var remainingSeconds = armedStateService.IsArmed
        ? Math.Max(0, (int)(armedStateService.ArmedUntilUtc - DateTime.UtcNow).TotalSeconds)
        : 0;

    return Results.Ok(new
    {
        isArmed = armedStateService.IsArmed,
        armedByUser = armedStateService.ArmedByUser,
        armedUntilUtc = armedStateService.IsArmed ? armedStateService.ArmedUntilUtc : (DateTime?)null,
        remainingSeconds,
        settings = new
        {
            settings.ButtonText,
            settings.ConfirmPhrase,
            settings.ArmTtlSeconds,
            settings.RequireConfirmPhrase,
            settings.BgColor,
            settings.TextColor,
            settings.BorderColor
        }
    });
}).RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/sync/run", async (CommerceSyncService commerceSyncService) =>
    Results.Ok(await commerceSyncService.RunManualSyncAsync()))
    .DisableAntiforgery()
    .RequireAuthorization(AimsRbac.PolicySyncManage);

api.MapPost("/settings/button", async (ButtonSettingsWorkflowService buttonSettingsWorkflowService, ButtonSettings settings) =>
{
    var result = await buttonSettingsWorkflowService.SaveAsync(settings);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/inventory/items", async (InventoryWorkflowService inventoryWorkflowService, InventoryItem item) =>
{
    var result = await inventoryWorkflowService.SaveItemAsync(item);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapPost("/inventory/suppliers", async (InventoryWorkflowService inventoryWorkflowService, Supplier supplier) =>
{
    var result = await inventoryWorkflowService.SaveSupplierAsync(supplier);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapPost("/inventory/components", async (InventoryWorkflowService inventoryWorkflowService, ProductComponent component) =>
{
    var result = await inventoryWorkflowService.SaveProductComponentAsync(component);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapPost("/inventory/receive", async (InventoryWorkflowService inventoryWorkflowService, InventoryReceiveRequest request) =>
{
    var result = await inventoryWorkflowService.ReceiveAsync(request.Sku, request.ItemName, request.Quantity, request.Notes);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapPost("/inventory/adjust", async (InventoryWorkflowService inventoryWorkflowService, InventoryAdjustRequest request) =>
{
    var result = await inventoryWorkflowService.AdjustAsync(request.Sku, request.Delta, request.Notes);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapPost("/inventory/transform", async (InventoryWorkflowService inventoryWorkflowService, InventoryTransformRequest request) =>
{
    var result = await inventoryWorkflowService.TransformAsync(
        request.FromSku,
        request.FromQuantity,
        request.ToSku,
        request.ToSkuName,
        request.ToQuantity,
        request.Notes);

    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyInventoryManage);

api.MapPost("/production/arm", async (ProductionControlService productionControlService) =>
{
    var result = await productionControlService.ArmAsync();
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/production/targets", async (ProductionControlService productionControlService, NewLaserRequest request) =>
{
    var result = await productionControlService.AddLaserAsync(request);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/production/disarm", async (ProductionControlService productionControlService) =>
{
    var result = await productionControlService.DisarmAsync();
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyProductionManage);

api.MapPost("/production/fire", async (ProductionControlService productionControlService, FireProductionRequest request) =>
{
    var result = await productionControlService.FireAsync(request);
    return result.Succeeded ? Results.Ok(result) : Results.BadRequest(result);
}).DisableAntiforgery()
  .RequireAuthorization(AimsRbac.PolicyProductionManage);

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public sealed class InventoryReceiveRequest
{
    public string Sku { get; set; } = string.Empty;
    public string ItemName { get; set; } = string.Empty;
    public decimal Quantity { get; set; }
    public string? Notes { get; set; }
}

public sealed class InventoryAdjustRequest
{
    public string Sku { get; set; } = string.Empty;
    public decimal Delta { get; set; }
    public string? Notes { get; set; }
}

public sealed class InventoryTransformRequest
{
    public string FromSku { get; set; } = string.Empty;
    public decimal FromQuantity { get; set; }
    public string ToSku { get; set; } = string.Empty;
    public string ToSkuName { get; set; } = string.Empty;
    public decimal ToQuantity { get; set; }
    public string? Notes { get; set; }
}
