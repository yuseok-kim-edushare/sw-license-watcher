using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup.Tests;

public class SetupArgumentsTests
{
    [Fact]
    public void Quiet_install_reads_device_code_and_log_path()
    {
        var parsed = SetupArguments.Parse(
        [
            "/quiet",
            "--device-code=ASSET-9",
            "--log=C:\\temp\\setup.log",
            "--payload-dir=C:\\payload"
        ]);

        Assert.True(parsed.Quiet);
        Assert.False(parsed.Uninstall);
        Assert.Equal("ASSET-9", parsed.DeviceCode);
        Assert.Equal("C:\\temp\\setup.log", parsed.LogPath);
        Assert.Equal("C:\\payload", parsed.PayloadDirectory);
    }
}
