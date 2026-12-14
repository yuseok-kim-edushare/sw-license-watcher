using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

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
        endpoints.MapGet(AgentPaths.InstallerCompanyBaseUrl, (CompanySetupAddressStore addresses) =>
            Results.Ok(new CompanySetupAddress(addresses.Read())));
        endpoints.MapPut(AgentPaths.InstallerCompanyBaseUrl, (
            CompanySetupAddress request,
            CompanySetupAddressStore addresses) =>
        {
            if (!CompanySettingsValidator.TryValidateServerBaseUrl(request.ServerBaseUrl, out var error))
            {
                return TypedResults.Json(
                    new ErrorResponse(error),
                    ApiJsonSerializerContext.Default.ErrorResponse,
                    statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Ok(new CompanySetupAddress(addresses.Save(request.ServerBaseUrl)));
        });
        endpoints.MapGet(AgentPaths.InstallerSetup + "/{version}", async (
            string version,
            HttpContext http,
            CompanySetupExporter exporter,
            CancellationToken cancellationToken) =>
        {
            CompanySetupFile? built = null;
            try
            {
                var normalized = WorkerUpdatePackageStore.TryNormalizeVersion(version, out var safe)
                    ? safe
                    : version;
                built = await exporter.CreateAsync(
                    normalized,
                    WorkerUpdatePackageUrls.ForInstallerSetupRequest(http.Request, normalized),
                    cancellationToken);
                var file = built;
                return Results.Stream(
                    async body =>
                    {
                        try
                        {
                            await using var input = new FileStream(
                                file.FilePath,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.Read);
                            await input.CopyToAsync(body);
                        }
                        finally
                        {
                            file.Dispose();
                        }
                    },
                    contentType: "application/octet-stream",
                    fileDownloadName: file.DownloadName);
            }
            catch (Exception ex)
            {
                built?.Dispose();
                if (ex is CompanySetupException company)
                {
                    return TypedResults.Json(
                        new ErrorResponse(company.Message),
                        ApiJsonSerializerContext.Default.ErrorResponse,
                        statusCode: company.StatusCode);
                }

                throw;
            }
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
                    version => WorkerUpdatePackageUrls.ForInstallerSetupRequest(http.Request, version),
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
