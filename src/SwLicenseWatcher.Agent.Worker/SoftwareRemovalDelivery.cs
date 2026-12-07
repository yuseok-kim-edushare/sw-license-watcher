using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Agent.Worker;

public sealed class SoftwareRemovalDelivery(
    AgentApiClient api,
    AgentAssignmentStore assignmentStore,
    IOptions<WorkerAgentOptions> options,
    SoftwareRemovalLauncher launcher,
    ILogger<SoftwareRemovalDelivery> logger)
{
    private readonly ConcurrentDictionary<long, byte> _seen = new();

    public void Queue(AgentPublishOutcome outcome, CancellationToken cancellationToken)
    {
        if (outcome.Result != AgentPublishResult.Succeeded || outcome.SoftwareRemovalCommand is null)
        {
            return;
        }

        Queue(outcome.SoftwareRemovalCommand, cancellationToken);
    }

    public void Queue(AgentSoftwareRemovalCommand command, CancellationToken cancellationToken)
    {
        if (!_seen.TryAdd(command.Id, 0))
        {
            return;
        }

        _ = DeliverAsync(command, cancellationToken);
    }

    public static bool TryMapExit(int? exitCode, bool timedOut, out string status, out string? message)
    {
        if (timedOut || exitCode == SoftwareRemovalGrant.ExitTimedOut)
        {
            status = SoftwareRemovalGrant.Failed;
            message = "timed out";
            return true;
        }

        if (exitCode is 0 or 3010)
        {
            status = SoftwareRemovalGrant.Succeeded;
            message = null;
            return true;
        }

        if (exitCode == SoftwareRemovalLaunch.ErrorCancelled)
        {
            status = SoftwareRemovalGrant.Cancelled;
            message = "consent cancelled";
            return true;
        }

        if (exitCode == SoftwareRemovalGrant.ExitHandleUnavailable)
        {
            status = SoftwareRemovalGrant.Failed;
            message = "launched, exit unknown";
            return true;
        }

        status = SoftwareRemovalGrant.Failed;
        message = exitCode is null ? "exit unknown" : $"exit {exitCode.Value}";
        return true;
    }

    internal async Task DeliverAsync(AgentSoftwareRemovalCommand command, CancellationToken cancellationToken)
    {
        var started = false;
        try
        {
            var match = MatchLocalInstall(command);
            if (match is null)
            {
                _seen.TryRemove(command.Id, out _);
                return;
            }

            if (match == false)
            {
                await ReportAsync(command, SoftwareRemovalGrant.Failed, "installed software no longer matches", cancellationToken);
                return;
            }

            using var attempt = await launcher.TryStartAsync(command, cancellationToken);
            if (attempt.Kind is SoftwareRemovalLaunchKind.NoSession or SoftwareRemovalLaunchKind.NotStarted)
            {
                _seen.TryRemove(command.Id, out _);
                return;
            }

            if (attempt.Kind == SoftwareRemovalLaunchKind.Rejected || attempt.Wait is null)
            {
                await ReportAsync(command, SoftwareRemovalGrant.Failed, "could not start", cancellationToken);
                return;
            }

            started = true;
            var code = assignmentStore.ResolveDeviceCode(options.Value.DeviceCode);
            if (!await api.ConsumeSoftwareRemovalAsync(command.Id, code, cancellationToken))
            {
                logger.LogWarning("Software removal {Id} started but consume failed.", command.Id);
            }

            var result = await attempt.Wait.WaitAsync(SoftwareRemovalGrant.LaunchWait, cancellationToken);
            TryMapExit(result.ExitCode, result.TimedOut, out var status, out var message);
            await ReportAsync(command, status, message, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (!started)
            {
                _seen.TryRemove(command.Id, out _);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Software removal {Id} failed before a result was reported.", command.Id);
            if (!started)
            {
                _seen.TryRemove(command.Id, out _);
            }
        }
    }

    private async Task ReportAsync(
        AgentSoftwareRemovalCommand command,
        string status,
        string? message,
        CancellationToken cancellationToken)
    {
        var code = assignmentStore.ResolveDeviceCode(options.Value.DeviceCode);
        if (!await api.CompleteSoftwareRemovalAsync(command.Id, code, status, message, cancellationToken))
        {
            logger.LogWarning("Software removal {Id} result {Status} was not accepted.", command.Id, status);
        }
    }

    private static bool? MatchLocalInstall(AgentSoftwareRemovalCommand command)
    {
        if (!InstalledSoftwareUninstallLookup.TryRead(
                command.ProductKey,
                command.RegistryView,
                command.DiscoveryScope,
                out var target) ||
            target is null)
        {
            return null;
        }

        return SoftwareRemovalIdentity.Matches(command, target);
    }
}
