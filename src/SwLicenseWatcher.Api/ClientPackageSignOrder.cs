namespace SwLicenseWatcher.Api;

internal static class ClientPackageSignOrder
{
    internal const string WorkerExe = "SwLicenseWatcher.Agent.Worker.exe";

    internal const string WatchdogExe = "SwLicenseWatcher.Agent.Watchdog.exe";

    internal const string ToastExe = "SwLicenseWatcher.Agent.Toast.exe";

    internal const string SoftwareRemovalExe = "SwLicenseWatcher.Agent.SoftwareRemoval.exe";

    internal const string SetupLauncherExe = "SwLicenseWatcher-Setup.exe";

    internal const string SetupUiExe = "SwLicenseWatcher.Setup.exe";

    internal const string PackagerExe = "Packager.exe";

    private static readonly string[] ClientExeNames = [WorkerExe, WatchdogExe, ToastExe, SoftwareRemovalExe];

    private static readonly string[] InstallerExeNames = [SetupLauncherExe, SetupUiExe, PackagerExe];

    public static IReadOnlyList<string> Build(string workerDirectory, string packagerDirectory)
    {
        var workerClients = RequireUnique(workerDirectory, "Worker", ClientExeNames);
        var packagerClients = RequireUnique(packagerDirectory, "installer", ClientExeNames);
        var installers = RequireUnique(packagerDirectory, "installer", InstallerExeNames);
        var ordered = new List<string>(ClientExeNames.Length * 2 + InstallerExeNames.Length);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in ClientExeNames)
        {
            ordered.Add(workerClients[name]);
            ordered.Add(packagerClients[name]);
            reserved.Add(workerClients[name]);
            reserved.Add(packagerClients[name]);
        }

        foreach (var name in InstallerExeNames)
        {
            reserved.Add(installers[name]);
        }

        AppendOtherBinaries(ordered, workerDirectory, reserved);
        AppendOtherBinaries(ordered, packagerDirectory, reserved);
        foreach (var name in InstallerExeNames)
        {
            ordered.Add(installers[name]);
        }

        return ordered;
    }

    private static Dictionary<string, string> RequireUnique(string directory, string packageLabel, IReadOnlyList<string> names)
    {
        if (!Directory.Exists(directory))
        {
            throw new UpdatePackageSignException($"The {packageLabel} package directory does not exist.");
        }

        var wanted = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetFileName(file);
            if (!wanted.Contains(name))
            {
                continue;
            }

            if (!found.TryAdd(name, file))
            {
                throw new UpdatePackageSignException($"The {packageLabel} package contains more than one {name}.");
            }
        }

        foreach (var name in names)
        {
            if (!found.ContainsKey(name))
            {
                throw new UpdatePackageSignException($"The {packageLabel} package does not contain {name}.");
            }
        }

        return found;
    }

    private static void AppendOtherBinaries(List<string> ordered, string directory, HashSet<string> reserved)
    {
        var extras = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            if (!file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                !file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (reserved.Contains(file))
            {
                continue;
            }

            extras.Add(file);
        }

        extras.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(
            RelativePath(directory, left),
            RelativePath(directory, right)));
        ordered.AddRange(extras);
    }

    private static string RelativePath(string directory, string file)
    {
        var root = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(file);
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full[root.Length..] : full;
    }
}
