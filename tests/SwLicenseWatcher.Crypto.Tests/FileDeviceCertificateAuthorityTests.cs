using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Crypto.Tests;

public class FileDeviceCertificateAuthorityTests
{
    [Fact]
    public void Written_key_round_trips_and_a_missing_file_is_not_created()
    {
        var directory = Path.Combine(Path.GetTempPath(), "swlw-ca-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "device-ca.mldsa87.json");
            var missing = FileDeviceCertificateAuthority.ReadFile(path);
            Assert.False(missing.Exists);

            var material = FileDeviceCertificateAuthority.Generate();
            FileDeviceCertificateAuthority.WriteAtomically(path, material);
            var loaded = FileDeviceCertificateAuthority.ReadFile(path);

            Assert.True(loaded.Exists);
            Assert.NotNull(loaded.Material);
            Assert.True(DeviceCaReconcile.Same(material, loaded.Material));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
