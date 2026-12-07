using System.Text.Json.Serialization;

namespace SwLicenseWatcher.Core;

public sealed record PcIdentity(
    string DeviceCode,
    string HostName,
    string DomainName,
    string OperatingSystem,
    string AgentVersion,
    string? DeviceId = null,
    string? DevicePublicKey = null,
    string? DeviceCertificate = null,
    string? DeviceProof = null);

public sealed record InstalledSoftwareEntry(
    string Name,
    string? Version,
    string? Publisher,
    string? InstallLocation,
    string DiscoveryScope,
    string DiscoverySource,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Classification = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? LicenseSource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? LicenseSourceOverride = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    DateTimeOffset? InstalledAtUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ProductKey = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? RegistryView = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? RemovalMode = null);

public sealed record InventoryIngestionRequest(
    PcIdentity Pc,
    IReadOnlyCollection<InstalledSoftwareEntry> InstalledSoftware,
    DateTimeOffset CollectedAtUtc);

public sealed record AgentHeartbeat(
    string DeviceCode,
    string HostName,
    string ServiceName,
    string Version,
    DateTimeOffset ReportedAtUtc,
    string Status,
    string? DeviceId = null,
    string? DevicePublicKey = null,
    string? DeviceCertificate = null,
    string? DeviceProof = null);

[JsonConverter(typeof(JsonStringEnumConverter<SoftwarePolicyClassification>))]
public enum SoftwarePolicyClassification
{
    [JsonStringEnumMemberName("white")]
    Whitelist,
    [JsonStringEnumMemberName("managed")]
    Managed,
    [JsonStringEnumMemberName("black")]
    Blacklist
}

public sealed record SoftwarePolicyEntry(
    long Id,
    string ProductName,
    string? Publisher,
    string? VersionPattern,
    SoftwarePolicyClassification Classification,
    string? Notes,
    bool Enabled,
    DateTimeOffset UpdatedAtUtc,
    string? DefaultLicenseSource = null);

public sealed record SoftwarePolicyWriteRequest(
    string ProductName,
    string? Publisher,
    string? VersionPattern,
    SoftwarePolicyClassification? Classification,
    string? Notes,
    bool Enabled = true,
    string? DefaultLicenseSource = null);

public sealed record SoftwarePolicyPreviewRequest(
    string ProductName,
    string? Publisher,
    string? VersionPattern,
    SoftwarePolicyClassification? Classification,
    string? Notes,
    bool Enabled = true,
    string? DefaultLicenseSource = null,
    long? ReplacingPolicyId = null);

public sealed record SoftwarePolicyPreviewSample(
    string Name,
    string? Version,
    string? Publisher,
    int DeviceCount,
    string ResultingClassification,
    bool ChosenByThisPolicy,
    string? WinningProductName);

public sealed record SoftwarePolicyPreviewResponse(
    int MatchingInstallCount,
    int MatchingDeviceCount,
    int MatchingProductCount,
    int ChosenInstallCount,
    IReadOnlyList<SoftwarePolicyPreviewSample> Samples);

public readonly record struct PolicyPreviewInstall(long PcId, InstalledSoftwareEntry Software);

public sealed record SoftwareClassificationWriteRequest(
    SoftwarePolicyClassification? Classification,
    string? Publisher = null,
    string? DefaultLicenseSource = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Notes = null);

public sealed record SoftwareClassificationItemWriteRequest(
    string? Name,
    SoftwarePolicyClassification? Classification,
    string? Publisher = null,
    string? DefaultLicenseSource = null,
    string? Notes = null);

public sealed record SoftwareClassificationBatchWriteRequest(
    IReadOnlyList<SoftwareClassificationItemWriteRequest>? Items);

public sealed record SoftwareClassificationBatchResponse(
    int UpdatedCount,
    IReadOnlyList<SoftwarePolicyEntry> Items);

public sealed record DeviceSoftwareLicenseSourceWriteRequest(string? LicenseSource, string? Name = null);

public sealed record SoftwarePolicyMatch(
    InstalledSoftwareEntry Software,
    SoftwarePolicyEntry? Policy)
{
    public bool IsUnclassified => Policy is null;

    public bool IsBlacklisted => Policy?.Classification == SoftwarePolicyClassification.Blacklist;

    public SoftwarePolicyClassification? Classification => Policy?.Classification;

    public string StoredClassification => SoftwarePolicyClassificationNames.ToInstalledSoftwareStorage(Classification);
}

public sealed record SoftwareViolationEntry(
    long Id,
    string DeviceCode,
    string HostName,
    string SoftwareName,
    string? SoftwareVersion,
    string? Publisher,
    long PolicyId,
    string PolicyProductName,
    SoftwarePolicyClassification Classification,
    DateTimeOffset DetectedAtUtc,
    DateTimeOffset LastSeenAtUtc,
    long PcId = 0);

public sealed record WorkerHealthReport(
    string ServiceName,
    string Version,
    DateTimeOffset ReportedAtUtc);

public sealed record StoredAgentAssignment(string? AssignedHostName, string? AssignedDeviceCode = null);

public sealed record UpdateManifest(
    string TargetServiceName,
    string Version,
    string PackageUrl,
    string Sha256,
    bool RequireAuthenticode,
    int RollbackAfterMinutes);

public sealed record GitHubWorkerUpdateImportRequest(
    string? Version = null,
    bool UpdatePin = true);

public sealed record GitHubWorkerUpdateImportResponse(
    string Version,
    string PackageUrl,
    string Sha256,
    string SourceAssetUrl,
    bool Pinned,
    bool ServedByApi);

public sealed record GitHubClientPackagesImportResponse(
    GitHubWorkerUpdateImportResponse Worker,
    GitHubWorkerUpdateImportResponse Installer);

public sealed record GitHubWorkerReleaseSummary(
    string Version,
    DateTimeOffset? PublishedAtUtc,
    bool HasWorkerPackage,
    bool HasChecksums,
    bool Cached,
    bool HasPackagerPackage);

public sealed record ServerUpdateReleaseSummary(
    string Version,
    DateTimeOffset? PublishedAtUtc,
    bool HasPackage,
    bool HasChecksums,
    bool Staged);

public sealed record ServerUpdateStatusResponse(
    string Version,
    string HostKind,
    string PackageFileName,
    bool HelperInstalled,
    string? HelperInstallHint,
    bool GitHubConfigured,
    string Owner,
    string Repository,
    IReadOnlyList<ServerUpdateReleaseSummary> Releases,
    string? StagedVersion,
    string? LastApplyStatus,
    string? LastApplyMessage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Error = null);

public sealed record ServerUpdateImportRequest(string? Version = null);

public sealed record ServerUpdateImportResponse(
    string Version,
    string Sha256,
    string PackageFileName);

public sealed record ServerUpdateApplyRequest(string? Version = null);

public sealed record ServerUpdateApplyResponse(string Version, string Message);

public sealed record CompanySetupAddress(string ServerBaseUrl);

public sealed record GitHubUpdateSourceResponse(
    bool Configured,
    string Owner,
    string Repository,
    IReadOnlyList<GitHubWorkerReleaseSummary> Releases,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Error = null);

public sealed record NewBlacklistViolation(
    InstalledSoftwareEntry Software,
    SoftwarePolicyEntry Policy);

public sealed record SnapshotSaveResult(
    bool Applied,
    IReadOnlyList<InstalledSoftwareEntry> PreviousSoftware,
    IReadOnlyList<NewBlacklistViolation> NewViolations);

public sealed record StalePcHeartbeat(
    string DeviceCode,
    string HostName,
    DateTimeOffset LastHeartbeatUtc);
