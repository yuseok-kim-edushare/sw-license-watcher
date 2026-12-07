using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Api;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Api.Tests;

public class CompanySetupExporterTests
{
    [Fact]
    public void Create_builds_a_setup_executable_from_the_cached_packager_zip()
    {
        var root = NewRoot();
        try
        {
            WritePackagerZip(root, "1.2.3");
            var addresses = new CompanySetupAddressStore(Options.Create(GitHub(root)), new StubHostEnvironment(root));
            addresses.Save("https://license.contoso.local");
            var exporter = Exporter(root, addresses, new string('k', 32));

            using var built = exporter.Create("1.2.3");
            var extracted = PayloadExtractor.ExtractZip(
                AttachedPayload.ReadZip(built.FilePath),
                Path.Combine(root, "payload"));
            var settings = CompanySettingsStore.Load(PayloadLayout.GetCompanyJsonPath(extracted));

            Assert.Equal(PayloadLayout.LauncherFileName, built.DownloadName);
            Assert.Equal("https://license.contoso.local", settings.ServerBaseUrl);
            Assert.Equal(new string('k', 32), settings.AgentToken);
            Assert.Equal("https://github.com/Contoso/sw-license-watcher", settings.SourceRepositoryUrl);
            Assert.Contains("BouncyCastle.Cryptography", File.ReadAllText(PayloadLayout.GetThirdPartyNoticesPath(extracted)), StringComparison.Ordinal);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Create_requires_a_saved_address_a_token_and_a_cached_zip()
    {
        var root = NewRoot();
        try
        {
            var addresses = new CompanySetupAddressStore(Options.Create(GitHub(root)), new StubHostEnvironment(root));
            var missingAddress = Exporter(root, addresses, new string('k', 32));
            var addressError = Assert.Throws<CompanySetupException>(() => missingAddress.Create("1.2.3"));
            Assert.Equal(StatusCodes.Status400BadRequest, addressError.StatusCode);

            addresses.Save("https://license.contoso.local");
            var missingToken = Exporter(root, addresses, "short");
            var tokenError = Assert.Throws<CompanySetupException>(() => missingToken.Create("1.2.3"));
            Assert.Equal(StatusCodes.Status400BadRequest, tokenError.StatusCode);

            var missingZip = Exporter(root, addresses, new string('k', 32));
            var zipError = Assert.Throws<CompanySetupException>(() => missingZip.Create("1.2.3"));
            Assert.Equal(StatusCodes.Status404NotFound, zipError.StatusCode);
        }
        finally
        {
            Delete(root);
        }
    }

    private static CompanySetupExporter Exporter(string root, CompanySetupAddressStore addresses, string agentToken)
    {
        var gitHub = Options.Create(GitHub(root));
        return new CompanySetupExporter(
            addresses,
            new WorkerUpdatePackageStore(gitHub, new StubHostEnvironment(root)),
            gitHub,
            Options.Create(new ApiSecurityOptions { AgentToken = agentToken, AdminToken = new string('a', 32) }));
    }

    private static GitHubUpdateOptions GitHub(string root) => new()
    {
        Owner = "Contoso",
        Repository = "sw-license-watcher",
        PackageDirectory = root,
        MaxPackageBytes = 8 * 1024 * 1024
    };

    private static void WritePackagerZip(string root, string version)
    {
        var stage = Path.Combine(root, "stage");
        var setupUi = Path.Combine(stage, PayloadLayout.SetupUiDirectory);
        var worker = PayloadLayout.GetWorkerDirectory(stage);
        var watchdog = PayloadLayout.GetWatchdogDirectory(stage);
        Directory.CreateDirectory(setupUi);
        Directory.CreateDirectory(worker);
        Directory.CreateDirectory(watchdog);
        File.WriteAllText(Path.Combine(stage, PayloadLayout.LauncherFileName), "launcher");
        File.WriteAllText(Path.Combine(setupUi, PayloadLayout.SetupUiFileName), "setup");
        File.WriteAllText(Path.Combine(worker, PayloadLayout.WorkerExe), "worker");
        File.WriteAllText(Path.Combine(worker, PayloadLayout.VersionFileName), version);
        File.WriteAllText(Path.Combine(watchdog, PayloadLayout.WatchdogExe), "watchdog");
        ZipFile.CreateFromDirectory(stage, Path.Combine(root, WorkerUpdatePackageNames.PackagerZipFileName(version)));
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "slw-setup-" + Guid.NewGuid().ToString("N"));

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
