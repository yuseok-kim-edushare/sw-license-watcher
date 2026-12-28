using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup;

internal static class QuietInstall
{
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

            var progress = new Progress<string>(message => WriteLog(logPath, message));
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

        File.AppendAllText(path, DateTimeOffset.Now.ToString("o") + " " + message + Environment.NewLine);
    }
}
