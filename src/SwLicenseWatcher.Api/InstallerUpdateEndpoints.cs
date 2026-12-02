using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal static class InstallerUpdateEndpoints
{
    internal static IEndpointRouteBuilder MapInstallerUpdateEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(AgentPaths.InstallerManifest, async (
            HttpContext http,
            InstallerUpdatePinService installerPin,
            WorkerUpdatePackageStore packages,
            CancellationToken cancellationToken) =>
        {
            if (!installerPin.HasDatabase)
            {
                return DatabaseRequired();
            }

            var pin = await installerPin.GetAsync(cancellationToken);
            if (pin is null)
            {
                return TypedResults.Json(
                    new ErrorResponse("The installer deployment pin is not set."),
                    ApiJsonSerializerContext.Default.ErrorResponse,
                    statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Ok(WorkerUpdatePackageUrls.WithLocalInstallerPackageUrlIfCached(pin, http.Request, packages));
        });
        endpoints.MapPut(AgentPaths.InstallerManifest, async (
            UpdateManifest request,
            InstallerUpdatePinService installerPin,
            CancellationToken cancellationToken) =>
        {
            if (!installerPin.HasDatabase)
            {
                return DatabaseRequired();
            }

            var pin = request with
            {
                TargetServiceName = InstallerDeploymentPin.TargetName,
                RollbackAfterMinutes = InstallerDeploymentPin.StoredRollbackAfterMinutes
            };
            if (!UpdateManifestValidator.TryValidate(pin, out var validationError, "installer deployment pin"))
            {
                return Results.BadRequest(validationError);
            }

            var saved = await installerPin.SaveAsync(pin, cancellationToken);
            return Results.Ok(saved);
        });
        endpoints.MapGet(AgentPaths.InstallerPackage + "/{version}", (
            string version,
            WorkerUpdatePackageStore packages) =>
        {
            if (!packages.TryGetPackagerPackagePath(version, out var path))
            {
                return TypedResults.Json(
                    new ErrorResponse("The installer package for this version is not cached."),
                    ApiJsonSerializerContext.Default.ErrorResponse,
                    statusCode: StatusCodes.Status404NotFound);
            }

            return Results.File(
                path,
                contentType: "application/zip",
                fileDownloadName: Path.GetFileName(path),
                enableRangeProcessing: true);
        });
        endpoints.MapPost(AgentPaths.InstallerGitHub, async (
            GitHubWorkerUpdateImportRequest? request,
            HttpContext http,
            GitHubWorkerUpdateImporter importer,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var imported = await importer.ImportClientPackagesAsync(
                    request ?? new GitHubWorkerUpdateImportRequest(),
                    version => WorkerUpdatePackageUrls.ForRequest(http.Request, version),
                    version => WorkerUpdatePackageUrls.ForInstallerRequest(http.Request, version),
                    cancellationToken);
                return Results.Ok(imported);
            }
            catch (GitHubReleaseImportException ex)
            {
                return TypedResults.Json(
                    new ErrorResponse(ex.Message),
                    ApiJsonSerializerContext.Default.ErrorResponse,
                    statusCode: (int)ex.StatusCode);
            }
            catch (HttpRequestException)
            {
                return TypedResults.Json(
                    new ErrorResponse("The API could not reach GitHub to download the release."),
                    ApiJsonSerializerContext.Default.ErrorResponse,
                    statusCode: StatusCodes.Status502BadGateway);
            }
        });

        return endpoints;
    }

    private static IResult DatabaseRequired() =>
        TypedResults.Json(
            new ErrorResponse("The installer deployment pin requires an inventory database."),
            ApiJsonSerializerContext.Default.ErrorResponse,
            statusCode: StatusCodes.Status400BadRequest);
}
