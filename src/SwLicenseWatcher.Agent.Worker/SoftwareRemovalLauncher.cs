using System.Text.Json;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Agent.Worker;

public enum SoftwareRemovalLaunchKind
{
    Started,
    NoSession,
    NotStarted,
    Rejected
}

public sealed class SoftwareRemovalLaunchAttempt : IDisposable
{
    private readonly string? _payloadPath;

    public SoftwareRemovalLaunchAttempt(
        SoftwareRemovalLaunchKind kind,
        SoftwareRemovalWait? wait,
        string? payloadPath)
    {
        Kind = kind;
        Wait = wait;
        _payloadPath = payloadPath;
    }

    public SoftwareRemovalLaunchKind Kind { get; }

    public SoftwareRemovalWait? Wait { get; }

    public void Dispose()
    {
        Wait?.Dispose();
        if (string.IsNullOrWhiteSpace(_payloadPath) || !File.Exists(_payloadPath))
        {
            return;
        }

        try
        {
            File.Delete(_payloadPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

public sealed class SoftwareRemovalLauncher(
    ISoftwareRemovalProcessStarter processStarter,
    IOptions<LocalStateStoreOptions> localState,
    AgentDeviceIdentityStore identityStore,
    ILogger<SoftwareRemovalLauncher> logger)
{
    public const string HelperFileName = "SwLicenseWatcher.Agent.SoftwareRemoval.exe";

    public Task<SoftwareRemovalLaunchAttempt> TryStartAsync(
        AgentSoftwareRemovalCommand command,
        CancellationToken cancellationToken) =>
        TryStartAsync(command, AppContext.BaseDirectory, cancellationToken);

    public async Task<SoftwareRemovalLaunchAttempt> TryStartAsync(
        AgentSoftwareRemovalCommand command,
        string helperDirectory,
        CancellationToken cancellationToken)
    {
        var helper = ResolveHelperPath(helperDirectory);
        if (helper is null)
        {
            logger.LogWarning("Software removal helper {Helper} was not found beside the Worker.", HelperFileName);
            return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.NotStarted, null, null);
        }

        var stored = identityStore.Ensure();
        if (!MldsaDeviceCrypto.TryFromBase64(stored.PrivateKey, out var privateKey))
        {
            logger.LogWarning("Device identity is not ready to sign software removal {Id}.", command.Id);
            return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.Rejected, null, null);
        }

        SignedSoftwareRemovalPayload envelope;
        try
        {
            envelope = SoftwareRemovalAccess.Sign(privateKey, command, DateTimeOffset.UtcNow);
        }
        catch (ArgumentException ex)
        {
            logger.LogWarning(ex, "Unable to sign software removal {Id}.", command.Id);
            return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.Rejected, null, null);
        }

        var directory = Path.Combine(
            Path.GetDirectoryName(localState.Value.QueueDirectory) ?? UserToastProofs.DefaultDirectory,
            "removals");
        Directory.CreateDirectory(directory);
        var payloadPath = Path.Combine(directory, $"{command.Id}.json");
        try
        {
            var json = JsonSerializer.Serialize(envelope, InventoryJsonSerializerContext.Default.SignedSoftwareRemovalPayload);
            await File.WriteAllTextAsync(payloadPath, json, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Unable to write software removal payload for {Id}.", command.Id);
            return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.NotStarted, null, payloadPath);
        }

        uint sessionId = 0;
        if (!processStarter.RunsInCurrentSession)
        {
            var session = SoftwareRemovalLaunch.SelectSession(
                command.DiscoveryScope,
                processStarter.ConsoleSessionId(),
                processStarter.ListActiveSessions());
            if (session is null)
            {
                logger.LogInformation("Software removal {Id} is waiting for a logged-on session.", command.Id);
                return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.NoSession, null, payloadPath);
            }

            sessionId = session.Value;
        }

        try
        {
            if (!processStarter.TryStart(sessionId, helper, payloadPath, out var wait) || wait is null)
            {
                logger.LogWarning("Software removal helper could not be started for {Id}.", command.Id);
                return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.NotStarted, null, payloadPath);
            }

            return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.Started, wait, payloadPath);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Software removal helper could not be started for {Id}.", command.Id);
            return new SoftwareRemovalLaunchAttempt(SoftwareRemovalLaunchKind.NotStarted, null, payloadPath);
        }
    }

    public static string? ResolveHelperPath(string? baseDirectory = null)
    {
        var root = baseDirectory ?? AppContext.BaseDirectory;
        var nested = Path.Combine(root, "removal", HelperFileName);
        if (File.Exists(nested))
        {
            return nested;
        }

        var sibling = Path.Combine(root, HelperFileName);
        return File.Exists(sibling) ? sibling : null;
    }
}
