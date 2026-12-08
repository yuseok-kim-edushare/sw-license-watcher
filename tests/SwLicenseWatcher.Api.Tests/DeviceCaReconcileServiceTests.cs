using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Api;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Api.Tests;

public class DeviceCaReconcileServiceTests
{
    [Fact]
    public async Task File_is_copied_into_an_empty_database()
    {
        var material = Key("YQ==", "Yg==");
        using var fixture = new Fixture();
        FileDeviceCertificateAuthority.WriteAtomically(fixture.Path, material);

        var settled = await fixture.Service.TryReconcileAsync(CancellationToken.None);

        Assert.True(settled);
        Assert.NotNull(fixture.Store.Row);
        Assert.True(DeviceCaReconcile.Same(material, ToMaterial(fixture.Store.Row)));
        Assert.True(fixture.Authority.IsReady);
        Assert.Null(fixture.Authority.FaultMessage);
        Assert.Equal(0, fixture.Lifetime.StopCount);
    }

    [Fact]
    public async Task Missing_file_is_restored_from_the_database_without_a_new_key()
    {
        var material = Key("Yw==", "ZA==");
        using var fixture = new Fixture();
        fixture.Store.Row = ToRow(material);

        var settled = await fixture.Service.TryReconcileAsync(CancellationToken.None);
        var restored = FileDeviceCertificateAuthority.ReadFile(fixture.Path);

        Assert.True(settled);
        Assert.Equal(0, fixture.Store.Inserts);
        Assert.NotNull(restored.Material);
        Assert.True(DeviceCaReconcile.Same(material, restored.Material));
        Assert.True(fixture.Authority.IsReady);
    }

    [Fact]
    public async Task Different_keys_stop_the_process_and_leave_the_file()
    {
        var file = Key("YQ==", "Yg==");
        var stored = Key("Yw==", "ZA==");
        using var fixture = new Fixture();
        FileDeviceCertificateAuthority.WriteAtomically(fixture.Path, file);
        fixture.Store.Row = ToRow(stored);

        var settled = await fixture.Service.TryReconcileAsync(CancellationToken.None);
        var after = FileDeviceCertificateAuthority.ReadFile(fixture.Path);

        Assert.True(settled);
        Assert.Equal(1, fixture.Lifetime.StopCount);
        Assert.NotNull(fixture.Authority.FaultMessage);
        Assert.Contains("different public keys", fixture.Authority.FaultMessage, StringComparison.Ordinal);
        Assert.NotNull(after.Material);
        Assert.True(DeviceCaReconcile.Same(file, after.Material));
    }

    [Fact]
    public async Task Missing_file_and_unavailable_database_does_not_create_a_key()
    {
        using var fixture = new Fixture();
        fixture.Store.Fail = true;

        var settled = await fixture.Service.TryReconcileAsync(CancellationToken.None);

        Assert.False(settled);
        Assert.False(File.Exists(fixture.Path));
        Assert.Equal(0, fixture.Store.Inserts);
        Assert.False(fixture.Authority.IsReady);
        Assert.Null(fixture.Authority.FaultMessage);
    }

    [Fact]
    public async Task Neither_copy_creates_one_row_and_writes_that_row_to_the_file()
    {
        using var fixture = new Fixture();

        var settled = await fixture.Service.TryReconcileAsync(CancellationToken.None);
        var file = FileDeviceCertificateAuthority.ReadFile(fixture.Path);

        Assert.True(settled);
        Assert.Equal(1, fixture.Store.Inserts);
        Assert.NotNull(fixture.Store.Row);
        Assert.NotNull(file.Material);
        Assert.True(DeviceCaReconcile.Same(ToMaterial(fixture.Store.Row), file.Material));
        Assert.True(fixture.Authority.IsReady);
    }

    private static DeviceCaKeyMaterial Key(string publicKey, string privateKey) =>
        new(DeviceIdentityAlgorithms.Mldsa87, publicKey, privateKey);

    private static DeviceCaStoredRow ToRow(DeviceCaKeyMaterial material) =>
        new(material.Algorithm, material.PublicKey, material.PrivateKey);

    private static DeviceCaKeyMaterial ToMaterial(DeviceCaStoredRow row) =>
        new(row.Algorithm, row.PublicKey, row.PrivateKey);

    private sealed class Fixture : IDisposable
    {
        public Fixture()
        {
            Directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "swlw-ca-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            Path = System.IO.Path.Combine(Directory, "device-ca.mldsa87.json");
            Store = new MemoryCaStore();
            Authority = new DurableDeviceCertificateAuthority();
            Lifetime = new TestLifetime();
            Service = new DeviceCaReconcileService(
                Store,
                Authority,
                Options.Create(new DeviceEnrollmentOptions { CaKeyPath = Path }),
                Options.Create(new DatabaseOptions()),
                new TestEnvironment(Directory),
                Lifetime,
                NullLogger<DeviceCaReconcileService>.Instance);
        }

        public string Directory { get; }

        public string Path { get; }

        public MemoryCaStore Store { get; }

        public DurableDeviceCertificateAuthority Authority { get; }

        public TestLifetime Lifetime { get; }

        public DeviceCaReconcileService Service { get; }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }

    private sealed class MemoryCaStore : IDeviceCaStore
    {
        public DeviceCaStoredRow? Row { get; set; }

        public bool Fail { get; set; }

        public int Inserts { get; private set; }

        public Task<DeviceCaStoredRow?> ReadAsync(CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("The database is down.");
            }

            return Task.FromResult(Row);
        }

        public Task<bool> TryInsertAsync(DeviceCaKeyMaterial material, CancellationToken cancellationToken)
        {
            if (Fail)
            {
                throw new InvalidOperationException("The database is down.");
            }

            if (Row is not null)
            {
                return Task.FromResult(false);
            }

            Row = new DeviceCaStoredRow(material.Algorithm, material.PublicKey, material.PrivateKey);
            Inserts++;
            return Task.FromResult(true);
        }
    }

    private sealed class TestLifetime : IHostApplicationLifetime
    {
        public int StopCount { get; private set; }

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => CancellationToken.None;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => StopCount++;
    }

    private sealed class TestEnvironment(string contentRoot) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";

        public string ApplicationName { get; set; } = "SwLicenseWatcher.Api.Tests";

        public string ContentRootPath { get; set; } = contentRoot;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
