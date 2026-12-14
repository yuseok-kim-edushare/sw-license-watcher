using Microsoft.JSInterop;
using SwLicenseWatcher.Admin.Services;

namespace SwLicenseWatcher.Admin.Tests;

public class DownloadFileTests
{
    [Fact]
    public void DescribeFailure_reads_the_api_error_and_a_dropped_transfer()
    {
        Assert.Equal(
            "The installer package for this version is not cached.",
            AdminApiClient.DescribeFailure(
                404,
                """{"error":"The installer package for this version is not cached."}"""));
        Assert.Equal(
            "파일을 받는 동안 연결이 끊겼습니다. 다시 받아 주세요.",
            AdminApiClient.DescribeFailure(0, null));
        Assert.Equal(
            "인증에 실패했습니다. 관리자 토큰 또는 JWT를 다시 입력하세요.",
            AdminApiClient.DescribeFailure(401, "ignored"));
    }

    [Fact]
    public async Task DownloadFileAsync_fetches_the_api_origin_in_the_browser()
    {
        var js = new RecordingJs("ok");
        var tokens = new TokenStore(js);
        await tokens.SetAsync("secret-token");
        using var http = new HttpClient { BaseAddress = new Uri("https://telemetry.example/admin/") };
        var api = new AdminApiClient(http, js, tokens);

        await api.DownloadFileAsync(
            "/api/updates/installer/setup/0.4.6",
            "SwLicenseWatcher-Setup.exe",
            TestContext.Current.CancellationToken);

        Assert.Equal("swlwDownloadFromUrl", js.LastIdentifier);
        Assert.Equal("https://telemetry.example/api/updates/installer/setup/0.4.6", js.LastArgs?[0]);
        Assert.Equal("SwLicenseWatcher-Setup.exe", js.LastArgs?[1]);
        Assert.Equal("secret-token", js.LastArgs?[2]);
    }

    [Fact]
    public async Task DownloadFileAsync_clears_the_token_when_the_download_is_unauthorized()
    {
        var js = new RecordingJs("401\n{}");
        var tokens = new TokenStore(js);
        await tokens.SetAsync("secret-token");
        using var http = new HttpClient { BaseAddress = new Uri("https://telemetry.example/") };
        var api = new AdminApiClient(http, js, tokens);

        var error = await Assert.ThrowsAsync<AdminApiException>(() =>
            api.DownloadFileAsync(
                "/api/updates/installer/setup/0.4.6",
                "SwLicenseWatcher-Setup.exe",
                TestContext.Current.CancellationToken));

        Assert.Equal(401, error.StatusCode);
        Assert.False(tokens.HasToken);
    }

    private sealed class RecordingJs(string downloadResult) : IJSRuntime
    {
        public string? LastIdentifier { get; private set; }

        public object?[]? LastArgs { get; private set; }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            if (identifier != "swlwDownloadFromUrl")
            {
                return ValueTask.FromResult(default(TValue)!);
            }

            LastIdentifier = identifier;
            LastArgs = args;
            return ValueTask.FromResult((TValue)(object)downloadResult);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            if (identifier != "swlwDownloadFromUrl")
            {
                return ValueTask.FromResult(default(TValue)!);
            }

            LastIdentifier = identifier;
            LastArgs = args;
            return ValueTask.FromResult((TValue)(object)downloadResult);
        }
    }
}
