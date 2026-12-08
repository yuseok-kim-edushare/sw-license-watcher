using Microsoft.Extensions.Options;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Api;

internal sealed class DeviceCaReconcileService(
    IDeviceCaStore store,
    DurableDeviceCertificateAuthority authority,
    IOptions<DeviceEnrollmentOptions> enrollment,
    IOptions<DatabaseOptions> database,
    IHostEnvironment environment,
    IHostApplicationLifetime lifetime,
    ILogger<DeviceCaReconcileService> logger) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _settled;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retry = database.Value.SchemaReconcileRetry;
        if (retry <= TimeSpan.Zero)
        {
            retry = TimeSpan.FromSeconds(30);
        }

        using var timer = new PeriodicTimer(retry);
        do
        {
            if (await TryReconcileAsync(stoppingToken))
            {
                return;
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task<bool> TryReconcileAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_settled)
            {
                return true;
            }

            return await ReconcileOnceAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> ReconcileOnceAsync(CancellationToken cancellationToken)
    {
        var path = ResolvePath();
        var file = FileDeviceCertificateAuthority.ReadFile(path);
        if (file.Exists && file.Material is null)
        {
            FailPermanent(file.Error ?? "The device CA file is malformed.");
            return true;
        }

        DeviceCaStoredRow? row = null;
        var unavailable = false;
        try
        {
            row = await store.ReadAsync(cancellationToken);
        }
        catch (InvalidDeviceCaStoreException ex)
        {
            FailPermanent(ex.Message);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Device CA database read failed; it will retry.");
            unavailable = true;
        }

        if (!unavailable && row is not null &&
            !FileDeviceCertificateAuthority.TryMaterial(row.Algorithm, row.PublicKey, row.PrivateKey, out _))
        {
            FailPermanent("The device CA row in the database is malformed.");
            return true;
        }

        DeviceCaKeyMaterial? databaseMaterial = null;
        var read = DeviceCaRead.Unavailable;
        if (!unavailable && row is null)
        {
            read = DeviceCaRead.Empty;
        }
        else if (!unavailable && row is not null)
        {
            FileDeviceCertificateAuthority.TryMaterial(row.Algorithm, row.PublicKey, row.PrivateKey, out databaseMaterial!);
            read = DeviceCaRead.Found(databaseMaterial);
        }

        var decision = DeviceCaReconcile.Decide(file.Material, read);
        switch (decision.Kind)
        {
            case DeviceCaReconcileKind.Wait:
                return false;
            case DeviceCaReconcileKind.LoadFilePendingDatabase:
                var first = !authority.IsReady;
                authority.Use(decision.Material!);
                if (first)
                {
                    logger.LogWarning("Device CA file is loaded. The database copy is not available yet.");
                }

                return false;
            case DeviceCaReconcileKind.SeedDatabaseFromFile:
                return await SeedAsync(decision.Material!, cancellationToken);
            case DeviceCaReconcileKind.RestoreFileFromDatabase:
                return await RestoreAsync(path, decision.Material!, cancellationToken);
            case DeviceCaReconcileKind.UseMatch:
                authority.Use(decision.Material!);
                _settled = true;
                logger.LogInformation("Device CA file and database row match.");
                return true;
            case DeviceCaReconcileKind.CreateNew:
                return await CreateAsync(path, cancellationToken);
            case DeviceCaReconcileKind.Mismatch:
                FailPermanent(MismatchMessage(file.Material!, databaseMaterial!));
                return true;
            default:
                return false;
        }
    }

    private async Task<bool> SeedAsync(DeviceCaKeyMaterial material, CancellationToken cancellationToken)
    {
        try
        {
            if (!await store.TryInsertAsync(material, cancellationToken))
            {
                var winner = await ReadMaterialAsync(cancellationToken);
                if (winner is null)
                {
                    return false;
                }

                if (!DeviceCaReconcile.Same(material, winner))
                {
                    FailPermanent(MismatchMessage(material, winner));
                    return true;
                }
            }
        }
        catch (InvalidDeviceCaStoreException ex)
        {
            FailPermanent(ex.Message);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Device CA database write failed; it will retry.");
            authority.Use(material);
            return false;
        }

        authority.Use(material);
        _settled = true;
        logger.LogInformation("Stored the device CA in the database.");
        return true;
    }

    private async Task<bool> RestoreAsync(string path, DeviceCaKeyMaterial material, CancellationToken cancellationToken)
    {
        try
        {
            FileDeviceCertificateAuthority.WriteAtomically(path, material);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Device CA file restore failed; it will retry.");
            return false;
        }

        authority.Use(material);
        _settled = true;
        logger.LogInformation("Restored the device CA file from the database.");
        return true;
    }

    private async Task<bool> CreateAsync(string path, CancellationToken cancellationToken)
    {
        var created = FileDeviceCertificateAuthority.Generate();
        try
        {
            var inserted = await store.TryInsertAsync(created, cancellationToken);
            var committed = created;
            if (!inserted)
            {
                var winner = await ReadMaterialAsync(cancellationToken);
                if (winner is null)
                {
                    return false;
                }

                committed = winner;
            }

            FileDeviceCertificateAuthority.WriteAtomically(path, committed);
            authority.Use(committed);
            _settled = true;
            logger.LogInformation("Created a device CA and stored it in the database and the local file.");
            return true;
        }
        catch (InvalidDeviceCaStoreException ex)
        {
            FailPermanent(ex.Message);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Device CA creation failed; it will retry.");
            return false;
        }
    }

    private async Task<DeviceCaKeyMaterial?> ReadMaterialAsync(CancellationToken cancellationToken)
    {
        var row = await store.ReadAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        if (!FileDeviceCertificateAuthority.TryMaterial(row.Algorithm, row.PublicKey, row.PrivateKey, out var material))
        {
            throw new InvalidDeviceCaStoreException("The device CA row in the database is malformed.");
        }

        return material;
    }

    private void FailPermanent(string message)
    {
        authority.Fault(message);
        _settled = true;
        logger.LogCritical("{Message}", message);
        lifetime.StopApplication();
    }

    private string ResolvePath()
    {
        var path = enrollment.Value.CaKeyPath;
        if (!Path.IsPathRooted(path))
        {
            path = Path.Combine(environment.ContentRootPath, path);
        }

        return path;
    }

    private static string MismatchMessage(DeviceCaKeyMaterial file, DeviceCaKeyMaterial database) =>
        string.Equals(file.PublicKey, database.PublicKey, StringComparison.Ordinal)
            ? "The device CA file and the database row have the same public key and different private keys. The process will stop."
            : $"The device CA file ({DeviceCaReconcile.Fingerprint(file.PublicKey)}) and the database row ({DeviceCaReconcile.Fingerprint(database.PublicKey)}) have different public keys. The process will stop.";
}
