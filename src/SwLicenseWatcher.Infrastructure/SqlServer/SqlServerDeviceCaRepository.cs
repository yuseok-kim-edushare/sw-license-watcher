using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Infrastructure.Relational;

namespace SwLicenseWatcher.Infrastructure.SqlServer;

internal sealed class SqlServerDeviceCaRepository(RelationalDataContext context) : IDeviceCaStore
{
    public Task<DeviceCaStoredRow?> ReadAsync(CancellationToken cancellationToken) =>
        context.ReadDeviceCaAsync(cancellationToken);

    public Task<bool> TryInsertAsync(DeviceCaKeyMaterial material, CancellationToken cancellationToken) =>
        context.TryInsertDeviceCaAsync(material, cancellationToken);
}
