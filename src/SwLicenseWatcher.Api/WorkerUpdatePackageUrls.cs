using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal static class WorkerUpdatePackageUrls
{
    internal static string ForRequest(HttpRequest request, string version) =>
        ForRequest(request, AgentPaths.WorkerPackage, version);

    internal static string ForInstallerRequest(HttpRequest request, string version) =>
        ForRequest(request, AgentPaths.InstallerPackage, version);

    internal static string ForInstallerSetupRequest(HttpRequest request, string version) =>
        ForRequest(request, AgentPaths.InstallerSetup, version);

    private static string ForRequest(HttpRequest request, string packagePath, string version)
    {
        var builder = new UriBuilder
        {
            Scheme = request.Scheme,
            Host = request.Host.Host,
            Path = $"{request.PathBase}{packagePath}/{Uri.EscapeDataString(version)}"
        };
        if (request.Host.Port is { } port)
        {
            builder.Port = port;
        }

        return builder.Uri.AbsoluteUri;
    }

    internal static UpdateManifest WithLocalPackageUrlIfCached(
        UpdateManifest pin,
        HttpRequest request,
        WorkerUpdatePackageStore packages)
    {
        if (!packages.TryGetPackagePath(pin.Version, out _))
        {
            return pin;
        }

        return pin with { PackageUrl = ForRequest(request, WorkerUpdatePackageNames.NormalizeVersion(pin.Version)) };
    }

    internal static UpdateManifest WithLocalInstallerPackageUrlIfCached(
        UpdateManifest pin,
        HttpRequest request,
        WorkerUpdatePackageStore packages)
    {
        var version = WorkerUpdatePackageNames.NormalizeVersion(pin.Version);
        if (packages.TryGetCompanySetupPath(version, out _))
        {
            return pin with { PackageUrl = ForInstallerSetupRequest(request, version) };
        }

        if (!packages.TryGetPackagerPackagePath(version, out _))
        {
            return pin;
        }

        return pin with { PackageUrl = ForInstallerRequest(request, version) };
    }
}
