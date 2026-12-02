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

    public async Task<GitHubClientPackagesImportResponse> ImportClientPackagesAsync(
        GitHubWorkerUpdateImportRequest request,
        Func<string, string> workerPackageUrlForVersion,
        Func<string, string> installerPackageUrlForVersion,
        CancellationToken cancellationToken)
    {
        if (!installerPin.HasDatabase)
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadRequest,
                "The installer deployment pin requires an inventory database.");
        }

        var release = await ResolveReleaseAsync(request.Version, cancellationToken);
        if (!WorkerUpdatePackageStore.TryNormalizeVersion(release.TagName, out var version))
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadGateway,
                "The GitHub release tag is not a safe package version.");
        }

        var workerZipName = WorkerUpdatePackageNames.WorkerZipFileName(version);
        var packagerZipName = WorkerUpdatePackageNames.PackagerZipFileName(version);
        var workerAsset = RequireAsset(release, version, workerZipName);
        var packagerAsset = RequireAsset(release, version, packagerZipName);
        var checksums = RequireAsset(release, version, WorkerUpdatePackageNames.ChecksumAssetName);
        var sums = await ReadChecksumTextAsync(checksums, cancellationToken);
        var workerSha = ExpectedSha256(sums, workerZipName);
        var packagerSha = ExpectedSha256(sums, packagerZipName);
        var workerTemp = Path.GetTempFileName();
        var packagerTemp = Path.GetTempFileName();
        try
        {
            await DownloadVerifiedAsync(workerAsset, workerTemp, workerSha, "Worker", cancellationToken);
            await DownloadVerifiedAsync(packagerAsset, packagerTemp, packagerSha, "installer", cancellationToken);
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
                    (workerSha, packagerSha) = await SignDownloadedPackagesAsync(workerTemp, packagerTemp, cancellationToken);
                }
                catch (GitHubReleaseImportException)
                {
                    unsignedPackages.NotifyUnsigned("client", version);
                    throw;
                }
            }

            await SavePackageFileAsync(packages.SavePackageAsync, version, workerTemp, cancellationToken);
            await SavePackageFileAsync(packages.SavePackagerPackageAsync, version, packagerTemp, cancellationToken);
        }
        finally
        {
            TryDeleteFile(workerTemp);
            TryDeleteFile(packagerTemp);
        }

        var workerUrl = PackageUrl(workerPackageUrlForVersion(version), workerAsset);
        var installerUrl = PackageUrl(installerPackageUrlForVersion(version), packagerAsset);
        var workerPinValue = await workerPin.GetEffectiveAsync(cancellationToken);
        var updatedWorker = workerPinValue with
        {
            Version = version,
            PackageUrl = workerUrl,
            Sha256 = workerSha,
            RequireAuthenticode = signer.ShouldSignClient
        };
        var updatedInstaller = new UpdateManifest(
            InstallerDeploymentPin.TargetName,
            version,
            installerUrl,
            packagerSha,
            signer.ShouldSignClient,
            InstallerDeploymentPin.StoredRollbackAfterMinutes);
        var pinned = request.UpdatePin;
        if (pinned)
        {
            if (!UpdateManifestValidator.TryValidate(updatedWorker, out var workerError))
            {
                throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadRequest, workerError);
            }

            if (!UpdateManifestValidator.TryValidate(updatedInstaller, out var installerError, "installer deployment pin"))
            {
                throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadRequest, installerError);
            }

            await workerPin.SaveAsync(updatedWorker, cancellationToken);
            await installerPin.SaveAsync(updatedInstaller, cancellationToken);
        }

        logger.LogInformation("Imported Worker and installer packages {Version} from GitHub.", version);
        return new GitHubClientPackagesImportResponse(
            ToResponse(version, workerUrl, workerSha, SourceUrl(workerAsset), pinned),
            ToResponse(version, installerUrl, packagerSha, SourceUrl(packagerAsset), pinned));
    }

    private async Task<(string WorkerSha, string PackagerSha)> SignDownloadedPackagesAsync(
        string workerPackagePath,
        string packagerPackagePath,
        CancellationToken cancellationToken)
    {
        var work = Path.Combine(Path.GetTempPath(), "slw-sign-" + Guid.NewGuid().ToString("N"));
        var workerExtract = Path.Combine(work, "worker");
        var packagerExtract = Path.Combine(work, "packager");
        var signedWorker = Path.Combine(work, "worker.zip");
        var signedPackager = Path.Combine(work, "packager.zip");
        try
        {
            Directory.CreateDirectory(workerExtract);
            Directory.CreateDirectory(packagerExtract);
            try
            {
                Extract(workerPackagePath, workerExtract);
                Extract(packagerPackagePath, packagerExtract);
                var files = ClientPackageSignOrder.Build(workerExtract, packagerExtract);
                await signer.SignFilesAsync(files, cancellationToken);
                ServerUpdateZip.CreateFromDirectory(workerExtract, signedWorker);
                ServerUpdateZip.CreateFromDirectory(packagerExtract, signedPackager);
                File.Copy(signedWorker, workerPackagePath, overwrite: true);
                File.Copy(signedPackager, packagerPackagePath, overwrite: true);
                return (
                    await HashFileAsync(workerPackagePath, cancellationToken),
                    await HashFileAsync(packagerPackagePath, cancellationToken));
            }
            catch (UpdatePackageSignException ex)
            {
                throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadGateway, ex.Message);
            }
            catch (InvalidDataException ex)
            {
                throw new GitHubReleaseImportException(System.Net.HttpStatusCode.BadGateway, ex.Message);
            }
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

    private void Extract(string packagePath, string destination)
    {
        using var file = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        ServerUpdateZip.Extract(file, destination, options.Value.MaxPackageBytes);
    }

    private async Task DownloadVerifiedAsync(
        GitHubReleaseAssetDocument asset,
        string destination,
        string expectedSha256,
        string packageLabel,
        CancellationToken cancellationToken)
    {
        await using (var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await gitHub.DownloadAssetAsync(asset, file, cancellationToken);
        }

        var actual = await HashFileAsync(destination, cancellationToken);
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadGateway,
                $"The downloaded {packageLabel} package SHA-256 does not match SHA256SUMS.txt.");
        }
    }

    private static async Task SavePackageFileAsync(
        Func<string, Stream, CancellationToken, Task> savePackage,
        string version,
        string path,
        CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        await savePackage(version, file, cancellationToken);
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).ToLowerInvariant();
    }

    private static GitHubWorkerUpdateImportResponse ToResponse(
        string version,
        string packageUrl,
        string sha256,
        string sourceUrl,
        bool pinned) =>
        new(
            version,
            packageUrl,
            sha256,
            sourceUrl,
            pinned,
            ServedByApi: !string.Equals(packageUrl, sourceUrl, StringComparison.Ordinal));

    private static string PackageUrl(string packageUrl, GitHubReleaseAssetDocument asset) =>
        string.IsNullOrWhiteSpace(packageUrl) ? SourceUrl(asset) : packageUrl;

    private static string SourceUrl(GitHubReleaseAssetDocument asset) =>
        asset.BrowserDownloadUrl ?? asset.ApiUrl ?? string.Empty;

    private static GitHubReleaseAssetDocument RequireAsset(GitHubReleaseDocument release, string version, string name) =>
        FindAsset(release, name) ??
        throw new GitHubReleaseImportException(
            System.Net.HttpStatusCode.NotFound,
            $"GitHub release {version} does not contain {name}.");

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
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

    private async Task<string> ReadChecksumTextAsync(
        GitHubReleaseAssetDocument checksums,
        CancellationToken cancellationToken)
    {
        await using var buffer = new MemoryStream();
        await gitHub.DownloadAssetAsync(checksums, buffer, cancellationToken);
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string ExpectedSha256(string text, string zipName)
    {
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
