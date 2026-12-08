using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Core.Tests;

public class DeviceCaReconcileTests
{
    private static DeviceCaKeyMaterial Key(string publicKey, string privateKey) =>
        new(DeviceIdentityAlgorithms.Mldsa87, publicKey, privateKey);

    [Fact]
    public void Missing_file_and_unavailable_database_waits()
    {
        var decision = DeviceCaReconcile.Decide(null, DeviceCaRead.Unavailable);

        Assert.Equal(DeviceCaReconcileKind.Wait, decision.Kind);
        Assert.Null(decision.Material);
    }

    [Fact]
    public void File_without_a_database_stays_on_the_file()
    {
        var file = Key("YQ==", "Yg==");

        var decision = DeviceCaReconcile.Decide(file, DeviceCaRead.Unavailable);

        Assert.Equal(DeviceCaReconcileKind.LoadFilePendingDatabase, decision.Kind);
        Assert.Same(file, decision.Material);
    }

    [Fact]
    public void Empty_database_is_seeded_from_the_file()
    {
        var file = Key("YQ==", "Yg==");

        var decision = DeviceCaReconcile.Decide(file, DeviceCaRead.Empty);

        Assert.Equal(DeviceCaReconcileKind.SeedDatabaseFromFile, decision.Kind);
        Assert.Same(file, decision.Material);
    }

    [Fact]
    public void Database_row_restores_a_missing_file()
    {
        var stored = Key("YQ==", "Yg==");

        var decision = DeviceCaReconcile.Decide(null, DeviceCaRead.Found(stored));

        Assert.Equal(DeviceCaReconcileKind.RestoreFileFromDatabase, decision.Kind);
        Assert.Same(stored, decision.Material);
    }

    [Fact]
    public void Neither_copy_creates_one_key()
    {
        var decision = DeviceCaReconcile.Decide(null, DeviceCaRead.Empty);

        Assert.Equal(DeviceCaReconcileKind.CreateNew, decision.Kind);
    }

    [Fact]
    public void Matching_copies_are_used()
    {
        var file = Key("YQ==", "Yg==");
        var stored = Key("YQ==", "Yg==");

        var decision = DeviceCaReconcile.Decide(file, DeviceCaRead.Found(stored));

        Assert.Equal(DeviceCaReconcileKind.UseMatch, decision.Kind);
    }

    [Fact]
    public void Different_public_keys_do_not_pick_a_winner()
    {
        var file = Key("YQ==", "Yg==");
        var stored = Key("Yw==", "ZA==");

        var decision = DeviceCaReconcile.Decide(file, DeviceCaRead.Found(stored));

        Assert.Equal(DeviceCaReconcileKind.Mismatch, decision.Kind);
        Assert.Null(decision.Material);
    }

    [Fact]
    public void Different_private_keys_do_not_pick_a_winner()
    {
        var file = Key("YQ==", "Yg==");
        var stored = Key("YQ==", "ZA==");

        var decision = DeviceCaReconcile.Decide(file, DeviceCaRead.Found(stored));

        Assert.Equal(DeviceCaReconcileKind.Mismatch, decision.Kind);
    }

    [Fact]
    public void Fingerprint_is_a_stable_public_key_prefix()
    {
        var first = DeviceCaReconcile.Fingerprint("YQ==");
        var second = DeviceCaReconcile.Fingerprint("YQ==");

        Assert.Equal(first, second);
        Assert.Equal(12, first.Length);
        Assert.NotEqual(first, DeviceCaReconcile.Fingerprint("Yg=="));
    }
}
