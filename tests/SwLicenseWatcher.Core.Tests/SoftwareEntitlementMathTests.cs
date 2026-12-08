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

        var coverage = SoftwareEntitlementMath.Cover(patterns, installs);

        Assert.Equal(3, coverage.InstalledCount);
        Assert.Equal(1, coverage.CompanyCount);
        Assert.Equal(new long[] { 1, 4, 5 }, coverage.InstalledPcs.Order());
        Assert.Equal(1, SoftwareEntitlementMath.Gap(coverage.InstalledCount, 2));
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

        var coverage = SoftwareEntitlementMath.Cover(patterns, installs);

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
            new SoftwareEntitlementWriteRequest("Visio", 10, []),
            out var patternError));
        Assert.Contains("pattern", patternError, StringComparison.OrdinalIgnoreCase);

        Assert.False(SoftwareEntitlementValidator.TryValidate(
            new SoftwareEntitlementWriteRequest("Visio", -1, [new("Visio")]),
            out var quantityError));
        Assert.Contains("quantity", quantityError, StringComparison.OrdinalIgnoreCase);
    }
}
