using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;

namespace SwLicenseWatcher.Api;

internal static class ResponsePacing
{
    internal static void AllowQuietGaps(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        if (http.Features.Get<IHttpMinResponseDataRateFeature>() is { } minRate)
        {
            minRate.MinDataRate = null;
        }
    }
}
