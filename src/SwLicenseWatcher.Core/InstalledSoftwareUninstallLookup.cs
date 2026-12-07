using System.Runtime.Versioning;
using Microsoft.Win32;

namespace SwLicenseWatcher.Core;

public static class InstalledSoftwareUninstallLookup
{
    public static bool TryRead(string productKey, string registryView, string discoveryScope, out SoftwareRemovalTarget? target)
    {
        target = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return TryReadWindows(productKey, registryView, discoveryScope, out target);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryReadWindows(
        string productKey,
        string registryView,
        string discoveryScope,
        out SoftwareRemovalTarget? target)
    {
        target = null;
        if (!TryNormalizeKey(productKey, out var keyName) ||
            !SoftwareRemovalViews.IsKnown(registryView) ||
            !TryLocate(discoveryScope, keyName, out var hive, out var subKey))
        {
            return false;
        }

        var view = registryView switch
        {
            SoftwareRemovalViews.Registry64 => RegistryView.Registry64,
            SoftwareRemovalViews.Registry32 => RegistryView.Registry32,
            _ => RegistryView.Default
        };

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var product = baseKey.OpenSubKey(subKey);
            if (product is null)
            {
                return false;
            }

            var name = product.GetValue("DisplayName") as string;
            if (string.IsNullOrWhiteSpace(name))
            {
                return false;
            }

            var decision = SoftwareRemovalClassifier.Classify(
                product.GetValue("UninstallString") as string,
                product.GetValue("QuietUninstallString") as string,
                product.GetValue("WindowsInstaller"),
                keyName);
            target = new SoftwareRemovalTarget(
                name.Trim(),
                BlankToNull(product.GetValue("DisplayVersion") as string),
                BlankToNull(product.GetValue("Publisher") as string),
                keyName,
                registryView,
                discoveryScope,
                decision.Mode,
                decision.Command);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool TryNormalizeKey(string? productKey, out string keyName)
    {
        keyName = productKey?.Trim() ?? "";
        return keyName.Length is > 0 and <= SoftwareRemovalGrant.MaxProductKeyLength &&
            keyName is not "." and not ".." &&
            keyName.IndexOfAny(['\\', '/']) < 0;
    }

    [SupportedOSPlatform("windows")]
    private static bool TryLocate(string discoveryScope, string keyName, out RegistryHive hive, out string subKey)
    {
        const string relative = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";
        hive = RegistryHive.LocalMachine;
        subKey = "";
        if (discoveryScope.Equals("Machine", StringComparison.OrdinalIgnoreCase))
        {
            hive = RegistryHive.LocalMachine;
            subKey = relative + "\\" + keyName;
            return true;
        }

        if (discoveryScope.Equals("User", StringComparison.OrdinalIgnoreCase))
        {
            hive = RegistryHive.CurrentUser;
            subKey = relative + "\\" + keyName;
            return true;
        }

        if (discoveryScope.StartsWith("User:", StringComparison.OrdinalIgnoreCase))
        {
            var sid = discoveryScope[5..];
            if (sid.Length == 0 || sid.IndexOfAny(['\\', '/']) >= 0)
            {
                return false;
            }

            hive = RegistryHive.Users;
            subKey = sid + "\\" + relative + "\\" + keyName;
            return true;
        }

        return false;
    }

    private static string? BlankToNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
