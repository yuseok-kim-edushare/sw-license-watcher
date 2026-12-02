namespace SwLicenseWatcher.Core;

public static class SoftwarePolicyPreview
{
    public const int MaxSamples = 20;

    public static SoftwarePolicyPreviewResponse Evaluate(
        SoftwarePolicyEntry draft,
        IReadOnlyList<SoftwarePolicyEntry> policies,
        IReadOnlyList<PolicyPreviewInstall> installs)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(policies);
        ArgumentNullException.ThrowIfNull(installs);

        var installCount = 0;
        var chosenCount = 0;
        var devices = new HashSet<long>();
        var products = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var samples = new Dictionary<SampleKey, HashSet<long>>();

        foreach (var install in installs)
        {
            if (!SoftwarePolicyMatcher.Applies(install.Software, draft))
            {
                continue;
            }

            installCount++;
            devices.Add(install.PcId);
            products.Add(install.Software.Name.Trim());
            var match = SoftwarePolicyMatcher.Match(install.Software, policies);
            var chosen = match.Policy?.Id == draft.Id;
            if (chosen)
            {
                chosenCount++;
            }

            var key = new SampleKey(
                install.Software.Name.Trim(),
                install.Software.Version,
                install.Software.Publisher,
                match.StoredClassification,
                chosen,
                match.Policy?.ProductName);
            if (!samples.TryGetValue(key, out var sampleDevices))
            {
                sampleDevices = [];
                samples.Add(key, sampleDevices);
            }

            sampleDevices.Add(install.PcId);
        }

        var listed = samples
            .OrderByDescending(pair => pair.Value.Count)
            .ThenBy(pair => pair.Key.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxSamples)
            .Select(pair => new SoftwarePolicyPreviewSample(
                pair.Key.Name,
                pair.Key.Version,
                pair.Key.Publisher,
                pair.Value.Count,
                pair.Key.Classification,
                pair.Key.Chosen,
                pair.Key.WinningProductName))
            .ToList();

        return new SoftwarePolicyPreviewResponse(installCount, devices.Count, products.Count, chosenCount, listed);
    }

    private readonly record struct SampleKey(
        string Name,
        string? Version,
        string? Publisher,
        string Classification,
        bool Chosen,
        string? WinningProductName);
}
