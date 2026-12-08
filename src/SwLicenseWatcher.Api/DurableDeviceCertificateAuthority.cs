using SwLicenseWatcher.Core;
using SwLicenseWatcher.Crypto;

namespace SwLicenseWatcher.Api;

internal sealed class DurableDeviceCertificateAuthority : IDeviceCertificateAuthority
{
    private readonly object _gate = new();
    private FileDeviceCertificateAuthority? _authority;
    private string? _fault;

    public string? FaultMessage
    {
        get
        {
            lock (_gate)
            {
                return _fault;
            }
        }
    }

    public bool IsReady
    {
        get
        {
            lock (_gate)
            {
                return _authority is not null && _fault is null;
            }
        }
    }

    public void Use(DeviceCaKeyMaterial material)
    {
        lock (_gate)
        {
            if (_fault is not null)
            {
                return;
            }

            _authority = new FileDeviceCertificateAuthority(material);
        }
    }

    public void Fault(string message)
    {
        lock (_gate)
        {
            _fault = message;
            _authority = null;
        }
    }

    public DeviceCertificateDocument Issue(string deviceId, string publicKeyBase64)
    {
        var authority = Current(out var error) ?? throw new InvalidOperationException(error);
        return authority.Issue(deviceId, publicKeyBase64);
    }

    public bool TryVerify(DeviceCertificateDocument certificate, out string error)
    {
        var authority = Current(out error);
        if (authority is null)
        {
            return false;
        }

        return authority.TryVerify(certificate, out error);
    }

    private FileDeviceCertificateAuthority? Current(out string error)
    {
        lock (_gate)
        {
            if (_fault is not null)
            {
                error = _fault;
                return null;
            }

            if (_authority is null)
            {
                error = "The device CA is not available.";
                return null;
            }

            error = string.Empty;
            return _authority;
        }
    }
}
