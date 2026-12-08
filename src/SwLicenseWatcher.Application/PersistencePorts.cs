using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Application;

public interface IHealthProbe
{
    Task ProbeAsync(CancellationToken cancellationToken);
}

public interface ISnapshotRepository
{
    Task<SnapshotSaveResult> SaveSnapshotAsync(
        InventoryIngestionRequest snapshot,
        CancellationToken cancellationToken);
}

public interface IHeartbeatRepository
{
    Task SaveHeartbeatAsync(AgentHeartbeat heartbeat, CancellationToken cancellationToken);

    Task<List<StalePcHeartbeat>> GetStaleHeartbeatsAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken);

    Task<List<StalePcHeartbeat>> ClaimNewlyStaleHeartbeatsAsync(
        DateTimeOffset cutoff,
        DateTimeOffset notifiedAtUtc,
        CancellationToken cancellationToken);
}

public interface IDeviceQuery
{
    Task<(int TotalCount, List<DeviceSummary> Items)> ListDevicesAsync(
        int skip,
        int take,
        string? search,
        int? staleAfterHours,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);

    Task<DeviceDetail?> GetDeviceAsync(
        string deviceCode,
        string? classification,
        CancellationToken cancellationToken);

    Task<DeviceDetail?> GetDeviceByIdAsync(
        long pcId,
        string? classification,
        CancellationToken cancellationToken);

    Task<List<DeviceInstallation>> ListDeviceInstallationsAsync(
        long pcId,
        CancellationToken cancellationToken);

    Task<DeviceAgentAssignment?> GetDeviceAssignmentAsync(
        string deviceCode,
        string? deviceId,
        CancellationToken cancellationToken,
        string? devicePublicKey = null);

    Task<DeviceEnrollmentKeys?> GetDeviceEnrollmentKeysAsync(
        string deviceCode,
        string? deviceId,
        CancellationToken cancellationToken,
        string? devicePublicKey = null);

    Task<DeviceProfileUpdateResult> UpdateDeviceProfileAsync(
        string deviceCode,
        DeviceProfileWriteRequest request,
        CancellationToken cancellationToken);

    Task<bool> DeleteDeviceAsync(
        long pcId,
        CancellationToken cancellationToken);

    Task BindDeviceEnrollmentAsync(
        string deviceCode,
        string? deviceId,
        string devicePublicKey,
        string deviceCertificate,
        string issuedDeviceId,
        CancellationToken cancellationToken,
        DateTimeOffset? installedAtUtc = null);
}

public interface ISoftwareQuery
{
    Task<(int TotalCount, List<SoftwareAggregate> Items)> ListSoftwareAsync(
        int skip,
        int take,
        string? search,
        string? classification,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);

    Task<(int TotalCount, List<SoftwareDevice> Items)> ListSoftwareDevicesAsync(
        string name,
        int skip,
        int take,
        string? classification,
        CancellationToken cancellationToken);

    Task<(int TotalCount, List<SoftwareAggregateAssets> Items)> ListSoftwareWithAssetsAsync(
        int skip,
        int take,
        string? search,
        string? classification,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);
}

public interface IViolationQuery
{
    Task<(int TotalCount, List<SoftwareViolationEntry> Items)> ListViolationsAsync(
        int skip,
        int take,
        string? search,
        DateTimeOffset? since,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);
}

public interface IPolicyStore
{
    Task<(int TotalCount, List<SoftwarePolicyEntry> Items)> ListPoliciesAsync(
        int skip,
        int take,
        string? search,
        string? classification,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);

    Task<SoftwarePolicyEntry?> GetPolicyAsync(long id, CancellationToken cancellationToken);

    Task<SoftwarePolicyEntry> CreatePolicyAsync(
        SoftwarePolicyWriteRequest request,
        CancellationToken cancellationToken);

    Task<SoftwarePolicyEntry?> UpdatePolicyAsync(
        long id,
        SoftwarePolicyWriteRequest request,
        CancellationToken cancellationToken);

    Task<bool> DeletePolicyAsync(long id, CancellationToken cancellationToken);

    Task<SoftwarePolicyPreviewResponse> PreviewPolicyAsync(
        SoftwarePolicyPreviewRequest request,
        CancellationToken cancellationToken);

    Task<SoftwarePolicyEntry> UpsertSoftwareClassificationAsync(
        string productName,
        SoftwareClassificationWriteRequest request,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SoftwarePolicyEntry>> UpsertSoftwareClassificationsAsync(
        IReadOnlyList<(string Name, SoftwareClassificationWriteRequest Request)> items,
        CancellationToken cancellationToken);

    Task<bool> SetDeviceSoftwareLicenseSourceAsync(
        string deviceCode,
        string softwareName,
        string? licenseSource,
        CancellationToken cancellationToken);
}

public interface IUninstallRequestStore
{
    Task<UninstallRequestCreatedResponse?> CreateUninstallRequestAsync(
        string deviceCode,
        CancellationToken cancellationToken);

    Task<AgentUninstallRequestResponse?> GetAgentUninstallRequestAsync(
        long id,
        string deviceCode,
        CancellationToken cancellationToken);

    Task<bool> ConsumeUninstallRequestAsync(
        long id,
        string deviceCode,
        string code,
        CancellationToken cancellationToken);

    Task<(int TotalCount, List<AdminUninstallRequest> Items)> ListUninstallRequestsAsync(
        int skip,
        int take,
        string? search,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);

    Task<bool> ApproveUninstallRequestAsync(long id, CancellationToken cancellationToken);

    Task<bool> DenyUninstallRequestAsync(long id, CancellationToken cancellationToken);

    Task<UninstallRequestCreatedResponse?> CreateDirectedUninstallRequestAsync(
        string deviceCode,
        CancellationToken cancellationToken);

    Task<AgentUninstallCommand?> GetDirectedUninstallCommandAsync(
        string deviceCode,
        CancellationToken cancellationToken);

    Task<bool> CancelDirectedUninstallRequestAsync(long id, CancellationToken cancellationToken);
}

public sealed record EnqueuedUserMessage(
    AgentUserMessageCommand Command,
    IReadOnlyList<string> DeviceAliases);

public enum SoftwareRemovalCreateOutcome
{
    Created,
    DeviceMissing,
    SoftwareMissing,
    Conflict
}

public sealed record EnqueuedSoftwareRemoval(
    AgentSoftwareRemovalCommand Command,
    IReadOnlyList<string> DeviceAliases,
    DateTimeOffset ExpiresAtUtc);

public sealed record SoftwareRemovalCreateResult(
    SoftwareRemovalCreateOutcome Outcome,
    EnqueuedSoftwareRemoval? Enqueued);

public interface ISoftwareRemovalStore
{
    Task<SoftwareRemovalCreateResult> CreateAsync(
        string deviceCode,
        SoftwareRemovalCreateRequest request,
        CancellationToken cancellationToken);

    Task<bool> CancelAsync(
        long id,
        string deviceCode,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SoftwareRemovalSummary>> ListForDeviceAsync(
        long pcId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentSoftwareRemovalCommand>> ListPendingAsync(
        string deviceCode,
        int take,
        CancellationToken cancellationToken);

    Task<AgentSoftwareRemovalCommand?> GetOldestPendingAsync(
        string deviceCode,
        CancellationToken cancellationToken);

    Task<bool> ConsumeAsync(
        long id,
        string deviceCode,
        CancellationToken cancellationToken);

    Task<bool> CompleteAsync(
        long id,
        string deviceCode,
        string status,
        string? message,
        CancellationToken cancellationToken);
}

public interface IUserMessageStore
{
    Task<EnqueuedUserMessage?> EnqueueAsync(
        string deviceCode,
        string title,
        string body,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<EnqueuedUserMessage>> BroadcastAsync(
        string title,
        string body,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AgentUserMessageCommand>> ListPendingAsync(
        string deviceCode,
        int take,
        CancellationToken cancellationToken);

    Task<AgentUserMessageCommand?> GetOldestPendingAsync(
        string deviceCode,
        CancellationToken cancellationToken);

    Task<bool> ConsumeAsync(
        long id,
        string deviceCode,
        CancellationToken cancellationToken);
}

public interface IWorkerUpdatePinStore
{
    Task<UpdateManifest?> GetWorkerUpdatePinAsync(
        string targetServiceName,
        CancellationToken cancellationToken);

    Task<UpdateManifest> UpsertWorkerUpdatePinAsync(
        UpdateManifest pin,
        CancellationToken cancellationToken);

    Task<bool> SeedWorkerUpdatePinIfEmptyAsync(
        UpdateManifest pin,
        CancellationToken cancellationToken);
}

public interface IDeviceCaStore
{
    Task<DeviceCaStoredRow?> ReadAsync(CancellationToken cancellationToken);

    Task<bool> TryInsertAsync(DeviceCaKeyMaterial material, CancellationToken cancellationToken);
}

public interface ISoftwareEntitlementStore
{
    Task<(int TotalCount, List<SoftwareEntitlementEntry> Items)> ListAsync(
        int skip,
        int take,
        string? search,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false);

    Task<SoftwareEntitlementEntry?> GetAsync(long id, CancellationToken cancellationToken);

    Task<SoftwareEntitlementEntry> CreateAsync(
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken);

    Task<SoftwareEntitlementEntry?> UpdateAsync(
        long id,
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(long id, CancellationToken cancellationToken);

    Task<SoftwareEntitlementPreviewResponse> PreviewAsync(
        SoftwareEntitlementPreviewRequest request,
        CancellationToken cancellationToken);
}
