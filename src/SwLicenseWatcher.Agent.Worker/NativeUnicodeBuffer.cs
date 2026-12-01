using System.Runtime.InteropServices;
using System.Text;

namespace SwLicenseWatcher.Agent.Worker;

internal static class NativeUnicodeBuffer
{
    internal const int CommandLineSpareChars = 8;

    internal static string QuoteCommandLine(string applicationPath, string argument) =>
        $"\"{applicationPath}\" \"{argument}\"";

    internal static nint Alloc(string value, int extraChars = 0)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (extraChars < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(extraChars));
        }

        var byteCount = checked((value.Length + 1 + extraChars) * sizeof(char));
        var buffer = Marshal.AllocHGlobal(byteCount);
        var bytes = new byte[byteCount];
        Encoding.Unicode.GetBytes(value, 0, value.Length, bytes, 0);
        Marshal.Copy(bytes, 0, buffer, byteCount);
        return buffer;
    }

    internal static void Free(ref nint buffer)
    {
        if (buffer == 0)
        {
            return;
        }

        Marshal.FreeHGlobal(buffer);
        buffer = 0;
    }
}
