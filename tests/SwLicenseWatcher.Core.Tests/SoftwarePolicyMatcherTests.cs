using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Core.Tests;

public class SoftwarePolicyMatcherTests
{
    [Fact]
    public void Match_returns_unclassified_when_no_policy_applies()
    {
        var software = Software("Google Chrome", "120.0");
        var match = SoftwarePolicyMatcher.Match(software, [Policy("Firefox", SoftwarePolicyClassification.Blacklist)]);

        Assert.True(match.IsUnclassified);
        Assert.False(match.IsBlacklisted);
        Assert.Null(match.Policy);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, match.StoredClassification);
    }

    [Fact]
    public void Match_uses_exact_name_match_without_wildcards()
    {
        var software = Software("Google Chrome", "120.0");
        var match = SoftwarePolicyMatcher.Match(software, [Policy("Google Chrome", SoftwarePolicyClassification.Managed)]);

        Assert.Equal(SoftwarePolicyClassification.Managed, match.Classification);
    }

    [Fact]
    public void Match_ignores_leading_and_trailing_whitespace_on_names()
    {
        var software = Software("Microsoft SQL Server 2025 LocalDB ", "17.0");
        var match = SoftwarePolicyMatcher.Match(
            software,
            [Policy("Microsoft SQL Server 2025 LocalDB", SoftwarePolicyClassification.Whitelist)]);

        Assert.Equal(SoftwarePolicyClassification.Whitelist, match.Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.White, match.StoredClassification);
    }

    [Fact]
    public void Match_supports_prefix_and_wildcard_name_patterns()
    {
        var chrome = Software("Google Chrome", "120.0");
        var torrent = Software("uTorrent Web", "1.0");

        Assert.Equal(
            SoftwarePolicyClassification.Whitelist,
            SoftwarePolicyMatcher.Match(chrome, [Policy("Google Chrome*", SoftwarePolicyClassification.Whitelist)]).Classification);
        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(torrent, [Policy("*Torrent*", SoftwarePolicyClassification.Blacklist)]).Classification);
    }

    [Fact]
    public void Match_prefers_blacklist_over_whitelist()
    {
        var software = Software("uTorrent", "3.5");
        var match = SoftwarePolicyMatcher.Match(software,
        [
            Policy("uTorrent*", SoftwarePolicyClassification.Whitelist),
            Policy("uTorrent", SoftwarePolicyClassification.Blacklist)
        ]);

        Assert.True(match.IsBlacklisted);
        Assert.Equal(SoftwarePolicyClassification.Blacklist, match.Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Black, match.StoredClassification);
    }

    [Fact]
    public void Match_ignores_disabled_policies()
    {
        var software = Software("uTorrent", "3.5");
        var match = SoftwarePolicyMatcher.Match(software, [Policy("uTorrent", SoftwarePolicyClassification.Blacklist, enabled: false)]);

        Assert.True(match.IsUnclassified);
    }

    [Fact]
    public void Match_applies_optional_publisher_and_version_conditions()
    {
        var software = Software("Visual Studio", "17.8.0", "Microsoft Corporation");
        var policies = new[]
        {
            Policy("Visual Studio*", SoftwarePolicyClassification.Managed, publisher: "Microsoft*", versionPattern: ">=17.0,<18.0")
        };

        Assert.Equal(SoftwarePolicyClassification.Managed, SoftwarePolicyMatcher.Match(software, policies).Classification);
        Assert.True(SoftwarePolicyMatcher.Match(Software("Visual Studio", "16.11.0", "Microsoft Corporation"), policies).IsUnclassified);
        Assert.True(SoftwarePolicyMatcher.Match(Software("Visual Studio", "17.8.0", "Other"), policies).IsUnclassified);
    }

    [Fact]
    public void MatchAll_exposes_storage_classification_for_each_entry()
    {
        var matches = SoftwarePolicyMatcher.MatchAll(
            [Software("Google Chrome", "120.0"), Software("uTorrent", "3.5")],
            [Policy("uTorrent", SoftwarePolicyClassification.Blacklist)]);

        Assert.Equal(
            [SoftwarePolicyClassificationNames.Unclassified, SoftwarePolicyClassificationNames.Black],
            matches.Select(match => match.StoredClassification));
        Assert.Equal(
            [SoftwarePolicyClassificationNames.Unclassified, SoftwarePolicyClassificationNames.Black],
            matches.Select(SoftwarePolicyClassificationNames.ToInstalledSoftwareStorage));
    }

    [Theory]
    [InlineData("16.0", "16.0", true)]
    [InlineData("16.0.1", "16.*", true)]
    [InlineData("17.0", ">=16.0,<17.0", false)]
    [InlineData("16.11", ">=16.0,<17.0", true)]
    [InlineData(null, ">=16.0", false)]
    [InlineData("1.2.3", null, true)]
    public void MatchesVersion_supports_exact_wildcard_and_comparisons(string? installed, string? pattern, bool expected)
    {
        Assert.Equal(expected, SoftwarePolicyMatcher.MatchesVersion(installed, pattern));
    }

    [Fact]
    public void CompareVersions_orders_dotted_numeric_segments()
    {
        Assert.True(SoftwarePolicyMatcher.CompareVersions("17.8.0", "17.0") > 0);
        Assert.Equal(0, SoftwarePolicyMatcher.CompareVersions("16.0", "16.0.0"));
        Assert.True(SoftwarePolicyMatcher.CompareVersions("v1.2", "1.1") > 0);
    }

    private static InstalledSoftwareEntry Software(string name, string? version, string? publisher = null) =>
        new(name, version, publisher, null, "HKLM", "Uninstall");

    private static SoftwarePolicyEntry Policy(
        string productName,
        SoftwarePolicyClassification classification,
        string? publisher = null,
        string? versionPattern = null,
        bool enabled = true) =>
        new(1, productName, publisher, versionPattern, classification, null, enabled, DateTimeOffset.UtcNow);

    [Fact]
    public void Match_groups_named_versions_with_one_regular_expression()
    {
        var policies = new[] { Policy(@"re:^알집 (10\.94|12\.13)$", SoftwarePolicyClassification.Blacklist) };

        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(Software("알집 10.94", "10.94"), policies).Classification);
        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(Software("알집 12.13", "12.13"), policies).Classification);
        Assert.True(SoftwarePolicyMatcher.Match(Software("알집 9.0", "9.0"), policies).IsUnclassified);
        Assert.True(SoftwarePolicyMatcher.Match(Software("알집 뷰어", "1.0"), policies).IsUnclassified);
        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(Software("alzip", "1"), [Policy("re:^AlZip$", SoftwarePolicyClassification.Blacklist)]).Classification);
    }

    [Fact]
    public void Match_prefers_exact_name_over_regular_expression_for_the_same_classification()
    {
        var match = SoftwarePolicyMatcher.Match(
            Software("알집 10.94", "10.94"),
            [
                Policy(@"re:^알집 (10\.94|12\.13)$", SoftwarePolicyClassification.Managed),
                Policy("알집 10.94", SoftwarePolicyClassification.Managed)
            ]);

        Assert.Equal("알집 10.94", match.Policy!.ProductName);
    }

    [Fact]
    public void Match_applies_a_publisher_regular_expression()
    {
        var policy = Policy("Editor", SoftwarePolicyClassification.Blacklist, publisher: "re:^ESTsoft$");

        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(Software("Editor", "1", "ESTsoft"), [policy]).Classification);
        Assert.True(SoftwarePolicyMatcher.Match(Software("Editor", "1", "Other"), [policy]).IsUnclassified);
    }
}

public class SoftwarePolicyValidatorTests
{
    [Fact]
    public void TryValidate_requires_product_name_and_classification()
    {
        Assert.False(SoftwarePolicyValidator.TryValidate(null, out _));
        Assert.False(SoftwarePolicyValidator.TryValidate(new SoftwarePolicyWriteRequest("", null, null, SoftwarePolicyClassification.Blacklist, null), out _));
        Assert.False(SoftwarePolicyValidator.TryValidate(new SoftwarePolicyWriteRequest("uTorrent", null, null, null, null), out _));
        Assert.True(SoftwarePolicyValidator.TryValidate(new SoftwarePolicyWriteRequest("uTorrent", null, null, SoftwarePolicyClassification.Blacklist, null), out var error));
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void TryValidate_rejects_unknown_default_license_source()
    {
        Assert.False(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("Office", null, null, SoftwarePolicyClassification.Managed, null, true, "personal"),
            out var error));
        Assert.Equal("The policy default license source must be company or byo.", error);
    }

    [Theory]
    [InlineData("company")]
    [InlineData("BYO")]
    [InlineData(null)]
    [InlineData("")]
    public void TryValidate_accepts_company_byo_or_blank_default_license_source(string? source)
    {
        Assert.True(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("Office", null, null, SoftwarePolicyClassification.Managed, null, true, source),
            out var error));
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void TryValidateClassification_requires_known_classification()
    {
        Assert.False(SoftwarePolicyValidator.TryValidateClassification(null, out _));
        Assert.False(SoftwarePolicyValidator.TryValidateClassification(
            new SoftwareClassificationWriteRequest(null), out var error));
        Assert.Equal("The policy classification must be white, managed, or black.", error);
        Assert.True(SoftwarePolicyValidator.TryValidateClassification(
            new SoftwareClassificationWriteRequest(SoftwarePolicyClassification.Managed, "Microsoft", "company"),
            out error));
        Assert.Equal(string.Empty, error);
        Assert.False(SoftwarePolicyValidator.TryValidateClassification(
            new SoftwareClassificationWriteRequest(SoftwarePolicyClassification.Managed, null, "personal"),
            out error));
        Assert.Equal("The policy default license source must be company or byo.", error);
        Assert.False(SoftwarePolicyValidator.TryValidateClassification(
            new SoftwareClassificationWriteRequest(SoftwarePolicyClassification.Managed, "Microsoft", "company", new string('n', 1025)),
            out error));
        Assert.Equal("The policy exceeds persisted field limits.", error);
    }

    [Fact]
    public void TryValidateClassificationBatch_rejects_empty_and_over_limit()
    {
        Assert.False(SoftwarePolicyValidator.TryValidateClassificationBatch(null, out _, out var error));
        Assert.Equal("At least one software classification item is required.", error);
        Assert.False(SoftwarePolicyValidator.TryValidateClassificationBatch(
            new SoftwareClassificationBatchWriteRequest([]), out _, out error));
        Assert.Equal("At least one software classification item is required.", error);

        var tooMany = Enumerable.Range(0, SoftwarePolicyValidator.MaxClassificationBatchItems + 1)
            .Select(i => new SoftwareClassificationItemWriteRequest($"App-{i}", SoftwarePolicyClassification.Whitelist))
            .ToList();
        Assert.False(SoftwarePolicyValidator.TryValidateClassificationBatch(
            new SoftwareClassificationBatchWriteRequest(tooMany), out _, out error));
        Assert.Equal($"At most {SoftwarePolicyValidator.MaxClassificationBatchItems} software classification items are allowed.", error);
    }

    [Fact]
    public void TryValidateClassificationBatch_rejects_missing_name_and_unknown_source()
    {
        Assert.False(SoftwarePolicyValidator.TryValidateClassificationBatch(
            new SoftwareClassificationBatchWriteRequest(
            [
                new SoftwareClassificationItemWriteRequest(" ", SoftwarePolicyClassification.Managed)
            ]),
            out _,
            out var error));
        Assert.Equal("Software name is required.", error);

        Assert.False(SoftwarePolicyValidator.TryValidateClassificationBatch(
            new SoftwareClassificationBatchWriteRequest(
            [
                new SoftwareClassificationItemWriteRequest("Chrome", SoftwarePolicyClassification.Managed, null, "personal")
            ]),
            out _,
            out error));
        Assert.Equal("The policy default license source must be company or byo.", error);
    }

    [Fact]
    public void TryValidateClassificationBatch_accepts_valid_items()
    {
        Assert.True(SoftwarePolicyValidator.TryValidateClassificationBatch(
            new SoftwareClassificationBatchWriteRequest(
            [
                new SoftwareClassificationItemWriteRequest("Chrome", SoftwarePolicyClassification.Managed, "Google", "company"),
                new SoftwareClassificationItemWriteRequest("uTorrent", SoftwarePolicyClassification.Blacklist)
            ]),
            out var items,
            out var error));
        Assert.Equal(string.Empty, error);
        Assert.Equal(2, items.Count);
        Assert.Equal("Chrome", items[0].Name);
        Assert.Equal(SoftwarePolicyClassification.Managed, items[0].Write.Classification);
    }

    [Fact]
    public void TryValidate_allows_default_license_source_on_non_managed_but_storage_clears_it()
    {
        Assert.True(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("Office", null, null, SoftwarePolicyClassification.Whitelist, null, true, "company"),
            out var error));
        Assert.Equal(string.Empty, error);
        Assert.Null(LicenseSourceNames.ForManagedPolicy(SoftwarePolicyClassification.Whitelist, "company"));
    }

    [Fact]
    public void TryValidate_rejects_invalid_regular_expressions()
    {
        Assert.False(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("re:[", null, null, SoftwarePolicyClassification.Blacklist, null),
            out var error));
        Assert.Equal("The regular expression is invalid or uses an unsupported feature.", error);

        Assert.False(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("알집", @"re:(a)\1", null, SoftwarePolicyClassification.Blacklist, null),
            out error));
        Assert.Equal("The regular expression is invalid or uses an unsupported feature.", error);

        Assert.True(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest(@"re:^알집 (10\.94|12\.13)$", null, null, SoftwarePolicyClassification.Blacklist, null),
            out error));
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("16.*")]
    [InlineData(">=17.0,<18.0")]
    [InlineData("*")]
    public void TryValidate_accepts_version_patterns(string? pattern)
    {
        Assert.True(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("Office", null, pattern, SoftwarePolicyClassification.Blacklist, null),
            out var error));
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData(">=")]
    [InlineData(">")]
    [InlineData("==17")]
    [InlineData("re:[")]
    public void TryValidate_rejects_invalid_version_patterns(string pattern)
    {
        Assert.False(SoftwarePolicyValidator.TryValidate(
            new SoftwarePolicyWriteRequest("Office", null, pattern, SoftwarePolicyClassification.Blacklist, null),
            out var error));
        Assert.Equal("The version pattern is invalid.", error);
    }
}
