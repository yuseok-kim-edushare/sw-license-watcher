namespace SwLicenseWatcher.Core;

public sealed record SoftwareEntitlementPattern(
    string ProductName,
    string? Publisher = null,
    string? VersionPattern = null);

public sealed record SoftwareEntitlementEntry(
    long Id,
    string Name,
    int Quantity,
    IReadOnlyList<SoftwareEntitlementPattern> Patterns,
    int CompanyCount,
    int InstalledCount,
    int Gap,
    DateTimeOffset UpdatedAtUtc);

public sealed record SoftwareEntitlementWriteRequest(
    string? Name,
    int? Quantity,
    IReadOnlyList<SoftwareEntitlementPattern>? Patterns);

public sealed record SoftwareEntitlementPreviewRequest(
    string? Name,
    int? Quantity,
    IReadOnlyList<SoftwareEntitlementPattern>? Patterns,
    long? ReplacingEntitlementId = null);

public sealed record SoftwareEntitlementPreviewResponse(
    int CompanyCount,
    int InstalledCount,
    int Gap,
    int OverlappingDeviceCount,
    IReadOnlyList<string> OverlappingNames);

public sealed record EntitlementListResponse(
    int Skip,
    int Take,
    int TotalCount,
    IReadOnlyList<SoftwareEntitlementEntry> Items);

public readonly record struct SoftwareEntitlementInstall(
    long PcId,
    string Name,
    string? Version,
    string? Publisher,
    string Classification,
    string? LicenseSource);

public sealed record SoftwareEntitlementCoverage(int CompanyCount, int InstalledCount, HashSet<long> InstalledPcs);

public readonly record struct SoftwareEntitlementOverlap(int DeviceCount, IReadOnlyList<string> Names);

public static class SoftwareEntitlementMath
{
    public const int MaxListedOverlaps = 8;

    public static int Gap(int installedCount, int quantity) => installedCount - quantity;

    public static SoftwareEntitlementCoverage Cover(
        IReadOnlyList<SoftwareEntitlementPattern> patterns,
        IReadOnlyList<SoftwareEntitlementInstall> installs)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(installs);

        var installed = new HashSet<long>();
        var company = new HashSet<long>();
        if (patterns.Count == 0)
        {
            return new SoftwareEntitlementCoverage(0, 0, installed);
        }

        foreach (var install in installs)
        {
            if (!MatchesAny(install, patterns) ||
                string.Equals(install.Classification, SoftwarePolicyClassificationNames.Black, StringComparison.Ordinal) ||
                string.Equals(install.LicenseSource, LicenseSourceNames.Byo, StringComparison.Ordinal))
            {
                continue;
            }

            installed.Add(install.PcId);
            if (string.Equals(install.LicenseSource, LicenseSourceNames.Company, StringComparison.Ordinal))
            {
                company.Add(install.PcId);
            }
        }

        return new SoftwareEntitlementCoverage(company.Count, installed.Count, installed);
    }

    public static SoftwareEntitlementOverlap Overlap(
        IReadOnlySet<long> installedPcs,
        IReadOnlyList<(string Name, IReadOnlySet<long> Pcs)> others)
    {
        ArgumentNullException.ThrowIfNull(installedPcs);
        ArgumentNullException.ThrowIfNull(others);

        var devices = new HashSet<long>();
        var names = new List<string>();
        foreach (var other in others)
        {
            var hit = false;
            foreach (var pcId in installedPcs)
            {
                if (!other.Pcs.Contains(pcId))
                {
                    continue;
                }

                devices.Add(pcId);
                hit = true;
            }

            if (hit && names.Count < MaxListedOverlaps)
            {
                names.Add(other.Name);
            }
        }

        return new SoftwareEntitlementOverlap(devices.Count, names);
    }

    private static bool MatchesAny(SoftwareEntitlementInstall install, IReadOnlyList<SoftwareEntitlementPattern> patterns)
    {
        var software = new InstalledSoftwareEntry(
            install.Name,
            install.Version,
            install.Publisher,
            null,
            "entitlement",
            "entitlement",
            install.Classification);
        foreach (var pattern in patterns)
        {
            var policy = new SoftwarePolicyEntry(
                0,
                pattern.ProductName,
                pattern.Publisher,
                pattern.VersionPattern,
                SoftwarePolicyClassification.Whitelist,
                null,
                true,
                default);
            if (SoftwarePolicyMatcher.Applies(software, policy))
            {
                return true;
            }
        }

        return false;
    }
}

public static class SoftwareEntitlementValidator
{
    public const int MaxPatterns = 20;

    public const int MaxQuantity = 1_000_000;

    public static bool TryValidate(SoftwareEntitlementWriteRequest? request, out string error)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            error = "The entitlement name is required.";
            return false;
        }

        if (request.Name.Trim().Length > 256)
        {
            error = "The entitlement name exceeds the persisted field limit.";
            return false;
        }

        if (request.Quantity is null or < 0 or > MaxQuantity)
        {
            error = $"The entitlement quantity must be between 0 and {MaxQuantity}.";
            return false;
        }

        if (request.Patterns is null || request.Patterns.Count is < 1 or > MaxPatterns)
        {
            error = $"An entitlement needs between 1 and {MaxPatterns} name patterns.";
            return false;
        }

        foreach (var pattern in request.Patterns)
        {
            if (pattern is null || string.IsNullOrWhiteSpace(pattern.ProductName))
            {
                error = "Each entitlement pattern needs a product name.";
                return false;
            }

            if (pattern.ProductName.Length > 256 ||
                (pattern.Publisher?.Length ?? 0) > 256 ||
                (pattern.VersionPattern?.Length ?? 0) > 64)
            {
                error = "An entitlement pattern exceeds persisted field limits.";
                return false;
            }

            if (!SoftwarePolicyMatcher.TryValidatePattern(pattern.ProductName, out error) ||
                !SoftwarePolicyMatcher.TryValidatePattern(pattern.Publisher, out error) ||
                !SoftwarePolicyMatcher.TryValidateVersionPattern(pattern.VersionPattern, out error))
            {
                return false;
            }
        }

        error = string.Empty;
        return true;
    }
}
