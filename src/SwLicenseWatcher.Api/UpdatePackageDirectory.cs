using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal static class UpdatePackageDirectory
{
    public static string Resolve(GitHubUpdateOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        return Path.IsPathRooted(options.PackageDirectory)
            ? options.PackageDirectory
            : Path.Combine(environment.ContentRootPath, options.PackageDirectory);
    }
}
