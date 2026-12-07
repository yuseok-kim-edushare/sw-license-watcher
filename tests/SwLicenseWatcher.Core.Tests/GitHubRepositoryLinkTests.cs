using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Core.Tests;

public class GitHubRepositoryLinkTests
{
    [Theory]
    [InlineData("Contoso", "sw-license-watcher", "https://github.com/Contoso/sw-license-watcher")]
    [InlineData("a.b", "repo_1", "https://github.com/a.b/repo_1")]
    public void TryCreate_accepts_a_repository_slug(string owner, string repository, string expected)
    {
        Assert.True(GitHubRepositoryLink.TryCreate(owner, repository, out var url));
        Assert.Equal(expected, url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("owner/repo")]
    [InlineData("has space")]
    public void TryCreate_rejects_an_unsafe_segment(string owner)
    {
        Assert.False(GitHubRepositoryLink.TryCreate(owner, "repo", out _));
    }

    [Fact]
    public void TryNormalize_keeps_the_repository_path_and_drops_a_trailing_slash()
    {
        Assert.True(GitHubRepositoryLink.TryNormalize(
            "https://github.com/Contoso/sw-license-watcher/",
            out var url));
        Assert.Equal("https://github.com/Contoso/sw-license-watcher", url);
        Assert.False(GitHubRepositoryLink.TryNormalize("https://github.com/Contoso/sw-license-watcher/issues", out _));
        Assert.False(GitHubRepositoryLink.TryNormalize("http://github.com/Contoso/sw-license-watcher", out _));
    }
}
