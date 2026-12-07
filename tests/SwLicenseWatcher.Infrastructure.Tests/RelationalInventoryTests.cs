using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Infrastructure.Relational;

namespace SwLicenseWatcher.Infrastructure.Tests;

public abstract class RelationalInventoryTests
{
    protected abstract RelationalDataContext Context { get; }

    protected abstract void EnsureAvailable();

    [Fact]
    public async Task Probe_succeeds_against_applied_schema()
    {
        EnsureAvailable();
        await Context.ProbeAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Snapshot_round_trips_device_software_and_stale_rejection()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var collected = new DateTimeOffset(2026, 9, 11, 4, 0, 0, TimeSpan.Zero);
        var installedAt = new DateTimeOffset(2024, 3, 15, 0, 0, 0, TimeSpan.Zero);

        var first = await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, collected, Software("Notepad++", "8.6", installedAt)),
            token);
        Assert.True(first.Applied);
        Assert.Empty(first.PreviousSoftware);

        var devices = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        Assert.Equal(1, devices.TotalCount);
        var summary = Assert.Single(devices.Items);
        Assert.Equal(deviceCode, summary.DeviceCode);
        Assert.Equal(collected, summary.LastInventoryUtc);
        Assert.True(summary.PcId > 0);

        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.NotNull(detail);
        Assert.Equal(summary.PcId, detail.PcId);
        var installed = Assert.Single(detail.InstalledSoftware);
        Assert.Equal("Notepad++", installed.Name);
        Assert.Equal(installedAt, installed.InstalledAtUtc);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, installed.Classification);
        var softwareDevices = await Context.ListSoftwareDevicesAsync("Notepad++", 0, 10, classification: null, token);
        Assert.Equal(installedAt, Assert.Single(softwareDevices.Items).InstalledAtUtc);

        var aggregates = await Context.ListSoftwareAsync(0, 10, "Notepad", classification: null, token);
        Assert.Contains(aggregates.Items, item => item.Name == "Notepad++" && item.DeviceCount >= 1);

        var stale = await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, collected.AddMinutes(-1), Software("Ignored", "1.0")),
            token);
        Assert.False(stale.Applied);

        var newer = await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, collected.AddMinutes(1), Software("7-Zip", "24.08")),
            token);
        Assert.True(newer.Applied);
        Assert.Equal("Notepad++", Assert.Single(newer.PreviousSoftware).Name);

        var replaced = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        var replacedSoftware = Assert.Single(replaced!.InstalledSoftware);
        Assert.Equal("7-Zip", replacedSoftware.Name);
        Assert.Null(replacedSoftware.InstalledAtUtc);
    }

    [Fact]
    public async Task Directed_uninstall_grant_is_returned_until_consumed_or_cancelled()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, new DateTimeOffset(2026, 9, 11, 10, 0, 0, TimeSpan.Zero), Software("7-Zip", "24")),
            token);

        var created = await Context.CreateDirectedUninstallRequestAsync(deviceCode, token);
        Assert.NotNull(created);
        Assert.Equal(UninstallGrant.Approved, created.Status);
        Assert.Equal(UninstallGrant.OriginAdmin, created.Origin);

        var command = await Context.GetDirectedUninstallCommandAsync(deviceCode, token);
        Assert.NotNull(command);
        Assert.Equal(created.Id, command.Id);
        Assert.False(string.IsNullOrWhiteSpace(command.Code));

        var listed = await Context.ListUninstallRequestsAsync(0, 10, deviceCode, token);
        var row = Assert.Single(listed.Items, item => item.Id == created.Id);
        Assert.Equal(UninstallGrant.OriginAdmin, row.Origin);
        Assert.Equal(UninstallGrant.Approved, row.Status);
        var device = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.True(row.PcId > 0);
        Assert.Equal(device!.PcId, row.PcId);

        Assert.True(await Context.CancelDirectedUninstallRequestAsync(created.Id, token));
        Assert.Null(await Context.GetDirectedUninstallCommandAsync(deviceCode, token));
    }

    [Fact]
    public async Task Blacklist_policy_records_violation_and_managed_license_source()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var torrent = Unique("uTorrent");
        var office = Unique("Microsoft 365");

        await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(
                torrent + "*",
                Publisher: null,
                VersionPattern: null,
                SoftwarePolicyClassification.Blacklist,
                "P2P 금지"),
            token);
        await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(
                office,
                Publisher: null,
                VersionPattern: null,
                SoftwarePolicyClassification.Managed,
                "회사 기본",
                DefaultLicenseSource: LicenseSourceNames.Company),
            token);

        var save = await Context.SaveSnapshotAsync(
            Snapshot(
                deviceCode,
                DateTimeOffset.UtcNow,
                Software(torrent + " 3.5", "3.5.5"),
                Software(office, "16.0")),
            token);
        Assert.True(save.Applied);
        Assert.Equal(torrent + " 3.5", Assert.Single(save.NewViolations).Software.Name);

        var violations = await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token);
        Assert.Equal(1, violations.TotalCount);
        var violation = Assert.Single(violations.Items);
        Assert.Equal(torrent + " 3.5", violation.SoftwareName);

        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.NotNull(detail);
        Assert.True(violation.PcId > 0);
        Assert.Equal(detail.PcId, violation.PcId);
        Assert.Equal(
            SoftwarePolicyClassificationNames.Black,
            detail.InstalledSoftware.Single(entry => entry.Name.StartsWith(torrent, StringComparison.Ordinal)).Classification);
        var managed = detail.InstalledSoftware.Single(entry => entry.Name == office);
        Assert.Equal(SoftwarePolicyClassificationNames.Managed, managed.Classification);
        Assert.Equal(LicenseSourceNames.Company, managed.LicenseSource);

        Assert.True(await Context.SetDeviceSoftwareLicenseSourceAsync(
            deviceCode, office, LicenseSourceNames.Byo, token));
        var overridden = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(
            LicenseSourceNames.Byo,
            overridden!.InstalledSoftware.Single(entry => entry.Name == office).LicenseSource);
        Assert.Equal(
            LicenseSourceNames.Byo,
            overridden.InstalledSoftware.Single(entry => entry.Name == office).LicenseSourceOverride);
    }

    [Fact]
    public async Task Software_classification_covers_the_product_name_and_keeps_a_version_policy()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var name = Unique("Office");

        await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(
                name,
                Publisher: null,
                VersionPattern: "1.*",
                SoftwarePolicyClassification.Blacklist,
                "old version"),
            token);

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, DateTimeOffset.UtcNow, Software(name, "1.2"), Software(name, "2.0")),
            token)).Applied);

        var saved = await Context.UpsertSoftwareClassificationAsync(
            name,
            new SoftwareClassificationWriteRequest(
                SoftwarePolicyClassification.Managed,
                Notes: "name wide"),
            token);
        Assert.Equal(SoftwarePolicyClassification.Managed, saved.Classification);
        Assert.True(string.IsNullOrEmpty(saved.VersionPattern));
        Assert.True(string.IsNullOrEmpty(saved.Publisher));

        var policies = await Context.ListPoliciesAsync(0, 20, name, classification: null, token);
        var exact = policies.Items.Where(item => item.ProductName == name).ToList();
        Assert.Contains(exact, item => item.VersionPattern == "1.*" && item.Classification == SoftwarePolicyClassification.Blacklist);
        Assert.Contains(exact, item => string.IsNullOrEmpty(item.VersionPattern) && item.Classification == SoftwarePolicyClassification.Managed);

        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        var installs = detail!.InstalledSoftware.Where(item => item.Name == name).ToList();
        Assert.Equal(SoftwarePolicyClassificationNames.Black, installs.Single(item => item.Version == "1.2").Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Managed, installs.Single(item => item.Version == "2.0").Classification);
    }

    [Fact]
    public async Task Regex_policy_recolors_the_named_versions_it_matches()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var family = Unique("Alzip");
        var oldName = family + " 10.94";
        var newName = family + " 12.13";
        var viewer = family + " Viewer";

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, DateTimeOffset.UtcNow, Software(oldName, "10.94"), Software(newName, "12.13"), Software(viewer, "1")),
            token)).Applied);

        await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(
                "re:^" + family + @" (10\.94|12\.13)$",
                Publisher: null,
                VersionPattern: null,
                SoftwarePolicyClassification.Blacklist,
                Notes: null),
            token);

        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(SoftwarePolicyClassificationNames.Black, detail!.InstalledSoftware.Single(item => item.Name == oldName).Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Black, detail.InstalledSoftware.Single(item => item.Name == newName).Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, detail.InstalledSoftware.Single(item => item.Name == viewer).Classification);
    }

    [Fact]
    public async Task DeleteDevice_removes_the_pc_and_its_current_inventory()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var software = "Notepad++";

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, new DateTimeOffset(2026, 9, 12, 8, 0, 0, TimeSpan.Zero), Software(software, "8.6")),
            token)).Applied);

        var listedBefore = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        var pcId = Assert.Single(listedBefore.Items).PcId;
        Assert.True(pcId > 0);
        Assert.True(await Context.DeleteDeviceAsync(pcId, token));
        Assert.False(await Context.DeleteDeviceAsync(pcId, token));

        var deleted = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Null(deleted);

        var listed = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        Assert.Equal(0, listed.TotalCount);
        Assert.Empty((await Context.ListSoftwareAsync(0, 10, software, classification: null, token)).Items);
    }

    [Fact]
    public async Task Heartbeat_updates_pc_and_clears_stale_notification_claim()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var heartbeatAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        await Context.SaveHeartbeatAsync(
            new AgentHeartbeat(deviceCode, "host-" + deviceCode, "Worker", "1.0.0", heartbeatAt, "Healthy"),
            token);

        var devices = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        Assert.Equal(heartbeatAt, Assert.Single(devices.Items).LastHeartbeatUtc);

        var cutoff = heartbeatAt.AddHours(24);
        var claimed = await Context.ClaimNewlyStaleHeartbeatsAsync(
            cutoff,
            heartbeatAt.AddHours(25),
            token);
        Assert.Contains(claimed, pc => pc.DeviceCode == deviceCode);

        var claimedAgain = await Context.ClaimNewlyStaleHeartbeatsAsync(
            cutoff,
            heartbeatAt.AddHours(26),
            token);
        Assert.DoesNotContain(claimedAgain, pc => pc.DeviceCode == deviceCode);

        var recoveredAt = heartbeatAt.AddHours(30);
        await Context.SaveHeartbeatAsync(
            new AgentHeartbeat(deviceCode, "host-" + deviceCode, "Worker", "1.0.1", recoveredAt, "Healthy"),
            token);
        var afterRecovery = await Context.ClaimNewlyStaleHeartbeatsAsync(
            recoveredAt.AddHours(-1),
            recoveredAt,
            token);
        Assert.DoesNotContain(afterRecovery, pc => pc.DeviceCode == deviceCode);
    }

    [Fact]
    public async Task ListSoftwareWithAssets_groups_pages_and_associates_distinct_devices()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var prefix = Unique("sw");
        var nameA = prefix + "-a";
        var nameB = prefix + "-b";
        var nullVersionPc = Unique("PC");
        var emptyVersionPc = Unique("PC");
        var duplicatePc = Unique("PC");
        var trailingSpacePc = Unique("PC");
        var assignedCode = Unique("ASSET");
        const string assignedHost = "asset-host";
        var collected = new DateTimeOffset(2026, 10, 8, 9, 0, 0, TimeSpan.Zero);

        await Context.SaveSnapshotAsync(
            Snapshot(nullVersionPc, collected, Software(nameA, null)),
            token);
        await Context.SaveSnapshotAsync(
            Snapshot(emptyVersionPc, collected, Software(nameA, "")),
            token);
        await Context.SaveSnapshotAsync(
            Snapshot(duplicatePc, collected, Software(nameB, "1.0"), Software(nameB, "1.0")),
            token);
        await Context.SaveSnapshotAsync(
            Snapshot(trailingSpacePc, collected, Software(nameB, "1.0 ")),
            token);
        Assert.Equal(
            DeviceProfileUpdateResult.Updated,
            await Context.UpdateDeviceProfileAsync(
                duplicatePc,
                new DeviceProfileWriteRequest(assignedHost, AdminNotes: null, assignedCode),
                token));

        var all = await Context.ListSoftwareWithAssetsAsync(0, 10, prefix, classification: null, token);
        Assert.Equal(3, all.TotalCount);
        Assert.Equal(3, all.Items.Count);

        var nullGroup = all.Items[0];
        Assert.Equal(nameA, nullGroup.Software.Name);
        Assert.Null(nullGroup.Software.Version);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, nullGroup.Software.Classification);
        Assert.Equal(1, nullGroup.Software.DeviceCount);
        var nullDevice = Assert.Single(nullGroup.Devices);
        Assert.Equal(nullVersionPc, nullDevice.DeviceCode);
        Assert.Equal("host-" + nullVersionPc, nullDevice.DeviceName);
        Assert.True(nullDevice.PcId > 0);

        var emptyGroup = all.Items[1];
        Assert.Equal(nameA, emptyGroup.Software.Name);
        Assert.Equal(string.Empty, emptyGroup.Software.Version);
        Assert.Equal(1, emptyGroup.Software.DeviceCount);
        var emptyDevice = Assert.Single(emptyGroup.Devices);
        Assert.Equal(emptyVersionPc, emptyDevice.DeviceCode);
        Assert.Equal("host-" + emptyVersionPc, emptyDevice.DeviceName);
        Assert.True(emptyDevice.PcId > 0);

        var grouped = all.Items[2];
        Assert.Equal(nameB, grouped.Software.Name);
        Assert.Equal("1.0", grouped.Software.Version?.TrimEnd());
        Assert.Equal(2, grouped.Software.DeviceCount);
        Assert.Equal([assignedCode, trailingSpacePc], grouped.Devices.Select(device => device.DeviceCode));
        Assert.Equal([assignedHost, "host-" + trailingSpacePc], grouped.Devices.Select(device => device.DeviceName));
        Assert.All(grouped.Devices, device => Assert.True(device.PcId > 0));

        var page = await Context.ListSoftwareWithAssetsAsync(1, 1, prefix, classification: null, token);
        Assert.Equal(3, page.TotalCount);
        var only = Assert.Single(page.Items);
        Assert.Equal(nameA, only.Software.Name);
        Assert.Equal(string.Empty, only.Software.Version);
        Assert.Equal(1, only.Software.DeviceCount);
        var onlyDevice = Assert.Single(only.Devices);
        Assert.Equal(emptyVersionPc, onlyDevice.DeviceCode);
        Assert.Equal("host-" + emptyVersionPc, onlyDevice.DeviceName);
        Assert.True(onlyDevice.PcId > 0);
    }

    [Fact]
    public async Task Worker_update_pin_upserts_and_seeds_once()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var serviceName = Unique("svc");
        var pin = new UpdateManifest(serviceName, "1.2.3", "https://updates.example/worker.zip", new string('a', 64), true, 10);
        Assert.Null(await Context.GetWorkerUpdatePinAsync(serviceName, token));
        Assert.True(await Context.SeedWorkerUpdatePinIfEmptyAsync(pin, token));
        Assert.False(await Context.SeedWorkerUpdatePinIfEmptyAsync(pin, token));

        var updated = pin with { Version = "1.2.4", RequireAuthenticode = false };
        var stored = await Context.UpsertWorkerUpdatePinAsync(updated, token);
        Assert.Equal("1.2.4", stored.Version);
        Assert.False(stored.RequireAuthenticode);
        Assert.Equal("1.2.4", (await Context.GetWorkerUpdatePinAsync(serviceName, token))!.Version);
    }

    [Fact]
    public async Task User_message_enqueue_broadcast_and_consume()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, DateTimeOffset.UtcNow, Software("Notepad", "1")),
            token);

        var enqueued = await Context.EnqueueUserMessageAsync(deviceCode, "Hello", "Body", token);
        Assert.NotNull(enqueued);
        var pending = await Context.ListPendingUserMessagesAsync(deviceCode, 5, token);
        Assert.Contains(pending, message => message.Id == enqueued.Command.Id);
        Assert.True(await Context.ConsumeUserMessageAsync(enqueued.Command.Id, deviceCode, token));

        var broadcast = await Context.BroadcastUserMessagesAsync("All", "Notice", token);
        Assert.Contains(broadcast, item => item.DeviceAliases.Contains(deviceCode, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Software_removal_rejects_a_mismatch_keeps_one_active_request_and_expires()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var name = Unique("Widget");
        var blocked = Removable(name, SoftwareRemovalModes.None);
        await Context.SaveSnapshotAsync(Snapshot(deviceCode, DateTimeOffset.UtcNow, blocked), token);
        var blockedRequest = new SoftwareRemovalCreateRequest(blocked.ProductKey!, blocked.RegistryView!, blocked.DiscoveryScope, blocked.Name);
        Assert.Equal(
            SoftwareRemovalCreateOutcome.SoftwareMissing,
            (await Context.CreateSoftwareRemovalAsync(deviceCode, blockedRequest, token)).Outcome);
        Assert.Equal(
            SoftwareRemovalCreateOutcome.DeviceMissing,
            (await Context.CreateSoftwareRemovalAsync(Unique("missing"), blockedRequest, token)).Outcome);

        var installed = Removable(name, SoftwareRemovalModes.Visible);
        await Context.SaveSnapshotAsync(Snapshot(deviceCode, DateTimeOffset.UtcNow.AddMinutes(1), installed), token);
        var request = new SoftwareRemovalCreateRequest(installed.ProductKey!, installed.RegistryView!, installed.DiscoveryScope, installed.Name);
        var mismatch = request with { ProductKey = "other-key" };
        Assert.Equal(
            SoftwareRemovalCreateOutcome.SoftwareMissing,
            (await Context.CreateSoftwareRemovalAsync(deviceCode, mismatch, token)).Outcome);

        var created = await Context.CreateSoftwareRemovalAsync(deviceCode, request, token);
        Assert.Equal(SoftwareRemovalCreateOutcome.Created, created.Outcome);
        Assert.Equal(
            SoftwareRemovalCreateOutcome.Conflict,
            (await Context.CreateSoftwareRemovalAsync(deviceCode, request, token)).Outcome);
        Assert.True(await Context.CancelSoftwareRemovalAsync(created.Enqueued!.Command.Id, deviceCode, token));

        var again = await Context.CreateSoftwareRemovalAsync(deviceCode, request, token);
        Assert.Equal(SoftwareRemovalCreateOutcome.Created, again.Outcome);
        await Context.ExpireSoftwareRemovalsAsync(deviceCode, DateTimeOffset.UtcNow.AddDays(8), token);
        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        var expired = Assert.Single(detail!.SoftwareRemovals!, item => item.Id == again.Enqueued!.Command.Id);
        Assert.Equal(SoftwareRemovalGrant.Expired, expired.Status);
        var active = await Context.CreateSoftwareRemovalAsync(deviceCode, request, token);
        Assert.Equal(SoftwareRemovalCreateOutcome.Created, active.Outcome);
        Assert.True(await Context.ConsumeSoftwareRemovalAsync(active.Enqueued!.Command.Id, deviceCode, token));
        await Context.ExpireSoftwareRemovalsAsync(deviceCode, DateTimeOffset.UtcNow.AddHours(1), token);
        detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        var running = Assert.Single(detail!.SoftwareRemovals!, item => item.Id == active.Enqueued.Command.Id);
        Assert.Equal(SoftwareRemovalGrant.Running, running.Status);
        Assert.Null(running.ResultMessage);
    }

    [Fact]
    public async Task Same_asset_code_with_a_new_key_keeps_the_previous_installation()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var firstCollected = new DateTimeOffset(2026, 10, 2, 1, 0, 0, TimeSpan.Zero);
        var firstKey = "first-key-" + deviceCode;
        var secondKey = "second-key-" + deviceCode;
        var oldSoftware = "Old-" + deviceCode;
        var newSoftware = "New-" + deviceCode;

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, firstCollected, firstKey, Software(oldSoftware, "1")),
            token)).Applied);
        var installedAt = new DateTimeOffset(2026, 10, 2, 1, 5, 0, TimeSpan.Zero);
        await Context.BindDeviceEnrollmentAsync(deviceCode, null, firstKey, "{}", "id-old-" + deviceCode, token, installedAt);

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, firstCollected.AddHours(-3), secondKey, Software(newSoftware, "2")),
            token)).Applied);

        var listed = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        Assert.Equal(2, listed.TotalCount);
        Assert.Contains(listed.Items, device => device.SupersededAtUtc is not null && device.InstalledAtUtc == installedAt);
        Assert.Contains(listed.Items, device => device.SupersededAtUtc is null && device.InstalledAtUtc is null);

        var current = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(newSoftware, Assert.Single(current!.InstalledSoftware).Name);
        Assert.Null(current.SupersededAtUtc);

        var previous = await Context.GetDeviceAsync("id-old-" + deviceCode, classification: null, token);
        Assert.Equal(oldSoftware, Assert.Single(previous!.InstalledSoftware).Name);
        Assert.NotNull(previous.SupersededAtUtc);
        Assert.Equal(installedAt, previous.InstalledAtUtc);

        await Context.BindDeviceEnrollmentAsync(
            deviceCode, null, secondKey, "{}", "id-new-" + deviceCode, token, installedAt.AddHours(4));
        await Context.BindDeviceEnrollmentAsync(
            deviceCode, null, secondKey, "{}", "id-new-" + deviceCode, token, installedAt.AddHours(8));
        current = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(installedAt.AddHours(4), current!.InstalledAtUtc);
        Assert.Equal("id-new-" + deviceCode, current.DeviceId);

        var oldOnly = await Context.ListSoftwareAsync(0, 10, oldSoftware, classification: null, token);
        Assert.DoesNotContain(oldOnly.Items, item => item.Name == oldSoftware && item.DeviceCount > 0);
        var currentSoftware = await Context.ListSoftwareAsync(0, 10, newSoftware, classification: null, token);
        Assert.Contains(currentSoftware.Items, item => item.Name == newSoftware && item.DeviceCount >= 1);

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, firstCollected.AddHours(5), secondKey, Software(newSoftware, "3")),
            token)).Applied);
        listed = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        Assert.Equal(2, listed.TotalCount);

        var previousId = listed.Items.Single(device => device.SupersededAtUtc is not null).PcId;
        var currentId = listed.Items.Single(device => device.SupersededAtUtc is null).PcId;
        Assert.True(previousId > 0);
        Assert.True(currentId > 0);
        Assert.NotEqual(previousId, currentId);
        var installations = await Context.ListDeviceInstallationsAsync(previousId, token);
        Assert.Equal(2, installations.Count);
        Assert.Contains(installations, item => item.PcId == currentId && item.SupersededAtUtc is null);
        Assert.Contains(installations, item => item.PcId == previousId && item.SupersededAtUtc is not null);

        Assert.True(await Context.DeleteDeviceAsync(previousId, token));
        listed = await Context.ListDevicesAsync(0, 10, deviceCode, staleAfterHours: null, token);
        var remaining = Assert.Single(listed.Items);
        Assert.Equal(currentId, remaining.PcId);
        Assert.Null(remaining.SupersededAtUtc);
        current = await Context.GetDeviceByIdAsync(currentId, classification: null, token);
        Assert.Equal(newSoftware, Assert.Single(current!.InstalledSoftware).Name);
        Assert.Null(await Context.GetDeviceByIdAsync(previousId, classification: null, token));
        Assert.False(await Context.DeleteDeviceAsync(previousId, token));
    }

    [Fact]
    public async Task DeleteDevice_removes_that_pcs_violation_and_leaves_another_pc()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var removedCode = Unique("PC");
        var keptCode = Unique("PC");
        var software = Unique("BadApp");
        var collected = new DateTimeOffset(2026, 10, 2, 8, 0, 0, TimeSpan.Zero);

        await Context.CreatePolicyAsync(Blacklist(software), token);
        Assert.True((await Context.SaveSnapshotAsync(Snapshot(removedCode, collected, Software(software, "1")), token)).Applied);
        Assert.True((await Context.SaveSnapshotAsync(Snapshot(keptCode, collected, Software(software, "1")), token)).Applied);

        var removed = await Context.GetDeviceAsync(removedCode, classification: null, token);
        Assert.NotNull(removed);
        Assert.True(await Context.DeleteDeviceAsync(removed.PcId, token));

        Assert.Equal(0, (await Context.ListViolationsAsync(0, 10, removedCode, since: null, token)).TotalCount);
        var kept = await Context.ListViolationsAsync(0, 10, keptCode, since: null, token);
        Assert.Equal(software, Assert.Single(kept.Items).SoftwareName);
    }

    [Fact]
    public async Task Snapshot_drops_a_removed_programs_violation_without_a_new_detection()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var droppedCode = Unique("PC");
        var keptCode = Unique("PC");
        var software = Unique("BadApp");
        var keptSoftware = Unique("Keep");
        var first = new DateTimeOffset(2026, 10, 3, 8, 0, 0, TimeSpan.Zero);

        await Context.CreatePolicyAsync(Blacklist(software), token);
        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(droppedCode, first, Software(software, "1"), Software(keptSoftware, "1")),
            token)).Applied);
        Assert.True((await Context.SaveSnapshotAsync(Snapshot(keptCode, first, Software(software, "1")), token)).Applied);

        var second = await Context.SaveSnapshotAsync(Snapshot(droppedCode, first.AddHours(1), Software(keptSoftware, "1")), token);
        Assert.True(second.Applied);
        Assert.Empty(second.NewViolations);
        Assert.Equal(0, (await Context.ListViolationsAsync(0, 10, droppedCode, since: null, token)).TotalCount);
        Assert.Equal(software, Assert.Single((await Context.ListViolationsAsync(0, 10, keptCode, since: null, token)).Items).SoftwareName);
    }

    [Fact]
    public async Task RemoveRowsLeftByDeletedPcs_drops_orphans_and_uninstalled_program_violations_only()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var orphanCode = Unique("PC");
        var uninstalledCode = Unique("PC");
        var keptCode = Unique("PC");
        var orphanSoftware = Unique("BadApp");
        var uninstalledSoftware = Unique("BadApp");
        var keptSoftware = Unique("BadApp");
        var collected = new DateTimeOffset(2026, 10, 4, 8, 0, 0, TimeSpan.Zero);

        await Context.CreatePolicyAsync(Blacklist(orphanSoftware), token);
        await Context.CreatePolicyAsync(Blacklist(uninstalledSoftware), token);
        await Context.CreatePolicyAsync(Blacklist(keptSoftware), token);
        Assert.True((await Context.SaveSnapshotAsync(Snapshot(orphanCode, collected, Software(orphanSoftware, "1")), token)).Applied);
        Assert.True((await Context.SaveSnapshotAsync(Snapshot(uninstalledCode, collected, Software(uninstalledSoftware, "1")), token)).Applied);
        Assert.True((await Context.SaveSnapshotAsync(Snapshot(keptCode, collected, Software(keptSoftware, "1")), token)).Applied);

        Assert.True(await Context.SetDeviceSoftwareLicenseSourceAsync(orphanCode, orphanSoftware, LicenseSourceNames.Company, token));
        Assert.NotNull(await Context.CreateUninstallRequestAsync(orphanCode, token));
        Assert.NotNull(await Context.EnqueueUserMessageAsync(orphanCode, "notice", "body", token));
        var heartbeatAt = collected.AddHours(-30);
        await Context.SaveHeartbeatAsync(
            new AgentHeartbeat(orphanCode, "host-" + orphanCode, "Worker", "1.0.0", heartbeatAt, "Healthy"),
            token);
        var claimed = await Context.ClaimNewlyStaleHeartbeatsAsync(heartbeatAt.AddHours(24), heartbeatAt.AddHours(25), token);
        Assert.Contains(claimed, pc => pc.DeviceCode == orphanCode);

        var orphan = await Context.GetDeviceAsync(orphanCode, classification: null, token);
        var uninstalled = await Context.GetDeviceAsync(uninstalledCode, classification: null, token);
        Assert.NotNull(orphan);
        Assert.NotNull(uninstalled);
        await Context.DeleteInstalledSoftwareAsync(uninstalled.PcId, token);
        Assert.Equal(uninstalledSoftware, Assert.Single((await Context.ListViolationsAsync(0, 10, uninstalledCode, since: null, token)).Items).SoftwareName);

        var orphanRows = await Context.CountPcChildRowsAsync(orphan.PcId, token);
        Assert.True(orphanRows >= 6);
        await Context.DeletePcKeepingChildRowsAsync(orphan.PcId, token);

        var removed = await Context.RemoveRowsLeftByDeletedPcsAsync(token);
        Assert.True(removed >= orphanRows);
        Assert.Equal(0, await Context.CountPcChildRowsAsync(orphan.PcId, token));
        Assert.Equal(0, (await Context.ListViolationsAsync(0, 10, uninstalledCode, since: null, token)).TotalCount);
        Assert.Equal(keptSoftware, Assert.Single((await Context.ListViolationsAsync(0, 10, keptCode, since: null, token)).Items).SoftwareName);
        Assert.Equal(0, await Context.RemoveRowsLeftByDeletedPcsAsync(token));
    }

    [Fact]
    public async Task Policy_edits_recolor_installs_and_sync_violations_immediately()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var otherCode = Unique("PC");
        var name = Unique("Office");
        var other = Unique("Editor");
        var collected = DateTimeOffset.UtcNow;

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, collected, Software(name, "1.2"), Software(name, "2.0"), Software(other, "1")),
            token)).Applied);
        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(otherCode, collected, Software(name, "1.2")),
            token)).Applied);

        var preview = await Context.PreviewPolicyAsync(
            new SoftwarePolicyPreviewRequest(name, null, "1.*", SoftwarePolicyClassification.Blacklist, null),
            token);
        Assert.Equal(2, preview.MatchingInstallCount);
        Assert.Equal(2, preview.MatchingDeviceCount);
        Assert.Equal(1, preview.MatchingProductCount);
        Assert.Equal(2, preview.ChosenInstallCount);

        var created = await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(name, null, "1.*", SoftwarePolicyClassification.Blacklist, "old"),
            token);

        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(SoftwarePolicyClassificationNames.Black, Install(detail, name, "1.2").Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, Install(detail, name, "2.0").Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, Install(detail, other, "1").Classification);
        Assert.Equal(name, Assert.Single((await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token)).Items).SoftwareName);

        await Context.UpdatePolicyAsync(
            created.Id,
            new SoftwarePolicyWriteRequest(name, null, null, SoftwarePolicyClassification.Whitelist, "cleared"),
            token);
        detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(SoftwarePolicyClassificationNames.White, Install(detail, name, "1.2").Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.White, Install(detail, name, "2.0").Classification);
        Assert.Equal(0, (await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token)).TotalCount);
        Assert.Equal(0, (await Context.ListViolationsAsync(0, 10, otherCode, since: null, token)).TotalCount);

        var blocked = await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(other, null, null, SoftwarePolicyClassification.Blacklist, null),
            token);
        detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(SoftwarePolicyClassificationNames.Black, Install(detail, other, "1").Classification);
        Assert.Equal(other, Assert.Single((await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token)).Items).SoftwareName);

        Assert.True(await Context.DeletePolicyAsync(blocked.Id, token));
        detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, Install(detail, other, "1").Classification);
        Assert.Equal(0, (await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token)).TotalCount);
    }

    [Fact]
    public async Task Version_narrowing_keeps_the_violation_for_the_version_that_still_matches()
    {
        EnsureAvailable();
        var token = TestContext.Current.CancellationToken;
        var deviceCode = Unique("PC");
        var name = Unique("Office");

        Assert.True((await Context.SaveSnapshotAsync(
            Snapshot(deviceCode, DateTimeOffset.UtcNow, Software(name, "1.2"), Software(name, "2.0")),
            token)).Applied);
        var created = await Context.CreatePolicyAsync(
            new SoftwarePolicyWriteRequest(name, null, null, SoftwarePolicyClassification.Blacklist, null),
            token);
        Assert.Equal(1, (await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token)).TotalCount);

        await Context.UpdatePolicyAsync(
            created.Id,
            new SoftwarePolicyWriteRequest(name, null, "1.*", SoftwarePolicyClassification.Blacklist, null),
            token);

        var detail = await Context.GetDeviceAsync(deviceCode, classification: null, token);
        Assert.Equal(SoftwarePolicyClassificationNames.Black, Install(detail, name, "1.2").Classification);
        Assert.Equal(SoftwarePolicyClassificationNames.Unclassified, Install(detail, name, "2.0").Classification);
        var violation = Assert.Single((await Context.ListViolationsAsync(0, 10, deviceCode, since: null, token)).Items);
        Assert.Equal(name, violation.SoftwareName);
        Assert.Equal("1.2", violation.SoftwareVersion);
    }

    private static InstalledSoftwareEntry Install(DeviceDetail? detail, string name, string version)
    {
        if (detail is null)
        {
            throw new InvalidOperationException("The device was not stored.");
        }

        return detail.InstalledSoftware.Single(item => item.Name == name && item.Version == version);
    }

    protected static string Unique(string prefix) => prefix + "-" + Guid.NewGuid().ToString("N")[..12];

    protected static InventoryIngestionRequest Snapshot(
        string deviceCode,
        DateTimeOffset collectedAt,
        params InstalledSoftwareEntry[] software) =>
        Snapshot(deviceCode, collectedAt, devicePublicKey: null, software);

    protected static InventoryIngestionRequest Snapshot(
        string deviceCode,
        DateTimeOffset collectedAt,
        string? devicePublicKey,
        params InstalledSoftwareEntry[] software) =>
        new(
            new PcIdentity(deviceCode, "host-" + deviceCode, "WORKGROUP", "Windows 11 Pro", "1.0.0", DevicePublicKey: devicePublicKey),
            software,
            collectedAt);

    protected static InstalledSoftwareEntry Software(string name, string? version, DateTimeOffset? installedAtUtc = null) =>
        new(name, version, "Publisher", @"C:\Program Files\" + name, "HKLM Uninstall", "UninstallRegistry", InstalledAtUtc: installedAtUtc);

    private static InstalledSoftwareEntry Removable(string name, string mode) =>
        new(
            name,
            "1.2",
            "Publisher",
            @"C:\Program Files\" + name,
            "Machine",
            "Registry.Uninstall",
            ProductKey: "WidgetKey",
            RegistryView: SoftwareRemovalViews.Registry64,
            RemovalMode: mode);

    private static SoftwarePolicyWriteRequest Blacklist(string productName) =>
        new(productName, Publisher: null, VersionPattern: null, SoftwarePolicyClassification.Blacklist, Notes: null);
}
