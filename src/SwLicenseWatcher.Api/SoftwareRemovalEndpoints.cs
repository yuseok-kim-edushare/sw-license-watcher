using System.Text;
using System.Text.Json;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal static class SoftwareRemovalEndpoints
{
    internal static IEndpointRouteBuilder MapSoftwareRemovalEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/inventory/devices/{deviceCode}/software-removals", async (
            string deviceCode,
            SoftwareRemovalCreateRequest request,
            ISoftwareRemovalStore store,
            SoftwareRemovalEventHub hub,
            CancellationToken cancellationToken) =>
        {
            if (!UninstallQueryApi.TryValidateDeviceCode(deviceCode, out var normalizedDeviceCode, out var deviceError))
            {
                return Results.BadRequest(deviceError);
            }

            if (!TryValidateCreate(request, out var createError))
            {
                return Results.BadRequest(createError);
            }

            var created = await store.CreateAsync(normalizedDeviceCode, request, cancellationToken);
            return created.Outcome switch
            {
                SoftwareRemovalCreateOutcome.DeviceMissing => Results.NotFound("The device is not registered."),
                SoftwareRemovalCreateOutcome.SoftwareMissing => Results.NotFound("The installed software cannot be removed."),
                SoftwareRemovalCreateOutcome.Conflict => Results.Conflict("A software removal is already in progress for this PC."),
                _ => Created(normalizedDeviceCode, created.Enqueued!, hub)
            };
        });

        endpoints.MapPost("/api/inventory/devices/{deviceCode}/software-removals/{id:long}/cancel", async (
            string deviceCode,
            long id,
            ISoftwareRemovalStore store,
            CancellationToken cancellationToken) =>
        {
            if (!UninstallQueryApi.TryValidateDeviceCode(deviceCode, out var normalizedDeviceCode, out var deviceError))
            {
                return Results.BadRequest(deviceError);
            }

            return await store.CancelAsync(id, normalizedDeviceCode, cancellationToken)
                ? Results.NoContent()
                : Results.Conflict("The software removal is not pending.");
        });

        endpoints.MapPost("/api/agents/software-removals/{id:long}/consume", async (
            long id,
            SoftwareRemovalConsumeRequest request,
            ISoftwareRemovalStore store,
            DeviceEnrollmentService enrollment,
            CancellationToken cancellationToken) =>
        {
            if (!UninstallQueryApi.TryValidateDeviceCode(request.DeviceCode, out var deviceCode, out var deviceError))
            {
                return Results.BadRequest(deviceError);
            }

            var proofError = await enrollment.AuthorizeEnrolledAgentAsync(
                deviceCode, request.DeviceId, request.DeviceProof, cancellationToken);
            if (proofError is not null)
            {
                return Results.BadRequest(proofError);
            }

            return await store.ConsumeAsync(id, deviceCode, cancellationToken)
                ? Results.NoContent()
                : Results.Conflict("The software removal is not valid.");
        });

        endpoints.MapPost("/api/agents/software-removals/{id:long}/result", async (
            long id,
            SoftwareRemovalResultRequest request,
            ISoftwareRemovalStore store,
            DeviceEnrollmentService enrollment,
            CancellationToken cancellationToken) =>
        {
            if (!UninstallQueryApi.TryValidateDeviceCode(request.DeviceCode, out var deviceCode, out var deviceError))
            {
                return Results.BadRequest(deviceError);
            }

            if (!SoftwareRemovalGrant.IsTerminalResult(request.Status))
            {
                return Results.BadRequest("The software removal result is not valid.");
            }

            var proofError = await enrollment.AuthorizeEnrolledAgentAsync(
                deviceCode, request.DeviceId, request.DeviceProof, cancellationToken);
            if (proofError is not null)
            {
                return Results.BadRequest(proofError);
            }

            return await store.CompleteAsync(id, deviceCode, request.Status, request.Message, cancellationToken)
                ? Results.NoContent()
                : Results.Conflict("The software removal is not valid.");
        });

        return endpoints;
    }

    private static IResult Created(string deviceCode, EnqueuedSoftwareRemoval enqueued, SoftwareRemovalEventHub hub)
    {
        hub.Publish(enqueued.DeviceAliases, enqueued.Command);
        return Results.Created(
            $"/api/inventory/devices/{Uri.EscapeDataString(deviceCode)}/software-removals/{enqueued.Command.Id}",
            new SoftwareRemovalCreatedResponse(
                enqueued.Command.Id,
                deviceCode,
                SoftwareRemovalGrant.Pending,
                enqueued.ExpiresAtUtc));
    }

    private static bool TryValidateCreate(SoftwareRemovalCreateRequest? request, out string error)
    {
        if (request is null ||
            string.IsNullOrWhiteSpace(request.ProductKey) ||
            request.ProductKey.Trim().Length > SoftwareRemovalGrant.MaxProductKeyLength ||
            !SoftwareRemovalViews.IsKnown(request.RegistryView?.Trim()) ||
            string.IsNullOrWhiteSpace(request.DiscoveryScope) ||
            request.DiscoveryScope.Trim().Length > 256 ||
            string.IsNullOrWhiteSpace(request.Name) ||
            request.Name.Trim().Length > 256)
        {
            error = "The software removal request is not valid.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    internal static Task WriteAsync(HttpContext http, AgentSoftwareRemovalCommand command, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(command, InventoryJsonSerializerContext.Default.AgentSoftwareRemovalCommand);
        var payload = $"event: software-removal\ndata: {json}\n\n";
        return http.Response.WriteAsync(payload, Encoding.UTF8, cancellationToken);
    }
}
