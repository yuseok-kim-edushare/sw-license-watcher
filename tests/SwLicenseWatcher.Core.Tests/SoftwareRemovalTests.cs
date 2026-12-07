using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Core.Tests;

public class SoftwareRemovalTests
{
    private static readonly Guid Product = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public void Classify_builds_a_visible_msi_command_without_quiet_switches()
    {
        var decision = SoftwareRemovalClassifier.Classify(
            @"MsiExec.exe /I{11111111-2222-3333-4444-555555555555} /qn",
            null,
            1,
            "{11111111-2222-3333-4444-555555555555}");

        Assert.Equal(SoftwareRemovalModes.Visible, decision.Mode);
        Assert.Equal("msiexec.exe", decision.Command!.FileName);
        Assert.Equal($"/x {Product:B} /norestart", decision.Command.Arguments);
        Assert.DoesNotContain("/qn", decision.Command.Arguments, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/quiet", decision.Command.Arguments, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Classify_normalizes_an_uninstall_string_that_is_msiexec()
    {
        var decision = SoftwareRemovalClassifier.Classify(
            @"C:\Windows\System32\msiexec.exe /x {11111111-2222-3333-4444-555555555555} /quiet",
            null,
            0,
            "Vendor App");

        Assert.Equal(SoftwareRemovalModes.Visible, decision.Mode);
        Assert.Equal($"/x {Product:B} /norestart", decision.Command!.Arguments);
    }

    [Fact]
    public void Classify_prefers_the_interactive_string_over_a_quiet_string()
    {
        var decision = SoftwareRemovalClassifier.Classify(
            @"""C:\Program Files\App\uninstall.exe""",
            @"""C:\Program Files\App\uninstall.exe"" /SILENT",
            null,
            "App");

        Assert.Equal(SoftwareRemovalModes.Visible, decision.Mode);
        Assert.Equal(@"C:\Program Files\App\uninstall.exe", decision.Command!.FileName);
        Assert.Equal("", decision.Command.Arguments);
    }

    [Fact]
    public void Classify_marks_a_silent_only_command_as_quiet()
    {
        var decision = SoftwareRemovalClassifier.Classify(
            null,
            @"""C:\Program Files\App\unins000.exe"" /VERYSILENT",
            null,
            "App");

        Assert.Equal(SoftwareRemovalModes.QuietOnly, decision.Mode);
        Assert.Equal(@"C:\Program Files\App\unins000.exe", decision.Command!.FileName);
        Assert.Equal("/VERYSILENT", decision.Command.Arguments);
    }

    [Theory]
    [InlineData(@"msiexec /i {11111111-2222-3333-4444-555555555555}")]
    [InlineData(@"msiexec /x {11111111-2222-3333-4444-555555555555} https://example.test/x")]
    [InlineData(@"cmd.exe /c rmdir C:\App")]
    [InlineData(@"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe -File x.ps1")]
    [InlineData(@"uninstall.exe /S")]
    [InlineData(@"C:\Program Files\App\uninstall.exe http://example.test/remove")]
    public void TryParse_rejects_install_urls_interpreters_and_relative_names(string command)
    {
        Assert.False(SoftwareRemovalCommands.TryParse(command, out var parsed, out _));
        Assert.Null(parsed);
    }

    [Fact]
    public void Launch_uses_runas_for_machine_scope_and_retries_open_after_740()
    {
        Assert.Equal(SoftwareRemovalLaunch.RunAsVerb, SoftwareRemovalLaunch.InitialVerb("Machine"));
        Assert.Equal(SoftwareRemovalLaunch.OpenVerb, SoftwareRemovalLaunch.InitialVerb("User"));
        Assert.Equal(SoftwareRemovalLaunch.OpenVerb, SoftwareRemovalLaunch.InitialVerb("User:S-1-5-21-1"));
        Assert.True(SoftwareRemovalLaunch.ShouldRetryWithRunAs(SoftwareRemovalLaunch.OpenVerb, SoftwareRemovalLaunch.ErrorElevationRequired));
        Assert.False(SoftwareRemovalLaunch.ShouldRetryWithRunAs(SoftwareRemovalLaunch.RunAsVerb, SoftwareRemovalLaunch.ErrorElevationRequired));
        Assert.False(SoftwareRemovalLaunch.ShouldRetryWithRunAs(SoftwareRemovalLaunch.OpenVerb, SoftwareRemovalLaunch.ErrorCancelled));
    }

    [Fact]
    public void SelectSession_targets_the_matching_sid_or_the_console_session()
    {
        var sessions = new SoftwareRemovalSession[]
        {
            new(1, "S-1-5-21-1"),
            new(2, "S-1-5-21-2")
        };

        Assert.Equal(2u, SoftwareRemovalLaunch.SelectSession("User:S-1-5-21-2", 1, sessions));
        Assert.Null(SoftwareRemovalLaunch.SelectSession("User:S-1-5-21-9", 1, sessions));
        Assert.Equal(1u, SoftwareRemovalLaunch.SelectSession("Machine", 1, sessions));
        Assert.Null(SoftwareRemovalLaunch.SelectSession("Machine", 4, sessions));
        Assert.Null(SoftwareRemovalLaunch.SelectSession("User", 0xFFFFFFFF, sessions));
    }

    [Fact]
    public void Matches_requires_the_granted_identity()
    {
        var command = new SoftwareRemovalCommand(@"C:\Program Files\App\uninstall.exe", "");
        var target = new SoftwareRemovalTarget(
            "Widget",
            "1.0",
            "Acme",
            "{11111111-2222-3333-4444-555555555555}",
            SoftwareRemovalViews.Registry64,
            "Machine",
            SoftwareRemovalModes.Visible,
            command);
        var grant = new AgentSoftwareRemovalCommand(
            4,
            target.ProductKey,
            target.RegistryView,
            target.DiscoveryScope,
            target.Name,
            target.Version,
            target.Publisher,
            target.RemovalMode);

        Assert.True(SoftwareRemovalIdentity.Matches(grant, target));
        Assert.False(SoftwareRemovalIdentity.Matches(grant with { Name = "Other" }, target));
        Assert.False(SoftwareRemovalIdentity.Matches(grant with { RemovalMode = SoftwareRemovalModes.QuietOnly }, target));
        Assert.False(SoftwareRemovalIdentity.Matches(grant, target with { RemovalMode = SoftwareRemovalModes.None, Command = null }));
    }
}
