namespace SwLicenseWatcher.Core;

public static class GitHubRepositoryLink
{
    public static bool TryCreate(string? owner, string? repository, out string url)
    {
        url = string.Empty;
        if (!IsSegment(owner) || !IsSegment(repository))
        {
            return false;
        }

        url = "https://github.com/" + owner + "/" + repository;
        return true;
    }

    public static bool TryNormalize(string? url, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(url) ||
            !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment) ||
            !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        return TryCreate(parts[0], parts[1], out normalized);
    }

    private static bool IsSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 100 || value is "." or "..")
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.')
            {
                return false;
            }
        }

        return true;
    }
}
