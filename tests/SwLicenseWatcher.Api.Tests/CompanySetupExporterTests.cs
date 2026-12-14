using System.IO.Compression;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Api;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Api.Tests;

public class CompanySetupExporterTests
{
    [Fact]
    public async Task Create_builds_a_setup_executable_from_the_cached_packager_zip()
    {
        var root = NewRoot();
        try
        {
            WritePackagerZip(root, "1.2.3");
            var addresses = new CompanySetupAddressStore(Options.Create(GitHub(root)), new StubHostEnvironment(root));
            addresses.Save("https://license.contoso.local");
            var exporter = Exporter(root, addresses, new string('k', 32));

            using var built = await exporter.CreateAsync("1.2.3", SetupUrl, CancellationToken.None);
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
    public async Task Create_reuses_the_held_setup_without_the_packager_zip()
    {
        var root = NewRoot();
        try
        {
            WritePackagerZip(root, "1.2.3");
            var addresses = new CompanySetupAddressStore(Options.Create(GitHub(root)), new StubHostEnvironment(root));
            addresses.Save("https://license.contoso.local");
            var signer = new CountingSigner();
            var exporter = Exporter(root, addresses, new string('k', 32), signer);
            using (var first = await exporter.CreateAsync("1.2.3", SetupUrl, CancellationToken.None))
            {
                Assert.True(AttachedPayload.HasPayload(first.FilePath));
            }

            Assert.Equal(2, signer.Calls);
            File.Delete(Path.Combine(root, WorkerUpdatePackageNames.PackagerZipFileName("1.2.3")));

            using var second = await exporter.CreateAsync("1.2.3", SetupUrl, CancellationToken.None);
            Assert.Contains(
                $"{Path.DirectorySeparatorChar}.setup-download-",
                second.FilePath,
                StringComparison.OrdinalIgnoreCase);
            var settings = CompanySettingsStore.Load(PayloadLayout.GetCompanyJsonPath(
                PayloadExtractor.ExtractZip(AttachedPayload.ReadZip(second.FilePath), Path.Combine(root, "payload"))));
            Assert.Equal("https://license.contoso.local", settings.ServerBaseUrl);
            Assert.Equal(2, signer.Calls);

            addresses.Save("https://license.other.local");
            var missing = await Assert.ThrowsAsync<CompanySetupException>(() =>
                exporter.CreateAsync("1.2.3", SetupUrl, CancellationToken.None));
            Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Create_rebuilds_from_the_cached_packager_when_the_address_changes()
    {
        var root = NewRoot();
        try
        {
            WritePackagerZip(root, "1.2.3");
            var zipPath = Path.Combine(root, WorkerUpdatePackageNames.PackagerZipFileName("1.2.3"));
            var original = await File.ReadAllBytesAsync(zipPath, CancellationToken.None);
            var addresses = new CompanySetupAddressStore(Options.Create(GitHub(root)), new StubHostEnvironment(root));
            addresses.Save("https://license.contoso.local");
            var signer = new CountingSigner();
            var pins = new MemoryPins
            {
                Pin = new UpdateManifest(
                    InstallerDeploymentPin.TargetName,
                    "1.2.3",
                    "https://license.contoso.local/api/updates/installer/package/1.2.3",
                    new string('a', 64),
                    false,
                    InstallerDeploymentPin.StoredRollbackAfterMinutes)
            };
            var exporter = Exporter(
                root,
                addresses,
                new string('k', 32),
                signer,
                new InstallerUpdatePinService(
                    pins,
                    Options.Create(new SqlServerStorageOptions { ConnectionString = "Server=.;" })));

            using (await exporter.CreateAsync("1.2.3", SetupUrl, CancellationToken.None))
            {
            }

            Assert.Equal(SetupUrl, pins.Pin?.PackageUrl);
            Assert.NotEqual(new string('a', 64), pins.Pin?.Sha256);
            Assert.True(pins.Pin?.RequireAuthenticode);
            var firstSha = pins.Pin?.Sha256;

            addresses.Save("https://license.other.local");
            using var rebuilt = await exporter.CreateAsync("1.2.3", SetupUrl, CancellationToken.None);
            var settings = CompanySettingsStore.Load(PayloadLayout.GetCompanyJsonPath(
                PayloadExtractor.ExtractZip(AttachedPayload.ReadZip(rebuilt.FilePath), Path.Combine(root, "rebuilt"))));
            Assert.Equal("https://license.other.local", settings.ServerBaseUrl);
            Assert.Equal(4, signer.Calls);
            Assert.Equal(original, await File.ReadAllBytesAsync(zipPath, CancellationToken.None));
            Assert.NotEqual(firstSha, pins.Pin?.Sha256);
            Assert.Equal(SetupUrl, pins.Pin?.PackageUrl);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Create_requires_a_saved_address_a_token_and_a_cached_zip()
    {
        var root = NewRoot();
        try
        {
            var addresses = new CompanySetupAddressStore(Options.Create(GitHub(root)), new StubHostEnvironment(root));
            var missingAddress = Exporter(root, addresses, new string('k', 32));
            var addressError = await Assert.ThrowsAsync<CompanySetupException>(() =>
                missingAddress.CreateAsync("1.2.3", SetupUrl, CancellationToken.None));
            Assert.Equal(StatusCodes.Status400BadRequest, addressError.StatusCode);

            addresses.Save("https://license.contoso.local");
            var missingToken = Exporter(root, addresses, "short");
            var tokenError = await Assert.ThrowsAsync<CompanySetupException>(() =>
                missingToken.CreateAsync("1.2.3", SetupUrl, CancellationToken.None));
            Assert.Equal(StatusCodes.Status400BadRequest, tokenError.StatusCode);

            var missingZip = Exporter(root, addresses, new string('k', 32));
            var zipError = await Assert.ThrowsAsync<CompanySetupException>(() =>
                missingZip.CreateAsync("1.2.3", SetupUrl, CancellationToken.None));
            Assert.Equal(StatusCodes.Status404NotFound, zipError.StatusCode);
        }
        finally
        {
            Delete(root);
        }
    }

    private const string SetupUrl = "https://license.contoso.local/api/updates/installer/setup/1.2.3";

    private static CompanySetupExporter Exporter(
        string root,
        CompanySetupAddressStore addresses,
        string agentToken,
        IUpdatePackageSigner? signer = null,
        InstallerUpdatePinService? pins = null)
    {
        var gitHub = Options.Create(GitHub(root));
        return new CompanySetupExporter(
            addresses,
            new WorkerUpdatePackageStore(gitHub, new StubHostEnvironment(root)),
            pins ?? new InstallerUpdatePinService(
                new UnusedPinStore(),
                Options.Create(new SqlServerStorageOptions())),
            gitHub,
            Options.Create(new ApiSecurityOptions { AgentToken = agentToken, AdminToken = new string('a', 32) }),
            signer ?? DisabledUpdatePackageSigner.Instance);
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
        var toast = Path.Combine(worker, "toast");
        var removal = Path.Combine(worker, "removal");
        Directory.CreateDirectory(toast);
        Directory.CreateDirectory(removal);
        File.WriteAllText(Path.Combine(worker, PayloadLayout.WorkerExe), "worker");
        File.WriteAllText(Path.Combine(worker, PayloadLayout.VersionFileName), version);
        File.WriteAllText(Path.Combine(toast, "SwLicenseWatcher.Agent.Toast.exe"), "toast");
        File.WriteAllText(Path.Combine(removal, "SwLicenseWatcher.Agent.SoftwareRemoval.exe"), "removal");
        File.WriteAllText(Path.Combine(watchdog, PayloadLayout.WatchdogExe), "watchdog");
        ZipFile.CreateFromDirectory(stage, Path.Combine(root, WorkerUpdatePackageNames.PackagerZipFileName(version)));
    }

    private sealed class CountingSigner : IUpdatePackageSigner
    {
        public int Calls { get; private set; }

        public bool SignClientPackages => true;

        public bool SignServerPackages => false;

        public bool ShouldSignClient => true;

        public bool ShouldSignServer => false;

        public Task SignBinariesAsync(string directory, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }
    }

    private sealed class MemoryPins : IWorkerUpdatePinStore
    {
        public UpdateManifest? Pin { get; set; }

        public Task<UpdateManifest?> GetWorkerUpdatePinAsync(string targetServiceName, CancellationToken cancellationToken) =>
            Task.FromResult(
                string.Equals(targetServiceName, InstallerDeploymentPin.TargetName, StringComparison.Ordinal)
                    ? Pin
                    : null);

        public Task<UpdateManifest> UpsertWorkerUpdatePinAsync(UpdateManifest pin, CancellationToken cancellationToken)
        {
            Pin = pin;
            return Task.FromResult(pin);
        }

        public Task<bool> SeedWorkerUpdatePinIfEmptyAsync(UpdateManifest pin, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }

    private sealed class UnusedPinStore : IWorkerUpdatePinStore
    {
        public Task<UpdateManifest?> GetWorkerUpdatePinAsync(string targetServiceName, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<UpdateManifest> UpsertWorkerUpdatePinAsync(UpdateManifest pin, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<bool> SeedWorkerUpdatePinIfEmptyAsync(UpdateManifest pin, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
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
