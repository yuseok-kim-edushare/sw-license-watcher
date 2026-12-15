using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Api;

internal sealed class CompanySetupException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

internal sealed class CompanySetupFile : IDisposable
{
    private readonly string _directory;

    public CompanySetupFile(string directory, string filePath, string downloadName)
    {
        _directory = directory;
        FilePath = filePath;
        DownloadName = downloadName;
    }

    public string FilePath { get; }

    public string DownloadName { get; }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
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

internal static class CompanySetupMaterializer
{
    public static void Build(
        string extractedPackager,
        GitHubUpdateOptions gitHub,
        string serverBaseUrl,
        string agentToken,
        string outputExePath)
    {
        var repositoryUrl = GitHubRepositoryLink.TryCreate(gitHub.Owner, gitHub.Repository, out var url)
            ? url
            : null;
        CompanySetupPackage.CreateFromDirectory(
            extractedPackager,
            serverBaseUrl.Trim(),
            agentToken,
            repositoryUrl,
            outputExePath);
    }
}

internal sealed class CompanySetupExporter(
    CompanySetupAddressStore addresses,
    WorkerUpdatePackageStore packages,
    InstallerUpdatePinService installerPins,
    IOptions<GitHubUpdateOptions> gitHub,
    IOptions<ApiSecurityOptions> security,
    IUpdatePackageSigner signer)
{
    public async Task<CompanySetupFile> CreateAsync(
        string version,
        string setupPackageUrl,
        CancellationToken cancellationToken)
    {
        var address = addresses.Read();
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new CompanySetupException(
                StatusCodes.Status400BadRequest,
                "Save the employee server address before building the company setup executable.");
        }

        if (!CompanySettingsValidator.TryValidateServerBaseUrl(address, out var addressError))
        {
            throw new CompanySetupException(StatusCodes.Status400BadRequest, addressError);
        }

        var token = security.Value.AgentToken.Trim();
        if (!ApiSecurityOptionsValidator.HasUsableToken(token))
        {
            throw new CompanySetupException(
                StatusCodes.Status400BadRequest,
                "Security:AgentToken must contain at least 32 characters.");
        }

        if (packages.TryGetCompanySetupForAddress(version, address, out var cached))
        {
            return await LinkCachedSetupAsync(cached, cancellationToken);
        }

        if (!packages.TryGetPackagerPackagePath(version, out var zipPath))
        {
            throw new CompanySetupException(
                StatusCodes.Status404NotFound,
                "The installer package for this version is not cached.");
        }

        if (signer.SignClientPackages && !signer.ShouldSignClient)
        {
            throw new CompanySetupException(
                StatusCodes.Status502BadGateway,
                "Client package signing is enabled, but Artifact Signing is not configured.");
        }

        var work = Directory.CreateTempSubdirectory("swlw-company-setup-");
        try
        {
            var extract = Path.Combine(work.FullName, "packager");
            Directory.CreateDirectory(extract);
            using (var file = File.OpenRead(zipPath))
            {
                ServerUpdateZip.Extract(file, extract, gitHub.Value.MaxPackageBytes);
            }

            if (signer.ShouldSignClient)
            {
                await signer.SignFilesAsync(ClientPackageSignOrder.EmbeddedInstallerFiles(extract), cancellationToken);
            }

            var output = Path.Combine(work.FullName, PayloadLayout.LauncherFileName);
            CompanySetupMaterializer.Build(extract, gitHub.Value, address, token, output);
            TryDeleteDirectory(extract);
            if (signer.ShouldSignClient)
            {
                await signer.SignFilesAsync([output], cancellationToken);
                if (!AttachedPayload.HasPayload(output))
                {
                    throw new InvalidOperationException(
                        "The company setup executable was signed but the payload could not be read back.");
                }
            }

            await packages.SaveCompanySetupAsync(version, output, address, cancellationToken);
            await AlignPinAsync(version, output, setupPackageUrl, cancellationToken);
            return new CompanySetupFile(work.FullName, output, PayloadLayout.LauncherFileName);
        }
        catch (CompanySetupException)
        {
            TryDeleteDirectory(work.FullName);
            throw;
        }
        catch (UpdatePackageSignException ex)
        {
            TryDeleteDirectory(work.FullName);
            throw new CompanySetupException(StatusCodes.Status502BadGateway, ex.Message);
        }
        catch (InvalidDataException)
        {
            TryDeleteDirectory(work.FullName);
            throw new CompanySetupException(
                StatusCodes.Status400BadRequest,
                "The cached installer package could not be read.");
        }
        catch (InvalidOperationException ex)
        {
            TryDeleteDirectory(work.FullName);
            throw new CompanySetupException(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch
        {
            TryDeleteDirectory(work.FullName);
            throw;
        }
    }

    private async Task AlignPinAsync(
        string version,
        string exePath,
        string setupPackageUrl,
        CancellationToken cancellationToken)
    {
        if (!installerPins.HasDatabase || string.IsNullOrWhiteSpace(setupPackageUrl))
        {
            return;
        }

        if (!WorkerUpdatePackageStore.TryNormalizeVersion(version, out var normalized))
        {
            return;
        }

        var pin = await installerPins.GetAsync(cancellationToken);
        if (pin is null ||
            !string.Equals(
                WorkerUpdatePackageNames.NormalizeVersion(pin.Version),
                normalized,
                StringComparison.Ordinal))
        {
            return;
        }

        var sha = await HashAsync(exePath, cancellationToken);
        await installerPins.SaveAsync(
            pin with
            {
                PackageUrl = setupPackageUrl,
                Sha256 = sha,
                RequireAuthenticode = signer.ShouldSignClient
            },
            cancellationToken);
    }

    private static async Task<CompanySetupFile> LinkCachedSetupAsync(
        string cachedPath,
        CancellationToken cancellationToken)
    {
        var parent = Path.GetDirectoryName(cachedPath);
        if (!string.IsNullOrEmpty(parent))
        {
            string? work = null;
            try
            {
                work = Directory.CreateDirectory(
                    Path.Combine(parent, WorkerUpdatePackageStore.SetupDownloadDirectoryPrefix + Guid.NewGuid().ToString("N"))).FullName;
                var output = Path.Combine(work, PayloadLayout.LauncherFileName);
                if (FileHardLink.TryCreate(cachedPath, output))
                {
                    return new CompanySetupFile(work, output, PayloadLayout.LauncherFileName);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            if (work is not null)
            {
                TryDeleteDirectory(work);
            }
        }

        var temp = Directory.CreateTempSubdirectory("swlw-company-setup-");
        try
        {
            var copy = Path.Combine(temp.FullName, PayloadLayout.LauncherFileName);
            await using (var input = new FileStream(
                cachedPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(
                copy,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1024 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                await input.CopyToAsync(output, cancellationToken);
            }

            return new CompanySetupFile(temp.FullName, copy, PayloadLayout.LauncherFileName);
        }
        catch
        {
            TryDeleteDirectory(temp.FullName);
            throw;
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, cancellationToken)).ToLowerInvariant();
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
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
