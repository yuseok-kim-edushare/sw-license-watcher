using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal sealed class WorkerUpdatePackageStore
{
    internal const string SetupDownloadDirectoryPrefix = ".setup-download-";

    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public WorkerUpdatePackageStore(IOptions<GitHubUpdateOptions> options, IHostEnvironment environment)
    {
        _root = UpdatePackageDirectory.Resolve(options.Value, environment);
    }

    public bool TryGetPackagePath(string version, out string path) =>
        TryGetNamedPackagePath(version, WorkerUpdatePackageNames.WorkerZipFileName, out path);

    public bool TryGetPackagerPackagePath(string version, out string path) =>
        TryGetNamedPackagePath(version, WorkerUpdatePackageNames.PackagerZipFileName, out path);

    public Task SavePackageAsync(string version, Stream source, CancellationToken cancellationToken) =>
        SaveNamedPackageAsync(
            version,
            WorkerUpdatePackageNames.WorkerZipFileName,
            "The Worker package version is not safe to store on disk.",
            source,
            cancellationToken);

    public Task SavePackagerPackageAsync(string version, Stream source, CancellationToken cancellationToken) =>
        SaveNamedPackageAsync(
            version,
            WorkerUpdatePackageNames.PackagerZipFileName,
            "The installer package version is not safe to store on disk.",
            source,
            cancellationToken);

    public bool TryGetCompanySetupPath(string version, out string path)
    {
        path = string.Empty;
        if (!TryNormalizeVersion(version, out var normalized) || !Directory.Exists(_root))
        {
            return false;
        }

        foreach (var candidate in Directory.EnumerateFiles(_root, WorkerUpdatePackageNames.CompanySetupFilePrefix(normalized) + "*.exe"))
        {
            if (IsCompanySetupFile(normalized, candidate))
            {
                path = candidate;
                return true;
            }
        }

        return false;
    }

    public void DeleteAbandonedSetupDownloads()
    {
        if (!Directory.Exists(_root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(_root, SetupDownloadDirectoryPrefix + "*"))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public bool TryGetCompanySetupForAddress(string version, string serverBaseUrl, out string path)
    {
        path = string.Empty;
        if (!TryNormalizeVersion(version, out var normalized) || string.IsNullOrWhiteSpace(serverBaseUrl))
        {
            return false;
        }

        var candidate = Path.Combine(
            _root,
            WorkerUpdatePackageNames.CompanySetupExeFileName(normalized, serverBaseUrl));
        if (!File.Exists(candidate))
        {
            return false;
        }

        path = candidate;
        return true;
    }

    public async Task SaveCompanySetupAsync(
        string version,
        string sourceFile,
        string serverBaseUrl,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizeVersion(version, out var normalized))
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadRequest,
                "The installer package version is not safe to store on disk.");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_root);
            var destination = Path.Combine(
                _root,
                WorkerUpdatePackageNames.CompanySetupExeFileName(normalized, serverBaseUrl));
            var temp = destination + ".tmp";
            try
            {
                await using (var input = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await input.CopyToAsync(output, cancellationToken);
                }

                File.Move(temp, destination, overwrite: true);
                var saved = Path.GetFullPath(destination);
                foreach (var existing in Directory.EnumerateFiles(
                    _root,
                    WorkerUpdatePackageNames.CompanySetupFilePrefix(normalized) + "*.exe"))
                {
                    if (!string.Equals(Path.GetFullPath(existing), saved, StringComparison.OrdinalIgnoreCase) &&
                        IsCompanySetupFile(normalized, existing))
                    {
                        File.Delete(existing);
                    }
                }
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool IsCompanySetupFile(string version, string path)
    {
        var name = Path.GetFileName(path);
        var prefix = WorkerUpdatePackageNames.CompanySetupFilePrefix(version);
        return name.StartsWith(prefix, StringComparison.Ordinal) &&
            name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            name.Length == prefix.Length + 64 + ".exe".Length;
    }

    private bool TryGetNamedPackagePath(string version, Func<string, string> fileName, out string path)
    {
        path = string.Empty;
        if (!TryNormalizeVersion(version, out var normalized))
        {
            return false;
        }

        var candidate = Path.Combine(_root, fileName(normalized));
        if (!File.Exists(candidate))
        {
            return false;
        }

        path = candidate;
        return true;
    }

    private async Task SaveNamedPackageAsync(
        string version,
        Func<string, string> fileName,
        string unsafeVersionMessage,
        Stream source,
        CancellationToken cancellationToken)
    {
        if (!TryNormalizeVersion(version, out var normalized))
        {
            throw new GitHubReleaseImportException(
                System.Net.HttpStatusCode.BadRequest,
                unsafeVersionMessage);
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_root);
            var destination = Path.Combine(_root, fileName(normalized));
            var temp = destination + ".tmp";
            try
            {
                await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    await source.CopyToAsync(file, cancellationToken);
                }

                File.Move(temp, destination, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    internal static bool TryNormalizeVersion(string? version, out string normalized)
    {
        normalized = WorkerUpdatePackageNames.NormalizeVersion(version ?? string.Empty);
        return WorkerUpdatePackageNames.IsSafeVersion(normalized);
    }
}
