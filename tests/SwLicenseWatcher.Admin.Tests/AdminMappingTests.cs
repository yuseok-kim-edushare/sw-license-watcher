using System.Text.Json;
using SwLicenseWatcher.Admin.Services;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Admin.Tests;

public class AdminMappingTests
{
    [Fact]
    public void Filter_values_preserve_api_storage_names_and_order()
    {
        Assert.Equal(["", "white", "managed", "black", "unclassified"], DashboardPresentation.SoftwareClasses);
        Assert.Equal(["", "white", "managed", "black"], DashboardPresentation.PolicyClasses);
    }

    [Theory]
    [InlineData(null, "-")]
    [InlineData("", "-")]
    [InlineData("value", "value")]
    [InlineData(42, "42")]
    public void Dash_maps_missing_and_present_values(object? value, string expected)
    {
        Assert.Equal(expected, DashboardPresentation.Dash(value));
    }

    [Theory]
    [InlineData("company", "회사")]
    [InlineData("byo", "BYO")]
    [InlineData("Company", "-")]
    [InlineData(null, "-")]
    public void LicenseLabel_maps_known_storage_values(string? value, string expected)
    {
        Assert.Equal(expected, DashboardPresentation.LicenseLabel(value));
    }

    [Theory]
    [InlineData(SoftwarePolicyClassification.Whitelist, "white")]
    [InlineData(SoftwarePolicyClassification.Managed, "managed")]
    [InlineData(SoftwarePolicyClassification.Blacklist, "black")]
    [InlineData((SoftwarePolicyClassification)999, "managed")]
    public void ClassifyStorage_maps_enum_values(SoftwarePolicyClassification value, string expected)
    {
        Assert.Equal(expected, DashboardPresentation.ClassificationStorage(value));
    }

    [Fact]
    public void SoftwareKey_includes_name_version_and_classification()
    {
        var first = new SoftwareAggregate("Editor", "1.0", "managed", 2);
        var secondVersion = first with { Version = "2.0" };
        var secondClass = first with { Classification = "black" };

        Assert.Equal("Editor\u001f1.0\u001fmanaged", DashboardPresentation.SoftwareKey(first));
        Assert.NotEqual(DashboardPresentation.SoftwareKey(first), DashboardPresentation.SoftwareKey(secondVersion));
        Assert.NotEqual(DashboardPresentation.SoftwareKey(first), DashboardPresentation.SoftwareKey(secondClass));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(" company ", "company")]
    public void EmptyToNull_trims_values_and_maps_whitespace_to_null(string? value, string? expected)
    {
        Assert.Equal(expected, DashboardPresentation.EmptyToNull(value));
    }

    [Theory]
    [InlineData("DESKTOP-1", null, "DESKTOP-1")]
    [InlineData("DESKTOP-1", "마케팅-01", "마케팅-01")]
    public void PcName_prefers_assigned_host_name(string hostName, string? assigned, string expected)
    {
        Assert.Equal(expected, DashboardPresentation.PcName(hostName, assigned));
    }

    [Theory]
    [InlineData("WHITE", SoftwarePolicyClassification.Whitelist)]
    [InlineData("blacklist", SoftwarePolicyClassification.Blacklist)]
    [InlineData("managed", SoftwarePolicyClassification.Managed)]
    public void TryParseClassification_accepts_ui_and_legacy_names(
        string value,
        SoftwarePolicyClassification expected)
    {
        Assert.True(SoftwarePolicyClassificationNames.TryParse(value, out var actual));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Admin_json_options_use_camel_case_enum_contract_and_case_insensitive_reads()
    {
        var request = new SoftwareClassificationWriteRequest(
            SoftwarePolicyClassification.Managed,
            "Contoso",
            "company");

        var json = JsonSerializer.Serialize(request, AdminApiClient.JsonOptions);
        var health = JsonSerializer.Deserialize<HealthResponse>(
            """{"STATUS":"Healthy","UTC":"1970-01-01T00:00:00Z"}""",
            AdminApiClient.JsonOptions);

        Assert.Equal(
            """{"classification":"managed","publisher":"Contoso","defaultLicenseSource":"company"}""",
            json);
        Assert.NotNull(health);
        Assert.Equal("Healthy", health.Status);
        Assert.Equal(DateTimeOffset.UnixEpoch, health.Utc);
    }

    [Fact]
    public void Updates_pin_dirty_detection_preserves_unsaved_edits()
    {
        var loaded = new UpdateManifest(
            "SwLicenseWatcher.Agent.Worker",
            "1.0.0",
            "https://updates.example/worker-1.0.0.zip",
            new string('a', 64),
            RequireAuthenticode: true,
            RollbackAfterMinutes: 10);

        Assert.False(SwLicenseWatcher.Admin.Components.UpdatesTab.HasUnsavedPinChanges(
            loaded, " 1.0.0 ", "https://updates.example/worker-1.0.0.zip", new string('a', 64), true, 10));
        Assert.True(SwLicenseWatcher.Admin.Components.UpdatesTab.HasUnsavedPinChanges(
            loaded, "1.1.0", "https://updates.example/worker-1.0.0.zip", new string('a', 64), true, 10));
        Assert.True(SwLicenseWatcher.Admin.Components.UpdatesTab.HasUnsavedPinChanges(
            loaded, "1.0.0", "https://updates.example/worker-1.0.0.zip", new string('a', 64), false, 10));
        Assert.True(SwLicenseWatcher.Admin.Components.UpdatesTab.HasUnsavedPinChanges(
            loaded, "1.0.0", "https://updates.example/worker-1.0.0.zip", new string('a', 64), true, 15));
        Assert.False(SwLicenseWatcher.Admin.Components.UpdatesTab.HasUnsavedPinChanges(
            null, "", "", "", true, 10));
        Assert.True(SwLicenseWatcher.Admin.Components.UpdatesTab.HasUnsavedPinChanges(
            null, "1.0.0", "", "", true, 10));
    }

    [Fact]
    public void Release_import_requires_both_packages_and_stays_available_for_the_latest_release()
    {
        var ready = new GitHubWorkerReleaseSummary("1.2.3", null, true, true, false, true);
        var missingPackager = new GitHubWorkerReleaseSummary("1.2.4", null, true, true, false, false);
        var missingWorker = new GitHubWorkerReleaseSummary("1.2.5", null, false, true, false, true);

        Assert.True(SwLicenseWatcher.Admin.Components.UpdatesTab.CanImportRelease(false, "", [ready], true));
        Assert.True(SwLicenseWatcher.Admin.Components.UpdatesTab.CanImportRelease(false, "1.2.3", [ready, missingPackager, missingWorker], true));
        Assert.False(SwLicenseWatcher.Admin.Components.UpdatesTab.CanImportRelease(false, "1.2.4", [ready, missingPackager, missingWorker], true));
        Assert.False(SwLicenseWatcher.Admin.Components.UpdatesTab.CanImportRelease(false, "1.2.5", [ready, missingPackager, missingWorker], true));
        Assert.False(SwLicenseWatcher.Admin.Components.UpdatesTab.CanImportRelease(true, "", [ready], true));
        Assert.False(SwLicenseWatcher.Admin.Components.UpdatesTab.CanImportRelease(false, "", [ready], false));
    }

    [Fact]
    public void Device_drawer_dirty_detection_preserves_unsaved_profile_edits()
    {
        var loaded = new DeviceDetail(
            "PC-001",
            "HOST-01",
            "CORP",
            "Windows 11",
            "1.0.0",
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            [],
            AssignedHostName: "재무-01",
            AdminNotes: "기존 메모",
            AssignedDeviceCode: "ASSET-001");

        Assert.False(SwLicenseWatcher.Admin.Components.DetailDrawer.HasUnsavedDeviceProfileChanges(
            null, "ASSET-001", "재무-01", "기존 메모"));
        Assert.False(SwLicenseWatcher.Admin.Components.DetailDrawer.HasUnsavedDeviceProfileChanges(
            loaded, " ASSET-001 ", "재무-01", "기존 메모"));
        Assert.True(SwLicenseWatcher.Admin.Components.DetailDrawer.HasUnsavedDeviceProfileChanges(
            loaded, "ASSET-002", "재무-01", "기존 메모"));
        Assert.True(SwLicenseWatcher.Admin.Components.DetailDrawer.HasUnsavedDeviceProfileChanges(
            loaded, "ASSET-001", "재무-02", "기존 메모"));
        Assert.True(SwLicenseWatcher.Admin.Components.DetailDrawer.HasUnsavedDeviceProfileChanges(
            loaded, "ASSET-001", "재무-01", "수정 중인 메모"));
    }

    [Theory]
    [InlineData(SoftwareRemovalModes.Visible, "사용자 화면에 표시")]
    [InlineData(SoftwareRemovalModes.QuietOnly, "창이 없을 수 있음")]
    [InlineData(SoftwareRemovalModes.None, "제거 불가")]
    [InlineData(null, "에이전트 업데이트 필요")]
    public void Removal_mode_label_matches_the_pc_detail_copy(string? mode, string label)
    {
        Assert.Equal(label, SwLicenseWatcher.Admin.Components.DetailDrawer.RemovalModeLabel(mode));
    }

    [Theory]
    [InlineData(SoftwareRemovalGrant.Succeeded, "성공")]
    [InlineData(SoftwareRemovalGrant.Failed, "실패")]
    [InlineData(SoftwareRemovalGrant.Cancelled, "취소")]
    [InlineData(SoftwareRemovalGrant.Expired, "만료")]
    public void Removal_status_label_reports_success_and_failure(string status, string label)
    {
        Assert.Equal(label, SwLicenseWatcher.Admin.Components.DetailDrawer.RemovalStatusLabel(status));
    }

    [Fact]
    public void Removal_reports_keep_outcomes_after_the_install_leaves_inventory()
    {
        var stayed = Install("남는 프로그램", "stay-key");
        var gone = Removal(8, "지운 프로그램", "gone-key", SoftwareRemovalGrant.Succeeded, null);
        var failed = Removal(7, "남는 프로그램", "stay-key", SoftwareRemovalGrant.Failed, "exit 1603");
        var waiting = Removal(6, "대기 프로그램", "wait-key", SoftwareRemovalGrant.Pending, null);

        var reports = SwLicenseWatcher.Admin.Components.DetailDrawer.RemovalReports([stayed], [failed, gone, waiting]);

        var report = Assert.Single(reports);
        Assert.Equal(gone.Id, report.Id);
    }

    private static InstalledSoftwareEntry Install(string name, string productKey) =>
        new(name, "1.0", "게시자", null, "Machine", "registry", ProductKey: productKey, RegistryView: "64");

    private static SoftwareRemovalSummary Removal(
        long id,
        string name,
        string productKey,
        string status,
        string? message) =>
        new(id, productKey, "64", "Machine", name, "1.0", "게시자", SoftwareRemovalModes.Visible, status, message, DateTimeOffset.UnixEpoch);
}
