using System.Net;
using System.Threading.RateLimiting;
using DnaX.Data.Migrations;
using DnaX.Hosting;
using DnaX.RemoteAccess;
using DnaX.RemoteAccess.Mcp;
using DnaX.RemoteAccess.Sqlite;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Monkeysphere.Core;
using Monkeysphere.Data;
using Monkeysphere.Web.Components;
using Monkeysphere.Web.Remote;
using Monkeysphere.Web.Security;
using Monkeysphere.Web;

if (args.Contains("--healthcheck", StringComparer.Ordinal))
{
    using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
    try { return (await probe.GetAsync("http://127.0.0.1:8080/health/ready")).IsSuccessStatusCode ? 0 : 1; }
    catch (HttpRequestException) { return 1; }
    catch (OperationCanceledException) { return 1; }
}
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

string writableDataRoot = ResolveDataRoot(builder.Configuration, builder.Environment);
Directory.CreateDirectory(writableDataRoot);
await using FileStream instanceLock = await AcquireInstanceLockAsync(
    Path.Combine(writableDataRoot, "monkeysphere.lock"),
    TimeSpan.FromSeconds(5));
string? restorePackage = RestorePackageArgument(args);
if (restorePackage is not null)
{
    string rollback = await OfflineBackupRestore.RestoreAsync(restorePackage, writableDataRoot);
    Console.WriteLine($"Restore completed. Previous data was retained at: {rollback}");
    return 0;
}

builder.Host.UseWindowsService(options => options.ServiceName = "Monkeysphere");
builder.Host.UseSystemd();

builder.Services.AddDnaXHosting();
builder.Services.AddOptions<DnaXPathOptions>()
    .Configure<IConfiguration>((options, configuration) =>
        options.WritableDataRoot = configuration["MONKEYSPHERE_DATA_ROOT"] ?? "data");
builder.Services.AddDataProtection()
    .SetApplicationName("Monkeysphere");
builder.Services.AddOptions<KeyManagementOptions>()
    .Configure<IConfiguration, IHostEnvironment, ILoggerFactory>((options, configuration, environment, loggerFactory) =>
    {
        string dataRoot = ResolveDataRoot(configuration, environment);
        DirectoryInfo keyDirectory = Directory.CreateDirectory(Path.Combine(dataRoot, "keys"));
        options.XmlRepository = new FileSystemXmlRepository(keyDirectory, loggerFactory);
    });
builder.Services.AddSingleton(new DebugResetAvailability(
    builder.Configuration.GetValue<bool>("Monkeysphere:Debug:AllowDatabaseReset")));
// Read from the composed configuration rather than the builder's, so a host that layers
// configuration on afterwards (a packaged deployment, a test) still governs the gate.
builder.Services.AddSingleton(provider => new BackstageAvailability(
    provider.GetRequiredService<IConfiguration>().GetValue<bool>("Monkeysphere:Backstage:Available")));
builder.Services.AddScoped<IBackstageAccount, HttpBackstageAccount>();
builder.Services.AddScoped<IBackstageVisibility, BackstageVisibility>();
builder.Services.AddHostedService<BackstageStartupWorker>();
// The deployment's only outbound request, and only used when an import asks for it. Registered as
// a concrete type rather than as IContactPhotoFetcher so nothing can acquire one by accident.
builder.Services.AddHttpClient<ContactPhotoFetcher>(ContactPhotoFetcher.Configure)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 3,
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    });
builder.Services.AddScoped<ICurrentDomainScope, HttpCurrentDomain>();
builder.Services.AddScoped<ICurrentDomain>(provider => provider.GetRequiredService<ICurrentDomainScope>());
builder.Services.AddMonkeysphereData();
builder.Services.AddOptions<BackupScheduleOptions>()
    .Bind(builder.Configuration.GetSection("Monkeysphere:Backups"));
builder.Services.AddHostedService<BackupScheduleWorker>();

builder.Services.AddSingleton(provider => AdministratorCredential.Load(provider.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(SessionLifetime.Load(builder.Configuration));
builder.Services.AddScoped<AbsoluteSessionCookieEvents>();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";
        // A __Host- prefixed cookie is always required to be Secure, while trusted
        // local deployments deliberately support plain HTTP. SameAsRequest makes
        // the cookie Secure as soon as the trusted proxy reports HTTPS.
        options.Cookie.Name = "Monkeysphere.Session";
        options.Cookie.HttpOnly = true;
        options.Cookie.IsEssential = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        // Idle timeout; it slides, so ordinary use keeps a session alive. The absolute ceiling
        // is enforced separately by AbsoluteSessionCookieEvents.
        options.ExpireTimeSpan = SessionLifetime.Load(builder.Configuration).IdleTimeout;
        options.SlidingExpiration = true;
        options.EventsType = typeof(AbsoluteSessionCookieEvents);
    });
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        }));
});

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<MonkeysphereRemoteQueries>();
builder.Services.AddScoped<MonkeysphereSchemaQueries>();
builder.Services.AddScoped<MonkeysphereStructureLifecycleQueries>();
builder.Services.AddScoped<MonkeysphereFieldLifecycleQueries>();
builder.Services.AddScoped<MonkeysphereOperationsQueries>();
builder.Services.AddScoped<MonkeysphereAdministrationCommands>();
builder.Services.AddScoped<RemotePresetQueries>();
builder.Services.AddScoped<RemoteCredentialManager>();
builder.Services.AddScoped<RemoteCommandIdentityProvider>();
builder.Services.AddScoped<RemoteRecordWriter>();
builder.Services.AddScoped<RemoteUploadCommands>();
builder.Services.AddScoped<RemoteContactPreviewCommands>();
builder.Services.AddScoped<RemoteContactExportCommands>();
builder.Services.AddScoped<RemoteRecordSourceCommands>();
builder.Services.AddScoped<RemoteImageCommands>();
builder.Services.AddScoped<RecordImageUploadService>();
builder.Services.AddHostedService<RecordPreviewCleanupWorker>();
builder.Services.AddHostedService<TagRenameWorker>();
builder.Services.AddHostedService<RemoteUploadCleanupWorker>();
builder.Services.AddDnaXRemoteAccess(builder.Configuration.GetSection("DnaX:RemoteAccess"));
builder.Services.AddDnaXRemoteAccessSqlite("RemoteAccess", provider =>
{
    string path = provider.GetRequiredService<IDnaXPaths>().ResolveWritable("remote-access.db");
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    SqliteConnectionStringBuilder connectionString = new()
    {
        DataSource = path,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Shared,
        Pooling = true,
        ForeignKeys = true,
        DefaultTimeout = 30,
    };
    return new SqliteConnection(connectionString.ConnectionString);
});
builder.Services.AddDnaXRemoteMcp()
    .WithTools<MonkeysphereRemoteTools>()
    .WithTools<MonkeysphereDiscoveryTools>()
    .WithTools<MonkeysphereSchemaTools>()
    .WithTools<MonkeysphereRecordWriteTools>()
    .WithTools<MonkeysphereRecordBatchTools>()
    .WithTools<MonkeysphereRecordDeletionTools>()
    .WithTools<MonkeysphereRecordMergeTools>()
    .WithTools<MonkeysphereRelationshipWriteTools>()
    .WithTools<MonkeysphereGraphSettingsTools>()
    .WithTools<MonkeysphereStructureWriteTools>()
    .WithTools<MonkeysphereStructureLifecycleTools>()
    .WithTools<MonkeysphereFieldLifecycleTools>()
    .WithTools<MonkeysphereOperationsTools>()
    .WithTools<MonkeysphereAdministrationTools>()
    .WithTools<MonkeyspherePresetReadTools>()
    .WithTools<MonkeyspherePresetWriteTools>()
    .WithTools<MonkeysphereDomainWriteTools>()
    .WithTools<MonkeysphereTagReadTools>()
    .WithTools<MonkeysphereTagWriteTools>()
    .WithTools<MonkeysphereSavedViewReadTools>()
    .WithTools<MonkeysphereSavedViewWriteTools>()
    .WithTools<MonkeysphereGraphViewReadTools>()
    .WithTools<MonkeysphereGraphViewWriteTools>()
    .WithTools<MonkeysphereCalendarTools>()
    .WithTools<MonkeysphereReminderTools>()
    .WithTools<MonkeysphereMapTools>()
    .WithTools<MonkeysphereDashboardTools>()
    .WithTools<MonkeysphereRecordQueryTools>()
    .WithTools<MonkeysphereUploadTools>()
    .WithTools<MonkeysphereContactPreviewTools>()
    .WithTools<MonkeysphereContactExportTools>()
    .WithTools<MonkeysphereRecordSourceTools>()
    .WithTools<MonkeysphereImageTools>();

string[] trustedProxyValues = (builder.Configuration["MONKEYSPHERE_TRUSTED_PROXIES"] ?? string.Empty)
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
IPAddress[] trustedProxies = trustedProxyValues.Select(value =>
    IPAddress.TryParse(value, out IPAddress? address)
        ? address
        : throw new InvalidOperationException("MONKEYSPHERE_TRUSTED_PROXIES contains an invalid IP address."))
    .ToArray();
if (trustedProxies.Length > 0)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost;
        options.ForwardLimit = 1;
        options.RequireHeaderSymmetry = true;
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (IPAddress address in trustedProxies)
        {
            options.KnownProxies.Add(address);
        }
    });
}

WebApplication app = builder.Build();

_ = app.Services.GetRequiredService<AdministratorCredential>();
await app.Services.InitializeMonkeysphereDomainsAsync();
await app.Services.MigrateDnaXDatabaseAsync("RemoteAccess");

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseMonkeysphereSecurityHeaders();

app.Use(async (context, next) =>
{
    try
    {
        await next(context);
    }
    catch (DomainValidationException) when (
        context.Request.Headers.ContainsKey(DomainSelection.HeaderName) &&
        !context.Response.HasStarted)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("The requested domain is invalid.");
    }
});

if (trustedProxies.Length > 0)
{
    app.UseForwardedHeaders();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAuthentication();
app.UseDnaXRemoteAccess();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous();
app.MapGet("/health/live", () => Results.Ok(new { status = "alive" })).AllowAnonymous();
app.MapGet("/health/ready", async (HttpContext context, IDnaXDatabaseMigrator migrator, CancellationToken token) =>
{
    try
    {
        bool ready = await context.RequestServices.AreDomainDatabasesReadyAsync(token)
            && (await migrator.GetStatusAsync("RemoteAccess", token)).State == DnaXMigrationState.Current;
        return ready ? Results.Ok(new { status = "ready" }) : Results.Json(new { status = "not-ready" }, statusCode: 503);
    }
    catch (Exception error) when (error is not OperationCanceledException) { return Results.Json(new { status = "not-ready" }, statusCode: 503); }
}).AllowAnonymous();
app.MapAdministratorAuthentication();
app.MapDomainSelection();
app.MapRecordImages();
app.MapRecordSourceValues();
app.MapCalendarExport();
app.MapVCardExport();
app.MapBackupDownloads();
app.MapMonkeysphereRemoteApi();
app.MapDnaXRemoteMcp();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

await app.RunAsync();
return 0;

static string? RestorePackageArgument(string[] arguments)
{
    int index = Array.FindIndex(arguments, argument => string.Equals(argument, "--restore-backup", StringComparison.OrdinalIgnoreCase));
    if (index < 0)
    {
        return null;
    }

    if (index + 1 >= arguments.Length || string.IsNullOrWhiteSpace(arguments[index + 1]))
    {
        throw new InvalidOperationException("--restore-backup requires a .monkeysphere-backup path.");
    }

    return arguments[index + 1];
}

static async Task<FileStream> AcquireInstanceLockAsync(string path, TimeSpan timeout)
{
    DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
    while (true)
    {
        try
        {
            return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException) when (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(50);
        }
        catch (IOException exception)
        {
            throw new IOException("Another Monkeysphere process is using this data root. Stop it before starting or restoring.", exception);
        }
    }
}

static string ResolveDataRoot(IConfiguration configuration, IHostEnvironment environment)
{
    string configured = configuration["MONKEYSPHERE_DATA_ROOT"] ?? "data";
    return Path.IsPathRooted(configured)
        ? Path.GetFullPath(configured)
        : Path.GetFullPath(Path.Combine(environment.ContentRootPath, configured));
}

public partial class Program;
