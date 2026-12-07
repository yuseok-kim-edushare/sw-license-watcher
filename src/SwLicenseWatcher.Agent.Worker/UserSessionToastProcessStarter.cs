using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Agent.Worker;

public interface IToastHelperProcessStarter
{
    int? StartAndWait(string exePath, string payloadPath, TimeSpan timeout);
}

public readonly record struct SoftwareRemovalStartResult(bool Started, bool TimedOut, int? ExitCode);

public interface ISoftwareRemovalProcessStarter
{
    bool RunsInCurrentSession { get; }

    IReadOnlyList<SoftwareRemovalSession> ListActiveSessions();

    uint ConsoleSessionId();

    bool TryStart(uint sessionId, string exePath, string payloadPath, out SoftwareRemovalWait? wait);
}

public sealed class SoftwareRemovalWait : IDisposable
{
    private readonly Process? _process;
    private readonly nint _handle;
    private int _disposed;

    internal SoftwareRemovalWait(Process process)
    {
        _process = process;
    }

    internal SoftwareRemovalWait(nint handle)
    {
        _handle = handle;
    }

    public async Task<SoftwareRemovalStartResult> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (_process is not null)
        {
            var exited = _process.WaitForExitAsync(cancellationToken);
            var delay = Task.Delay(timeout, cancellationToken);
            var finished = await Task.WhenAny(exited, delay);
            if (finished != exited)
            {
                return new SoftwareRemovalStartResult(true, true, SoftwareRemovalGrant.ExitTimedOut);
            }

            await exited;
            return new SoftwareRemovalStartResult(true, false, _process.ExitCode);
        }

        return await Task.Run(() => WaitHandle(_handle, timeout, cancellationToken), cancellationToken);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _process?.Dispose();
        if (_handle != 0)
        {
            NativeMethods.CloseHandle(_handle);
        }
    }

    private static SoftwareRemovalStartResult WaitHandle(nint handle, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var remaining = timeout;
        while (remaining > TimeSpan.Zero)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var slice = remaining > TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : remaining;
            var waited = NativeMethods.WaitForSingleObject(handle, (uint)Math.Max(1, slice.TotalMilliseconds));
            if (waited == NativeMethods.WaitObject0)
            {
                return NativeMethods.GetExitCodeProcess(handle, out var exitCode)
                    ? new SoftwareRemovalStartResult(true, false, (int)exitCode)
                    : new SoftwareRemovalStartResult(true, false, null);
            }

            remaining -= slice;
        }

        return new SoftwareRemovalStartResult(true, true, SoftwareRemovalGrant.ExitTimedOut);
    }
}

public sealed class UserSessionToastProcessStarter : IToastHelperProcessStarter, ISoftwareRemovalProcessStarter
{
    public int? StartAndWait(string exePath, string payloadPath, TimeSpan timeout)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        if (!WindowsServiceHelpers.IsWindowsService() && !WindowsIdentity.GetCurrent().IsSystem)
        {
            return StartAsCurrentUser(exePath, payloadPath, timeout);
        }

        return StartInActiveSessions(exePath, payloadPath, timeout);
    }

    private static int? StartAsCurrentUser(string exePath, string payloadPath, TimeSpan timeout)
    {
        var start = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory
        };
        start.ArgumentList.Add(payloadPath);
        using var process = Process.Start(start);
        if (process is null)
        {
            return null;
        }

        if (!process.WaitForExit(timeout))
        {
            try
            {
                process.Kill(true);
            }
            catch (InvalidOperationException)
            {
            }

            return null;
        }

        return process.ExitCode;
    }

    private static int? StartInActiveSessions(string exePath, string payloadPath, TimeSpan timeout)
    {
        if (!NativeMethods.WTSEnumerateSessions(0, 0, 1, out var sessionList, out var count) || sessionList == 0)
        {
            return null;
        }

        var launched = false;
        var lastExit = (int?)null;
        try
        {
            var size = Marshal.SizeOf<NativeMethods.WtsSessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<NativeMethods.WtsSessionInfo>(sessionList + (i * size));
                if (info.State != NativeMethods.WtsActive || info.SessionId == 0)
                {
                    continue;
                }

                var exit = StartAsUser(info.SessionId, exePath, payloadPath, timeout);
                if (exit is not null)
                {
                    launched = true;
                    lastExit = exit;
                }
            }
        }
        finally
        {
            NativeMethods.WTSFreeMemory(sessionList);
        }

        return launched ? lastExit : null;
    }

    private static int? StartAsUser(uint sessionId, string exePath, string payloadPath, TimeSpan timeout)
    {
        var userToken = nint.Zero;
        var primaryToken = nint.Zero;
        var environment = nint.Zero;
        var applicationName = nint.Zero;
        var commandLine = nint.Zero;
        var desktop = nint.Zero;
        var workingDirectory = nint.Zero;
        var processInfo = new NativeMethods.ProcessInformation();
        try
        {
            if (!NativeMethods.WTSQueryUserToken(sessionId, out userToken))
            {
                return null;
            }

            if (!NativeMethods.DuplicateTokenEx(
                    userToken,
                    NativeMethods.GenericAll,
                    0,
                    NativeMethods.SecurityImpersonation,
                    NativeMethods.TokenPrimary,
                    out primaryToken))
            {
                return null;
            }

            var creationFlags = NativeMethods.CreateNoWindow;
            if (NativeMethods.CreateEnvironmentBlock(out environment, primaryToken, false))
            {
                creationFlags |= NativeMethods.CreateUnicodeEnvironment;
            }
            else
            {
                environment = 0;
            }

            applicationName = NativeUnicodeBuffer.Alloc(exePath);
            commandLine = NativeUnicodeBuffer.Alloc(
                NativeUnicodeBuffer.QuoteCommandLine(exePath, payloadPath),
                NativeUnicodeBuffer.CommandLineSpareChars);
            desktop = NativeUnicodeBuffer.Alloc(@"winsta0\default");
            workingDirectory = NativeUnicodeBuffer.Alloc(Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory);
            var startup = new NativeMethods.StartupInfo
            {
                cb = Marshal.SizeOf<NativeMethods.StartupInfo>(),
                lpDesktop = desktop
            };
            var created = NativeMethods.CreateProcessAsUser(
                primaryToken,
                applicationName,
                commandLine,
                0,
                0,
                0,
                creationFlags,
                environment,
                workingDirectory,
                ref startup,
                out processInfo);
            if (created == 0)
            {
                return null;
            }

            var waited = NativeMethods.WaitForSingleObject(
                processInfo.hProcess,
                (uint)Math.Clamp(timeout.TotalMilliseconds, 1, uint.MaxValue - 1));
            if (waited != NativeMethods.WaitObject0)
            {
                return null;
            }

            return NativeMethods.GetExitCodeProcess(processInfo.hProcess, out var exitCode)
                ? (int)exitCode
                : null;
        }
        finally
        {
            NativeUnicodeBuffer.Free(ref applicationName);
            NativeUnicodeBuffer.Free(ref commandLine);
            NativeUnicodeBuffer.Free(ref desktop);
            NativeUnicodeBuffer.Free(ref workingDirectory);

            if (processInfo.hThread != 0)
            {
                NativeMethods.CloseHandle(processInfo.hThread);
            }

            if (processInfo.hProcess != 0)
            {
                NativeMethods.CloseHandle(processInfo.hProcess);
            }

            if (environment != 0)
            {
                NativeMethods.DestroyEnvironmentBlock(environment);
            }

            if (primaryToken != 0)
            {
                NativeMethods.CloseHandle(primaryToken);
            }

            if (userToken != 0)
            {
                NativeMethods.CloseHandle(userToken);
            }
        }
    }

    public bool RunsInCurrentSession =>
        OperatingSystem.IsWindows() &&
        !WindowsServiceHelpers.IsWindowsService() &&
        !WindowsIdentity.GetCurrent().IsSystem;

    public IReadOnlyList<SoftwareRemovalSession> ListActiveSessions()
    {
        if (!OperatingSystem.IsWindows() ||
            !NativeMethods.WTSEnumerateSessions(0, 0, 1, out var sessionList, out var count) ||
            sessionList == 0)
        {
            return [];
        }

        var sessions = new List<SoftwareRemovalSession>();
        try
        {
            var size = Marshal.SizeOf<NativeMethods.WtsSessionInfo>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<NativeMethods.WtsSessionInfo>(sessionList + (i * size));
                if (info.State != NativeMethods.WtsActive || info.SessionId == 0)
                {
                    continue;
                }

                sessions.Add(new SoftwareRemovalSession(info.SessionId, TryReadSessionSid(info.SessionId)));
            }
        }
        finally
        {
            NativeMethods.WTSFreeMemory(sessionList);
        }

        return sessions;
    }

    public uint ConsoleSessionId() =>
        OperatingSystem.IsWindows() ? NativeMethods.WTSGetActiveConsoleSessionId() : 0xFFFFFFFF;

    public bool TryStart(uint sessionId, string exePath, string payloadPath, out SoftwareRemovalWait? wait)
    {
        wait = null;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (RunsInCurrentSession)
        {
            return TryStartCurrentUser(exePath, payloadPath, out wait);
        }

        var handle = LaunchInSession(sessionId, exePath, payloadPath);
        if (handle == 0)
        {
            return false;
        }

        wait = new SoftwareRemovalWait(handle);
        return true;
    }

    private static bool TryStartCurrentUser(string exePath, string payloadPath, out SoftwareRemovalWait? wait)
    {
        wait = null;
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = exePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory
            };
            start.ArgumentList.Add(payloadPath);
            var process = Process.Start(start);
            if (process is null)
            {
                return false;
            }

            wait = new SoftwareRemovalWait(process);
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static nint LaunchInSession(uint sessionId, string exePath, string payloadPath)
    {
        var userToken = nint.Zero;
        var primaryToken = nint.Zero;
        var environment = nint.Zero;
        var applicationName = nint.Zero;
        var commandLine = nint.Zero;
        var desktop = nint.Zero;
        var workingDirectory = nint.Zero;
        var processInfo = new NativeMethods.ProcessInformation();
        var releaseProcess = true;
        try
        {
            if (!NativeMethods.WTSQueryUserToken(sessionId, out userToken) ||
                !NativeMethods.DuplicateTokenEx(
                    userToken,
                    NativeMethods.GenericAll,
                    0,
                    NativeMethods.SecurityImpersonation,
                    NativeMethods.TokenPrimary,
                    out primaryToken))
            {
                return 0;
            }

            var creationFlags = NativeMethods.CreateNoWindow;
            if (NativeMethods.CreateEnvironmentBlock(out environment, primaryToken, false))
            {
                creationFlags |= NativeMethods.CreateUnicodeEnvironment;
            }
            else
            {
                environment = 0;
            }

            applicationName = NativeUnicodeBuffer.Alloc(exePath);
            commandLine = NativeUnicodeBuffer.Alloc(
                NativeUnicodeBuffer.QuoteCommandLine(exePath, payloadPath),
                NativeUnicodeBuffer.CommandLineSpareChars);
            desktop = NativeUnicodeBuffer.Alloc(@"winsta0\default");
            workingDirectory = NativeUnicodeBuffer.Alloc(Path.GetDirectoryName(exePath) ?? Environment.SystemDirectory);
            var startup = new NativeMethods.StartupInfo
            {
                cb = Marshal.SizeOf<NativeMethods.StartupInfo>(),
                lpDesktop = desktop
            };
            if (NativeMethods.CreateProcessAsUser(
                    primaryToken,
                    applicationName,
                    commandLine,
                    0,
                    0,
                    0,
                    creationFlags,
                    environment,
                    workingDirectory,
                    ref startup,
                    out processInfo) == 0)
            {
                return 0;
            }

            releaseProcess = false;
            return processInfo.hProcess;
        }
        finally
        {
            NativeUnicodeBuffer.Free(ref applicationName);
            NativeUnicodeBuffer.Free(ref commandLine);
            NativeUnicodeBuffer.Free(ref desktop);
            NativeUnicodeBuffer.Free(ref workingDirectory);
            if (processInfo.hThread != 0)
            {
                NativeMethods.CloseHandle(processInfo.hThread);
            }

            if (releaseProcess && processInfo.hProcess != 0)
            {
                NativeMethods.CloseHandle(processInfo.hProcess);
            }

            if (environment != 0)
            {
                NativeMethods.DestroyEnvironmentBlock(environment);
            }

            if (primaryToken != 0)
            {
                NativeMethods.CloseHandle(primaryToken);
            }

            if (userToken != 0)
            {
                NativeMethods.CloseHandle(userToken);
            }
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string? TryReadSessionSid(uint sessionId)
    {
        if (!NativeMethods.WTSQueryUserToken(sessionId, out var token))
        {
            return null;
        }

        try
        {
            using var identity = new WindowsIdentity(token);
            return identity.User?.Value;
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
        finally
        {
            NativeMethods.CloseHandle(token);
        }
    }
}
