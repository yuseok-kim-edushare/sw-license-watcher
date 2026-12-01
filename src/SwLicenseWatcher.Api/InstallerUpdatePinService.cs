using Microsoft.Extensions.Options;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

public sealed class InstallerUpdatePinService(
    IWorkerUpdatePinStore repository,
    IOptions<SqlServerStorageOptions> storage)
{
    public bool HasDatabase => !string.IsNullOrWhiteSpace(storage.Value.ConnectionString);

    public Task<UpdateManifest?> GetAsync(CancellationToken cancellationToken)
    {
        if (!HasDatabase)
        {
            return Task.FromResult<UpdateManifest?>(null);
        }

        return repository.GetWorkerUpdatePinAsync(InstallerDeploymentPin.TargetName, cancellationToken);
    }

    public Task<UpdateManifest> SaveAsync(UpdateManifest pin, CancellationToken cancellationToken)
    {
        if (!HasDatabase)
        {
            throw new InvalidOperationException(
                "The installer deployment pin requires an inventory database.");
        }

        var stored = pin with
        {
            TargetServiceName = InstallerDeploymentPin.TargetName,
            RollbackAfterMinutes = InstallerDeploymentPin.StoredRollbackAfterMinutes
        };
        return repository.UpsertWorkerUpdatePinAsync(stored, cancellationToken);
    }
}
