using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal sealed class GitHubWorkerUpdateImporter(
    GitHubReleaseClient gitHub,
    WorkerUpdatePackageStore packages,
    WorkerUpdatePinService workerPin,
    InstallerUpdatePinService installerPin,
    IOptions<GitHubUpdateOptions> options,
    IUpdatePackageSigner signer,
    IUnsignedPackageNotifier unsignedPackages,
    ILogger<GitHubWorkerUpdateImporter> logger)
{
    public async Task<GitHubUpdateSourceResponse> GetSourceAsync(CancellationToken cancellationToken)
    {
        var configured = options.Value;
        if (!configured.IsConfigured)
        {
            return new GitHubUpdateSourceResponse(false, configured.Owner, configured.Repository, []);
        }

        try
        {
            var releases = await gitHub.ListAsync(cancellationToken);
            var summaries = new List<GitHubWorkerReleaseSummary>(releases.Count);
            foreach (var release in releases)
            {
                if (!WorkerUpdatePackageStore.TryNormalizeVersion(release.TagName, out var version))
                {
                    continue;
                }

                var zipName = WorkerUpdatePackageNames.WorkerZipFileName(version);
                summaries.Add(new GitHubWorkerReleaseSummary(
                    version,
                    release.PublishedAt,
                    HasNamedAsset(release, zipName),
                    HasNamedAsset(release, WorkerUpdatePackageNames.ChecksumAssetName),
                    packages.TryGetPackagePath(version, out _),
                    HasNamedAsset(release, WorkerUpdatePackageNames.PackagerZipFileName(version))));
            }

            return new GitHubUpdateSourceResponse(true, configured.Owner.Trim(), configured.Repository.Trim(), summaries);
        }
        catch (GitHubReleaseImportException ex)
        {
            logger.LogWarning(ex, "Could not list GitHub releases for Worker updates.");
            return new GitHubUpdateSourceResponse(
                true,
                configured.Owner.Trim(),
                configured.Repository.Trim(),
                [],
                ex.Message);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning(ex, "Could not list GitHub releases for Worker updates.");
            return new GitHubUpdateSourceResponse(
                true,
                configured.Owner.Trim(),
                configured.Repository.Trim(),
                [],
                "The API could not reach GitHub to list releases.");
        }
    }

    public async Task<GitHubWorkerUpdateImportResponse> ImportAsync(
        GitHubWorkerUpdateImportRequest request,
        Func<string, string> packageUrlForVersion,
        CancellationToken cancellationToken)
    {
        var imported = await ImportReleaseZipAsync(
            request.Version,
            "Worker",
            WorkerUpdatePackageNames.WorkerZipFileName,
            packages.SavePackageAsync,
            cancellationToken);
        var packageUrl = packageUrlForVersion(imported.Version);
        if (string.IsNullOrWhiteSpace(packageUrl))
        {
            packageUrl = imported.SourceUrl;
        }

        var pin = await workerPin.GetEffectiveAsync(cancellationToken);
        var updated = pin with
        {
            Version = imported.Version,
            PackageUrl = packageUrl,
            Sha256 = imported.Sha256,
            RequireAuthenticode = signer.ShouldSignClient
        };
        var pinned = request.UpdatePin;
        if (pinned)
        {
            if (!UpdateManifestValidator.TryValidate(updated, out var validationError))
            {
                throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadRequest, validationError);
            }

            await workerPin.SaveAsync(updated, cancellationToken);
        }

        logger.LogInformation("Imported Worker update package {Version} from GitHub.", imported.Version);
        return new GitHubWorkerUpdateImportResponse(
            imported.Version,
            packageUrl,
            imported.Sha256,
            imported.SourceUrl,
            pinned,
            ServedByApi: !string.Equals(packageUrl, imported.SourceUrl, StringComparison.Ordinal));
    }

    public async Task<GitHubWorkerUpdateImportResponse> ImportInstallerAsync(
        GitHubWorkerUpdateImportRequest request,
        Func<string, string> packageUrlForVersion,
        CancellationToken cancellationToken)
    {
        if (!installerPin.HasDatabase)
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadRequest,
                "The installer deployment pin requires an inventory database.");
        }

        var imported = await ImportReleaseZipAsync(
            request.Version,
            "installer",
            WorkerUpdatePackageNames.PackagerZipFileName,
            packages.SavePackagerPackageAsync,
            cancellationToken);
        var packageUrl = packageUrlForVersion(imported.Version);
        if (string.IsNullOrWhiteSpace(packageUrl))
        {
            packageUrl = imported.SourceUrl;
        }

        var updated = new UpdateManifest(
            InstallerDeploymentPin.TargetName,
            imported.Version,
            packageUrl,
            imported.Sha256,
            signer.ShouldSignClient,
            InstallerDeploymentPin.StoredRollbackAfterMinutes);
        if (!UpdateManifestValidator.TryValidate(updated, out var validationError, "installer deployment pin"))
        {
            throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadRequest, validationError);
        }

        await installerPin.SaveAsync(updated, cancellationToken);
        logger.LogInformation("Imported installer package {Version} from GitHub.", imported.Version);
        return new GitHubWorkerUpdateImportResponse(
            imported.Version,
            packageUrl,
            imported.Sha256,
            imported.SourceUrl,
            Pinned: true,
            ServedByApi: !string.Equals(packageUrl, imported.SourceUrl, StringComparison.Ordinal));
    }

    private async Task<(string Version, string Sha256, string SourceUrl)> ImportReleaseZipAsync(
        string? requestedVersion,
        string packageLabel,
        Func<string, string> zipNameForVersion,
        Func<string, Stream, CancellationToken, Task> savePackage,
        CancellationToken cancellationToken)
    {
        var release = await ResolveReleaseAsync(requestedVersion, cancellationToken);
        if (!WorkerUpdatePackageStore.TryNormalizeVersion(release.TagName, out var version))
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadGateway,
                $"The GitHub release tag is not a safe {packageLabel} package version.");
        }

        var zipName = zipNameForVersion(version);
        var zip = FindAsset(release, zipName) ??
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.NotFound,
                $"GitHub release {version} does not contain {zipName}.");
        var checksums = FindAsset(release, WorkerUpdatePackageNames.ChecksumAssetName) ??
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.NotFound,
                $"GitHub release {version} does not contain {WorkerUpdatePackageNames.ChecksumAssetName}.");

        var sha256 = await ReadExpectedSha256Async(checksums, zipName, cancellationToken);
        var tempPackage = Path.GetTempFileName();
        try
        {
            await using (var file = new FileStream(tempPackage, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await gitHub.DownloadAssetAsync(zip, file, cancellationToken);
            }

            await using (var file = new FileStream(tempPackage, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).ToLowerInvariant();
                if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new GitHubReleaseImportException(
                        System.Net.HttpStatusCode.BadGateway,
                        $"The downloaded {packageLabel} package SHA-256 does not match SHA256SUMS.txt.");
                }
            }

            if (signer.SignClientPackages && !signer.ShouldSignClient)
            {
                unsignedPackages.NotifyUnsigned("client", version);
                throw new GitHubReleaseImportException(
                    System.Net.HttpStatusCode.BadGateway,
                    "Client package signing is enabled, but Artifact Signing is not configured.");
            }

            if (signer.ShouldSignClient)
            {
                try
                {
                    sha256 = await SignDownloadedPackageAsync(tempPackage, cancellationToken);
                }
                catch (GitHubReleaseImportException)
                {
                    unsignedPackages.NotifyUnsigned("client", version);
                    throw;
                }
            }

            await using (var file = new FileStream(tempPackage, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await savePackage(version, file, cancellationToken);
            }
        }
        finally
        {
            File.Delete(tempPackage);
        }

        return (version, sha256, zip.BrowserDownloadUrl ?? zip.ApiUrl ?? string.Empty);
    }

    private async Task<string> SignDownloadedPackageAsync(string packagePath, CancellationToken cancellationToken)
    {
        var work = Path.Combine(Path.GetTempPath(), "slw-sign-" + Guid.NewGuid().ToString("N"));
        var extract = Path.Combine(work, "extract");
        var signedZip = Path.Combine(work, "signed.zip");
        try
        {
            Directory.CreateDirectory(extract);
            await using (var file = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                ServerUpdateZip.Extract(file, extract, options.Value.MaxPackageBytes);
            }

            try
            {
                await signer.SignBinariesAsync(extract, cancellationToken);
            }
            catch (UpdatePackageSignException ex)
            {
                throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadGateway, ex.Message);
            }

            ServerUpdateZip.CreateFromDirectory(extract, signedZip);
            File.Copy(signedZip, packagePath, overwrite: true);
            await using var signed = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Convert.ToHexString(await SHA256.HashDataAsync(signed, cancellationToken)).ToLowerInvariant();
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                {
                    Directory.Delete(work, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private async Task<GitHubReleaseDocument> ResolveReleaseAsync(string? version, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return await gitHub.GetLatestAsync(cancellationToken);
        }

        var requested = version.Trim();
        try
        {
            return await gitHub.GetByTagAsync(requested, cancellationToken);
        }
        catch (GitHubReleaseImportException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            var normalized = WorkerUpdatePackageNames.NormalizeVersion(requested);
            if (!string.Equals(normalized, requested, StringComparison.Ordinal))
            {
                return await gitHub.GetByTagAsync(normalized, cancellationToken);
            }

            throw;
        }
    }

    private async Task<string> ReadExpectedSha256Async(
        GitHubReleaseAssetDocument checksums,
        string zipName,
        CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        await gitHub.DownloadAssetAsync(checksums, buffer, cancellationToken);
        var text = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
        if (!ReleaseChecksumParser.TryGetSha256(text, zipName, out var sha256))
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadGateway,
                $"{WorkerUpdatePackageNames.ChecksumAssetName} does not contain a SHA-256 for {zipName}.");
        }

        return sha256;
    }

    private static bool HasNamedAsset(GitHubReleaseDocument release, string name) =>
        FindAsset(release, name) is not null;

    private static GitHubReleaseAssetDocument? FindAsset(GitHubReleaseDocument release, string name)
    {
        if (release.Assets is null)
        {
            return null;
        }

        foreach (var asset in release.Assets)
        {
            if (string.Equals(asset.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }

        return null;
    }
}
