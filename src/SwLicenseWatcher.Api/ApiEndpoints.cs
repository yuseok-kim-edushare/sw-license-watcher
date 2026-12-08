namespace SwLicenseWatcher.Api;

internal static class ApiEndpoints
{
    internal static WebApplication MapApiEndpoints(this WebApplication app)
    {
        app.MapHealthEndpoints();
        app.MapDesignEndpoints();
        app.MapWorkerUpdateEndpoints();
        app.MapInstallerUpdateEndpoints();
        app.MapServerUpdateEndpoints();
        app.MapInventoryIngestionEndpoints();
        app.MapInventoryQuery();
        app.MapPolicyQuery();
        app.MapPolicyCrudEndpoints();
        app.MapEntitlementEndpoints();
        app.MapUninstallRequests();
        app.MapUserMessageEndpoints();
        app.MapSoftwareRemovalEndpoints();
        app.MapUpgradeAuthorizations();
        return app;
    }
}
