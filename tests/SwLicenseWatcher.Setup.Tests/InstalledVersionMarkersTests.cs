using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup.Tests;

public class InstalledVersionMarkersTests
{
    [Theory]
    [InlineData("0.0.25", "0.0.25", "0.0.25", true)]
    [InlineData("0.0.25", "0.0.0-local", "0.0.0-local", false)]
    [InlineData("1.2.3", null, "1.2.3", true)]
    [InlineData(null, null, null, true)]
    public void Consistency_compares_only_markers_that_are_present(
        string? worker,
        string? watchdog,
        string? arp,
        bool consistent)
    {
        Assert.Equal(consistent, InstalledVersionMarkers.AreConsistent(worker, watchdog, arp));
    }

    [Fact]
    public void Reads_a_stamped_local_version_file_even_when_it_is_not_semver()
    {
        using var directory = new TempDirectory();
        File.WriteAllText(Path.Combine(directory.Path, PayloadLayout.VersionFileName), "0.0.0-local\n");

        Assert.Equal("0.0.0-local", InstalledVersionMarkers.Read(directory.Path, PayloadLayout.WatchdogExe));
    }
}
