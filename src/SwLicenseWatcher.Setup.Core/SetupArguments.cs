namespace SwLicenseWatcher.Setup.Core;

public sealed class SetupArguments
{
    public bool Uninstall { get; init; }

    public bool Quiet { get; init; }

    public string? DeviceCode { get; init; }

    public string? LogPath { get; init; }

    public string? SourceExePath { get; init; }

    public string? PayloadDirectory { get; init; }

    public static SetupArguments Parse(IReadOnlyList<string> args)
    {
        var uninstall = false;
        var quiet = false;
        string? sourceExe = null;
        string? payloadDirectory = null;
        string? deviceCode = null;
        string? logPath = null;

        foreach (var arg in args)
        {
            if (string.Equals(arg, "/uninstall", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--uninstall", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-uninstall", StringComparison.OrdinalIgnoreCase))
            {
                uninstall = true;
                continue;
            }

            if (string.Equals(arg, "/quiet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "/qn", StringComparison.OrdinalIgnoreCase))
            {
                quiet = true;
                continue;
            }

            if (TryReadValue(arg, "--source-exe=", out var source))
            {
                sourceExe = source;
                continue;
            }

            if (TryReadValue(arg, "--payload-dir=", out var payload))
            {
                payloadDirectory = payload;
                continue;
            }

            if (TryReadValue(arg, "--device-code=", out var code) ||
                TryReadValue(arg, "/device-code=", out code))
            {
                deviceCode = code;
                continue;
            }

            if (TryReadValue(arg, "--log=", out var log) ||
                TryReadValue(arg, "/log=", out log))
            {
                logPath = log;
            }
        }

        return new SetupArguments
        {
            Uninstall = uninstall,
            Quiet = quiet,
            DeviceCode = deviceCode,
            LogPath = logPath,
            SourceExePath = sourceExe,
            PayloadDirectory = payloadDirectory
        };
    }

    private static bool TryReadValue(string arg, string prefix, out string value)
    {
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = arg[prefix.Length..].Trim().Trim('"');
            return value.Length > 0;
        }

        value = string.Empty;
        return false;
    }
}
