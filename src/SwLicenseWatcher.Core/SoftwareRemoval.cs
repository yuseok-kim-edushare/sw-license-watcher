using System.Globalization;
using System.Text;

namespace SwLicenseWatcher.Core;

public static class SoftwareRemovalModes
{
    public const string Visible = "visible";

    public const string QuietOnly = "quiet-only";

    public const string None = "none";

    public static bool IsKnown(string? mode) =>
        mode is Visible or QuietOnly or None;

    public static bool CanRequest(string? mode) =>
        mode is Visible or QuietOnly;
}

public static class SoftwareRemovalGrant
{
    public const string Pending = "pending";

    public const string Running = "running";

    public const string Succeeded = "succeeded";

    public const string Failed = "failed";

    public const string Cancelled = "cancelled";

    public const string Expired = "expired";

    public const int MaxProductKeyLength = 255;

    public const int MaxResultMessageLength = 256;

    public const int ExitTimedOut = 258;

    // ShellExecuteEx accepted the launch but returned no process handle.
    public const int ExitHandleUnavailable = unchecked((int)0xA0000101);

    public static readonly TimeSpan PendingLifetime = TimeSpan.FromDays(7);

    public static readonly TimeSpan RunningLifetime = TimeSpan.FromHours(24);

    public static readonly TimeSpan HelperWait = TimeSpan.FromMinutes(30);

    public static readonly TimeSpan LaunchWait = TimeSpan.FromMinutes(31);

    public static bool IsTerminalResult(string? status) =>
        status is Succeeded or Failed or Cancelled;
}

public static class SoftwareRemovalViews
{
    public const string Registry64 = "64";

    public const string Registry32 = "32";

    public const string Default = "default";

    public static bool IsKnown(string? view) =>
        view is Registry64 or Registry32 or Default;
}

public sealed record SoftwareRemovalCommand(string FileName, string Arguments)
{
    public bool IsMsiexec => SoftwareRemovalCommands.IsMsiexecFile(FileName);
}

public readonly record struct SoftwareRemovalDecision(string Mode, SoftwareRemovalCommand? Command);

public readonly record struct SoftwareRemovalSession(uint SessionId, string? UserSid);

public static class SoftwareRemovalClassifier
{
    public static SoftwareRemovalDecision Classify(
        string? uninstallString,
        string? quietUninstallString,
        object? windowsInstaller,
        string? productKey)
    {
        if (IsWindowsInstaller(windowsInstaller) && SoftwareRemovalCommands.TryParseGuid(productKey, out var productCode))
        {
            return VisibleMsi(productCode);
        }

        if (!string.IsNullOrWhiteSpace(uninstallString))
        {
            return FromCommand(uninstallString, preferQuiet: false);
        }

        if (!string.IsNullOrWhiteSpace(quietUninstallString))
        {
            return FromCommand(quietUninstallString, preferQuiet: true);
        }

        return new SoftwareRemovalDecision(SoftwareRemovalModes.None, null);
    }

    private static SoftwareRemovalDecision FromCommand(string commandLine, bool preferQuiet)
    {
        if (!SoftwareRemovalCommands.TryParse(commandLine, out var command, out var silent) || command is null)
        {
            return new SoftwareRemovalDecision(SoftwareRemovalModes.None, null);
        }

        if (command.IsMsiexec && SoftwareRemovalCommands.TryParse(commandLine, out var msi, out _) && msi is not null)
        {
            return new SoftwareRemovalDecision(SoftwareRemovalModes.Visible, msi);
        }

        if (preferQuiet && silent)
        {
            return new SoftwareRemovalDecision(SoftwareRemovalModes.QuietOnly, command);
        }

        return new SoftwareRemovalDecision(SoftwareRemovalModes.Visible, command);
    }

    private static SoftwareRemovalDecision VisibleMsi(Guid productCode) =>
        new(
            SoftwareRemovalModes.Visible,
            new SoftwareRemovalCommand(
                "msiexec.exe",
                $"/x {productCode.ToString("B", CultureInfo.InvariantCulture)} /norestart"));

    private static bool IsWindowsInstaller(object? value) => value switch
    {
        int number => number == 1,
        long number => number == 1,
        uint number => number == 1,
        short number => number == 1,
        string text => text.Trim() == "1",
        _ => false
    };
}

public static class SoftwareRemovalCommands
{
    public const int MaxCommandLength = 8191;

    private static readonly HashSet<string> BlockedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe",
        "powershell", "powershell.exe",
        "pwsh", "pwsh.exe",
        "wscript", "wscript.exe",
        "cscript", "cscript.exe",
        "mshta", "mshta.exe",
        "rundll32", "rundll32.exe",
        "reg", "reg.exe",
        "wsl", "wsl.exe",
        "bash", "bash.exe"
    };

    public static bool TryParse(string? commandLine, out SoftwareRemovalCommand? command, out bool silent)
    {
        command = null;
        silent = false;
        if (string.IsNullOrWhiteSpace(commandLine) || commandLine.Length > MaxCommandLength)
        {
            return false;
        }

        if (!TrySplit(commandLine, out var args) || args.Count == 0)
        {
            return false;
        }

        foreach (var arg in args)
        {
            if (ContainsUrl(arg))
            {
                return false;
            }
        }

        var fileName = Path.GetFileName(args[0]);
        if (BlockedFiles.Contains(fileName))
        {
            return false;
        }

        if (IsMsiexecFile(args[0]))
        {
            if (!TryMsiUninstall(args, out var productCode))
            {
                return false;
            }

            command = new SoftwareRemovalCommand(
                "msiexec.exe",
                $"/x {productCode.ToString("B", CultureInfo.InvariantCulture)} /norestart");
            silent = false;
            return true;
        }

        if (!Path.IsPathFullyQualified(args[0]))
        {
            return false;
        }

        silent = args.Skip(1).Any(IsSilentSwitch);
        command = new SoftwareRemovalCommand(args[0], JoinArguments(args.Skip(1).ToArray()));
        return true;
    }

    public static bool IsMsiexecFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("msiexec", StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseGuid(string? value, out Guid productCode)
    {
        productCode = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return Guid.TryParse(value.Trim(), out productCode);
    }

    internal static bool IsSilentSwitch(string token)
    {
        var text = token.Trim();
        return text.Equals("/qn", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("/quiet", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("/passive", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("/silent", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("/verysilent", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("/S", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("/s", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryMsiUninstall(IReadOnlyList<string> args, out Guid productCode)
    {
        productCode = default;
        var uninstall = false;
        Guid? found = null;
        for (var i = 1; i < args.Count; i++)
        {
            var token = args[i];
            if (IsInstallSwitch(token))
            {
                return false;
            }

            if (!TryUninstallSwitch(token, out var inline))
            {
                continue;
            }

            uninstall = true;
            Guid id;
            if (inline is Guid attached)
            {
                id = attached;
            }
            else if (i + 1 < args.Count && TryParseGuid(args[i + 1], out var next))
            {
                id = next;
                i++;
            }
            else
            {
                return false;
            }

            if (found is not null && found.Value != id)
            {
                return false;
            }

            found = id;
        }

        if (!uninstall || found is null)
        {
            return false;
        }

        productCode = found.Value;
        return true;
    }

    private static bool IsInstallSwitch(string token)
    {
        if (token.Length < 2 || token[0] is not ('/' or '-'))
        {
            return false;
        }

        if (token[1] is not ('i' or 'I'))
        {
            return false;
        }

        return token.Length == 2 || token[2] == '{';
    }

    private static bool TryUninstallSwitch(string token, out Guid? inline)
    {
        inline = null;
        if (token.Length < 2 || token[0] is not ('/' or '-'))
        {
            return false;
        }

        if (token[1] is not ('x' or 'X'))
        {
            return false;
        }

        if (token.Length == 2)
        {
            return true;
        }

        if (token[2] == '{' && TryParseGuid(token[2..], out var productCode))
        {
            inline = productCode;
            return true;
        }

        return false;
    }

    private static bool ContainsUrl(string token) =>
        token.Contains("://", StringComparison.OrdinalIgnoreCase);

    private static bool TrySplit(string commandLine, out List<string> args)
    {
        args = [];
        var current = new StringBuilder();
        var quoted = false;
        foreach (var character in commandLine)
        {
            if (character == '"')
            {
                quoted = !quoted;
                continue;
            }

            if (!quoted && char.IsWhiteSpace(character))
            {
                if (current.Length > 0)
                {
                    args.Add(current.ToString());
                    current.Clear();
                }

                continue;
            }

            current.Append(character);
        }

        if (quoted)
        {
            args = [];
            return false;
        }

        if (current.Length > 0)
        {
            args.Add(current.ToString());
        }

        return args.Count > 0;
    }

    private static string JoinArguments(IReadOnlyList<string> args)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < args.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(' ');
            }

            builder.Append(Quote(args[i]));
        }

        return builder.ToString();
    }

    private static string Quote(string value)
    {
        if (value.Length == 0)
        {
            return "\"\"";
        }

        if (value.AsSpan().IndexOfAny(" \t\"") < 0)
        {
            return value;
        }

        return "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}

public static class SoftwareRemovalLaunch
{
    public const int ErrorElevationRequired = 740;

    public const int ErrorCancelled = 1223;

    public const string OpenVerb = "open";

    public const string RunAsVerb = "runas";

    public static string InitialVerb(string discoveryScope) =>
        discoveryScope.StartsWith("User", StringComparison.OrdinalIgnoreCase) ? OpenVerb : RunAsVerb;

    public static bool ShouldRetryWithRunAs(string verb, int error) =>
        string.Equals(verb, OpenVerb, StringComparison.OrdinalIgnoreCase) &&
        error == ErrorElevationRequired;

    public static uint? SelectSession(
        string discoveryScope,
        uint consoleSessionId,
        IReadOnlyList<SoftwareRemovalSession> activeSessions)
    {
        if (discoveryScope.StartsWith("User:", StringComparison.OrdinalIgnoreCase))
        {
            var sid = discoveryScope[5..];
            foreach (var session in activeSessions)
            {
                if (session.SessionId == 0)
                {
                    continue;
                }

                if (string.Equals(session.UserSid, sid, StringComparison.OrdinalIgnoreCase))
                {
                    return session.SessionId;
                }
            }

            return null;
        }

        if (consoleSessionId is 0 or 0xFFFFFFFF)
        {
            return null;
        }

        foreach (var session in activeSessions)
        {
            if (session.SessionId == consoleSessionId)
            {
                return consoleSessionId;
            }
        }

        return null;
    }
}

public sealed record SoftwareRemovalTarget(
    string Name,
    string? Version,
    string? Publisher,
    string ProductKey,
    string RegistryView,
    string DiscoveryScope,
    string RemovalMode,
    SoftwareRemovalCommand? Command);

public static class SoftwareRemovalIdentity
{
    public static bool Matches(AgentSoftwareRemovalCommand grant, SoftwareRemovalTarget target)
    {
        if (target.Command is null || !SoftwareRemovalModes.CanRequest(target.RemovalMode))
        {
            return false;
        }

        if (!string.Equals(grant.RemovalMode, target.RemovalMode, StringComparison.Ordinal) ||
            !string.Equals(grant.ProductKey, target.ProductKey, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(grant.RegistryView, target.RegistryView, StringComparison.Ordinal) ||
            !string.Equals(grant.DiscoveryScope, target.DiscoveryScope, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(grant.Name.Trim(), target.Name.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !SameText(grant.Publisher, target.Publisher))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(grant.Version))
        {
            return true;
        }

        return string.Equals(grant.Version.Trim(), target.Version?.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool SameText(string? left, string? right)
    {
        var normalizedLeft = string.IsNullOrWhiteSpace(left) ? null : left.Trim();
        var normalizedRight = string.IsNullOrWhiteSpace(right) ? null : right.Trim();
        return string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
    }
}
