using System.Threading.Channels;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal interface IPackageFileSigner
{
    Task SignBinariesAsync(string directory, CancellationToken cancellationToken);

    Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken);
}

internal sealed class PackageSigningWorker(
    IOptions<ArtifactSigningOptions> options,
    IPackageFileSigner signer,
    ILogger<PackageSigningWorker> logger) : BackgroundService, IUpdatePackageSigner
{
    private readonly Channel<SignWork> _channel = Channel.CreateUnbounded<SignWork>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });

    public bool SignClientPackages => options.Value.SignClientPackages;

    public bool SignServerPackages => options.Value.SignServerPackages;

    public bool ShouldSignClient => options.Value.ShouldSignClient;

    public bool ShouldSignServer => options.Value.ShouldSignServer;

    public Task SignBinariesAsync(string directory, CancellationToken cancellationToken) =>
        EnqueueAsync(new SignWork(directory, files: null, cancellationToken), cancellationToken);

    public Task SignFilesAsync(IReadOnlyList<string> files, CancellationToken cancellationToken) =>
        EnqueueAsync(new SignWork(directory: null, files, cancellationToken), cancellationToken);

    private async Task EnqueueAsync(SignWork work, CancellationToken cancellationToken)
    {
        await _channel.Writer.WriteAsync(work, cancellationToken);
        await work.Completion.Task.WaitAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                if (work.Files is not null)
                {
                    await signer.SignFilesAsync(work.Files, work.Cancellation);
                }
                else
                {
                    await signer.SignBinariesAsync(work.Directory!, work.Cancellation);
                }

                work.Completion.TrySetResult();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Background package signing failed.");
                work.Completion.TrySetException(ex);
            }
        }
    }

    private sealed class SignWork(string? directory, IReadOnlyList<string>? files, CancellationToken cancellation)
    {
        public string? Directory { get; } = directory;

        public IReadOnlyList<string>? Files { get; } = files;

        public CancellationToken Cancellation { get; } = cancellation;

        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
