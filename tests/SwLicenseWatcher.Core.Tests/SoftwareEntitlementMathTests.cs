using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Core.Tests;

public class SoftwareEntitlementMathTests
{
    private static SoftwareEntitlementInstall Install(
        long pcId,
        string name,
        string classification,
        string? licenseSource = null,
        string? version = "1.0") =>
        new(pcId, name, version, "Contoso", classification, licenseSource);

    [Fact]
    public void One_pc_counts_once_across_versions_and_byo_and_black_are_excluded()
    {
        var patterns = new List<SoftwareEntitlementPattern> { new("Microsoft Visio*") };
        var installs = new List<SoftwareEntitlementInstall>
        {
            Install(1, "Microsoft Visio Standard", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company, "16.0"),
            Install(1, "Microsoft Visio Standard", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company, "16.1"),
            Install(2, "Microsoft Visio Pro", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Byo),
            Install(3, "Microsoft Visio Viewer", SoftwarePolicyClassificationNames.Black, LicenseSourceNames.Company),
            Install(4, "Microsoft Visio LTSC", SoftwarePolicyClassificationNames.Unclassified),
            Install(5, "Microsoft Visio", SoftwarePolicyClassificationNames.White),
            Install(6, "Other Tool", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company)
        };

        var coverage = SoftwareEntitlementMath.Cover(patterns, installs, allowMultipleVersions: false);

        Assert.Equal(3, coverage.InstalledCount);
        Assert.Equal(1, coverage.CompanyCount);
        Assert.Equal(1, coverage.VersionOverage);
        Assert.Equal(new long[] { 1, 4, 5 }, coverage.InstalledPcs.Order());
    }

    [Fact]
    public void Multiple_version_right_clears_the_extra_version_count()
    {
        var patterns = new List<SoftwareEntitlementPattern> { new("Microsoft Visio*") };
        var installs = new List<SoftwareEntitlementInstall>
        {
            Install(1, "Microsoft Visio Standard", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company, "16.0"),
            Install(1, "Microsoft Visio Standard", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company, "16.1")
        };

        var coverage = SoftwareEntitlementMath.Cover(patterns, installs, allowMultipleVersions: true);

        Assert.Equal(1, coverage.InstalledCount);
        Assert.Equal(0, coverage.VersionOverage);
    }

    [Fact]
    public void Same_version_on_one_pc_is_not_an_extra_version_and_capacity_scales_by_pcs()
    {
        var patterns = new List<SoftwareEntitlementPattern> { new("Office") };
        var installs = new List<SoftwareEntitlementInstall>
        {
            Install(1, "Office", SoftwarePolicyClassificationNames.White, version: "16.0"),
            Install(1, "Office", SoftwarePolicyClassificationNames.White, version: "16.0"),
            Install(2, "Office", SoftwarePolicyClassificationNames.White, version: "16.0"),
            Install(3, "Office", SoftwarePolicyClassificationNames.White, version: "17.0")
        };

        var coverage = SoftwareEntitlementMath.Cover(patterns, installs, allowMultipleVersions: false);

        Assert.Equal(3, coverage.InstalledCount);
        Assert.Equal(0, coverage.VersionOverage);
    }

    [Fact]
    public void Version_pattern_limits_the_pc_count()
    {
        var patterns = new List<SoftwareEntitlementPattern> { new("Office", VersionPattern: "16.*") };
        var installs = new List<SoftwareEntitlementInstall>
        {
            Install(1, "Office", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company, "16.0.1"),
            Install(2, "Office", SoftwarePolicyClassificationNames.Managed, LicenseSourceNames.Company, "17.0")
        };

        var coverage = SoftwareEntitlementMath.Cover(patterns, installs, allowMultipleVersions: false);

        Assert.Equal(1, coverage.InstalledCount);
        Assert.Contains(1, coverage.InstalledPcs);
    }

    [Fact]
    public void Overlap_names_pcs_that_also_match_another_purchase()
    {
        var visio = new HashSet<long> { 1, 2 };
        var office = new HashSet<long> { 2, 3 };
        var other = new HashSet<long> { 9 };

        var overlap = SoftwareEntitlementMath.Overlap(
            visio,
            [("Office", office), ("Other", other)]);

        Assert.Equal(1, overlap.DeviceCount);
        Assert.Equal(["Office"], overlap.Names);
    }

    [Fact]
    public void Validator_rejects_a_missing_pattern_and_a_user_term_without_its_device_cap()
    {
        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 10, 5, null, null, false, [], null),
            out var patternError));
        Assert.Contains("pattern", patternError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", -1, 1, null, null, false, [new("Visio")], null),
            out var quantityError));
        Assert.Contains("quantity", quantityError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 1, null, null, null, false, [new("Visio")], null),
            out var capError));
        Assert.Contains("together", capError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", null, null, null, null, false, [new("Visio")], null),
            out var missingError));
        Assert.Contains("user quantity", missingError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 1, 5, null, null, null, [new("Visio")], null),
            out var versionError));
        Assert.Contains("version", versionError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void One_user_over_the_device_cap_is_not_absorbed_by_spare_user_licenses()
    {
        var installed = new HashSet<long> { 1, 2, 3, 4 };
        var seats = new List<EntitlementSeatInput>
        {
            new("Kim", [1, 2, 3]),
            new("Lee", [4])
        };

        var assignment = SoftwareEntitlementMath.Evaluate(
            installed,
            seats,
            new EntitlementTerms(2, 2, null, null));

        Assert.Equal(2, assignment.UserSeatCount);
        Assert.Equal(0, assignment.UserGap);
        Assert.Equal(1, assignment.UserDeviceOverage);
        Assert.Equal(0, assignment.DeviceSeatCount);
        Assert.Equal(0, assignment.UnseatedCount);
    }

    [Fact]
    public void Extra_users_are_a_user_gap_even_when_the_device_total_is_small()
    {
        var installed = new HashSet<long> { 1, 2, 3 };
        var seats = new List<EntitlementSeatInput>
        {
            new("Kim", [1]),
            new("Lee", [2]),
            new("Park", [3])
        };

        var assignment = SoftwareEntitlementMath.Evaluate(
            installed,
            seats,
            new EntitlementTerms(2, 5, null, null));

        Assert.Equal(1, assignment.UserGap);
        Assert.Equal(0, assignment.UserDeviceOverage);
        Assert.Equal(0, assignment.UnseatedCount);
    }

    [Fact]
    public void User_licenses_and_device_licenses_are_counted_apart()
    {
        var installed = new HashSet<long> { 1, 2, 3, 4 };
        var seats = new List<EntitlementSeatInput>
        {
            new("Kim", [1, 2]),
            new(null, [3])
        };

        var assignment = SoftwareEntitlementMath.Evaluate(
            installed,
            seats,
            new EntitlementTerms(1, 2, 1, 1));

        Assert.Equal(0, assignment.UserGap);
        Assert.Equal(0, assignment.UserDeviceOverage);
        Assert.Equal(0, assignment.DeviceGap);
        Assert.Equal(0, assignment.DeviceSeatOverage);
        Assert.Equal(1, assignment.UnseatedCount);
    }

    [Fact]
    public void A_device_license_over_its_own_pc_cap_is_not_a_user_overage()
    {
        var assignment = SoftwareEntitlementMath.Evaluate(
            new HashSet<long> { 1, 2, 3 },
            [new EntitlementSeatInput(null, [1, 2, 3])],
            new EntitlementTerms(null, null, 1, 2));

        Assert.Equal(0, assignment.UserSeatCount);
        Assert.Equal(1, assignment.DeviceSeatOverage);
        Assert.Equal(0, assignment.UnseatedCount);
    }

    [Fact]
    public void Repeated_holder_names_are_listed_and_one_seat_counts_a_pc_once()
    {
        var assignment = SoftwareEntitlementMath.Evaluate(
            new HashSet<long> { 1 },
            [new EntitlementSeatInput("Kim", [1, 1]), new EntitlementSeatInput("kim", [])],
            new EntitlementTerms(2, 1, null, null));

        Assert.Equal(0, assignment.UserDeviceOverage);
        Assert.Equal(["Kim"], assignment.DuplicateHolders);
    }

    [Fact]
    public void Validator_rejects_a_user_seat_without_a_name_and_a_device_seat_on_a_user_only_purchase()
    {
        Assert.False(TryValidate(
            1,
            5,
            null,
            null,
            [new SoftwareEntitlementSeatWrite("user", null, ["PC-1"])],
            out var holderError));
        Assert.Contains("person", holderError, StringComparison.OrdinalIgnoreCase);

        Assert.False(TryValidate(
            null,
            null,
            1,
            1,
            [new SoftwareEntitlementSeatWrite("device", null, [])],
            out var emptyError));
        Assert.Contains("PC", emptyError, StringComparison.OrdinalIgnoreCase);

        Assert.False(TryValidate(
            1,
            5,
            null,
            null,
            [new SoftwareEntitlementSeatWrite("device", null, ["PC-1"])],
            out var wrongKind));
        Assert.Contains("device quantity", wrongKind, StringComparison.OrdinalIgnoreCase);

        Assert.True(TryValidate(
            1,
            5,
            2,
            1,
            [new SoftwareEntitlementSeatWrite("user", "Kim", null), new SoftwareEntitlementSeatWrite("device", null, ["PC-1"])],
            out var ok));
        Assert.Equal("", ok);
    }

    private static bool TryValidate(
        int? users,
        int? devicesPerUser,
        int? devices,
        int? devicesPerDevice,
        IReadOnlyList<SoftwareEntitlementSeatWrite> seats,
        out string error) =>
        SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", users, devicesPerUser, devices, devicesPerDevice, false, [new("Visio")], seats),
            out error);
}
