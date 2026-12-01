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
    public async Task ImportAsync_downloads_verifies_caches_and_pins()
    {
        var zip = "worker-package"u8.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        var sums = $"{sha}  SwLicenseWatcher.Agent.Worker-1.2.3.zip{Environment.NewLine}";
        var handler = new GitHubHandler(zip, sums);
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(handler, store, unsignedPackages: unsigned);

        var imported = await importer.ImportAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            CancellationToken.None);

        Assert.Equal("1.2.3", imported.Version);
        Assert.Equal(sha, imported.Sha256);
        Assert.True(imported.Pinned);
        Assert.Equal("https://license.contoso.local/api/updates/worker/package/1.2.3", imported.PackageUrl);
        Assert.Equal("1.2.3", store.Pin?.Version);
        Assert.Equal(sha, store.Pin?.Sha256);
        Assert.Equal("https://license.contoso.local/api/updates/worker/package/1.2.3", store.Pin?.PackageUrl);
        Assert.False(store.Pin?.RequireAuthenticode);
        Assert.Empty(unsigned.Calls);
        Assert.True(File.Exists(Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip")));
        Assert.Contains("/releases/tags/1.2.3", handler.Paths, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImportInstallerAsync_caches_the_packager_zip_and_leaves_the_worker_pin()
    {
        var zip = "packager-package"u8.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        var sums = $"{sha}  SwLicenseWatcher.Packager-1.2.3.zip{Environment.NewLine}";
        var store = new MemoryPinStore();
        var importer = CreateImporter(new GitHubHandler(zip, sums), store);

        var imported = await importer.ImportInstallerAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/installer/package/{version}",
            CancellationToken.None);

        Assert.Equal("1.2.3", imported.Version);
        Assert.Equal(sha, imported.Sha256);
        Assert.True(imported.Pinned);
        Assert.Equal("https://license.contoso.local/api/updates/installer/package/1.2.3", imported.PackageUrl);
        var installer = store.PinFor(InstallerDeploymentPin.TargetName);
        Assert.NotNull(installer);
        Assert.Equal(InstallerDeploymentPin.TargetName, installer.TargetServiceName);
        Assert.Equal(sha, installer.Sha256);
        Assert.Equal(InstallerDeploymentPin.StoredRollbackAfterMinutes, installer.RollbackAfterMinutes);
        Assert.Equal("0.0.1", store.Pin?.Version);
        Assert.Equal(
            "packager-package",
            await File.ReadAllTextAsync(
                Path.Combine(_root, "SwLicenseWatcher.Packager-1.2.3.zip"),
                TestContext.Current.CancellationToken));
        Assert.False(File.Exists(Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip")));
    }

    [Fact]
    public async Task GetSourceAsync_marks_cached_releases()
    {
        var zip = "worker-package"u8.ToArray();
        var sha = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        var handler = new GitHubHandler(zip, $"{sha}  SwLicenseWatcher.Agent.Worker-1.2.3.zip\n");
        Directory.CreateDirectory(_root);
        await File.WriteAllBytesAsync(
            Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip"),
            zip,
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
    public async Task ImportAsync_signs_the_package_with_a_test_certificate_and_rehashes_the_pin()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "signtool signs Windows PE files.");
        var signTool = TestCodeSigning.FindSignTool();
        Assert.SkipUnless(signTool is not null, "signtool.exe was not found under the Windows SDK.");
        var zip = TestCodeSigning.ZipAssembly("sample.dll");
        var githubSha = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        var password = "test-password";
        Directory.CreateDirectory(_root);
        var pfx = TestCodeSigning.WritePfx(_root, password);
        var signer = new LocalCertificatePackageSigner(signTool!, pfx, password);
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(
            new GitHubHandler(zip, $"{githubSha}  SwLicenseWatcher.Agent.Worker-1.2.3.zip\n"),
            store,
            signer,
            maxPackageBytes: 64 * 1024 * 1024,
            unsignedPackages: unsigned);

        var imported = await importer.ImportAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            CancellationToken.None);

        Assert.NotEqual(githubSha, imported.Sha256);
        Assert.True(store.Pin?.RequireAuthenticode);
        var cached = Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip");
        await using (var cachedStream = File.OpenRead(cached))
        {
            var cachedSha = Convert.ToHexString(await SHA256.HashDataAsync(cachedStream, TestContext.Current.CancellationToken)).ToLowerInvariant();
            Assert.Equal(imported.Sha256, cachedSha);
        }
        var signedDll = Path.Combine(_root, "signed-sample.dll");
        using (var archive = System.IO.Compression.ZipFile.OpenRead(cached))
        {
            var entry = Assert.Single(archive.Entries);
            using var input = entry.Open();
            using var output = File.Create(signedDll);
            input.CopyTo(output);
        }

        Assert.True(SignedFileCertificate.HasCertificate(signedDll));
        Assert.Empty(unsigned.Calls);
    }

    [Fact]
    public async Task ImportAsync_leaves_the_pin_unchanged_when_signing_fails()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "signtool signs Windows PE files.");
        var signTool = TestCodeSigning.FindSignTool();
        Assert.SkipUnless(signTool is not null, "signtool.exe was not found under the Windows SDK.");
        var zip = TestCodeSigning.ZipAssembly("sample.dll");
        var githubSha = Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant();
        Directory.CreateDirectory(_root);
        var pfx = TestCodeSigning.WritePfx(_root, "test-password");
        var signer = new LocalCertificatePackageSigner(signTool!, pfx, "wrong-password");
        var store = new MemoryPinStore();
        var unsigned = new RecordingUnsignedPackageNotifier();
        var importer = CreateImporter(
            new GitHubHandler(zip, $"{githubSha}  SwLicenseWatcher.Agent.Worker-1.2.3.zip\n"),
            store,
            signer,
            maxPackageBytes: 64 * 1024 * 1024,
            unsignedPackages: unsigned);

        var ex = await Assert.ThrowsAsync<GitHubReleaseImportException>(() => importer.ImportAsync(
            new GitHubWorkerUpdateImportRequest("1.2.3"),
            version => $"https://license.contoso.local/api/updates/worker/package/{version}",
            CancellationToken.None));

        Assert.Contains("signtool", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("0.0.1", store.Pin?.Version);
        Assert.Equal([("client", "1.2.3")], unsigned.Calls);
        Assert.False(File.Exists(Path.Combine(_root, "SwLicenseWatcher.Agent.Worker-1.2.3.zip")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private GitHubWorkerUpdateImporter CreateImporter(
        HttpMessageHandler handler,
        IWorkerUpdatePinStore pins,
        IUpdatePackageSigner? signer = null,
        long maxPackageBytes = 1024 * 1024,
        RecordingUnsignedPackageNotifier? unsignedPackages = null)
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
        var storage = Options.Create(new SqlServerStorageOptions { ConnectionString = "Server=.;" });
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
            githubOptions,
            signer ?? DisabledUpdatePackageSigner.Instance,
            unsignedPackages ?? new RecordingUnsignedPackageNotifier(),
            NullLogger<GitHubWorkerUpdateImporter>.Instance);
    }

    private sealed class GitHubHandler(byte[] zip, string sums) : HttpMessageHandler
    {
        public string Paths { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            Paths += path + "\n";
            if (path.Contains("/releases/tags/", StringComparison.Ordinal) ||
                path.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                return Json(ReleaseJson, array: false);
            }

            if (path.EndsWith("/releases", StringComparison.Ordinal))
            {
                return Json(ReleaseJson, array: true);
            }

            if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                return Bytes(zip);
            }

            if (path.EndsWith("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            {
                return Bytes(Encoding.UTF8.GetBytes(sums));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        private const string ReleaseJson = """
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
