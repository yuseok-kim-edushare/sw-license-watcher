using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Infrastructure.Relational;

namespace SwLicenseWatcher.Infrastructure.SqlServer;

internal sealed class SqlServerSoftwareEntitlementRepository(RelationalDataContext context) : ISoftwareEntitlementStore
{
    public Task<(int TotalCount, List<SoftwareEntitlementEntry> Items)> ListAsync(
        int skip,
        int take,
        string? search,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false) =>
        context.ListEntitlementsAsync(skip, take, search, cancellationToken, sort, sortDescending);

    public Task<SoftwareEntitlementEntry?> GetAsync(long id, CancellationToken cancellationToken) =>
        context.GetEntitlementAsync(id, cancellationToken);

    public Task<SoftwareEntitlementEntry> CreateAsync(
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken) =>
        context.CreateEntitlementAsync(request, cancellationToken);

    public Task<SoftwareEntitlementEntry?> UpdateAsync(
        long id,
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken) =>
        context.UpdateEntitlementAsync(id, request, cancellationToken);

    public Task<bool> DeleteAsync(long id, CancellationToken cancellationToken) =>
        context.DeleteEntitlementAsync(id, cancellationToken);

    public Task<SoftwareEntitlementPreviewResponse> PreviewAsync(
        SoftwareEntitlementPreviewRequest request,
        CancellationToken cancellationToken) =>
        context.PreviewEntitlementAsync(request, cancellationToken);
}
