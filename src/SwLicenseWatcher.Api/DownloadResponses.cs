namespace SwLicenseWatcher.Api;

internal static class DownloadResponses
{
    internal static IResult Physical(HttpContext http, string path, string contentType) =>
        SendFile(http, path, contentType, Path.GetFileName(path));

    internal static IResult ServeOwned(HttpContext http, CompanySetupFile file, string contentType)
    {
        var owned = file;
        http.Response.OnCompleted(() =>
        {
            owned.Dispose();
            return Task.CompletedTask;
        });
        return SendFile(http, file.FilePath, contentType, file.DownloadName);
    }

    private static IResult SendFile(HttpContext http, string path, string contentType, string downloadName)
    {
        ResponsePacing.AllowQuietGaps(http);

        // Company setup executables embed the agent token. Do not let a proxy cache them.
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        return Results.File(
            path,
            contentType,
            fileDownloadName: downloadName,
            enableRangeProcessing: true);
    }
}
