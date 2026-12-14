using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal sealed class UpdatePackageSignException(string message) : Exception(message);

internal interface IUpdatePackageSigner
{
    bool SignClientPackages { get; }

    bool SignServerPackages { get; }

    bool ShouldSignClient { get; }

    bool ShouldSignServer { get; }

    Task SignBinariesAsync(string directory, CancellationToken cancellationToken);

    Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken);
}

internal static class UpdateBinaryFiles
{
    public static string[] Enumerate(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new UpdatePackageSignException("The package directory does not exist.");
        }

        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                           path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (files.Length == 0)
        {
            throw new UpdatePackageSignException("The package contains no EXE or DLL to sign.");
        }

        return files;
    }
}

internal static class ArtifactSigningMetadata
{
    public static string Format(string endpoint, string accountName, string certificateProfileName) =>
        "{\"Endpoint\":" + Quote(endpoint) +
        ",\"CodeSigningAccountName\":" + Quote(accountName) +
        ",\"CertificateProfileName\":" + Quote(certificateProfileName) +
        "}";

    private static string Quote(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\':
                    builder.Append("\\\\");
                    break;
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\n':
                    builder.Append("\\n");
                    break;
                case '\r':
                    builder.Append("\\r");
                    break;
                default:
                    builder.Append(ch);
                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }
}

internal sealed class SignToolRequest
{
    public required string SignToolPath { get; init; }

    public required IReadOnlyList<string> Files { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);

    public string? TimestampUrl { get; init; }

    public string? DlibPath { get; init; }

    public string? MetadataPath { get; init; }

    public string? CertificatePath { get; init; }

    public string? CertificatePassword { get; init; }

    public ArtifactSigningOptions? AzureCredential { get; init; }

    public bool EnableDebugOutput { get; init; }

    public ILogger? Logger { get; init; }
}

internal static class ArtifactSigningCredentialEnvironment
{
    internal static readonly string[] Names =
    [
        "AZURE_TENANT_ID",
        "AZURE_CLIENT_ID",
        "AZURE_CLIENT_SECRET",
        "AZURE_CLIENT_CERTIFICATE_PATH",
        "AZURE_CLIENT_CERTIFICATE_PASSWORD"
    ];

    public static void Apply(IDictionary<string, string?> environment, ArtifactSigningOptions options)
    {
        if (!options.HasCredentialOverride)
        {
            return;
        }

        foreach (var name in Names)
        {
            environment.Remove(name);
        }

        Set(environment, "AZURE_TENANT_ID", options.TenantId);
        Set(environment, "AZURE_CLIENT_ID", options.ClientId);
        Set(environment, "AZURE_CLIENT_SECRET", options.ClientSecret);
        Set(environment, "AZURE_CLIENT_CERTIFICATE_PATH", options.ClientCertificatePath);
        Set(environment, "AZURE_CLIENT_CERTIFICATE_PASSWORD", options.ClientCertificatePassword);
    }

    private static void Set(IDictionary<string, string?> environment, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            environment[name] = value.Trim();
        }
    }
}

internal static class SignToolRunner
{
    public static async Task SignAsync(SignToolRequest request, CancellationToken cancellationToken)
    {
        if (request.Files.Count == 0)
        {
            throw new UpdatePackageSignException("The package contains no EXE or DLL to sign.");
        }

        if (!File.Exists(request.SignToolPath))
        {
            throw new UpdatePackageSignException($"signtool was not found at {request.SignToolPath}.");
        }

        var deadline = DateTime.UtcNow + request.Timeout;
        foreach (var file in request.Files)
        {
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new UpdatePackageSignException("Signing the package timed out.");
            }

            await SignFileAsync(request, file, remaining, cancellationToken);
        }
    }

    private static async Task SignFileAsync(
        SignToolRequest request,
        string file,
        TimeSpan remaining,
        CancellationToken cancellationToken)
    {
        var start = CreateProcessStartInfo(request, file);
        using var process = Process.Start(start) ??
            throw new UpdatePackageSignException("signtool could not be started.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(remaining);
        var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
        string output;
        string error;
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            output = await outputTask;
            error = await errorTask;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            var partial = FormatDiagnostics(
                TryReadCompleted(outputTask),
                TryReadCompleted(errorTask),
                maxLength: 8192);
            if (!string.IsNullOrWhiteSpace(partial))
            {
                request.Logger?.LogWarning(
                    "signtool timed out for {File}. Diagnostics:{NewLine}{Diagnostics}",
                    Path.GetFileName(file),
                    Environment.NewLine,
                    partial);
            }

            throw new UpdatePackageSignException($"signtool timed out while signing {Path.GetFileName(file)}.");
        }

        if (process.ExitCode == 0)
        {
            var successDiagnostics = FormatDiagnostics(output, error, maxLength: 8192);
            if (!string.IsNullOrWhiteSpace(successDiagnostics))
            {
                request.Logger?.LogDebug(
                    "signtool output for {File} (exit {ExitCode}):{NewLine}{Diagnostics}",
                    Path.GetFileName(file),
                    process.ExitCode,
                    Environment.NewLine,
                    successDiagnostics);
            }

            return;
        }

        var fullDiagnostics = FormatDiagnostics(output, error, maxLength: 8192);
        if (!string.IsNullOrWhiteSpace(fullDiagnostics))
        {
            request.Logger?.LogWarning(
                "signtool failed for {File} (exit {ExitCode}). Output:{NewLine}{Diagnostics}",
                Path.GetFileName(file),
                process.ExitCode,
                Environment.NewLine,
                fullDiagnostics);
        }

        var detail = FormatSummary(output, error, maxLength: 1500);
        throw new UpdatePackageSignException(
            string.IsNullOrWhiteSpace(detail)
                ? $"signtool failed for {Path.GetFileName(file)} with exit code {process.ExitCode}."
                : $"signtool failed for {Path.GetFileName(file)}: {detail}");
    }

    internal static ProcessStartInfo CreateProcessStartInfo(SignToolRequest request, string file)
    {
        var start = new ProcessStartInfo
        {
            FileName = request.SignToolPath,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add("sign");
        if (request.EnableDebugOutput)
        {
            start.ArgumentList.Add("/debug");
        }

        start.ArgumentList.Add("/fd");
        start.ArgumentList.Add("SHA256");
        if (!string.IsNullOrWhiteSpace(request.TimestampUrl))
        {
            start.ArgumentList.Add("/tr");
            start.ArgumentList.Add(request.TimestampUrl);
            start.ArgumentList.Add("/td");
            start.ArgumentList.Add("SHA256");
        }

        if (!string.IsNullOrWhiteSpace(request.CertificatePath))
        {
            start.ArgumentList.Add("/f");
            start.ArgumentList.Add(request.CertificatePath);
            start.ArgumentList.Add("/p");
            start.ArgumentList.Add(request.CertificatePassword ?? string.Empty);
        }
        else
        {
            start.ArgumentList.Add("/dlib");
            start.ArgumentList.Add(request.DlibPath ?? string.Empty);
            start.ArgumentList.Add("/dmdf");
            start.ArgumentList.Add(request.MetadataPath ?? string.Empty);
            if (request.AzureCredential is not null)
            {
                ArtifactSigningCredentialEnvironment.Apply(start.Environment, request.AzureCredential);
            }
        }

        start.ArgumentList.Add(file);
        return start;
    }

    internal static string FormatDiagnostics(string? output, string? error, int maxLength)
    {
        var trimmedOut = output?.Trim() ?? string.Empty;
        var trimmedErr = error?.Trim() ?? string.Empty;
        string combined;
        if (trimmedErr.Length == 0)
        {
            combined = trimmedOut;
        }
        else if (trimmedOut.Length == 0)
        {
            combined = trimmedErr;
        }
        else
        {
            combined = $"[stderr]{Environment.NewLine}{trimmedErr}{Environment.NewLine}[stdout]{Environment.NewLine}{trimmedOut}";
        }

        if (combined.Length > maxLength)
        {
            combined = combined[..maxLength] + "... (truncated)";
        }

        return combined;
    }

    internal static string FormatSummary(string? output, string? error, int maxLength)
    {
        var trimmedOut = CollapseLines(output);
        var trimmedErr = CollapseLines(error);
        string combined;
        if (trimmedErr.Length == 0)
        {
            combined = trimmedOut;
        }
        else if (trimmedOut.Length == 0)
        {
            combined = trimmedErr;
        }
        else
        {
            combined = $"{trimmedErr} | stdout: {trimmedOut}";
        }

        if (combined.Length > maxLength)
        {
            combined = combined[..maxLength];
        }

        return combined;
    }

    private static string CollapseLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
    }

    private static string? TryReadCompleted(Task<string> task) =>
        task.IsCompletedSuccessfully ? task.Result : null;

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }
}

internal sealed class DisabledUpdatePackageSigner : IUpdatePackageSigner
{
    public static DisabledUpdatePackageSigner Instance { get; } = new();

    public bool SignClientPackages => false;

    public bool SignServerPackages => false;

    public bool ShouldSignClient => false;

    public bool ShouldSignServer => false;

    public Task SignBinariesAsync(string directory, CancellationToken cancellationToken) =>
        Task.FromException(new UpdatePackageSignException("Artifact Signing is not configured."));

    public Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken) =>
        Task.FromException(new UpdatePackageSignException("Artifact Signing is not configured."));
}

internal sealed class ArtifactUpdatePackageSigner(
    IOptions<ArtifactSigningOptions> options,
    ILogger<ArtifactUpdatePackageSigner> logger) : IUpdatePackageSigner, IPackageFileSigner
{
    public bool SignClientPackages => options.Value.SignClientPackages;

    public bool SignServerPackages => options.Value.SignServerPackages;

    public bool ShouldSignClient => options.Value.ShouldSignClient;

    public bool ShouldSignServer => options.Value.ShouldSignServer;

    public Task SignBinariesAsync(string directory, CancellationToken cancellationToken) =>
        SignFilesAsync(UpdateBinaryFiles.Enumerate(directory), cancellationToken);

    public async Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            throw new UpdatePackageSignException("The package contains no EXE or DLL to sign.");
        }

        var configured = options.Value;
        if (!configured.IsConfigured)
        {
            throw new UpdatePackageSignException("Artifact Signing is not configured.");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new UpdatePackageSignException("Artifact Signing requires a Windows API host.");
        }

        if (!Uri.TryCreate(configured.Endpoint.Trim(), UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps)
        {
            throw new UpdatePackageSignException("Signing:Artifact:Endpoint must be an absolute HTTPS URI.");
        }

        if (!File.Exists(configured.DlibPath))
        {
            throw new UpdatePackageSignException($"Azure.CodeSigning.Dlib.dll was not found at {configured.DlibPath}.");
        }

        var metadataPath = Path.Combine(Path.GetTempPath(), "slw-signing-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            await File.WriteAllTextAsync(
                metadataPath,
                ArtifactSigningMetadata.Format(endpoint.AbsoluteUri, configured.AccountName.Trim(), configured.CertificateProfileName.Trim()),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            logger.LogInformation("Signing {Count} binaries with Azure Artifact Signing.", files.Count);
            if (configured.HasCredentialOverride)
            {
                logger.LogInformation("Applying Signing:Artifact credentials to the signtool process for this site.");
            }

            await SignToolRunner.SignAsync(
                new SignToolRequest
                {
                    SignToolPath = configured.SignToolPath.Trim(),
                    Files = files,
                    Timeout = configured.EffectiveTimeout,
                    TimestampUrl = configured.EffectiveTimestampUrl,
                    DlibPath = configured.DlibPath.Trim(),
                    MetadataPath = metadataPath,
                    AzureCredential = configured,
                    EnableDebugOutput = true,
                    Logger = logger
                },
                cancellationToken);
            AuthenticodeTrust.RequireTrusted(files);
        }
        finally
        {
            if (File.Exists(metadataPath))
            {
                File.Delete(metadataPath);
            }
        }
    }
}

internal sealed class LocalCertificatePackageSigner(
    string signToolPath,
    string certificatePath,
    string certificatePassword,
    bool signClient = true,
    bool signServer = false) : IUpdatePackageSigner
{
    public bool SignClientPackages => signClient;

    public bool SignServerPackages => signServer;

    public bool ShouldSignClient => signClient;

    public bool ShouldSignServer => signServer;

    public Task SignBinariesAsync(string directory, CancellationToken cancellationToken) =>
        SignFilesAsync(UpdateBinaryFiles.Enumerate(directory), cancellationToken);

    public async Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            throw new UpdatePackageSignException("The package contains no EXE or DLL to sign.");
        }

        if (!OperatingSystem.IsWindows())
        {
            throw new UpdatePackageSignException("Code signing requires Windows.");
        }

        await SignToolRunner.SignAsync(
            new SignToolRequest
            {
                SignToolPath = signToolPath,
                Files = files,
                Timeout = TimeSpan.FromMinutes(2),
                CertificatePath = certificatePath,
                CertificatePassword = certificatePassword
            },
            cancellationToken);
        foreach (var file in files)
        {
            if (!SignedFileCertificate.HasCertificate(file))
            {
                throw new UpdatePackageSignException($"Signing did not attach a certificate to {Path.GetFileName(file)}.");
            }
        }
    }
}

internal static class SignedFileCertificate
{
    public static bool HasCertificate(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using var certificate = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return !string.IsNullOrWhiteSpace(certificate.GetCertHashString());
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
