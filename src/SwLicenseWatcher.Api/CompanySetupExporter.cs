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

internal sealed class CompanySetupExporter(
    CompanySetupAddressStore addresses,
    WorkerUpdatePackageStore packages,
    IOptions<GitHubUpdateOptions> gitHub,
    IOptions<ApiSecurityOptions> security)
{
    public CompanySetupFile Create(string version)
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

        if (!packages.TryGetPackagerPackagePath(version, out var zipPath))
        {
            throw new CompanySetupException(
                StatusCodes.Status404NotFound,
                "The installer package for this version is not cached.");
        }

        var work = Directory.CreateTempSubdirectory("swlw-company-setup-");
        try
        {
            var extract = Path.Combine(work.FullName, "packager");
            using (var file = File.OpenRead(zipPath))
            {
                ServerUpdateZip.Extract(file, extract, gitHub.Value.MaxPackageBytes);
            }

            var output = Path.Combine(work.FullName, PayloadLayout.LauncherFileName);
            var repositoryUrl = GitHubRepositoryLink.TryCreate(gitHub.Value.Owner, gitHub.Value.Repository, out var url)
                ? url
                : null;
            CompanySetupPackage.CreateFromDirectory(extract, address.Trim(), token, repositoryUrl, output);
            Directory.Delete(extract, recursive: true);
            return new CompanySetupFile(work.FullName, output, PayloadLayout.LauncherFileName);
        }
        catch (CompanySetupException)
        {
            Delete(work.FullName);
            throw;
        }
        catch (InvalidDataException)
        {
            Delete(work.FullName);
            throw new CompanySetupException(
                StatusCodes.Status400BadRequest,
                "The cached installer package could not be read.");
        }
        catch (InvalidOperationException ex)
        {
            Delete(work.FullName);
            throw new CompanySetupException(StatusCodes.Status400BadRequest, ex.Message);
        }
        catch
        {
            Delete(work.FullName);
            throw;
        }
    }

    private static void Delete(string directory)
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
