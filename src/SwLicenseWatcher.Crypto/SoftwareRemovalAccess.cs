using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Crypto;

public static class SoftwareRemovalAccess
{
    public static SignedSoftwareRemovalPayload Sign(
        byte[] privateKey,
        AgentSoftwareRemovalCommand command,
        DateTimeOffset now)
    {
        if (command.Id <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(command), "The removal id must be positive.");
        }

        if (!TryNormalize(command, out var productKey, out var registryView, out var scope, out var name, out var publisher, out var version, out var mode, out var error))
        {
            throw new ArgumentException(error, nameof(command));
        }

        var issuedAtUnix = now.ToUnixTimeSeconds();
        var signature = MldsaDeviceCrypto.Sign(
            privateKey,
            SoftwareRemovalProofs.CanonicalBytes(
                command.Id, productKey, registryView, scope, name, publisher, version, mode, issuedAtUnix));
        return new SignedSoftwareRemovalPayload(
            command.Id,
            productKey,
            registryView,
            scope,
            name,
            publisher,
            version,
            mode,
            issuedAtUnix,
            DeviceIdentityAlgorithms.Mldsa87,
            MldsaDeviceCrypto.ToBase64(signature));
    }

    public static bool TryAccept(
        SignedSoftwareRemovalPayload? payload,
        byte[] publicKey,
        DateTimeOffset now,
        out AgentSoftwareRemovalCommand? command)
    {
        command = null;
        if (payload is null ||
            payload.Id <= 0 ||
            !string.Equals(payload.Alg, DeviceIdentityAlgorithms.Mldsa87, StringComparison.Ordinal) ||
            !MldsaDeviceCrypto.TryFromBase64(payload.Signature, out var signature))
        {
            return false;
        }

        var candidate = new AgentSoftwareRemovalCommand(
            payload.Id,
            payload.ProductKey,
            payload.RegistryView,
            payload.DiscoveryScope,
            payload.Name,
            payload.Version,
            payload.Publisher,
            payload.RemovalMode);
        if (!TryNormalize(candidate, out var productKey, out var registryView, out var scope, out var name, out var publisher, out var version, out var mode, out _))
        {
            return false;
        }

        DateTimeOffset issuedAt;
        try
        {
            issuedAt = DateTimeOffset.FromUnixTimeSeconds(payload.IssuedAtUnix);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        if (issuedAt > now + UserToastProofs.ClockSkew ||
            now - issuedAt > UserToastProofs.MaxAge)
        {
            return false;
        }

        if (!MldsaDeviceCrypto.Verify(
                publicKey,
                SoftwareRemovalProofs.CanonicalBytes(
                    payload.Id, productKey, registryView, scope, name, publisher, version, mode, payload.IssuedAtUnix),
                signature))
        {
            return false;
        }

        command = new AgentSoftwareRemovalCommand(
            payload.Id,
            productKey,
            registryView,
            scope,
            name,
            string.IsNullOrEmpty(version) ? null : version,
            string.IsNullOrEmpty(publisher) ? null : publisher,
            mode);
        return true;
    }

    private static bool TryNormalize(
        AgentSoftwareRemovalCommand command,
        out string productKey,
        out string registryView,
        out string scope,
        out string name,
        out string publisher,
        out string version,
        out string mode,
        out string error)
    {
        productKey = command.ProductKey?.Trim() ?? "";
        registryView = command.RegistryView?.Trim() ?? "";
        scope = command.DiscoveryScope?.Trim() ?? "";
        name = command.Name?.Trim() ?? "";
        publisher = command.Publisher?.Trim() ?? "";
        version = command.Version?.Trim() ?? "";
        mode = command.RemovalMode?.Trim() ?? "";
        if (productKey.Length is 0 or > SoftwareRemovalGrant.MaxProductKeyLength ||
            productKey.IndexOfAny(['\\', '/', '\r', '\n', '|']) >= 0 ||
            !SoftwareRemovalViews.IsKnown(registryView) ||
            scope.Length is 0 or > 256 ||
            scope.IndexOfAny(['\r', '\n', '|']) >= 0 ||
            name.Length is 0 or > 256 ||
            name.IndexOfAny(['\r', '\n', '|']) >= 0 ||
            publisher.Length > 256 ||
            publisher.IndexOfAny(['\r', '\n', '|']) >= 0 ||
            version.Length > 64 ||
            version.IndexOfAny(['\r', '\n', '|']) >= 0 ||
            !SoftwareRemovalModes.CanRequest(mode))
        {
            error = "The software removal identity is not valid.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
