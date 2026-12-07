using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Agent.Worker;

public sealed class AgentEventStreamClient(
    HttpClient httpClient,
    IOptions<WorkerAgentOptions> options,
    AgentAssignmentStore assignmentStore,
    AgentDeviceIdentityStore identityStore,
    ILogger<AgentEventStreamClient> logger)
{
    public async Task ListenAsync(
        Func<AgentUserMessageCommand, CancellationToken, Task> onMessage,
        Func<AgentSoftwareRemovalCommand, CancellationToken, Task> onRemoval,
        CancellationToken cancellationToken)
    {
        var deviceCode = assignmentStore.ResolveDeviceCode(options.Value.DeviceCode);
        var stored = identityStore.Ensure();
        if (!MldsaDeviceCrypto.TryFromBase64(stored.PrivateKey, out var privateKey))
        {
            logger.LogWarning("Device identity is not ready for the user-message event stream.");
            return;
        }

        var proof = MldsaDeviceCrypto.ToBase64(
            MldsaDeviceCrypto.Sign(privateKey, DeviceProofs.Payload(stored.DeviceId ?? "", deviceCode)));
        var path = $"{options.Value.EventsPath}?deviceCode={Uri.EscapeDataString(deviceCode)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.ApiToken);
        if (!string.IsNullOrWhiteSpace(stored.DeviceId))
        {
            request.Headers.TryAddWithoutValidation(DeviceProofHeaders.DeviceId, stored.DeviceId);
        }

        request.Headers.TryAddWithoutValidation(DeviceProofHeaders.DeviceProof, proof);
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var response = await httpClient.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await foreach (var sse in SseEventReader.ReadAsync(stream, cancellationToken))
        {
            if (SseEventReader.TryParseUserMessage(sse, out var command) && command is not null)
            {
                await onMessage(command, cancellationToken);
                continue;
            }

            if (SseEventReader.TryParseSoftwareRemoval(sse, out var removal) && removal is not null)
            {
                await onRemoval(removal, cancellationToken);
            }
        }

        logger.LogInformation("User-message event stream closed for {DeviceCode}.", deviceCode);
    }
}

public sealed class AgentEventStreamService(
    AgentEventStreamClient client,
    UserMessageDelivery delivery,
    SoftwareRemovalDelivery removals,
    IOptions<WorkerAgentOptions> options,
    ILogger<AgentEventStreamService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (options.Value.RunOnceForDiagnostics)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var reconnectAfter = TimeSpan.FromSeconds(5);
            try
            {
                await client.ListenAsync(
                    delivery.DeliverAsync,
                    (command, token) =>
                    {
                        removals.Queue(command, token);
                        return Task.CompletedTask;
                    },
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                reconnectAfter = ReconnectBase(ex);
                logger.LogWarning(ex, "User-message event stream failed; reconnecting.");
            }

            try
            {
                await Task.Delay(
                    JitterDelayCalculator.NextDelay(reconnectAfter, TimeSpan.FromSeconds(55)),
                    stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    internal static TimeSpan ReconnectBase(Exception exception) =>
        exception is HttpRequestException { StatusCode: HttpStatusCode.ServiceUnavailable }
            ? TimeSpan.FromMinutes(1)
            : TimeSpan.FromSeconds(5);
}
