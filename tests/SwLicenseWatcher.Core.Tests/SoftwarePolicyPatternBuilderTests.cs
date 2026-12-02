using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Core.Tests;

public class SoftwarePolicyPatternBuilderTests
{
    [Fact]
    public void Contains_prefix_and_suffix_wrap_a_literal_name()
    {
        Assert.True(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.Contains, "Torrent", out var contains, out var error));
        Assert.Equal(string.Empty, error);
        Assert.Equal("*Torrent*", contains);

        Assert.True(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.Prefix, "Google Chrome", out var prefix, out error));
        Assert.Equal("Google Chrome*", prefix);

        Assert.True(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.Suffix, "Viewer", out var suffix, out error));
        Assert.Equal("*Viewer", suffix);
    }

    [Fact]
    public void Literal_modes_reject_wildcard_characters()
    {
        Assert.False(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.Exact, "Chrome*", out _, out var error));
        Assert.Equal("* , ? , re: 는 와일드카드나 정규식에서 입력하세요.", error);
    }

    [Fact]
    public void OneOf_matches_only_the_listed_names()
    {
        Assert.True(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.OneOf,
            "알집 10.94\n알집 12.13",
            out var pattern,
            out var error));
        Assert.Equal(string.Empty, error);
        Assert.StartsWith("re:", pattern, StringComparison.Ordinal);

        var policy = Policy(pattern, SoftwarePolicyClassification.Blacklist);
        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(Software("알집 10.94"), [policy]).Classification);
        Assert.Equal(
            SoftwarePolicyClassification.Blacklist,
            SoftwarePolicyMatcher.Match(Software("알집 12.13"), [policy]).Classification);
        Assert.True(SoftwarePolicyMatcher.Match(Software("알집 9.0"), [policy]).IsUnclassified);
    }

    [Fact]
    public void Regex_mode_adds_the_prefix_and_rejects_an_invalid_expression()
    {
        Assert.True(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.Regex, @"^AlZip$", out var pattern, out var error));
        Assert.Equal(string.Empty, error);
        Assert.Equal(@"re:^AlZip$", pattern);

        Assert.False(SoftwarePolicyPatternBuilder.TryBuildProductPattern(
            SoftwarePolicyNameBuild.Regex, "[", out _, out error));
        Assert.Equal("정규식이 올바르지 않거나 지원하지 않는 문법입니다.", error);
    }

    [Fact]
    public void Version_range_and_comparisons_build_matcher_syntax()
    {
        Assert.True(SoftwarePolicyPatternBuilder.TryBuildVersionPattern(
            SoftwarePolicyVersionBuild.Range, "17.0", "18.0", out var range, out var error));
        Assert.Equal(string.Empty, error);
        Assert.Equal(">=17.0,<18.0", range);
        Assert.True(SoftwarePolicyMatcher.MatchesVersion("17.8", range));
        Assert.False(SoftwarePolicyMatcher.MatchesVersion("18.0", range));

        Assert.True(SoftwarePolicyPatternBuilder.TryBuildVersionPattern(
            SoftwarePolicyVersionBuild.AtLeast, "120", null, out var atLeast, out error));
        Assert.Equal(">=120", atLeast);

        Assert.True(SoftwarePolicyPatternBuilder.TryBuildVersionPattern(
            SoftwarePolicyVersionBuild.Any, null, null, out var any, out error));
        Assert.Null(any);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void Raw_version_rejects_a_dangling_comparison()
    {
        Assert.False(SoftwarePolicyPatternBuilder.TryBuildVersionPattern(
            SoftwarePolicyVersionBuild.Raw, ">=", null, out _, out var error));
        Assert.Equal("버전 패턴이 올바르지 않습니다. 예: 16.* 또는 >=17.0,<18.0", error);
    }

    private static InstalledSoftwareEntry Software(string name) =>
        new(name, "1", null, null, "HKLM", "Uninstall");

    private static SoftwarePolicyEntry Policy(string productName, SoftwarePolicyClassification classification) =>
        new(1, productName, null, null, classification, null, true, DateTimeOffset.UtcNow);
}

public class SoftwarePolicyPreviewTests
{
    [Fact]
    public void Evaluate_counts_installs_and_shows_when_another_policy_wins()
    {
        var draft = Policy(5, "Chrome", SoftwarePolicyClassification.Whitelist);
        var stronger = Policy(9, "Chrome", SoftwarePolicyClassification.Blacklist);
        var installs = new PolicyPreviewInstall[]
        {
            new(1, Software("Chrome", "120")),
            new(2, Software("Chrome", "121")),
            new(2, Software("Firefox", "120"))
        };

        var preview = SoftwarePolicyPreview.Evaluate(draft, [stronger, draft], installs);

        Assert.Equal(2, preview.MatchingInstallCount);
        Assert.Equal(2, preview.MatchingDeviceCount);
        Assert.Equal(1, preview.MatchingProductCount);
        Assert.Equal(0, preview.ChosenInstallCount);
        Assert.Equal(2, preview.Samples.Count);
        Assert.All(preview.Samples, sample =>
        {
            Assert.Equal(SoftwarePolicyClassificationNames.Black, sample.ResultingClassification);
            Assert.False(sample.ChosenByThisPolicy);
            Assert.Equal("Chrome", sample.WinningProductName);
            Assert.Equal(1, sample.DeviceCount);
        });
    }

    [Fact]
    public void Evaluate_applies_a_version_pattern_and_ignores_a_disabled_draft()
    {
        var draft = Policy(4, "Office", SoftwarePolicyClassification.Blacklist, "1.*");
        var installs = new PolicyPreviewInstall[]
        {
            new(1, Software("Office", "1.2")),
            new(1, Software("Office", "2.0"))
        };

        var preview = SoftwarePolicyPreview.Evaluate(draft, [draft], installs);
        Assert.Equal(1, preview.MatchingInstallCount);
        Assert.Equal(1, preview.ChosenInstallCount);
        Assert.Equal("1.2", Assert.Single(preview.Samples).Version);

        var disabled = draft with { Enabled = false };
        var skipped = SoftwarePolicyPreview.Evaluate(disabled, [], installs);
        Assert.Equal(0, skipped.MatchingInstallCount);
        Assert.Empty(skipped.Samples);
    }

    private static InstalledSoftwareEntry Software(string name, string version) =>
        new(name, version, "Publisher", null, "HKLM", "Uninstall");

    private static SoftwarePolicyEntry Policy(
        long id,
        string productName,
        SoftwarePolicyClassification classification,
        string? versionPattern = null) =>
        new(id, productName, null, versionPattern, classification, null, true, DateTimeOffset.UtcNow);
}
