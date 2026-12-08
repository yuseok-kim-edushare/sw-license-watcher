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
        Assert.Equal(1, SoftwareEntitlementMath.Gap(coverage.InstalledCount, 2, 1));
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
        Assert.Equal(6, SoftwareEntitlementMath.PcCapacity(3, 2));
        Assert.Equal(-3, SoftwareEntitlementMath.Gap(coverage.InstalledCount, 3, 2));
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
    public void Validator_rejects_a_missing_pattern_and_a_negative_quantity()
    {
        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 10, [], 1, false, "device", null),
            out var patternError));
        Assert.Contains("pattern", patternError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", -1, [new("Visio")], 1, false, "device", null),
            out var quantityError));
        Assert.Contains("quantity", quantityError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 1, [new("Visio")], 0, false, "device", null),
            out var pcError));
        Assert.Contains("PC", pcError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 1, [new("Visio")], 1, null, "device", null),
            out var versionError));
        Assert.Contains("version", versionError, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_user_over_the_device_cap_is_separate_from_the_seat_count()
    {
        var installed = new HashSet<long> { 1, 2, 3, 4 };
        var seats = new List<EntitlementSeatInput>
        {
            new("Kim", [1, 2, 3]),
            new("Lee", [4])
        };

        var assignment = SoftwareEntitlementMath.Assign(installed, seats, quantity: 2, devicesPerLicense: 2, userGrant: true);

        Assert.Equal(2, assignment.SeatCount);
        Assert.Equal(0, assignment.SeatGap);
        Assert.Equal(0, assignment.UnseatedCount);
        Assert.Equal(1, assignment.DeviceOverage);
        Assert.Empty(assignment.DuplicateHolders);
    }

    [Fact]
    public void Zero_seats_leave_every_install_unseated_and_extra_seats_are_a_gap()
    {
        var installed = new HashSet<long> { 1, 2 };
        var empty = SoftwareEntitlementMath.Assign(installed, [], 2, 1, userGrant: false);
        Assert.Equal(2, empty.UnseatedCount);
        Assert.Equal(-2, empty.SeatGap);
        Assert.Equal(0, empty.DeviceOverage);

        var issued = SoftwareEntitlementMath.Assign(
            installed,
            [new(null, [1L]), new(null, [2L]), new(null, [9L])],
            2,
            1,
            userGrant: false);
        Assert.Equal(1, issued.SeatGap);
        Assert.Equal(0, issued.UnseatedCount);
        Assert.Equal(0, issued.DeviceOverage);
    }

    [Fact]
    public void One_seat_counts_a_pc_once_and_lists_a_repeated_holder()
    {
        var assignment = SoftwareEntitlementMath.Assign(
            new HashSet<long> { 1 },
            [new("Kim", [1L, 1L]), new("kim", [])],
            2,
            1,
            userGrant: true);

        Assert.Equal(0, assignment.DeviceOverage);
        Assert.Equal(0, assignment.UnseatedCount);
        Assert.Equal(["Kim"], assignment.DuplicateHolders);
    }

    [Fact]
    public void Validator_rejects_a_user_without_a_name_an_empty_device_seat_and_a_repeated_pc()
    {
        Assert.False(TryValidate("user", [new SoftwareEntitlementSeatWrite(null, ["PC-1"])], out var holderError));
        Assert.Contains("person", holderError, StringComparison.OrdinalIgnoreCase);

        Assert.False(TryValidate("device", [new SoftwareEntitlementSeatWrite(null, [])], out var emptyError));
        Assert.Contains("PC", emptyError, StringComparison.OrdinalIgnoreCase);

        Assert.False(TryValidate(
            "device",
            [new SoftwareEntitlementSeatWrite(null, ["PC-1"]), new SoftwareEntitlementSeatWrite(null, ["pc-1"])],
            out var duplicateError));
        Assert.Contains("two seats", duplicateError, StringComparison.OrdinalIgnoreCase);

        Assert.True(TryValidate("user", [new SoftwareEntitlementSeatWrite("Kim", null)], out var userError));
        Assert.Equal("", userError);
    }

    private static bool TryValidate(string grant, IReadOnlyList<SoftwareEntitlementSeatWrite> seats, out string error) =>
        SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", 1, [new("Visio")], 1, false, grant, seats),
            out error);
}
