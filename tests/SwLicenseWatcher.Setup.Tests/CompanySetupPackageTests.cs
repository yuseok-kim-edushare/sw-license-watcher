using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup.Tests;

public class CompanySetupPackageTests
{
    [Fact]
    public void CreateFromDirectory_bakes_the_server_address_repository_and_notices()
    {
        using var directory = new TempDirectory();
        var release = Path.Combine(directory.Path, "release");
        WriteBundle(release);
        var output = Path.Combine(directory.Path, "SwLicenseWatcher-Setup.exe");

        CompanySetupPackage.CreateFromDirectory(
            release,
            "https://license.contoso.local",
            new string('k', 32),
            "https://github.com/Contoso/sw-license-watcher",
            output);

        var extracted = PayloadExtractor.ExtractZip(AttachedPayload.ReadZip(output), Path.Combine(directory.Path, "payload"));
        var settings = CompanySettingsStore.Load(PayloadLayout.GetCompanyJsonPath(extracted));
        Assert.Equal("https://license.contoso.local", settings.ServerBaseUrl);
        Assert.Equal(new string('k', 32), settings.AgentToken);
        Assert.Equal("https://github.com/Contoso/sw-license-watcher", settings.SourceRepositoryUrl);
        Assert.Contains("Npgsql", File.ReadAllText(PayloadLayout.GetThirdPartyNoticesPath(extracted)), StringComparison.Ordinal);
    }

    private static void WriteBundle(string release)
    {
        var setupUiDirectory = Path.Combine(release, PayloadLayout.SetupUiDirectory);
        var worker = PayloadLayout.GetWorkerDirectory(release);
        var watchdog = PayloadLayout.GetWatchdogDirectory(release);
        Directory.CreateDirectory(setupUiDirectory);
        Directory.CreateDirectory(worker);
        Directory.CreateDirectory(watchdog);
        File.WriteAllText(Path.Combine(release, PayloadLayout.LauncherFileName), "launcher");
        File.WriteAllText(Path.Combine(setupUiDirectory, PayloadLayout.SetupUiFileName), "setup");
        File.WriteAllText(Path.Combine(worker, PayloadLayout.WorkerExe), "worker");
        File.WriteAllText(Path.Combine(worker, PayloadLayout.VersionFileName), "1.2.3");
        File.WriteAllText(Path.Combine(watchdog, PayloadLayout.WatchdogExe), "watchdog");
    }
}
