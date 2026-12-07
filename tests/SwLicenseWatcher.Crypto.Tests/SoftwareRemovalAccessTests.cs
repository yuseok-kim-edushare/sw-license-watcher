using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Crypto.Tests;

public class SoftwareRemovalAccessTests
{
    [Fact]
    public void Sign_then_accept_a_fresh_payload()
    {
        var (publicKey, privateKey) = MldsaDeviceCrypto.GenerateKeyPair();
        var now = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        var command = Sample();
        var signed = SoftwareRemovalAccess.Sign(privateKey, command, now);

        Assert.Equal(DeviceIdentityAlgorithms.Mldsa87, signed.Alg);
        Assert.True(SoftwareRemovalAccess.TryAccept(signed, publicKey, now, out var accepted));
        Assert.Equal(command.Id, accepted!.Id);
        Assert.Equal(command.ProductKey, accepted.ProductKey);
        Assert.Equal(command.Name, accepted.Name);
    }

    [Fact]
    public void TryAccept_rejects_another_key_and_an_expired_payload()
    {
        var (publicKey, _) = MldsaDeviceCrypto.GenerateKeyPair();
        var (_, otherPrivate) = MldsaDeviceCrypto.GenerateKeyPair();
        var issued = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        var signed = SoftwareRemovalAccess.Sign(otherPrivate, Sample(), issued);

        Assert.False(SoftwareRemovalAccess.TryAccept(signed, publicKey, issued, out _));

        var (matchingPublic, matchingPrivate) = MldsaDeviceCrypto.GenerateKeyPair();
        var fresh = SoftwareRemovalAccess.Sign(matchingPrivate, Sample(), issued);
        Assert.False(SoftwareRemovalAccess.TryAccept(fresh, matchingPublic, issued + TimeSpan.FromMinutes(3), out _));
        Assert.True(SoftwareRemovalAccess.TryAccept(fresh, matchingPublic, issued + TimeSpan.FromSeconds(20), out _));
    }

    private static AgentSoftwareRemovalCommand Sample() =>
        new(8, "{11111111-2222-3333-4444-555555555555}", "64", "Machine", "Widget", "1.0", "Acme", SoftwareRemovalModes.Visible);
}
