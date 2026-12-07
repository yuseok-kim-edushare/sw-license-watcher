namespace SwLicenseWatcher.Setup.Core;

public static class CompanySetupPackage
{
    public static void CreateFromDirectory(
        string extractedRoot,
        string serverBaseUrl,
        string agentToken,
        string? sourceRepositoryUrl,
        string outputExePath)
    {
        if (!PackagerPaths.TryDiscover(extractedRoot, out var bundle, out _) || !bundle.CanPack)
        {
            throw new InvalidOperationException(
                "The cached installer package is missing the launcher, setup UI, or agent folders.");
        }

        if (AttachedPayload.HasPayload(bundle.LauncherStubPath!))
        {
            throw new InvalidOperationException("The launcher stub already has a payload.");
        }

        new CompanyPackager().Build(
            serverBaseUrl,
            agentToken,
            bundle.LauncherStubPath!,
            bundle.SetupUiPath!,
            bundle.WorkerDirectory!,
            bundle.WatchdogDirectory!,
            outputExePath,
            sourceRepositoryUrl);
    }
}
