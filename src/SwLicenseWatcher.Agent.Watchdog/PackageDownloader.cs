using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;
using System.Net.Http.Headers;

namespace SwLicenseWatcher.Agent.Watchdog;

public interface IPackageDownloader
{
    Task DownloadAsync(Uri uri, string path, CancellationToken cancellationToken);
}

public sealed class PackageDownloader(
    HttpClient httpClient,
    IOptions<WatchdogOptions> options) : IPackageDownloader
{
    internal const string StalledMessage = "The update package download stalled.";

    private readonly WatchdogOptions _options = options.Value;

    internal TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(60);

    public async Task DownloadAsync(Uri uri, string path, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (ShouldAttachAgentToken(uri))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiToken);
        }

        using var response = await WithIdleAsync(
            token => httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token),
            cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > _options.MaxPackageBytes)
        {
            throw new InvalidDataException("The update package exceeds the configured download limit.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await WithIdleAsync(token => source.ReadAsync(buffer, token).AsTask(), cancellationToken)) > 0)
        {
            total += read;
            if (total > _options.MaxPackageBytes)
            {
                throw new InvalidDataException("The update package exceeds the configured download limit.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
        }
    }

    private async Task<T> WithIdleAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(IdleTimeout);
        try
        {
            return await action(idle.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException(StalledMessage);
        }
    }

    internal bool ShouldAttachAgentToken(Uri uri) =>
        Uri.TryCreate(_options.ServerBaseUrl, UriKind.Absolute, out var server) &&
        string.Equals(uri.Scheme, server.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(uri.Host, server.Host, StringComparison.OrdinalIgnoreCase) &&
        uri.Port == server.Port;
}
