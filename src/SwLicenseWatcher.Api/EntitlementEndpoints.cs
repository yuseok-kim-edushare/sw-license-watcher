using System.Globalization;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal static class EntitlementEndpoints
{
    internal static IEndpointRouteBuilder MapEntitlementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/entitlements", async (
            ISoftwareEntitlementStore store,
            int? skip,
            int? take,
            string? search,
            string? format,
            string? sort,
            string? dir,
            CancellationToken cancellationToken) =>
        {
            if (!QueryList.TryValidateSearch(search, out var searchError))
            {
                return Results.BadRequest(searchError);
            }

            if (!QueryList.TryNormalizeSort(sort, dir, AdminListSort.Entitlements, out var sortColumn, out var sortDescending, out var sortError))
            {
                return Results.BadRequest(sortError);
            }

            var csv = QueryList.WantsCsv(format);
            var (normalizedSkip, normalizedTake) = QueryList.NormalizePaging(skip, take, csv);
            var (totalCount, items) = await store.ListAsync(
                normalizedSkip, normalizedTake, search, cancellationToken, sortColumn, sortDescending);
            if (csv)
            {
                return InventoryCsv.File(
                    "entitlements.csv",
                    ["Id", "Name", "Quantity", "CompanyCount", "InstalledCount", "Gap", "Patterns", "UpdatedAtUtc"],
                    items.Select(EntitlementCsvRow));
            }

            return Results.Ok(new EntitlementListResponse(normalizedSkip, normalizedTake, totalCount, items));
        });
        endpoints.MapGet("/api/entitlements/{id:long}", async (
            long id,
            ISoftwareEntitlementStore store,
            CancellationToken cancellationToken) =>
        {
            var entitlement = await store.GetAsync(id, cancellationToken);
            return entitlement is null ? Results.NotFound() : Results.Ok(entitlement);
        });
        endpoints.MapPost("/api/entitlements/preview", async (
            SoftwareEntitlementPreviewRequest request,
            ISoftwareEntitlementStore store,
            CancellationToken cancellationToken) =>
        {
            if (request is null)
            {
                return Results.BadRequest("The entitlement payload is required.");
            }

            if (request.ReplacingEntitlementId is < 1)
            {
                return Results.BadRequest("replacingEntitlementId must be a positive entitlement id.");
            }

            if (!SoftwareEntitlementValidator.TryValidate(new SoftwareEntitlementWriteRequest(request.Name, request.Quantity, request.Patterns), out var validationError))
            {
                return Results.BadRequest(validationError);
            }

            return Results.Ok(await store.PreviewAsync(request, cancellationToken));
        });
        endpoints.MapPost("/api/entitlements", async (
            SoftwareEntitlementWriteRequest request,
            ISoftwareEntitlementStore store,
            CancellationToken cancellationToken) =>
        {
            if (!SoftwareEntitlementValidator.TryValidate(request, out var validationError))
            {
                return Results.BadRequest(validationError);
            }

            var created = await store.CreateAsync(request, cancellationToken);
            return Results.Created($"/api/entitlements/{created.Id}", created);
        });
        endpoints.MapPut("/api/entitlements/{id:long}", async (
            long id,
            SoftwareEntitlementWriteRequest request,
            ISoftwareEntitlementStore store,
            CancellationToken cancellationToken) =>
        {
            if (!SoftwareEntitlementValidator.TryValidate(request, out var validationError))
            {
                return Results.BadRequest(validationError);
            }

            var updated = await store.UpdateAsync(id, request, cancellationToken);
            return updated is null ? Results.NotFound() : Results.Ok(updated);
        });
        endpoints.MapDelete("/api/entitlements/{id:long}", async (
            long id,
            ISoftwareEntitlementStore store,
            CancellationToken cancellationToken) =>
            await store.DeleteAsync(id, cancellationToken) ? Results.NoContent() : Results.NotFound());
        return endpoints;
    }

    private static string?[] EntitlementCsvRow(SoftwareEntitlementEntry entry) =>
    [
        entry.Id.ToString(CultureInfo.InvariantCulture),
        entry.Name,
        entry.Quantity.ToString(CultureInfo.InvariantCulture),
        entry.CompanyCount.ToString(CultureInfo.InvariantCulture),
        entry.InstalledCount.ToString(CultureInfo.InvariantCulture),
        entry.Gap.ToString(CultureInfo.InvariantCulture),
        string.Join("; ", entry.Patterns.Select(FormatPattern)),
        InventoryCsv.Format(entry.UpdatedAtUtc)
    ];

    private static string FormatPattern(SoftwareEntitlementPattern pattern)
    {
        var parts = new List<string> { pattern.ProductName };
        if (!string.IsNullOrWhiteSpace(pattern.Publisher))
        {
            parts.Add(pattern.Publisher);
        }

        if (!string.IsNullOrWhiteSpace(pattern.VersionPattern))
        {
            parts.Add(pattern.VersionPattern);
        }

        return string.Join(" | ", parts);
    }
}
