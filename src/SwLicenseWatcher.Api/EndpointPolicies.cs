namespace SwLicenseWatcher.Api;

internal static class AgentPaths
{
    internal const string InventorySnapshots = "/api/inventory/snapshots";
    internal const string Heartbeats = "/api/agents/heartbeats";
    internal const string WorkerManifest = "/api/updates/worker/manifest";
    internal const string WorkerPackage = "/api/updates/worker/package";
    internal const string WorkerGitHub = "/api/updates/worker/github";
    internal const string InstallerManifest = "/api/updates/installer/manifest";
    internal const string InstallerPackage = "/api/updates/installer/package";
    internal const string InstallerCompanyBaseUrl = "/api/updates/installer/company-base-url";
    internal const string InstallerSetup = "/api/updates/installer/setup";
    internal const string InstallerGitHub = "/api/updates/installer/github";
    internal const string ServerUpdate = "/api/updates/server";
    internal const string ServerUpdateGitHub = "/api/updates/server/github";
    internal const string ServerUpdateApply = "/api/updates/server/apply";
    internal const string UninstallRequests = "/api/agents/uninstall-requests";
    internal const string UserMessages = "/api/agents/user-messages";
    internal const string SoftwareRemovals = "/api/agents/software-removals";
    internal const string Events = "/api/agents/events";
    internal const string UpgradeAuthorizations = "/api/agents/upgrade-authorizations";
}

internal static class EndpointPolicies
{
    internal const long SnapshotRequestBodyBytes = 8 * 1024 * 1024;
    internal const long HeartbeatRequestBodyBytes = 64 * 1024;

    internal static bool IsAgentEndpoint(PathString path, string httpMethod)
    {
        if (path.StartsWithSegments(AgentPaths.ServerUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (path.Equals(AgentPaths.WorkerManifest, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod);
        }

        if (path.StartsWithSegments(AgentPaths.WorkerPackage, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod);
        }

        return path.Equals(AgentPaths.InventorySnapshots, StringComparison.OrdinalIgnoreCase) |
            path.Equals(AgentPaths.Heartbeats, StringComparison.OrdinalIgnoreCase) |
            path.Equals(AgentPaths.Events, StringComparison.OrdinalIgnoreCase) |
            path.StartsWithSegments(AgentPaths.UninstallRequests, StringComparison.OrdinalIgnoreCase) |
            path.StartsWithSegments(AgentPaths.UserMessages, StringComparison.OrdinalIgnoreCase) |
            path.StartsWithSegments(AgentPaths.SoftwareRemovals, StringComparison.OrdinalIgnoreCase) |
            path.StartsWithSegments(AgentPaths.UpgradeAuthorizations, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsAdminEndpoint(PathString path, string httpMethod)
    {
        if (path.Equals(AgentPaths.WorkerManifest, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod) | HttpMethods.IsPut(httpMethod);
        }

        if (path.StartsWithSegments(AgentPaths.WorkerPackage, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod);
        }

        if (path.StartsWithSegments(AgentPaths.WorkerGitHub, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWithSegments(AgentPaths.ServerUpdate, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod) | HttpMethods.IsPost(httpMethod);
        }

        if (path.Equals(AgentPaths.InstallerManifest, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod) | HttpMethods.IsPut(httpMethod);
        }

        if (path.Equals(AgentPaths.InstallerCompanyBaseUrl, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod) | HttpMethods.IsPut(httpMethod);
        }

        if (path.StartsWithSegments(AgentPaths.InstallerPackage, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWithSegments(AgentPaths.InstallerSetup, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsGet(httpMethod);
        }

        if (path.Equals(AgentPaths.InstallerGitHub, StringComparison.OrdinalIgnoreCase))
        {
            return HttpMethods.IsPost(httpMethod);
        }

        return !IsAgentEndpoint(path, httpMethod);
    }

    internal static long? GetRequestBodySize(PathString path)
    {
        if (path.Equals(AgentPaths.InventorySnapshots, StringComparison.OrdinalIgnoreCase))
        {
            return SnapshotRequestBodyBytes;
        }

        if (path.Equals(AgentPaths.Heartbeats, StringComparison.OrdinalIgnoreCase))
        {
            return HeartbeatRequestBodyBytes;
        }

        return null;
    }
}
