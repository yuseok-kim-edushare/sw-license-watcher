using System.Security.Cryptography;
using System.Text;

namespace SwLicenseWatcher.Core;

public sealed record DeviceCaKeyMaterial(string Algorithm, string PublicKey, string PrivateKey);

public sealed record DeviceCaStoredRow(string Algorithm, string PublicKey, string PrivateKey);

public sealed class InvalidDeviceCaStoreException(string message) : Exception(message);

public enum DeviceCaReadStatus
{
    Unavailable,
    Empty,
    Found
}

public readonly record struct DeviceCaRead(DeviceCaReadStatus Status, DeviceCaKeyMaterial? Material)
{
    public static DeviceCaRead Unavailable { get; } = new(DeviceCaReadStatus.Unavailable, null);

    public static DeviceCaRead Empty { get; } = new(DeviceCaReadStatus.Empty, null);

    public static DeviceCaRead Found(DeviceCaKeyMaterial material) => new(DeviceCaReadStatus.Found, material);
}

public enum DeviceCaReconcileKind
{
    Wait,
    LoadFilePendingDatabase,
    SeedDatabaseFromFile,
    RestoreFileFromDatabase,
    UseMatch,
    Mismatch,
    CreateNew
}

public readonly record struct DeviceCaReconcileDecision(DeviceCaReconcileKind Kind, DeviceCaKeyMaterial? Material);

public static class DeviceCaReconcile
{
    public static DeviceCaReconcileDecision Decide(DeviceCaKeyMaterial? file, DeviceCaRead database)
    {
        if (database.Status == DeviceCaReadStatus.Found && database.Material is null)
        {
            throw new ArgumentException("A found device CA read requires key material.", nameof(database));
        }

        var stored = database.Status == DeviceCaReadStatus.Found ? database.Material : null;
        if (database.Status == DeviceCaReadStatus.Unavailable)
        {
            return file is null
                ? new DeviceCaReconcileDecision(DeviceCaReconcileKind.Wait, null)
                : new DeviceCaReconcileDecision(DeviceCaReconcileKind.LoadFilePendingDatabase, file);
        }

        if (file is null && database.Status == DeviceCaReadStatus.Empty)
        {
            return new DeviceCaReconcileDecision(DeviceCaReconcileKind.CreateNew, null);
        }

        if (file is not null && database.Status == DeviceCaReadStatus.Empty)
        {
            return new DeviceCaReconcileDecision(DeviceCaReconcileKind.SeedDatabaseFromFile, file);
        }

        if (file is null && stored is not null)
        {
            return new DeviceCaReconcileDecision(DeviceCaReconcileKind.RestoreFileFromDatabase, stored);
        }

        if (file is not null && stored is not null && Same(file, stored))
        {
            return new DeviceCaReconcileDecision(DeviceCaReconcileKind.UseMatch, file);
        }

        return new DeviceCaReconcileDecision(DeviceCaReconcileKind.Mismatch, null);
    }

    public static bool Same(DeviceCaKeyMaterial left, DeviceCaKeyMaterial right) =>
        string.Equals(left.Algorithm, right.Algorithm, StringComparison.Ordinal) &&
        string.Equals(left.PublicKey, right.PublicKey, StringComparison.Ordinal) &&
        string.Equals(left.PrivateKey, right.PrivateKey, StringComparison.Ordinal);

    public static string Fingerprint(string publicKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(publicKey));
        return Convert.ToHexString(hash)[..12].ToLowerInvariant();
    }
}
