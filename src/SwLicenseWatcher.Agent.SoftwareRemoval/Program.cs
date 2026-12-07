using System.Runtime.InteropServices;
using System.Text.Json;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

internal static class Program
{
    private const uint SeeMaskNoCloseProcess = 0x00000040;
    private const uint SeeMaskNoAsync = 0x00000100;
    private const int SwShowNormal = 1;

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || string.IsNullOrWhiteSpace(args[0]))
        {
            return 2;
        }

        try
        {
            if (!UserToastAccess.TryLoadPublicKey(UserToastProofs.DefaultPublicKeyPath, out var publicKey))
            {
                return 4;
            }

            var json = File.ReadAllText(args[0]);
            var payload = JsonSerializer.Deserialize(json, InventoryJsonSerializerContext.Default.SignedSoftwareRemovalPayload);
            if (!SoftwareRemovalAccess.TryAccept(payload, publicKey, DateTimeOffset.UtcNow, out var command) || command is null)
            {
                return 3;
            }

            if (!InstalledSoftwareUninstallLookup.TryRead(
                    command.ProductKey,
                    command.RegistryView,
                    command.DiscoveryScope,
                    out var target) ||
                target is null ||
                !SoftwareRemovalIdentity.Matches(command, target) ||
                target.Command is null)
            {
                return 5;
            }

            return Launch(target.Command, command.DiscoveryScope);
        }
        catch
        {
            return 1;
        }
    }

    private static int Launch(SoftwareRemovalCommand command, string discoveryScope)
    {
        var verb = SoftwareRemovalLaunch.InitialVerb(discoveryScope);
        if (TryExecute(command, verb, out var exit, out var error))
        {
            return exit;
        }

        if (SoftwareRemovalLaunch.ShouldRetryWithRunAs(verb, error) &&
            TryExecute(command, SoftwareRemovalLaunch.RunAsVerb, out exit, out error))
        {
            return exit;
        }

        return error == 0 ? 1 : error;
    }

    private static bool TryExecute(SoftwareRemovalCommand command, string verb, out int exitCode, out int error)
    {
        exitCode = 1;
        error = 1;
        var file = SoftwareRemovalCommands.IsMsiexecFile(command.FileName)
            ? Path.Combine(Environment.SystemDirectory, "msiexec.exe")
            : command.FileName;
        var info = new ShellExecuteInfo
        {
            cbSize = Marshal.SizeOf<ShellExecuteInfo>(),
            fMask = SeeMaskNoCloseProcess | SeeMaskNoAsync,
            lpVerb = verb,
            lpFile = file,
            lpParameters = string.IsNullOrEmpty(command.Arguments) ? null : command.Arguments,
            lpDirectory = Path.GetDirectoryName(file),
            nShow = SwShowNormal
        };
        if (!ShellExecuteEx(ref info))
        {
            error = Marshal.GetLastWin32Error();
            if (error == 0)
            {
                error = 1;
            }

            if (info.hProcess != 0)
            {
                CloseHandle(info.hProcess);
            }

            return false;
        }

        try
        {
            if (info.hProcess == 0)
            {
                exitCode = SoftwareRemovalGrant.ExitHandleUnavailable;
                error = 0;
                return true;
            }

            var waited = WaitForSingleObject(
                info.hProcess,
                (uint)Math.Clamp(SoftwareRemovalGrant.HelperWait.TotalMilliseconds, 1, uint.MaxValue - 1));
            if (waited != 0)
            {
                exitCode = SoftwareRemovalGrant.ExitTimedOut;
                error = 0;
                return true;
            }

            if (!GetExitCodeProcess(info.hProcess, out var code))
            {
                exitCode = 1;
                error = 0;
                return true;
            }

            exitCode = unchecked((int)code);
            error = 0;
            return true;
        }
        finally
        {
            if (info.hProcess != 0)
            {
                CloseHandle(info.hProcess);
            }
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ShellExecuteExW")]
    private static extern bool ShellExecuteEx(ref ShellExecuteInfo info);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(nint handle, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int cbSize;
        public uint fMask;
        public nint hwnd;
        public string? lpVerb;
        public string? lpFile;
        public string? lpParameters;
        public string? lpDirectory;
        public int nShow;
        public nint hInstApp;
        public nint lpIDList;
        public string? lpClass;
        public nint hkeyClass;
        public uint dwHotKey;
        public nint hIcon;
        public nint hProcess;
    }
}
