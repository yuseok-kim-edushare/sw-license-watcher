using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using SwLicenseWatcher.Api;

namespace SwLicenseWatcher.Api.Tests;

public class DownloadResponsesTests
{
    [Fact]
    public async Task Package_download_advertises_length_and_serves_a_range()
    {
        var root = Directory.CreateTempSubdirectory("swlw-dl-");
        try
        {
            var path = Path.Combine(root.FullName, "worker.zip");
            var payload = new byte[] { 10, 20, 30, 40, 50, 60, 70, 80 };
            await File.WriteAllBytesAsync(path, payload, TestContext.Current.CancellationToken);
            var full = NewContext();
            await DownloadResponses.Physical(full, path, "application/zip").ExecuteAsync(full);

            Assert.Equal(StatusCodes.Status200OK, full.Response.StatusCode);
            Assert.Equal(payload.Length, full.Response.ContentLength);
            Assert.Equal("bytes", full.Response.Headers.AcceptRanges.ToString());
            Assert.Equal("no-store", full.Response.Headers.CacheControl.ToString());
            Assert.Equal("nosniff", full.Response.Headers["X-Content-Type-Options"].ToString());
            Assert.Contains("worker.zip", full.Response.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);
            Assert.Equal(payload, Body(full));

            var partial = NewContext();
            partial.Request.Headers.Range = "bytes=2-4";
            await DownloadResponses.Physical(partial, path, "application/zip").ExecuteAsync(partial);

            Assert.Equal(StatusCodes.Status206PartialContent, partial.Response.StatusCode);
            Assert.Equal(new byte[] { 30, 40, 50 }, Body(partial));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Package_download_clears_the_minimum_response_rate()
    {
        var root = Directory.CreateTempSubdirectory("swlw-rate-");
        try
        {
            var path = Path.Combine(root.FullName, "worker.zip");
            await File.WriteAllBytesAsync(path, [1], TestContext.Current.CancellationToken);
            var http = NewContext();
            var rate = new RecordingRateFeature();
            http.Features.Set<IHttpMinResponseDataRateFeature>(rate);

            await DownloadResponses.Physical(http, path, "application/zip").ExecuteAsync(http);

            Assert.Null(rate.MinDataRate);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Owned_setup_file_is_removed_after_the_response_completes()
    {
        var root = Directory.CreateTempSubdirectory("swlw-setup-");
        var path = Path.Combine(root.FullName, "SwLicenseWatcher-Setup.exe");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3, 4 }, TestContext.Current.CancellationToken);
        var owned = new CompanySetupFile(root.FullName, path, "SwLicenseWatcher-Setup.exe");
        var (http, completion) = NewRecordingContext();
        try
        {
            await DownloadResponses.ServeOwned(http, owned, "application/octet-stream").ExecuteAsync(http);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, Body(http));
            Assert.True(File.Exists(path));
            Assert.NotEmpty(completion.Callbacks);

            foreach (var (callback, state) in completion.Callbacks)
            {
                await callback(state);
            }

            Assert.False(Directory.Exists(root.FullName));
        }
        finally
        {
            if (Directory.Exists(root.FullName))
            {
                root.Delete(true);
            }
        }
    }

    [Fact]
    public void Hard_link_shares_bytes_and_unlinking_keeps_the_original()
    {
        var root = Directory.CreateTempSubdirectory("swlw-link-");
        try
        {
            var source = Path.Combine(root.FullName, "source.bin");
            var link = Path.Combine(root.FullName, "link.bin");
            File.WriteAllBytes(source, new byte[] { 1, 2, 3, 4 });

            Assert.True(FileHardLink.TryCreate(source, link));
            using (var stream = new FileStream(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                stream.WriteByte(9);
            }

            Assert.Equal(9, File.ReadAllBytes(link)[0]);
            File.Delete(link);
            Assert.Equal(9, File.ReadAllBytes(source)[0]);
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static DefaultHttpContext NewContext() => NewRecordingContext().Http;

    private static (DefaultHttpContext Http, RecordingResponseFeature Completion) NewRecordingContext()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.Method = HttpMethods.Get;
        var completion = new RecordingResponseFeature(http.Features.Get<IHttpResponseFeature>()!);
        http.Features.Set<IHttpResponseFeature>(completion);
        http.Response.Body = new MemoryStream();
        return (http, completion);
    }

    private static byte[] Body(HttpContext http) => ((MemoryStream)http.Response.Body).ToArray();

    private sealed class RecordingRateFeature : IHttpMinResponseDataRateFeature
    {
        public MinDataRate? MinDataRate { get; set; } = new(bytesPerSecond: 240, gracePeriod: TimeSpan.FromSeconds(5));
    }

    private sealed class RecordingResponseFeature(IHttpResponseFeature inner) : IHttpResponseFeature
    {
        public List<(Func<object, Task> Callback, object State)> Callbacks { get; } = [];

        public int StatusCode
        {
            get => inner.StatusCode;
            set => inner.StatusCode = value;
        }

        public string? ReasonPhrase
        {
            get => inner.ReasonPhrase;
            set => inner.ReasonPhrase = value;
        }

        public IHeaderDictionary Headers
        {
            get => inner.Headers;
            set => inner.Headers = value;
        }

#pragma warning disable CS0618 // IHttpResponseFeature.Body is the interface member this test double must implement.
        public Stream Body
        {
            get => inner.Body;
            set => inner.Body = value;
        }
#pragma warning restore CS0618

        public bool HasStarted => inner.HasStarted;

        public void OnStarting(Func<object, Task> callback, object state) => inner.OnStarting(callback, state);

        public void OnCompleted(Func<object, Task> callback, object state) => Callbacks.Add((callback, state));
    }
}
