using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SwLicenseWatcher.Api.Tests;

internal static class TestCodeSigning
{
    public static string? FindSignTool()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        var roots = new[]
        {
            Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            Environment.GetEnvironmentVariable("ProgramFiles")
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var bin = Path.Combine(root, "Windows Kits", "10", "bin");
            if (!Directory.Exists(bin))
            {
                continue;
            }

            var found = Directory.EnumerateFiles(bin, "signtool.exe", SearchOption.AllDirectories)
                .Where(path => path.Contains($"{Path.DirectorySeparatorChar}x64{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static string WritePfx(string directory, string password)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=SwLicenseWatcher Test Code Signing",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: false));
        var usage = new OidCollection { new Oid("1.3.6.1.5.5.7.3.3") };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(usage, critical: false));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        var path = Path.Combine(directory, "test-codesign.pfx");
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));
        return path;
    }

    public static byte[] ZipAssembly(string entryName)
    {
        var source = typeof(TestCodeSigning).Assembly.Location;
        using var stream = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry(entryName);
            using var input = File.OpenRead(source);
            using var output = entry.Open();
            input.CopyTo(output);
        }

        return stream.ToArray();
    }
}

public class PackageSigningWorkerTests
{
    [Fact]
    public async Task Sign_request_runs_on_the_background_loop()
    {
        var inner = new RecordingFileSigner();
        var worker = new PackageSigningWorker(
            Microsoft.Extensions.Options.Options.Create(new SwLicenseWatcher.Core.ArtifactSigningOptions()),
            inner,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PackageSigningWorker>.Instance);
        using var stop = new CancellationTokenSource();
        await worker.StartAsync(stop.Token);
        try
        {
            var directory = Path.GetTempPath();
            await worker.SignBinariesAsync(directory, CancellationToken.None);
            Assert.Equal(directory, inner.Directory);
        }
        finally
        {
            await stop.CancelAsync();
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private sealed class RecordingFileSigner : IPackageFileSigner
    {
        public string? Directory { get; private set; }

        public IReadOnlyList<string>? Files { get; private set; }

        public Task SignBinariesAsync(string directory, CancellationToken cancellationToken)
        {
            Directory = directory;
            return Task.CompletedTask;
        }

        public Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
        {
            Files = files;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Sign_file_list_runs_on_the_background_loop_in_order()
    {
        var inner = new RecordingFileSigner();
        var worker = new PackageSigningWorker(
            Microsoft.Extensions.Options.Options.Create(new SwLicenseWatcher.Core.ArtifactSigningOptions()),
            inner,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<PackageSigningWorker>.Instance);
        using var stop = new CancellationTokenSource();
        await worker.StartAsync(stop.Token);
        try
        {
            string[] files = ["client.exe", "setup.exe"];
            await worker.SignFilesAsync(files, CancellationToken.None);
            Assert.Equal(files, inner.Files);
        }
        finally
        {
            await stop.CancelAsync();
            await worker.StopAsync(CancellationToken.None);
        }
    }
}

public class ArtifactSigningOptionsValidatorTests
{
    [Fact]
    public void Disabled_configuration_does_not_require_signing_tools()
    {
        var options = new SwLicenseWatcher.Core.ArtifactSigningOptions();

        Assert.False(ArtifactSigningOptionsValidator.IsActive(options));
        Assert.True(ArtifactSigningOptionsValidator.HasValidEndpoint(options));
        Assert.True(ArtifactSigningOptionsValidator.HasValidTimestampUrl(options));
        Assert.True(ArtifactSigningOptionsValidator.HasValidTools(options));
    }

    [Fact]
    public void Requested_signing_requires_https_endpoint_and_http_or_https_timestamp()
    {
        var options = new SwLicenseWatcher.Core.ArtifactSigningOptions
        {
            SignClientPackages = true,
            Endpoint = "http://eus.codesigning.azure.net/",
            TimestampUrl = "file:///timestamp"
        };

        Assert.True(ArtifactSigningOptionsValidator.IsActive(options));
        Assert.False(ArtifactSigningOptionsValidator.HasValidEndpoint(options));
        Assert.False(ArtifactSigningOptionsValidator.HasValidTimestampUrl(options));
    }

    [Fact]
    public void Site_credentials_require_a_complete_secret_or_certificate()
    {
        var secretOnly = new SwLicenseWatcher.Core.ArtifactSigningOptions
        {
            SignClientPackages = true,
            ClientSecret = "secret"
        };
        Assert.False(ArtifactSigningOptionsValidator.HasValidCredentialOverride(secretOnly));

        var secret = new SwLicenseWatcher.Core.ArtifactSigningOptions
        {
            SignClientPackages = true,
            TenantId = "tenant",
            ClientId = "client",
            ClientSecret = "secret"
        };
        Assert.True(ArtifactSigningOptionsValidator.HasValidCredentialOverride(secret));
        Assert.True(ArtifactSigningOptionsValidator.HasValidClientCertificate(secret));

        var missingCertificate = new SwLicenseWatcher.Core.ArtifactSigningOptions
        {
            SignClientPackages = true,
            TenantId = "tenant",
            ClientId = "client",
            ClientCertificatePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".pfx")
        };
        Assert.True(ArtifactSigningOptionsValidator.HasValidCredentialOverride(missingCertificate));
        Assert.False(ArtifactSigningOptionsValidator.HasValidClientCertificate(missingCertificate));

        var certificate = Path.GetTempFileName();
        try
        {
            var certificateOptions = new SwLicenseWatcher.Core.ArtifactSigningOptions
            {
                SignClientPackages = true,
                TenantId = "tenant",
                ClientId = "client",
                ClientCertificatePath = certificate,
                ClientCertificatePassword = "pw"
            };
            Assert.True(ArtifactSigningOptionsValidator.HasValidClientCertificate(certificateOptions));
        }
        finally
        {
            File.Delete(certificate);
        }
    }
}

public class ArtifactSigningCredentialEnvironmentTests
{
    [Fact]
    public void Empty_site_credentials_leave_the_process_environment_in_place()
    {
        var start = new System.Diagnostics.ProcessStartInfo();
        start.Environment["AZURE_CLIENT_SECRET"] = "inherited";

        ArtifactSigningCredentialEnvironment.Apply(start.Environment, new SwLicenseWatcher.Core.ArtifactSigningOptions());

        Assert.Equal("inherited", start.Environment["AZURE_CLIENT_SECRET"]);
    }

    [Fact]
    public void Site_secret_replaces_inherited_azure_credential_variables()
    {
        var start = new System.Diagnostics.ProcessStartInfo();
        start.Environment["AZURE_CLIENT_SECRET"] = "inherited-secret";
        start.Environment["AZURE_CLIENT_CERTIFICATE_PATH"] = @"C:\other-site.pfx";
        start.Environment["AZURE_CLIENT_CERTIFICATE_PASSWORD"] = "inherited-password";

        ArtifactSigningCredentialEnvironment.Apply(
            start.Environment,
            new SwLicenseWatcher.Core.ArtifactSigningOptions
            {
                TenantId = " tenant ",
                ClientId = "client",
                ClientSecret = "site-secret"
            });

        Assert.Equal("tenant", start.Environment["AZURE_TENANT_ID"]);
        Assert.Equal("client", start.Environment["AZURE_CLIENT_ID"]);
        Assert.Equal("site-secret", start.Environment["AZURE_CLIENT_SECRET"]);
        Assert.False(start.Environment.ContainsKey("AZURE_CLIENT_CERTIFICATE_PATH"));
        Assert.False(start.Environment.ContainsKey("AZURE_CLIENT_CERTIFICATE_PASSWORD"));
    }

    [Fact]
    public void Site_certificate_clears_an_inherited_client_secret()
    {
        var start = new System.Diagnostics.ProcessStartInfo();
        start.Environment["AZURE_CLIENT_SECRET"] = "inherited-secret";
        start.Environment["AZURE_TENANT_ID"] = "other-tenant";

        ArtifactSigningCredentialEnvironment.Apply(
            start.Environment,
            new SwLicenseWatcher.Core.ArtifactSigningOptions
            {
                TenantId = "tenant",
                ClientId = "client",
                ClientCertificatePath = @"C:\Secrets\site.pfx",
                ClientCertificatePassword = "pw"
            });

        Assert.False(start.Environment.ContainsKey("AZURE_CLIENT_SECRET"));
        Assert.Equal("tenant", start.Environment["AZURE_TENANT_ID"]);
        Assert.Equal("client", start.Environment["AZURE_CLIENT_ID"]);
        Assert.Equal(@"C:\Secrets\site.pfx", start.Environment["AZURE_CLIENT_CERTIFICATE_PATH"]);
        Assert.Equal("pw", start.Environment["AZURE_CLIENT_CERTIFICATE_PASSWORD"]);
    }
}

public class ArtifactSigningMetadataTests
{
    [Fact]
    public void Metadata_names_the_endpoint_account_and_profile()
    {
        var json = ArtifactSigningMetadata.Format(
            "https://eus.codesigning.azure.net/",
            "contoso",
            "contoso-profile");

        Assert.Contains("\"Endpoint\":\"https://eus.codesigning.azure.net/\"", json, StringComparison.Ordinal);
        Assert.Contains("\"CodeSigningAccountName\":\"contoso\"", json, StringComparison.Ordinal);
        Assert.Contains("\"CertificateProfileName\":\"contoso-profile\"", json, StringComparison.Ordinal);
    }
}

public class SignToolRunnerDiagnosticsTests
{
    [Fact]
    public void Debug_output_option_adds_debug_switch_before_fd()
    {
        var start = SignToolRunner.CreateProcessStartInfo(
            new SignToolRequest
            {
                SignToolPath = @"C:\Tools\signtool.exe",
                Files = [@"C:\Work\app.exe"],
                DlibPath = @"C:\Tools\Azure.CodeSigning.Dlib.dll",
                MetadataPath = @"C:\Temp\meta.json",
                EnableDebugOutput = true
            },
            @"C:\Work\app.exe");

        Assert.Equal("sign", start.ArgumentList[0]);
        Assert.Equal("/debug", start.ArgumentList[1]);
        Assert.Contains("/dlib", start.ArgumentList);
    }

    [Fact]
    public void Failure_diagnostics_preserve_both_stderr_and_stdout()
    {
        var diagnostics = SignToolRunner.FormatDiagnostics(
            "Dlib detail line 1\nDlib detail line 2",
            "SignTool Error: An unexpected internal error has occurred.",
            maxLength: 8192);
        var summary = SignToolRunner.FormatSummary(
            "Dlib detail line 1\nDlib detail line 2",
            "SignTool Error: An unexpected internal error has occurred.",
            maxLength: 1500);

        Assert.Contains("[stderr]", diagnostics, StringComparison.Ordinal);
        Assert.Contains("[stdout]", diagnostics, StringComparison.Ordinal);
        Assert.Contains("Dlib detail line 2", diagnostics, StringComparison.Ordinal);
        Assert.Contains("SignTool Error: An unexpected internal error has occurred.", summary, StringComparison.Ordinal);
        Assert.Contains("stdout: Dlib detail line 1 Dlib detail line 2", summary, StringComparison.Ordinal);
    }
}
