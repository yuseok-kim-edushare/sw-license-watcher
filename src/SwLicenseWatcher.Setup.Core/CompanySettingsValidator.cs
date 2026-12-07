using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Setup.Core;

public static class CompanySettingsValidator
{
    public const int MinimumTokenLength = 32;

    public static bool TryValidate(CompanySettings? settings, out string error)
    {
        error = string.Empty;
        if (settings is null)
        {
            error = "company.json is missing.";
            return false;
        }

        if (!TryValidateServerBaseUrl(settings.ServerBaseUrl, out error))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(settings.AgentToken) || settings.AgentToken.Trim().Length < MinimumTokenLength)
        {
            error = $"AgentToken must contain at least {MinimumTokenLength} characters.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(settings.Version))
        {
            error = "Version is required.";
            return false;
        }

        if (!TryValidateSourceRepositoryUrl(settings.SourceRepositoryUrl, out error))
        {
            return false;
        }

        return true;
    }

    public static bool TryValidateServerBaseUrl(string? serverBaseUrl, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(serverBaseUrl))
        {
            error = "ServerBaseUrl is required.";
            return false;
        }

        var trimmed = serverBaseUrl.Trim();
        if (trimmed.Contains('\r') || trimmed.Contains('\n') ||
            !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            error = "ServerBaseUrl must be an absolute URL.";
            return false;
        }

        var https = uri.Scheme == Uri.UriSchemeHttps;
        var httpLoopback = uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback;
        if (!https && !httpLoopback)
        {
            error = "ServerBaseUrl must use HTTPS (HTTP is allowed only for loopback diagnostics).";
            return false;
        }

        return true;
    }

    public static bool TryValidateSourceRepositoryUrl(string? url, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(url))
        {
            return true;
        }

        if (!GitHubRepositoryLink.TryNormalize(url, out _))
        {
            error = "SourceRepositoryUrl must be an https://github.com/owner/repository URL.";
            return false;
        }

        return true;
    }

    public static CompanySettings Normalize(CompanySettings settings)
    {
        var sourceRepositoryUrl = string.Empty;
        if (!string.IsNullOrWhiteSpace(settings.SourceRepositoryUrl) &&
            GitHubRepositoryLink.TryNormalize(settings.SourceRepositoryUrl, out var normalized))
        {
            sourceRepositoryUrl = normalized;
        }

        return new CompanySettings
        {
            ServerBaseUrl = settings.ServerBaseUrl.Trim(),
            AgentToken = settings.AgentToken.Trim(),
            Version = settings.Version.Trim(),
            SourceRepositoryUrl = sourceRepositoryUrl
        };
    }
}
