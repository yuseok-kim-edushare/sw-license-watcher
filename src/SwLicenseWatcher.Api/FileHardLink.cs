using System.Runtime.InteropServices;

namespace SwLicenseWatcher.Api;

internal static class FileHardLink
{
    public static bool TryCreate(string existingPath, string linkPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            return CreateHardLink(linkPath, existingPath, IntPtr.Zero);
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateHardLink(string linkPath, string existingPath, IntPtr securityAttributes);
}
