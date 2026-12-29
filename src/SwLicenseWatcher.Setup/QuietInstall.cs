using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup;

internal static class QuietInstall
{
    private static readonly object LogGate = new();

    public static int Run(
        CompanySettings settings,
        string payloadDirectory,
        SetupArguments arguments,
        AgentSetupOrchestrator setup,
        InPlaceUpgradeAuthorizer upgradeAuthorizer)
    {
        var logPath = string.IsNullOrWhiteSpace(arguments.LogPath)
            ? Path.Combine(Path.GetTempPath(), "SwLicenseWatcher-Setup-quiet.log")
            : arguments.LogPath;
        try
        {
            var coordinator = new SetupInstallCoordinator(setup);
            var existing = coordinator.DetectExistingInstallation();
            if (!DeviceCodeResolver.TryResolveForInstall(
                    arguments.DeviceCode,
                    Environment.MachineName,
                    existing.PreferredDeviceCode,
                    out var deviceCode,
                    out var error))
            {
                WriteLog(logPath, "error: " + error);
                return 2;
            }

            var progress = new SyncProgress(message => WriteLog(logPath, message));
            var outcome = coordinator.InstallAsync(
                    settings,
                    payloadDirectory,
                    deviceCode,
                    arguments.SourceExePath,
                    upgradeAuthorizer,
                    progress,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            WriteLog(
                logPath,
                "ok kind=" + outcome.Kind +
                " device=" + outcome.DeviceCode +
                (string.IsNullOrWhiteSpace(outcome.FallbackReason)
                    ? string.Empty
                    : " fallback=" + outcome.FallbackReason));
            return 0;
        }
        catch (Exception ex)
        {
            WriteLog(logPath, "error: " + ex.Message);
            return 1;
        }
    }

    private static void WriteLog(string path, string message)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var line = DateTimeOffset.Now.ToString("o") + " " + message + Environment.NewLine;
        lock (LogGate)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    using var stream = new FileStream(
                        path,
                        FileMode.Append,
                        FileAccess.Write,
                        FileShare.ReadWrite);
                    using var writer = new StreamWriter(stream);
                    writer.Write(line);
                    return;
                }
                catch (IOException) when (attempt < 8)
                {
                    Thread.Sleep(50 * attempt);
                }
            }
        }
    }

    private sealed class SyncProgress(Action<string> handler) : IProgress<string>
    {
        public void Report(string value) => handler(value);
    }
}
