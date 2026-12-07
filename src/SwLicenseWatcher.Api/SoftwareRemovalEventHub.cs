using System.Collections.Concurrent;
using System.Threading.Channels;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal sealed class SoftwareRemovalEventHub
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Channel<AgentSoftwareRemovalCommand>>> _subscribers =
        new(StringComparer.OrdinalIgnoreCase);

    public async IAsyncEnumerable<AgentSoftwareRemovalCommand> Subscribe(
        string deviceCode,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateUnbounded<AgentSoftwareRemovalCommand>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        var bucket = _subscribers.GetOrAdd(deviceCode, _ => new ConcurrentDictionary<Guid, Channel<AgentSoftwareRemovalCommand>>());
        bucket[id] = channel;
        try
        {
            await foreach (var message in channel.Reader.ReadAllAsync(cancellationToken))
            {
                yield return message;
            }
        }
        finally
        {
            bucket.TryRemove(id, out _);
            channel.Writer.TryComplete();
        }
    }

    public void Publish(IEnumerable<string> deviceAliases, AgentSoftwareRemovalCommand command)
    {
        foreach (var alias in deviceAliases)
        {
            if (string.IsNullOrWhiteSpace(alias) ||
                !_subscribers.TryGetValue(alias.Trim(), out var bucket))
            {
                continue;
            }

            foreach (var channel in bucket.Values)
            {
                channel.Writer.TryWrite(command);
            }
        }
    }
}
