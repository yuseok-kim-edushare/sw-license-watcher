using System.Net;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Agent.Watchdog;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Agent.Watchdog.Tests;

public class PackageDownloaderTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "slw-dl-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task DownloadAsync_sends_the_agent_token_only_to_the_configured_API_origin()
    {
        Directory.CreateDirectory(_root);
        var handler = new RecordingHandler("pkg"u8.ToArray());
        var options = Options.Create(new WatchdogOptions
        {
            ServerBaseUrl = "https://license.contoso.local",
            ApiToken = "agent-token-abcdefghijklmnopqrst",
            MaxPackageBytes = 1024
        });
        var downloader = new PackageDownloader(new HttpClient(handler), options);

        await downloader.DownloadAsync(
            new Uri("https://license.contoso.local/api/updates/worker/package/1.2.3"),
            Path.Combine(_root, "same-origin.zip"),
            CancellationToken.None);
        await downloader.DownloadAsync(
            new Uri("https://github.com/org/repo/releases/download/1.2.3/worker.zip"),
            Path.Combine(_root, "github.zip"),
            CancellationToken.None);

        Assert.Equal(2, handler.Authorizations.Count);
        Assert.Equal("Bearer agent-token-abcdefghijklmnopqrst", handler.Authorizations[0]);
        Assert.Null(handler.Authorizations[1]);
    }

    [Fact(Timeout = 5000)]
    public async Task DownloadAsync_fails_when_the_server_sends_no_headers()
    {
        Directory.CreateDirectory(_root);
        var downloader = Create(new HangingHandler(), TimeSpan.FromMilliseconds(200));

        var error = await Assert.ThrowsAsync<IOException>(() => downloader.DownloadAsync(
            new Uri("https://license.contoso.local/api/updates/worker/package/1.2.3"),
            Path.Combine(_root, "headers.zip"),
            TestContext.Current.CancellationToken));

        Assert.Equal(PackageDownloader.StalledMessage, error.Message);
        Assert.False(File.Exists(Path.Combine(_root, "headers.zip")));
    }

    [Fact(Timeout = 5000)]
    public async Task DownloadAsync_fails_when_the_body_goes_quiet()
    {
        Directory.CreateDirectory(_root);
        var downloader = Create(new StreamHandler(new StallingStream(), contentLength: 8), TimeSpan.FromMilliseconds(200));
        var destination = Path.Combine(_root, "body.zip");

        var error = await Assert.ThrowsAsync<IOException>(() => downloader.DownloadAsync(
            new Uri("https://license.contoso.local/api/updates/worker/package/1.2.3"),
            destination,
            TestContext.Current.CancellationToken));

        Assert.Equal(PackageDownloader.StalledMessage, error.Message);
    }

    [Fact]
    public async Task DownloadAsync_finishes_a_slow_body_that_keeps_sending_bytes()
    {
        Directory.CreateDirectory(_root);
        var payload = new byte[] { 1, 2, 3, 4 };
        var downloader = Create(
            new StreamHandler(new PacedStream(payload, TimeSpan.FromMilliseconds(20)), payload.Length),
            TimeSpan.FromSeconds(2));
        var destination = Path.Combine(_root, "paced.zip");

        await downloader.DownloadAsync(
            new Uri("https://license.contoso.local/api/updates/worker/package/1.2.3"),
            destination,
            TestContext.Current.CancellationToken);

        Assert.Equal(payload, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
    }

    [Fact(Timeout = 5000)]
    public async Task DownloadAsync_keeps_the_caller_cancellation()
    {
        Directory.CreateDirectory(_root);
        var downloader = Create(new HangingHandler(), TimeSpan.FromSeconds(30));
        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => downloader.DownloadAsync(
            new Uri("https://license.contoso.local/api/updates/worker/package/1.2.3"),
            Path.Combine(_root, "cancelled.zip"),
            cancelled.Token));
    }

    private PackageDownloader Create(HttpMessageHandler handler, TimeSpan idle) =>
        new(
            new HttpClient(handler),
            Options.Create(new WatchdogOptions
            {
                ServerBaseUrl = "https://license.contoso.local",
                ApiToken = "agent-token-abcdefghijklmnopqrst",
                MaxPackageBytes = 1024
            }))
        {
            IdleTimeout = idle
        };

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    private sealed class RecordingHandler(byte[] body) : HttpMessageHandler
    {
        public List<string?> Authorizations { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Authorizations.Add(request.Headers.Authorization?.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body)
            });
        }
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The handler should have been cancelled.");
        }
    }

    private sealed class StreamHandler(Stream stream, long? contentLength) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = new StreamContent(stream);
            if (contentLength is { } length)
            {
                content.Headers.ContentLength = length;
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private abstract class TestStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StallingStream : TestStream
    {
        private int _reads;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (_reads++ == 0)
            {
                buffer.Span[0] = 7;
                return 1;
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class PacedStream(byte[] payload, TimeSpan delay) : TestStream
    {
        private int _offset;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (_offset >= payload.Length)
            {
                return 0;
            }

            await Task.Delay(delay, cancellationToken);
            buffer.Span[0] = payload[_offset++];
            return 1;
        }
    }
}
