namespace SwLicenseWatcher.Setup.Core;

public sealed class CompanySettings
{
    public string ServerBaseUrl { get; set; } = string.Empty;

    public string AgentToken { get; set; } = string.Empty;

    public string Version { get; set; } = string.Empty;

    public string SourceRepositoryUrl { get; set; } = string.Empty;
}
