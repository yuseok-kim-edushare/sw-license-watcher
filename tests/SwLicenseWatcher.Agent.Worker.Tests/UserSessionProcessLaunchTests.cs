using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Agent.Worker;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Agent.Worker.Tests;

public class UserSessionProcessLaunchTests
{
    [Fact]
    public void Startup_info_matches_the_native_structure_size()
    {
        var expected = nint.Size == 8 ? 104 : 68;

        Assert.Equal(expected, Marshal.SizeOf<NativeMethods.StartupInfo>());
    }

    [Fact]
    public void Session_info_matches_the_native_structure_size()
    {
        var expected = nint.Size == 8 ? 24 : 12;

        Assert.Equal(expected, Marshal.SizeOf<NativeMethods.WtsSessionInfo>());
    }

    [Fact]
    public void Command_line_buffer_is_writable_and_larger_than_the_text()
    {
        var command = NativeUnicodeBuffer.QuoteCommandLine(@"C:\Program Files\SwLicenseWatcher\toast.exe", @"C:\ProgramData\SwLicenseWatcher\state\toasts\1.json");
        var buffer = NativeUnicodeBuffer.Alloc(command, NativeUnicodeBuffer.CommandLineSpareChars);
        try
        {
            Assert.Equal(command, Marshal.PtrToStringUni(buffer));
            var spare = Marshal.ReadInt16(buffer, (command.Length + 1) * sizeof(char));
            Assert.Equal(0, spare);
            Marshal.WriteInt16(buffer, (command.Length + 1) * sizeof(char), 0x20);
            Assert.Equal((short)0x20, Marshal.ReadInt16(buffer, (command.Length + 1) * sizeof(char)));
        }
        finally
        {
            NativeUnicodeBuffer.Free(ref buffer);
        }
    }

    [Fact]
    public void Reconnect_waits_longer_after_the_api_returns_503()
    {
        var unavailable = new HttpRequestException("unavailable", null, HttpStatusCode.ServiceUnavailable);
        var reset = new IOException("reset");

        Assert.Equal(TimeSpan.FromMinutes(1), AgentEventStreamService.ReconnectBase(unavailable));
        Assert.Equal(TimeSpan.FromSeconds(5), AgentEventStreamService.ReconnectBase(reset));
    }

    [Fact]
    public void Configuration_errors_are_recognized_when_wrapped()
    {
        var validation = new OptionsValidationException("Agent", typeof(WorkerAgentOptions), ["Agent:ApiToken is required."]);

        Assert.True(WorkerFatalLog.IsConfigurationError(validation));
        Assert.True(WorkerFatalLog.IsConfigurationError(new AggregateException(validation)));
        Assert.False(WorkerFatalLog.IsConfigurationError(new InvalidOperationException("boom")));
    }

    [Fact]
    public void Fatal_log_appends_the_exception_text()
    {
        var path = Path.Combine(Path.GetTempPath(), "slw-fatal-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            WorkerFatalLog.Append(path, new InvalidOperationException("worker failed"));

            var text = File.ReadAllText(path);
            Assert.Contains("worker failed", text, StringComparison.Ordinal);
            Assert.Contains(nameof(InvalidOperationException), text, StringComparison.Ordinal);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
