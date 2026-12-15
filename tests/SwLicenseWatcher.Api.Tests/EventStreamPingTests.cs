using System.Text;
using SwLicenseWatcher.Api;

namespace SwLicenseWatcher.Api.Tests;

public class EventStreamPingTests
{
    [Fact]
    public void Ping_is_an_sse_comment_larger_than_two_iis_intervals()
    {
        var ping = EventStreamPing.Body;
        var bytes = Encoding.UTF8.GetByteCount(ping);
        var floor = EventStreamPing.IisMinimumBytesPerSecond * (int)EventStreamPing.Interval.TotalSeconds * 2;

        Assert.StartsWith(": ", ping, StringComparison.Ordinal);
        Assert.EndsWith("\n\n", ping, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", ping[..^2], StringComparison.Ordinal);
        Assert.True(bytes > floor);
    }
}
