using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Setup.Core;

public static class InstalledVersionMarkers
{
    public static string? Read(string directory, string executableFileName)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
        {
            return null;
        }

        var versionFile = Path.Combine(directory, PayloadLayout.VersionFileName);
        if (TryReadVersionFile(versionFile, out var stamped))
        {
            return stamped;
        }

        var fromExecutable = ExecutableVersion.TryRead(Path.Combine(directory, executableFileName));
        return fromExecutable;
    }

    public static bool AreConsistent(params string?[] versions)
    {
        string? expected = null;
        foreach (var version in versions)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                continue;
            }

            var current = version.Trim();
            if (expected is null)
            {
                expected = current;
                continue;
            }

            if (!SameVersion(expected, current))
            {
                return false;
            }
        }

        return true;
    }

    public static bool SameVersion(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(right);
        }

        var leftText = left.Trim();
        var rightText = right.Trim();
        if (string.Equals(leftText, rightText, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return InPlaceUpgradePolicy.TryParse(leftText, out var leftVersion) &&
               InPlaceUpgradePolicy.TryParse(rightText, out var rightVersion) &&
               leftVersion == rightVersion;
    }

    private static bool TryReadVersionFile(string versionFile, out string version)
    {
        version = string.Empty;
        if (!File.Exists(versionFile))
        {
            return false;
        }

        try
        {
            var stamped = File.ReadAllText(versionFile).Trim();
            if (stamped.Length == 0)
            {
                return false;
            }

            version = stamped;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
