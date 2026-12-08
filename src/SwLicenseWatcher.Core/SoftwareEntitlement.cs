namespace SwLicenseWatcher.Core;

public sealed record SoftwareEntitlementPattern(
    string ProductName,
    string? Publisher = null,
    string? VersionPattern = null);

public sealed record SoftwareEntitlementSeatWrite(
    string? Kind,
    string? HolderName,
    IReadOnlyList<string>? DeviceCodes);

public sealed record SoftwareEntitlementSeatPc(
    long PcId,
    string DeviceCode,
    string HostName,
    bool Current);

public sealed record SoftwareEntitlementSeat(
    long Id,
    string? HolderName,
    IReadOnlyList<SoftwareEntitlementSeatPc> Pcs);

public readonly record struct EntitlementSeatInput(string? HolderName, IReadOnlyList<long> PcIds);

public sealed record EntitlementAssignment(
    int UserSeatCount,
    int UserGap,
    int UserDeviceOverage,
    int DeviceSeatCount,
    int DeviceGap,
    int DeviceSeatOverage,
    int UnseatedCount,
    IReadOnlyList<string> DuplicateHolders);

public readonly record struct EntitlementTerms(
    int? UserQuantity,
    int? DevicesPerUser,
    int? DeviceQuantity,
    int? DevicesPerDevice)
{
    public bool HasUserTerm => UserQuantity is not null;

    public bool HasDeviceTerm => DeviceQuantity is not null;

    public static EntitlementTerms FromStored(
        int? userQuantity,
        int? devicesPerUser,
        int? deviceQuantity,
        int? devicesPerDevice,
        string? legacyGrant,
        int legacyQuantity,
        int legacyPcsPerLicense)
    {
        if (userQuantity is null && deviceQuantity is null)
        {
            if (string.Equals(legacyGrant, EntitlementGrantKinds.User, StringComparison.OrdinalIgnoreCase))
            {
                return new EntitlementTerms(legacyQuantity, legacyPcsPerLicense, null, null);
            }

            return new EntitlementTerms(null, null, legacyQuantity, legacyPcsPerLicense);
        }

        return new EntitlementTerms(userQuantity, devicesPerUser, deviceQuantity, devicesPerDevice);
    }

    public (int Quantity, int PcsPerLicense, string GrantKind) Legacy()
    {
        var grant = HasUserTerm && HasDeviceTerm
            ? EntitlementGrantKinds.Mixed
            : HasUserTerm ? EntitlementGrantKinds.User : EntitlementGrantKinds.Device;
        return ((UserQuantity ?? 0) + (DeviceQuantity ?? 0), DevicesPerUser ?? DevicesPerDevice ?? 1, grant);
    }
}

public sealed class EntitlementSeatException(string message) : Exception(message);

public static class EntitlementGrantKinds
{
    public const string Device = "device";

    public const string User = "user";

    public const string Mixed = "mixed";

    public static bool TryParseSeat(string? value, out string kind)
    {
        if (string.Equals(value?.Trim(), Device, StringComparison.OrdinalIgnoreCase))
        {
            kind = Device;
            return true;
        }

        if (string.Equals(value?.Trim(), User, StringComparison.OrdinalIgnoreCase))
        {
            kind = User;
            return true;
        }

        kind = "";
        return false;
    }
}

public sealed record SoftwareEntitlementEntry(
    long Id,
    string Name,
    int? UserQuantity,
    int? DevicesPerUser,
    int? DeviceQuantity,
    int? DevicesPerDevice,
    bool AllowMultipleVersions,
    IReadOnlyList<SoftwareEntitlementPattern> Patterns,
    IReadOnlyList<SoftwareEntitlementSeat> Seats,
    int CompanyCount,
    int InstalledCount,
    int UserSeatCount,
    int UserGap,
    int UserDeviceOverage,
    int DeviceSeatCount,
    int DeviceGap,
    int DeviceSeatOverage,
    int UnseatedCount,
    int VersionOverage,
    DateTimeOffset UpdatedAtUtc);

public sealed record SoftwareEntitlementWriteRequest(
    string? Name,
    int? UserQuantity,
    int? DevicesPerUser,
    int? DeviceQuantity,
    int? DevicesPerDevice,
    bool? AllowMultipleVersions,
    IReadOnlyList<SoftwareEntitlementPattern>? Patterns,
    IReadOnlyList<SoftwareEntitlementSeatWrite>? Seats);

public sealed record SoftwareEntitlementPreviewRequest(
    string? Name,
    int? UserQuantity,
    int? DevicesPerUser,
    int? DeviceQuantity,
    int? DevicesPerDevice,
    bool? AllowMultipleVersions,
    IReadOnlyList<SoftwareEntitlementPattern>? Patterns,
    IReadOnlyList<SoftwareEntitlementSeatWrite>? Seats,
    long? ReplacingEntitlementId = null);

public sealed record SoftwareEntitlementPreviewResponse(
    int CompanyCount,
    int InstalledCount,
    int UserSeatCount,
    int UserGap,
    int UserDeviceOverage,
    int DeviceSeatCount,
    int DeviceGap,
    int DeviceSeatOverage,
    int UnseatedCount,
    int VersionOverage,
    int OverlappingDeviceCount,
    IReadOnlyList<string> OverlappingNames,
    IReadOnlyList<string> DuplicateHolders);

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

public sealed record SoftwareEntitlementCoverage(
    int CompanyCount,
    int InstalledCount,
    int VersionOverage,
    HashSet<long> InstalledPcs);

public readonly record struct SoftwareEntitlementOverlap(int DeviceCount, IReadOnlyList<string> Names);

public static class SoftwareEntitlementMath
{
    public const int MaxListedOverlaps = 8;

    public static EntitlementAssignment Evaluate(
        IReadOnlySet<long> installedPcs,
        IReadOnlyList<EntitlementSeatInput> seats,
        EntitlementTerms terms)
    {
        ArgumentNullException.ThrowIfNull(installedPcs);
        ArgumentNullException.ThrowIfNull(seats);

        var seated = new HashSet<long>();
        var userSeats = 0;
        var deviceSeats = 0;
        var userDeviceOverage = 0;
        var deviceSeatOverage = 0;
        var holders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var seat in seats)
        {
            var distinct = new HashSet<long>(seat.PcIds);
            seated.UnionWith(distinct);
            if (string.IsNullOrWhiteSpace(seat.HolderName))
            {
                deviceSeats++;
                var cap = terms.DevicesPerDevice ?? 1;
                if (distinct.Count > cap)
                {
                    deviceSeatOverage += distinct.Count - cap;
                }
            }
            else
            {
                userSeats++;
                var cap = terms.DevicesPerUser ?? 1;
                if (distinct.Count > cap)
                {
                    userDeviceOverage += distinct.Count - cap;
                }

                var holder = seat.HolderName.Trim();
                holders[holder] = holders.GetValueOrDefault(holder) + 1;
            }
        }

        var unseated = 0;
        foreach (var pcId in installedPcs)
        {
            if (!seated.Contains(pcId))
            {
                unseated++;
            }
        }

        var duplicates = new List<string>();
        foreach (var holder in holders)
        {
            if (holder.Value > 1 && duplicates.Count < MaxListedOverlaps)
            {
                duplicates.Add(holder.Key);
            }
        }

        var userGap = terms.UserQuantity is int users ? userSeats - users : userSeats;
        var deviceGap = terms.DeviceQuantity is int devices ? deviceSeats - devices : deviceSeats;
        return new EntitlementAssignment(
            userSeats,
            userGap,
            userDeviceOverage,
            deviceSeats,
            deviceGap,
            deviceSeatOverage,
            unseated,
            duplicates);
    }

    public static SoftwareEntitlementCoverage Cover(
        IReadOnlyList<SoftwareEntitlementPattern> patterns,
        IReadOnlyList<SoftwareEntitlementInstall> installs,
        bool allowMultipleVersions)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        ArgumentNullException.ThrowIfNull(installs);

        var installed = new HashSet<long>();
        var company = new HashSet<long>();
        var versionsByPc = new Dictionary<long, HashSet<string>>();
        if (patterns.Count == 0)
        {
            return new SoftwareEntitlementCoverage(0, 0, 0, installed);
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
            if (!versionsByPc.TryGetValue(install.PcId, out var versions))
            {
                versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                versionsByPc[install.PcId] = versions;
            }

            versions.Add(string.IsNullOrWhiteSpace(install.Version) ? "" : install.Version.Trim());
            if (string.Equals(install.LicenseSource, LicenseSourceNames.Company, StringComparison.Ordinal))
            {
                company.Add(install.PcId);
            }
        }

        var versionOverage = 0;
        if (!allowMultipleVersions)
        {
            foreach (var versions in versionsByPc.Values)
            {
                if (versions.Count > 1)
                {
                    versionOverage += versions.Count - 1;
                }
            }
        }

        return new SoftwareEntitlementCoverage(company.Count, installed.Count, versionOverage, installed);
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

    public const int MaxPcsPerLicense = 10_000;

    public const int MaxSeats = 100;

    public const int MaxPcsPerSeat = 30;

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

        if (request.UserQuantity is null && request.DeviceQuantity is null)
        {
            error = "A purchase needs a user quantity, a device quantity, or both.";
            return false;
        }

        if (!TryTerm(request.UserQuantity, request.DevicesPerUser, "user", out error) ||
            !TryTerm(request.DeviceQuantity, request.DevicesPerDevice, "device", out error))
        {
            return false;
        }

        if (request.AllowMultipleVersions is null)
        {
            error = "Say whether one license may install multiple versions on the same PC.";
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

        var seats = request.Seats ?? [];
        if (seats.Count > MaxSeats)
        {
            error = $"An entitlement can list at most {MaxSeats} seats.";
            return false;
        }

        var seenCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var seat in seats)
        {
            if (seat is null)
            {
                error = "A seat payload is required.";
                return false;
            }

            if (!EntitlementGrantKinds.TryParseSeat(seat.Kind, out var seatKind))
            {
                error = "A seat is a user seat or a device seat.";
                return false;
            }

            var userSeat = seatKind == EntitlementGrantKinds.User;
            if (userSeat && request.UserQuantity is null)
            {
                error = "A user seat needs a purchased user quantity on the same purchase.";
                return false;
            }

            if (!userSeat && request.DeviceQuantity is null)
            {
                error = "A device seat needs a purchased device quantity on the same purchase.";
                return false;
            }

            var holder = seat.HolderName?.Trim() ?? "";
            if (userSeat && holder.Length == 0)
            {
                error = "A user seat needs the person it was given to.";
                return false;
            }

            if (!userSeat && holder.Length > 0)
            {
                error = "A device seat has no user label.";
                return false;
            }

            if (holder.Length > 256)
            {
                error = "A seat holder exceeds the persisted field limit.";
                return false;
            }

            var codes = seat.DeviceCodes ?? [];
            if (!userSeat && codes.Count == 0)
            {
                error = "A device seat needs at least one PC.";
                return false;
            }

            if (codes.Count > MaxPcsPerSeat)
            {
                error = $"A seat can list at most {MaxPcsPerSeat} PCs.";
                return false;
            }

            foreach (var code in codes)
            {
                var deviceCode = code?.Trim() ?? "";
                if (deviceCode.Length == 0 || deviceCode.Length > 128)
                {
                    error = "Each seat PC needs a device code of at most 128 characters.";
                    return false;
                }

                if (!seenCodes.Add(deviceCode))
                {
                    error = "The same PC cannot be placed on two seats of one purchase.";
                    return false;
                }
            }
        }

        error = string.Empty;
        return true;
    }

    private static bool TryTerm(int? quantity, int? perSeat, string name, out string error)
    {
        if (quantity is null && perSeat is null)
        {
            error = string.Empty;
            return true;
        }

        if (quantity is null || perSeat is null)
        {
            error = $"The {name} quantity and the devices allowed for each one are set together.";
            return false;
        }

        if (quantity is < 0 or > MaxQuantity)
        {
            error = $"The {name} quantity must be between 0 and {MaxQuantity}.";
            return false;
        }

        if (perSeat is < 1 or > MaxPcsPerLicense)
        {
            error = $"Devices per {name} license must be between 1 and {MaxPcsPerLicense}.";
            return false;
        }

        error = string.Empty;
        return true;
    }
}
