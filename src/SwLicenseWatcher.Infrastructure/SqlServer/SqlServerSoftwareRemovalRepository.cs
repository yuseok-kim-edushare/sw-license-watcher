using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Infrastructure.Relational;

namespace SwLicenseWatcher.Infrastructure.SqlServer;

internal sealed class SqlServerSoftwareRemovalRepository(RelationalDataContext context) : ISoftwareRemovalStore
{
    public Task<SoftwareRemovalCreateResult> CreateAsync(
        string deviceCode,
        SoftwareRemovalCreateRequest request,
        CancellationToken cancellationToken) =>
        context.CreateSoftwareRemovalAsync(deviceCode, request, cancellationToken);

    public Task<bool> CancelAsync(long id, string deviceCode, CancellationToken cancellationToken) =>
        context.CancelSoftwareRemovalAsync(id, deviceCode, cancellationToken);

    public async Task<IReadOnlyList<SoftwareRemovalSummary>> ListForDeviceAsync(
        long pcId,
        CancellationToken cancellationToken) =>
        await context.ListSoftwareRemovalsAsync(pcId, cancellationToken);

    public async Task<IReadOnlyList<AgentSoftwareRemovalCommand>> ListPendingAsync(
        string deviceCode,
        int take,
        CancellationToken cancellationToken) =>
        await context.ListPendingSoftwareRemovalsAsync(deviceCode, take, cancellationToken);

    public Task<AgentSoftwareRemovalCommand?> GetOldestPendingAsync(
        string deviceCode,
        CancellationToken cancellationToken) =>
        context.GetOldestPendingSoftwareRemovalAsync(deviceCode, cancellationToken);

    public Task<bool> ConsumeAsync(long id, string deviceCode, CancellationToken cancellationToken) =>
        context.ConsumeSoftwareRemovalAsync(id, deviceCode, cancellationToken);

    public Task<bool> CompleteAsync(
        long id,
        string deviceCode,
        string status,
        string? message,
        CancellationToken cancellationToken) =>
        context.CompleteSoftwareRemovalAsync(id, deviceCode, status, message, cancellationToken);
}
