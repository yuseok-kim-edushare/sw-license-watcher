using System.Text;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Api;

internal sealed class CompanySetupAddressStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public CompanySetupAddressStore(IOptions<GitHubUpdateOptions> options, IHostEnvironment environment)
    {
        var root = UpdatePackageDirectory.Resolve(options.Value, environment);
        _path = Path.Combine(root, "company-setup-address.txt");
    }

    public string Read()
    {
        lock (_gate)
        {
            if (!File.Exists(_path))
            {
                return string.Empty;
            }

            return File.ReadAllText(_path).Trim();
        }
    }

    public string Save(string serverBaseUrl)
    {
        var trimmed = serverBaseUrl.Trim();
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllText(temp, trimmed + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, _path, overwrite: true);
        }

        return trimmed;
    }
}
