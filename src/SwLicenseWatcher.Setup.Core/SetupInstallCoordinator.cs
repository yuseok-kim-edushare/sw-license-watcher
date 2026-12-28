namespace SwLicenseWatcher.Setup.Core;

public enum SetupInstallKind
{
    Fresh,
    Upgrade,
    FreshFallback
}

public sealed record SetupInstallOutcome(
    SetupInstallKind Kind,
    string DeviceCode,
    string? FallbackReason);

public sealed class SetupInstallCoordinator
{
    private readonly AgentSetupOrchestrator _setup;

    public SetupInstallCoordinator(AgentSetupOrchestrator setup)
    {
        _setup = setup;
    }

    public ExistingAgentInstallation DetectExistingInstallation() =>
        _setup.DetectExistingInstallation();

    public async Task<SetupInstallOutcome> InstallAsync(
        CompanySettings settings,
        string payloadDirectory,
        string deviceCode,
        string? sourceExePath,
        InPlaceUpgradeAuthorizer? upgradeAuthorizer,
        IProgress<string>? progress,
        CancellationToken cancellationToken)
    {
        _setup.EnsureCanChangeMachine();
        var existing = _setup.DetectExistingInstallation();
        if (!existing.IsPresent)
        {
            progress?.Report("설치하는 중입니다...");
            CompleteInstall(settings, payloadDirectory, deviceCode, sourceExePath);
            return new SetupInstallOutcome(SetupInstallKind.Fresh, deviceCode, null);
        }

        try
        {
            if (existing.RequiresServerKeyAuthorization)
            {
                if (upgradeAuthorizer is null)
                {
                    throw new InvalidOperationException("업그레이드 확인을 준비하지 못했습니다.");
                }

                progress?.Report("서버에서 장치 키를 확인하는 중입니다...");
                await upgradeAuthorizer.AuthorizeAsync(existing, deviceCode, cancellationToken);
            }

            progress?.Report(settings.Version + " 으로 업그레이드하는 중입니다...");
            CompleteInstall(settings, payloadDirectory, deviceCode, sourceExePath);
            return new SetupInstallOutcome(SetupInstallKind.Upgrade, deviceCode, null);
        }
        catch (Exception ex) when (ex is not UnauthorizedAccessException and not OperationCanceledException)
        {
            progress?.Report("업그레이드 경로를 사용할 수 없어 새로 설치합니다...");
            InstallAsFresh(settings, payloadDirectory, deviceCode, sourceExePath);
            return new SetupInstallOutcome(SetupInstallKind.FreshFallback, deviceCode, ex.Message);
        }
    }

    private void CompleteInstall(
        CompanySettings settings,
        string payloadDirectory,
        string deviceCode,
        string? sourceExePath)
    {
        _setup.Install(settings, payloadDirectory, deviceCode, sourceExePath);
        _setup.OverwriteInstalledVersion(settings.Version);
    }

    private void InstallAsFresh(
        CompanySettings settings,
        string payloadDirectory,
        string deviceCode,
        string? sourceExePath)
    {
        try
        {
            _setup.Uninstall(removeState: false);
        }
        catch (Exception ex) when (ex is not UnauthorizedAccessException)
        {
            // Broken services or leftover files should not block a fresh install retry.
        }

        CompleteInstall(settings, payloadDirectory, deviceCode, sourceExePath);
    }
}
