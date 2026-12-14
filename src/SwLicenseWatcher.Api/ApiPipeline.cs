using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using SwLicenseWatcher.Core;
using SwLicenseWatcher.Infrastructure.Relational;

namespace SwLicenseWatcher.Api;

internal static class ApiPipeline
{
    internal static WebApplication UseApiPipeline(this WebApplication app)
    {
        app.Lifetime.ApplicationStopping.Register(() =>
            app.Services.GetRequiredService<UserMessageEventHub>().CompleteAll());
        app.Use(ExceptionHandlingMiddleware.InvokeAsync);
        app.Use(RequestPolicyMiddleware.InvokeAsync);
        app.UseAdminDashboard();
        return app;
    }

    internal static async Task InitializeApiAsync(this WebApplication app)
    {
        app.Services.GetRequiredService<WorkerUpdatePackageStore>().DeleteAbandonedSetupDownloads();
        await app.Services.GetRequiredService<RelationalSchemaApplicator>()
            .ApplyIfEnabledAsync(CancellationToken.None);
        await app.Services.GetRequiredService<DeletedPcRowCleanup>()
            .TrySweepAsync(CancellationToken.None);
        await app.Services.GetRequiredService<WorkerUpdatePinService>()
            .SeedIfEmptyAsync(CancellationToken.None);
        var deviceCa = app.Services.GetRequiredService<DurableDeviceCertificateAuthority>();
        await app.Services.GetRequiredService<DeviceCaReconcileService>()
            .TryReconcileAsync(CancellationToken.None);
        if (deviceCa.FaultMessage is { } fault)
        {
            throw new InvalidOperationException(fault);
        }
    }
}

internal static class ExceptionHandlingMiddleware
{
    internal static async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        try
        {
            await next();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (context.Response.HasStarted)
            {
                throw;
            }

            var logger = context.RequestServices.GetRequiredService<ILoggerFactory>()
                .CreateLogger("UnhandledException");
            logger.LogError(ex, "Unhandled exception.");
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(
                new ErrorResponse("An unexpected error occurred."),
                ApiJsonSerializerContext.Default.ErrorResponse);
        }
    }
}

internal static class RequestPolicyMiddleware
{
    internal static async Task InvokeAsync(HttpContext context, Func<Task> next)
    {
        if (EndpointPolicies.GetRequestBodySize(context.Request.Path) is { } maxRequestBodySize)
        {
            var feature = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
            if (feature is { IsReadOnly: false })
            {
                feature.MaxRequestBodySize = maxRequestBodySize;
            }
        }

        var security = context.RequestServices.GetRequiredService<IOptions<ApiSecurityOptions>>().Value;
        if (security.RequireHttps && !context.Request.IsHttps &&
            (context.Connection.RemoteIpAddress is null ||
             !System.Net.IPAddress.IsLoopback(context.Connection.RemoteIpAddress)))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("HTTPS is required.");
            return;
        }

        if (PublicPaths.IsAnonymous(context.Request.Path))
        {
            await next();
            return;
        }

        var supplied = context.Request.Headers.Authorization.ToString();
        var jwt = context.RequestServices.GetRequiredService<IJwtAccessTokenAuthenticator>();
        if (!await RequestAuthenticator.IsAuthorizedAsync(
                context,
                supplied,
                security,
                jwt,
                context.RequestAborted))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }

        await next();
    }
}
