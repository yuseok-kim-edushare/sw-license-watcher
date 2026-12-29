using System.Text.Json;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Setup.Core;

namespace SwLicenseWatcher.Setup.Tests;

public class SetupInstallCoordinatorTests
{
    [Fact]
    public async Task Fresh_install_writes_payload_and_version_markers()
    {
        using var env = new InstallEnv();
        var coordinator = env.CreateCoordinator();

        var outcome = await coordinator.InstallAsync(
            env.Settings,
            env.Payload,
            "ASSET-1",
            env.SourceSetup,
            upgradeAuthorizer: null,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(SetupInstallKind.Fresh, outcome.Kind);
        Assert.Equal("ASSET-1", outcome.DeviceCode);
        Assert.Equal("1.2.3", File.ReadAllText(Path.Combine(
            SetupPaths.WorkerDirectory(env.InstallRoot),
            PayloadLayout.VersionFileName)));
        Assert.Equal("1.2.3", File.ReadAllText(Path.Combine(
            SetupPaths.WatchdogDirectory(env.InstallRoot),
            PayloadLayout.VersionFileName)));
        Assert.Equal("1.2.3", env.Machine.LastArpVersion);
        Assert.DoesNotContain(env.Machine.Events, item => item.StartsWith("delete:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Successful_upgrade_keeps_identity_and_overwrites_stale_versions()
    {
        using var env = new InstallEnv();
        env.SeedExistingInstall(
            workerVersion: "0.0.25",
            watchdogVersion: "0.0.0-local",
            arpVersion: "0.0.0-local",
            withIdentity: true);
        var coordinator = env.CreateCoordinator();
        var authorizer = env.CreateAuthorizer(succeed: true);

        var outcome = await coordinator.InstallAsync(
            env.Settings,
            env.Payload,
            "ASSET-42",
            sourceExePath: null,
            authorizer,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(SetupInstallKind.Upgrade, outcome.Kind);
        Assert.Equal("mldsa-identity", File.ReadAllText(SetupPaths.DeviceIdentityPath(env.StateRoot)));
        Assert.Equal("1.2.3", File.ReadAllText(Path.Combine(
            SetupPaths.WorkerDirectory(env.InstallRoot),
            PayloadLayout.VersionFileName)));
        Assert.Equal("1.2.3", File.ReadAllText(Path.Combine(
            SetupPaths.WatchdogDirectory(env.InstallRoot),
            PayloadLayout.VersionFileName)));
        Assert.Equal("1.2.3", env.Machine.LastArpVersion);
        Assert.DoesNotContain(env.Machine.Events, item => item.StartsWith("delete:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Failed_upgrade_authorization_falls_back_to_fresh_install_and_overwrites_versions()
    {
        using var env = new InstallEnv();
        env.SeedExistingInstall(workerVersion: "0.1.0", watchdogVersion: "0.1.0", arpVersion: "0.1.0", withIdentity: true);
        env.WriteIdentity();
        var coordinator = env.CreateCoordinator();
        var authorizer = env.CreateAuthorizer(succeed: false);

        var outcome = await coordinator.InstallAsync(
            env.Settings,
            env.Payload,
            "ASSET-42",
            sourceExePath: null,
            authorizer,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(SetupInstallKind.FreshFallback, outcome.Kind);
        Assert.Contains("upgrade authorization failed", outcome.FallbackReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("worker-v2", File.ReadAllText(SetupPaths.WorkerExe(env.InstallRoot)));
        Assert.Equal("1.2.3", File.ReadAllText(Path.Combine(
            SetupPaths.WorkerDirectory(env.InstallRoot),
            PayloadLayout.VersionFileName)));
        Assert.Equal("1.2.3", env.Machine.LastArpVersion);
        Assert.Contains("delete:" + SetupPaths.WorkerServiceName, env.Machine.Events);
        Assert.Equal("mldsa-identity", File.ReadAllText(SetupPaths.DeviceIdentityPath(env.StateRoot)));
    }

    [Fact]
    public async Task Failed_in_place_upgrade_falls_back_to_fresh_install()
    {
        using var env = new InstallEnv();
        env.SeedExistingInstall(workerVersion: "0.0.25", watchdogVersion: "0.0.25", arpVersion: "0.0.25");
        env.Machine.FailNextStart = true;
        var coordinator = env.CreateCoordinator();

        var outcome = await coordinator.InstallAsync(
            env.Settings,
            env.Payload,
            "ASSET-42",
            sourceExePath: null,
            upgradeAuthorizer: null,
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.Equal(SetupInstallKind.FreshFallback, outcome.Kind);
        Assert.Equal("1.2.3", File.ReadAllText(Path.Combine(
            SetupPaths.WatchdogDirectory(env.InstallRoot),
            PayloadLayout.VersionFileName)));
        Assert.Contains("delete:" + SetupPaths.WatchdogServiceName, env.Machine.Events);
        Assert.Equal("worker-v2", File.ReadAllText(SetupPaths.WorkerExe(env.InstallRoot)));
    }

    private sealed class InstallEnv : IDisposable
    {
        private readonly TempDirectory _directory = new();

        public InstallEnv()
        {
            Payload = Path.Combine(_directory.Path, "payload");
            InstallRoot = Path.Combine(_directory.Path, "install");
            StateRoot = Path.Combine(_directory.Path, "state");
            var worker = PayloadLayout.GetWorkerDirectory(Payload);
            var watchdog = PayloadLayout.GetWatchdogDirectory(Payload);
            Directory.CreateDirectory(worker);
            Directory.CreateDirectory(watchdog);
            File.WriteAllText(Path.Combine(worker, PayloadLayout.WorkerExe), "worker-v2");
            File.WriteAllText(Path.Combine(watchdog, PayloadLayout.WatchdogExe), "watchdog-v2");
            SourceSetup = Path.Combine(_directory.Path, "source-setup.exe");
            File.WriteAllText(SourceSetup, "setup");
            Settings = new CompanySettings
            {
                ServerBaseUrl = "https://license.example.local",
                AgentToken = new string('t', 32),
                Version = "1.2.3"
            };
        }

        public string Payload { get; }

        public string InstallRoot { get; }

        public string StateRoot { get; }

        public string SourceSetup { get; }

        public CompanySettings Settings { get; }

        public RecordingMachineIntegration Machine { get; } = new();

        public SetupInstallCoordinator CreateCoordinator() =>
            new(new AgentSetupOrchestrator(
                Machine,
                installRoot: InstallRoot,
                stateRoot: StateRoot,
                privilege: UnrestrictedAdministratorPrivilege.Instance));

        public void SeedExistingInstall(
            string workerVersion,
            string watchdogVersion,
            string arpVersion,
            bool withIdentity = false)
        {
            Directory.CreateDirectory(SetupPaths.WorkerDirectory(InstallRoot));
            Directory.CreateDirectory(SetupPaths.WatchdogDirectory(InstallRoot));
            File.WriteAllText(SetupPaths.WorkerExe(InstallRoot), "worker-v1");
            File.WriteAllText(SetupPaths.WatchdogExe(InstallRoot), "watchdog-v1");
            File.WriteAllText(
                Path.Combine(SetupPaths.WorkerDirectory(InstallRoot), PayloadLayout.VersionFileName),
                workerVersion);
            File.WriteAllText(
                Path.Combine(SetupPaths.WatchdogDirectory(InstallRoot), PayloadLayout.VersionFileName),
                watchdogVersion);
            File.WriteAllText(
                Path.Combine(SetupPaths.WorkerDirectory(InstallRoot), "appsettings.json"),
                """{"Agent":{"DeviceCode":"ASSET-42","DomainName":"CORP"}}""");
            Machine.ExistingServices.Add(SetupPaths.WorkerServiceName);
            Machine.ExistingServices.Add(SetupPaths.WatchdogServiceName);
            Machine.LastArpVersion = arpVersion;
            if (withIdentity)
            {
                WriteIdentity();
            }
        }

        public void WriteIdentity()
        {
            Directory.CreateDirectory(Path.Combine(StateRoot, "state"));
            File.WriteAllText(SetupPaths.DeviceIdentityPath(StateRoot), "mldsa-identity");
        }

        public InPlaceUpgradeAuthorizer CreateAuthorizer(bool succeed)
        {
            var identityPath = SetupPaths.DeviceIdentityPath(StateRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(identityPath)!);
            if (!File.Exists(identityPath))
            {
                File.WriteAllText(
                    identityPath,
                    JsonSerializer.Serialize(
                        new StoredDeviceIdentity("id-1", "pk", "sk", "cert"),
                        InventoryJsonSerializerContext.Default.StoredDeviceIdentity));
            }

            return new InPlaceUpgradeAuthorizer(
                new FailingOrSucceedingApi(succeed),
                new FixedProofFactory(),
                new InstalledDeviceIdentityStore(StateRoot, new PassthroughProtector()));
        }

        public void Dispose() => _directory.Dispose();
    }

    private sealed class RecordingMachineIntegration : IAgentMachineIntegration
    {
        public List<string> Events { get; } = [];

        public HashSet<string> ExistingServices { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? LastArpVersion { get; set; }

        public bool FailNextStart { get; set; }

        public bool ServiceExists(string name) => ExistingServices.Contains(name);

        public string? ReadArpDisplayVersion() => LastArpVersion;

        public void StopService(string name) => Events.Add($"stop:{name}");

        public void InstallOrUpdateService(string name, string displayName, string description, string exePath)
        {
            ExistingServices.Add(name);
            Events.Add($"install:{name}");
        }

        public void StartService(string name)
        {
            if (FailNextStart)
            {
                FailNextStart = false;
                throw new InvalidOperationException("service start failed");
            }

            Events.Add($"start:{name}");
        }

        public void DeleteService(string name)
        {
            ExistingServices.Remove(name);
            Events.Add($"delete:{name}");
        }

        public void RegisterArp(string version, string setupExe)
        {
            LastArpVersion = version;
            Events.Add($"arp:{version}");
        }

        public void DeleteArp()
        {
            LastArpVersion = null;
            Events.Add("delete-arp");
        }
    }

    private sealed class FailingOrSucceedingApi(bool succeed) : IUpgradeAuthorizationClient
    {
        public Task<UpgradeAuthorizationResponse> AuthorizeAsync(
            UpgradeAuthorizationRequest request,
            CancellationToken cancellationToken)
        {
            if (!succeed)
            {
                throw new InvalidOperationException("upgrade authorization failed");
            }

            return Task.FromResult(new UpgradeAuthorizationResponse
            {
                DeviceCode = request.DeviceCode,
                DeviceId = request.DeviceId,
                DevicePublicKey = request.DevicePublicKey,
                DeviceCertificate = "cert"
            });
        }
    }

    private sealed class FixedProofFactory : IUpgradeProofFactory
    {
        public bool TryCreate(
            StoredLocalDeviceIdentity identity,
            string deviceCode,
            out UpgradeAuthorizationRequest request,
            out string error)
        {
            request = new UpgradeAuthorizationRequest
            {
                DeviceCode = deviceCode,
                DeviceId = identity.DeviceId,
                DevicePublicKey = identity.PublicKey,
                DeviceProof = "proof"
            };
            error = string.Empty;
            return true;
        }
    }

    private sealed class PassthroughProtector : ILocalStateProtector
    {
        public string Protect(string plaintext) => plaintext;

        public string Unprotect(string protectedPayload) => protectedPayload;
    }
}
