using Microsoft.Extensions.Options;
using SwLicenseWatcher.Agent.Watchdog;
using SwLicenseWatcher.Core;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory
});
builder.Services.AddWindowsService(options => options.ServiceName = "SwLicenseWatcher.Agent.Watchdog");
builder.Services.AddOptions<WatchdogOptions>()
    .Bind(builder.Configuration.GetSection("Watchdog"))
    .Validate(
        options => !string.IsNullOrWhiteSpace(options.DeviceCode),
        "Watchdog:DeviceCode is required.")
    .Validate(
        options => Uri.TryCreate(options.ServerBaseUrl, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)),
        "Watchdog:ServerBaseUrl must use HTTPS (HTTP is allowed only for loopback diagnostics).")
    .Validate(options => !string.IsNullOrWhiteSpace(options.ApiToken), "Watchdog:ApiToken is required.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.WorkerHealthFilePath),
        "Watchdog:WorkerHealthFilePath is required to verify Worker health after an update.")
    .Validate(WatchdogOptionsValidator.HasSafeDirectories,
        "Watchdog staging, backup, and Worker install directories must be distinct, non-root, and non-overlapping.")
    .Validate(options => options.MaxPackageBytes > 0 && options.MaxExtractedBytes >= options.MaxPackageBytes,
        "Watchdog package limits must be positive and MaxExtractedBytes must be at least MaxPackageBytes.")
    .ValidateOnStart();
builder.Services.AddHttpClient<UpdateManifestClient>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<WatchdogOptions>>().Value;
    client.BaseAddress = new Uri(options.ServerBaseUrl);
});
builder.Services.AddHttpClient<IPackageDownloader, PackageDownloader>(client =>
{
    // HttpClient.Timeout defaults to 100 seconds and aborts a Worker package after that,
    // even while bytes are still arriving. PackageDownloader cancels a read that goes
    // quiet so a stalled connection still returns to the update loop.
    client.Timeout = Timeout.InfiniteTimeSpan;
});
builder.Services.AddSingleton<IUpdatePackageVerifier, UpdatePackageVerifier>();
builder.Services.AddSingleton<ISafeZipExtractor, SafeZipExtractor>();
builder.Services.AddSingleton<WorkerUpdateFileSystem>();
builder.Services.AddSingleton<IWorkerServiceControl, WorkerServiceControl>();
builder.Services.AddSingleton<WorkerHealthMonitor>();
builder.Services.AddSingleton<IWorkerDeploymentManager, WorkerDeploymentManager>();
builder.Services.AddSingleton<IUninstallRegistryVersionWriter, UninstallRegistryVersionWriter>();
builder.Services.AddSingleton<WorkerUpdateManager>();
builder.Services.AddHostedService<Worker>();

await builder.Build().RunAsync();
