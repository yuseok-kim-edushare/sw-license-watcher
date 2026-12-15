using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Api;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Api.Tests;

public class WorkerUpdatePackageStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "slw-pkg-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Save_and_resolve_a_safe_version_and_reject_traversal()
    {
        var store = CreateStore();
        await using var payload = new MemoryStream("worker-zip"u8.ToArray());
        await store.SavePackageAsync("v1.2.3", payload, CancellationToken.None);

        Assert.True(store.TryGetPackagePath("1.2.3", out var path));
        Assert.Equal("worker-zip", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        await using var packager = new MemoryStream("packager-zip"u8.ToArray());
        await store.SavePackagerPackageAsync("v1.2.3", packager, CancellationToken.None);
        Assert.True(store.TryGetPackagerPackagePath("1.2.3", out var packagerPath));
        Assert.Equal("packager-zip", await File.ReadAllTextAsync(packagerPath, TestContext.Current.CancellationToken));
        Assert.NotEqual(path, packagerPath);
        Assert.False(store.TryGetPackagePath("../evil", out _));
        Assert.False(store.TryGetPackagerPackagePath("../evil", out _));
        Assert.False(store.TryGetPackagePath("missing", out _));
    }

    [Fact]
    public void DeleteAbandonedSetupDownloads_removes_link_directories_and_keeps_cached_packages()
    {
        Directory.CreateDirectory(_root);
        var store = CreateStore();
        var cached = Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip");
        File.WriteAllBytes(cached, [1, 2, 3]);
        var leftover = Path.Combine(_root, WorkerUpdatePackageStore.SetupDownloadDirectoryPrefix + "abc");
        Directory.CreateDirectory(leftover);
        File.WriteAllBytes(Path.Combine(leftover, "SwLicenseWatcher-Setup.exe"), [9]);
        var keep = Path.Combine(_root, "keep-me");
        Directory.CreateDirectory(keep);
        File.WriteAllBytes(Path.Combine(keep, "note.txt"), [4]);

        store.DeleteAbandonedSetupDownloads();

        Assert.False(Directory.Exists(leftover));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(cached));
        Assert.Equal(new byte[] { 4 }, File.ReadAllBytes(Path.Combine(keep, "note.txt")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private WorkerUpdatePackageStore CreateStore() =>
        new(
            Options.Create(new GitHubUpdateOptions { PackageDirectory = _root }),
            new StubHostEnvironment(_root));
}

public class WorkerUpdatePackageUrlsTests
{
    [Fact]
    public void Builds_an_absolute_package_url_from_the_incoming_request()
    {
        var http = new DefaultHttpContext();
        http.Request.Scheme = "https";
        http.Request.Host = new HostString("license.contoso.local", 443);
        http.Request.PathBase = "/slw";

        Assert.Equal(
            "https://license.contoso.local/slw/api/updates/worker/package/1.2.3",
            WorkerUpdatePackageUrls.ForRequest(http.Request, "1.2.3"));
    }

    [Fact]
    public void Rewrites_the_pin_only_when_the_package_is_cached()
    {
        var root = Path.Combine(Path.GetTempPath(), "slw-url-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new WorkerUpdatePackageStore(
                Options.Create(new GitHubUpdateOptions { PackageDirectory = root }),
                new StubHostEnvironment(root));
            var pin = new UpdateManifest(
                "SwLicenseWatcher.Agent.Worker",
                "1.2.3",
                "https://github.com/org/repo/releases/download/1.2.3/SwLicenseWatcher.Agent.Worker-1.2.3.zip",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                false,
                10);
            var http = new DefaultHttpContext();
            http.Request.Scheme = "https";
            http.Request.Host = new HostString("api.example.local");

            Assert.Equal(pin.PackageUrl, WorkerUpdatePackageUrls.WithLocalPackageUrlIfCached(pin, http.Request, store).PackageUrl);

            File.WriteAllBytes(Path.Combine(root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip"), [1]);
            Assert.Equal(
                "https://api.example.local/api/updates/worker/package/1.2.3",
                WorkerUpdatePackageUrls.WithLocalPackageUrlIfCached(pin, http.Request, store).PackageUrl);
            Assert.Equal(
                pin.PackageUrl,
                WorkerUpdatePackageUrls.WithLocalInstallerPackageUrlIfCached(pin, http.Request, store).PackageUrl);

            File.WriteAllBytes(Path.Combine(root, "SwLicenseWatcher.Packager-1.2.3.zip"), [2]);
            Assert.Equal(
                "https://api.example.local/api/updates/installer/package/1.2.3",
                WorkerUpdatePackageUrls.WithLocalInstallerPackageUrlIfCached(pin, http.Request, store).PackageUrl);

            File.WriteAllBytes(
                Path.Combine(root, WorkerUpdatePackageNames.CompanySetupExeFileName("1.2.3", "https://license.contoso.local")),
                [3]);
            Assert.Equal(
                "https://api.example.local/api/updates/installer/setup/1.2.3",
                WorkerUpdatePackageUrls.WithLocalInstallerPackageUrlIfCached(pin, http.Request, store).PackageUrl);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}

public class GitHubWorkerUpdateImporterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "slw-gh-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ImportClientPackagesAsync_downloads_both_zips_once_and_pins_both()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = LayoutZip(workerPackage: false, "binary"u8.ToArray());
        var workerSha = Sha(worker);
        var handler = new GitHubHandler(worker, packager, Checksums(worker, packager));
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(handler, store, unsignedPackages: unsigned);

        var imported = await importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None);

        Assert.Equal("1.2.3", imported.Worker.Version);
        Assert.Equal(workerSha, imported.Worker.Sha256);
        Assert.True(imported.Worker.Pinned);
        Assert.Equal("https://license.contoso.local/api/updates/worker/package/1.2.3", imported.Worker.PackageUrl);
        var setupSha = Sha(await File.ReadAllBytesAsync(SetupCache(), TestContext.Current.CancellationToken));
        Assert.Equal(setupSha, imported.Installer.Sha256);
        Assert.NotEqual(Sha(packager), imported.Installer.Sha256);
        Assert.True(imported.Installer.Pinned);
        Assert.Equal("https://license.contoso.local/api/updates/installer/setup/1.2.3", imported.Installer.PackageUrl);
        Assert.Equal("1.2.3", store.Pin?.Version);
        Assert.Equal(workerSha, store.Pin?.Sha256);
        Assert.False(store.Pin?.RequireAuthenticode);
        var installer = store.PinFor(InstallerDeploymentPin.TargetName);
        Assert.NotNull(installer);
        Assert.Equal(InstallerDeploymentPin.TargetName, installer.TargetServiceName);
        Assert.Equal(setupSha, installer.Sha256);
        Assert.Equal(InstallerDeploymentPin.StoredRollbackAfterMinutes, installer.RollbackAfterMinutes);
        Assert.False(installer.RequireAuthenticode);
        Assert.Empty(unsigned.Calls);
        Assert.Equal("worker-package", await File.ReadAllTextAsync(WorkerCache(), TestContext.Current.CancellationToken));
        Assert.Equal(packager, await File.ReadAllBytesAsync(PackagerCache(), TestContext.Current.CancellationToken));
        var extracted = PayloadExtractor.ExtractZip(
            AttachedPayload.ReadZip(SetupCache()),
            Path.Combine(_root, "payload"));
        var settings = CompanySettingsStore.Load(PayloadLayout.GetCompanyJsonPath(extracted));
        Assert.Equal("https://license.contoso.local", settings.ServerBaseUrl);
        Assert.Equal(new string('k', 32), settings.AgentToken);
        Assert.Equal(1, CountPath(handler.Paths, "/releases/tags/1.2.3"));
        Assert.Equal(1, CountPath(handler.Paths, "SHA256SUMS.txt"));
        Assert.Equal(1, CountPath(handler.Paths, "SwLicenseWatcher.Agent.Worker-1.2.3.zip"));
        Assert.Equal(1, CountPath(handler.Paths, "SwLicenseWatcher.Packager-1.2.3.zip"));
    }

    [Fact]
    public async Task ImportClientPackagesAsync_skips_both_pins_when_update_pin_is_false()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = LayoutZip(workerPackage: false, "binary"u8.ToArray());
        var store = new MemoryPinStore();
        var importer = CreateImporter(new GitHubHandler(worker, packager, Checksums(worker, packager)), store);

        var imported = await importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3", UpdatePin: false),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None);

        Assert.False(imported.Worker.Pinned);
        Assert.False(imported.Installer.Pinned);
        Assert.Equal("0.0.1", store.Pin?.Version);
        Assert.Null(store.PinFor(InstallerDeploymentPin.TargetName));
        Assert.True(File.Exists(WorkerCache()));
        Assert.True(File.Exists(PackagerCache()));
        Assert.True(File.Exists(SetupCache()));
        Assert.Equal(packager, await File.ReadAllBytesAsync(PackagerCache(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ImportClientPackagesAsync_does_not_cache_when_the_packager_asset_is_missing()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = "packager-package"u8.ToArray();
        var store = new MemoryPinStore();
        var importer = CreateImporter(
            new GitHubHandler(worker, packager, Checksums(worker, packager), includePackager: false),
            store);

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None));

        Assert.Contains("SwLicenseWatcher.Packager-1.2.3.zip", ex.Message, StringComparison.Ordinal);
        Assert.Equal("0.0.1", store.Pin?.Version);
        Assert.Null(store.PinFor(InstallerDeploymentPin.TargetName));
        Assert.False(File.Exists(WorkerCache()));
        Assert.False(File.Exists(PackagerCache()));
    }

    [Fact]
    public async Task ImportClientPackagesAsync_fails_before_download_without_an_installer_database()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = "packager-package"u8.ToArray();
        var handler = new GitHubHandler(worker, packager, Checksums(worker, packager));
        var importer = CreateImporter(handler, new MemoryPinStore(), connectionString: "");

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None));

        Assert.Contains("inventory database", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", handler.Paths);
    }

    [Fact]
    public async Task ImportClientPackagesAsync_fails_before_download_without_a_company_address()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = "packager-package"u8.ToArray();
        var handler = new GitHubHandler(worker, packager, Checksums(worker, packager));
        var importer = CreateImporter(handler, new MemoryPinStore(), saveAddress: false);

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Contains("employee server address", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", handler.Paths);
    }

    [Fact]
    public async Task ImportClientPackagesAsync_fails_before_download_without_a_usable_agent_token()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = "packager-package"u8.ToArray();
        var handler = new GitHubHandler(worker, packager, Checksums(worker, packager));
        var importer = CreateImporter(handler, new MemoryPinStore(), agentToken: "short");

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Contains("AgentToken", ex.Message, StringComparison.Ordinal);
        Assert.Equal("", handler.Paths);
    }

    [Fact]
    public async Task GetSourceAsync_marks_cached_releases()
    {
        var worker = "worker-package"u8.ToArray();
        var packager = "packager-package"u8.ToArray();
        var handler = new GitHubHandler(worker, packager, Checksums(worker, packager));
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(
            Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip"),
            worker,
            TestContext.Current.CancellationToken);
        var importer = CreateImporter(handler, new MemoryPinStore());

        var source = await importer.GetSourceAsync(CancellationToken.None);

        Assert.True(source.Configured);
        var release = Assert.Single(source.Releases);
        Assert.Equal("1.2.3", release.Version);
        Assert.True(release.HasWorkerPackage);
        Assert.True(release.HasChecksums);
        Assert.True(release.HasPackagerPackage);
        Assert.True(release.Cached);
    }

    [Fact]
    public async Task ImportClientPackagesAsync_signs_client_exes_before_the_installer_exe()
    {
        var payload = "binary"u8.ToArray();
        var worker = LayoutZip(workerPackage: true, payload);
        var packager = LayoutZip(workerPackage: false, payload);
        var signer = new RecordingSigner();
        var store = new MemoryPinStore();
        var importer = CreateImporter(
            new GitHubHandler(worker, packager, Checksums(worker, packager)),
            store,
            signer,
            maxPackageBytes: 8 * 1024 * 1024);

        await importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None);

        Assert.Equal(2, signer.Calls);
        Assert.Equal(
            [
                "worker/SwLicenseWatcher.Agent.Worker.exe",
                "packager/agent-worker/win-x64/SwLicenseWatcher.Agent.Worker.exe",
                "worker/watchdog-update/SwLicenseWatcher.Agent.Watchdog.exe",
                "packager/agent-watchdog/win-x64/SwLicenseWatcher.Agent.Watchdog.exe",
                "worker/toast/SwLicenseWatcher.Agent.Toast.exe",
                "packager/agent-worker/win-x64/toast/SwLicenseWatcher.Agent.Toast.exe",
                "worker/removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe",
                "packager/agent-worker/win-x64/removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe",
                "worker/nested/extra.dll",
                "packager/setup-ui/SwLicenseWatcher.Setup.exe",
                "setup/SwLicenseWatcher-Setup.exe"
            ],
            signer.Files.Select(SignPath).ToArray());
        Assert.True(store.Pin?.RequireAuthenticode);
        Assert.True(store.PinFor(InstallerDeploymentPin.TargetName)?.RequireAuthenticode);
    }

    [Fact]
    public async Task ImportClientPackagesAsync_leaves_both_pins_when_installer_signing_fails()
    {
        var payload = "binary"u8.ToArray();
        var worker = LayoutZip(workerPackage: true, payload);
        var packager = LayoutZip(workerPackage: false, payload);
        var signer = new RecordingSigner { FailOnFileName = "SwLicenseWatcher-Setup.exe" };
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(
            new GitHubHandler(worker, packager, Checksums(worker, packager)),
            store,
            signer,
            maxPackageBytes: 8 * 1024 * 1024,
            unsignedPackages: unsigned);

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None));

        Assert.Contains("SwLicenseWatcher-Setup.exe", ex.Message, StringComparison.Ordinal);
        Assert.Equal("0.0.1", store.Pin?.Version);
        Assert.Null(store.PinFor(InstallerDeploymentPin.TargetName));
        Assert.Equal([("client", "1.2.3")], unsigned.Calls);
        Assert.False(File.Exists(WorkerCache()));
        Assert.False(File.Exists(PackagerCache()));
        Assert.DoesNotContain(signer.Files, path => path.EndsWith("Packager.exe", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ImportClientPackagesAsync_signs_with_a_test_certificate_and_rehashes_both_pins()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "signtool signs Windows PE files.");
        var signTool = TestCodeSigning.FindSignTool();
        Assert.SkipUnless(signTool is not null, "signtool.exe was not found under the Windows SDK.");
        var payload = File.ReadAllBytes(typeof(TestCodeSigning).Assembly.Location);
        var worker = LayoutZip(workerPackage: true, payload);
        var packager = LayoutZip(workerPackage: false, payload);
        var password = "test-password";
        Directory.CreateDirectory(_root);
        var pfx = TestCodeSigning.WritePfx(_root, password);
        var signer = new LocalCertificatePackageSigner(signTool!, pfx, password);
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(
            new GitHubHandler(worker, packager, Checksums(worker, packager)),
            store,
            signer,
            maxPackageBytes: 256 * 1024 * 1024,
            unsignedPackages: unsigned);

        var imported = await importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None);

        Assert.NotEqual(Sha(worker), imported.Worker.Sha256);
        Assert.NotEqual(Sha(packager), imported.Installer.Sha256);
        Assert.True(store.Pin?.RequireAuthenticode);
        Assert.True(store.PinFor(InstallerDeploymentPin.TargetName)?.RequireAuthenticode);
        Assert.Equal(imported.Worker.Sha256, Sha(await File.ReadAllBytesAsync(WorkerCache(), TestContext.Current.CancellationToken)));
        Assert.Equal(packager, await File.ReadAllBytesAsync(PackagerCache(), TestContext.Current.CancellationToken));
        Assert.Equal(imported.Installer.Sha256, Sha(await File.ReadAllBytesAsync(SetupCache(), TestContext.Current.CancellationToken)));
        Assert.True(SignedFileCertificate.HasCertificate(ExtractEntry(WorkerCache(), "SwLicenseWatcher.Agent.Worker.exe")));
        Assert.True(SignedFileCertificate.HasCertificate(SetupCache()));
        Assert.True(AttachedPayload.HasPayload(SetupCache()));
        Assert.Equal((byte)'P', AttachedPayload.ReadZip(SetupCache())[0]);
        Assert.False(SignedFileCertificate.HasCertificate(ExtractEntry(PackagerCache(), "Packager.exe")));
        Assert.Empty(unsigned.Calls);
    }

    [Fact]
    public async Task ImportClientPackagesAsync_leaves_the_pins_when_signtool_fails()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "signtool signs Windows PE files.");
        var signTool = TestCodeSigning.FindSignTool();
        Assert.SkipUnless(signTool is not null, "signtool.exe was not found under the Windows SDK.");
        var payload = File.ReadAllBytes(typeof(TestCodeSigning).Assembly.Location);
        var worker = LayoutZip(workerPackage: true, payload);
        var packager = LayoutZip(workerPackage: false, payload);
        Directory.CreateDirectory(_root);
        var pfx = TestCodeSigning.WritePfx(_root, "test-password");
        var signer = new LocalCertificatePackageSigner(signTool!, pfx, "wrong-password");
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(
            new GitHubHandler(worker, packager, Checksums(worker, packager)),
            store,
            signer,
            maxPackageBytes: 256 * 1024 * 1024,
            unsignedPackages: unsigned);

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportClientPackagesAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            version => $"https://license.contoso.local/api/updates/installer/setup/{version}",
            CancellationToken.None));

        Assert.Contains("signtool", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0.0.1", store.Pin?.Version);
        Assert.Null(store.PinFor(InstallerDeploymentPin.TargetName));
        Assert.Equal([("client", "1.2.3")], unsigned.Calls);
        Assert.False(File.Exists(WorkerCache()));
        Assert.False(File.Exists(PackagerCache()));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private string WorkerCache() => Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip");

    private string PackagerCache() => Path.Combine(_root, "SwLicenseWatcher.Packager-1.2.3.zip");

    private string SetupCache() =>
        Path.Combine(_root, WorkerUpdatePackageNames.CompanySetupExeFileName("1.2.3", "https://license.contoso.local"));

    private static string Sha(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Checksums(byte[] worker, byte[] packager) =>
        $"{Sha(worker)}  SwLicenseWatcher.Agent.Worker-1.2.3.zip{Environment.NewLine}{Sha(packager)}  SwLicenseWatcher.Packager-1.2.3.zip{Environment.NewLine}";

    private static int CountPath(string paths, string fragment) =>
        paths.Split('\n').Count(line => line.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static string SignPath(string path)
    {
        var slash = path.Replace('\\', '/');
        var start = -1;
        foreach (var marker in new[] { "/worker/", "/packager/", "/setup/" })
        {
            var index = slash.LastIndexOf(marker, StringComparison.Ordinal);
            if (index > start)
            {
                start = index;
            }
        }

        return start < 0 ? slash : slash[(start + 1)..];
    }

    private static byte[] LayoutZip(bool workerPackage, byte[] payload) =>
        workerPackage
            ? Zip(
                ("SwLicenseWatcher.Agent.Worker.exe", payload),
                ("watchdog-update/SwLicenseWatcher.Agent.Watchdog.exe", payload),
                ("toast/SwLicenseWatcher.Agent.Toast.exe", payload),
                ("removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe", payload),
                ("nested/extra.dll", payload))
            : Zip(
                ("agent-worker/win-x64/SwLicenseWatcher.Agent.Worker.exe", payload),
                ("agent-watchdog/win-x64/SwLicenseWatcher.Agent.Watchdog.exe", payload),
                ("agent-worker/win-x64/toast/SwLicenseWatcher.Agent.Toast.exe", payload),
                ("agent-worker/win-x64/removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe", payload),
                ("extra-installer.dll", payload),
                ("SwLicenseWatcher-Setup.exe", payload),
                ("setup-ui/SwLicenseWatcher.Setup.exe", payload),
                ("Packager.exe", payload));

    private static byte[] Zip(params (string Name, byte[] Content)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var output = entry.Open();
                output.Write(content);
            }
        }

        return stream.ToArray();
    }

    private string ExtractEntry(string zipPath, string entryName)
    {
        using var archive = System.IO.Compression.ZipFile.OpenRead(zipPath);
        var entry = archive.Entries.Single(item => string.Equals(item.FullName, entryName, StringComparison.OrdinalIgnoreCase) ||
            item.FullName.EndsWith("/" + entryName, StringComparison.OrdinalIgnoreCase));
        var destination = Path.Combine(_root, "signed-" + entryName);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var input = entry.Open();
        using var output = File.Create(destination);
        input.CopyTo(output);
        return destination;
    }

    private GitHubWorkerUpdateImporter CreateImporter(
        HttpMessageHandler handler,
        IWorkerUpdatePinStore pins,
        IUpdatePackageSigner? signer = null,
        long maxPackageBytes = 1024 * 1024,
        RecordingUnsignedPackageNotifier? unsignedPackages = null,
        string connectionString = "Server=.;",
        bool saveAddress = true,
        string agentToken = "")
    {
        var githubOptions = Options.Create(new GitHubUpdateOptions
        {
            Owner = "org",
            Repository = "repo",
            PackageDirectory = _root,
            MaxPackageBytes = maxPackageBytes
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SwLicenseWatcher.Api.Tests");
        var storage = Options.Create(new SqlServerStorageOptions { ConnectionString = connectionString });
        var addressStore = new CompanySetupAddressStore(githubOptions, new StubHostEnvironment(_root));
        if (saveAddress)
        {
            addressStore.Save("https://license.contoso.local");
        }

        var pinService = new WorkerUpdatePinService(
            pins,
            Options.Create(new UpdateManifestOptions
            {
                TargetServiceName = "SwLicenseWatcher.Agent.Worker",
                Version = "0.0.1",
                PackageUrl = "https://example.local/worker.zip",
                Sha256 = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                RequireAuthenticode = false,
                RollbackAfterMinutes = 10
            }),
            storage,
            NullLogger<WorkerUpdatePinService>.Instance);
        return new GitHubWorkerUpdateImporter(
            new GitHubReleaseClient(http, githubOptions),
            new WorkerUpdatePackageStore(githubOptions, new StubHostEnvironment(_root)),
            pinService,
            new InstallerUpdatePinService(pins, storage),
            addressStore,
            githubOptions,
            Options.Create(new ApiSecurityOptions
            {
                AgentToken = string.IsNullOrEmpty(agentToken) ? new string('k', 32) : agentToken,
                AdminToken = new string('a', 32)
            }),
            signer ?? DisabledUpdatePackageSigner.Instance,
            unsignedPackages ?? new RecordingUnsignedPackageNotifier(),
            NullLogger<GitHubWorkerUpdateImporter>.Instance);
    }

    private sealed class RecordingSigner : IUpdatePackageSigner
    {
        public bool SignClientPackages { get; init; } = true;

        public bool SignServerPackages => false;

        public bool ShouldSignClient { get; init; } = true;

        public bool ShouldSignServer => false;

        public List<string> Files { get; } = [];

        public int Calls { get; private set; }

        public string? FailOnFileName { get; init; }

        public Task SignBinariesAsync(string directory, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
        {
            Calls++;
            foreach (var file in files)
            {
                if (FailOnFileName is not null &&
                    string.Equals(Path.GetFileName(file), FailOnFileName, StringComparison.OrdinalIgnoreCase))
                {
                    throw new UpdatePackageSignException($"signing failed for {FailOnFileName}");
                }

                Files.Add(file);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class GitHubHandler(byte[] workerZip, byte[] packagerZip, string sums, bool includePackager = true) : HttpMessageHandler
    {
        public string Paths { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            Paths += path + "\n";
            var name = Path.GetFileName(path);
            if (path.Contains("/releases/tags/", StringComparison.Ordinal) ||
                path.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return Json(ReleaseJson, array: false);
            }

            if (path.EndsWith("/releases", StringComparison.Ordinal))
            {
                return Json(ReleaseJson, array: true);
            }

            if (string.Equals(name, "SwLicenseWatcher.Agent.Worker-1.2.3.zip", StringComparison.OrdinalIgnoreCase))
            {
                return Bytes(workerZip);
            }

            if (string.Equals(name, "SwLicenseWatcher.Packager-1.2.3.zip", StringComparison.OrdinalIgnoreCase))
            {
                return Bytes(packagerZip);
            }

            if (string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return Bytes(Encoding.UTF8.GetBytes(sums));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private string ReleaseJson => includePackager ? ReleaseWithBothPackages : ReleaseWithoutPackager;

        private const string ReleaseWithBothPackages = """
            {
              "tag_name": "1.2.3",
              "published_at": "2026-01-01T00:00:00Z",
              "assets": [
                {
                  "name": "SwLicenseWatcher.Agent.Worker-1.2.3.zip",
                  "url": "https://api.github.com/repos/org/repo/releases/assets/1",
                  "browser_download_url": "https://github.com/org/repo/releases/download/1.2.3/SwLicenseWatcher.Agent.Worker-1.2.3.zip",
                  "size": 14
                },
                {
                  "name": "SwLicenseWatcher.Packager-1.2.3.zip",
                  "url": "https://api.github.com/repos/org/repo/releases/assets/3",
                  "browser_download_url": "https://github.com/org/repo/releases/download/1.2.3/SwLicenseWatcher.Packager-1.2.3.zip",
                  "size": 16
                },
                {
                  "name": "SHA256SUMS.txt",
                  "url": "https://api.github.com/repos/org/repo/releases/assets/2",
                  "browser_download_url": "https://github.com/org/repo/releases/download/1.2.3/SHA256SUMS.txt",
                  "size": 80
                }
              ]
            }
            """;

        private const string ReleaseWithoutPackager = """
            {
              "tag_name": "1.2.3",
              "published_at": "2026-01-01T00:00:00Z",
              "assets": [
                {
                  "name": "SwLicenseWatcher.Agent.Worker-1.2.3.zip",
                  "url": "https://api.github.com/repos/org/repo/releases/assets/1",
                  "browser_download_url": "https://github.com/org/repo/releases/download/1.2.3/SwLicenseWatcher.Agent.Worker-1.2.3.zip",
                  "size": 14
                },
                {
                  "name": "SHA256SUMS.txt",
                  "url": "https://api.github.com/repos/org/repo/releases/assets/2",
                  "browser_download_url": "https://github.com/org/repo/releases/download/1.2.3/SHA256SUMS.txt",
                  "size": 80
                }
              ]
            }
            """;

        private static Task<HttpResponseMessage> Json(string body, bool array)
        {
            var payload = array ? "[" + body + "]" : body;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }

        private static Task<HttpResponseMessage> Bytes(byte[] body) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body)
            });
    }

    internal sealed class RecordingUnsignedPackageNotifier : IUnsignedPackageNotifier
    {
        public List<(string Target, string Version)> Calls { get; } = [];

        public void NotifyUnsigned(string target, string version) => Calls.Add((target, version));
    }

    private sealed class MemoryPinStore : IWorkerUpdatePinStore
    {
        private readonly Dictionary<string, UpdateManifest> _pins = new(StringComparer.Ordinal)
        {
            ["SwLicenseWatcher.Agent.Worker"] = new(
                "SwLicenseWatcher.Agent.Worker",
                "0.0.1",
                "https://example.local/worker.zip",
                "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                true,
                10)
        };

        public UpdateManifest? Pin => PinFor("SwLicenseWatcher.Agent.Worker");

        public UpdateManifest? PinFor(string targetServiceName) =>
            _pins.TryGetValue(targetServiceName, out var pin) ? pin : null;

        public Task<UpdateManifest?> GetWorkerUpdatePinAsync(string targetServiceName, CancellationToken cancellationToken) =>
            Task.FromResult(PinFor(targetServiceName));

        public Task<UpdateManifest> UpsertWorkerUpdatePinAsync(UpdateManifest pin, CancellationToken cancellationToken)
        {
            _pins[pin.TargetServiceName] = pin;
            return Task.FromResult(pin);
        }

        public Task<bool> SeedWorkerUpdatePinIfEmptyAsync(UpdateManifest pin, CancellationToken cancellationToken) =>
            Task.FromResult(false);
    }
}

internal sealed class StubHostEnvironment(string contentRoot) : IHostEnvironment
{
    public string EnvironmentName { get; set; } = Environments.Development;
    public string ApplicationName { get; set; } = "tests";
    public string ContentRootPath { get; set; } = contentRoot;
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
}

public class ClientPackageSignOrderTests
{
    [Fact]
    public void Build_rejects_a_missing_or_duplicate_expected_executable()
    {
        var root = Path.Combine(Path.GetTempPath(), "slw-order-" + Guid.NewGuid().ToString("N"));
        var worker = Path.Combine(root, "worker");
        var packager = Path.Combine(root, "packager");
        try
        {
            WriteLayout(worker, packager);
            File.Delete(Path.Combine(worker, "toast", "SwLicenseWatcher.Agent.Toast.exe"));
            var missing = Assert.Throws<UpdatePackageSignException>(() => ClientPackageSignOrder.Build(worker, packager));
            Assert.Contains("does not contain SwLicenseWatcher.Agent.Toast.exe", missing.Message, StringComparison.Ordinal);

            Write(worker, "toast/SwLicenseWatcher.Agent.Toast.exe");
            Write(worker, "other/SwLicenseWatcher.Agent.Worker.exe");
            var duplicate = Assert.Throws<UpdatePackageSignException>(() => ClientPackageSignOrder.Build(worker, packager));
            Assert.Contains("more than one SwLicenseWatcher.Agent.Worker.exe", duplicate.Message, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static void WriteLayout(string worker, string packager)
    {
        Write(worker, "SwLicenseWatcher.Agent.Worker.exe");
        Write(worker, "watchdog-update/SwLicenseWatcher.Agent.Watchdog.exe");
        Write(worker, "toast/SwLicenseWatcher.Agent.Toast.exe");
        Write(worker, "removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe");
        Write(packager, "agent-worker/win-x64/SwLicenseWatcher.Agent.Worker.exe");
        Write(packager, "agent-watchdog/win-x64/SwLicenseWatcher.Agent.Watchdog.exe");
        Write(packager, "agent-worker/win-x64/toast/SwLicenseWatcher.Agent.Toast.exe");
        Write(packager, "agent-worker/win-x64/removal/SwLicenseWatcher.Agent.SoftwareRemoval.exe");
        Write(packager, "SwLicenseWatcher-Setup.exe");
        Write(packager, "setup-ui/SwLicenseWatcher.Setup.exe");
        Write(packager, "Packager.exe");
    }

    private static void Write(string root, string relative)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [1]);
    }
}
