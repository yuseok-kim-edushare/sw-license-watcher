using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.JSInterop;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Admin.Services;

public sealed class AdminApiClient(HttpClient http, IJSRuntime js, TokenStore tokens)
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public async Task<HealthResponse?> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendCoreAsync(HttpMethod.Get, "/health", body: null, cancellationToken);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.ServiceUnavailable)
        {
            return null;
        }

        return await response.Content.ReadFromJsonAsync<HealthResponse>(JsonOptions, cancellationToken);
    }

    public Task<DeviceListResponse> GetDevicesAsync(string query, CancellationToken cancellationToken = default) =>
        GetAsync<DeviceListResponse>($"/api/inventory/devices?{query}", cancellationToken);

    public Task<DeviceDetail> GetDeviceByIdAsync(long pcId, string? classification, CancellationToken cancellationToken = default)
    {
        var query = string.IsNullOrEmpty(classification) ? "" : "?classification=" + Uri.EscapeDataString(classification);
        return GetAsync<DeviceDetail>($"/api/inventory/pcs/{pcId}{query}", cancellationToken);
    }

    public Task<List<DeviceInstallation>> GetDeviceInstallationsAsync(long pcId, CancellationToken cancellationToken = default) =>
        GetAsync<List<DeviceInstallation>>($"/api/inventory/pcs/{pcId}/installations", cancellationToken);

    public Task<SoftwareAggregateListResponse> GetSoftwareAsync(string query, CancellationToken cancellationToken = default) =>
        GetAsync<SoftwareAggregateListResponse>($"/api/inventory/software?{query}", cancellationToken);

    public Task<SoftwareDeviceListResponse> GetSoftwareDevicesAsync(string name, string query, CancellationToken cancellationToken = default)
    {
        var nameQuery = "name=" + Uri.EscapeDataString(name);
        var suffix = string.IsNullOrEmpty(query) ? nameQuery : nameQuery + "&" + query.TrimStart('?');
        return GetAsync<SoftwareDeviceListResponse>($"/api/inventory/software/devices?{suffix}", cancellationToken);
    }

    public async Task<SoftwarePolicyEntry> PutClassificationAsync(
        string name,
        SoftwareClassificationWriteRequest request,
        CancellationToken cancellationToken = default)
    {
        var saved = await PutClassificationsAsync(
            new SoftwareClassificationBatchWriteRequest(
            [
                new SoftwareClassificationItemWriteRequest(
                    name,
                    request.Classification,
                    Publisher: null,
                    request.DefaultLicenseSource,
                    request.Notes)
            ]),
            cancellationToken);
        return saved.Items.Count > 0
            ? saved.Items[0]
            : throw new AdminApiException("분류 저장 응답이 비어 있습니다.", (int)HttpStatusCode.OK);
    }

    public Task<SoftwareClassificationBatchResponse> PutClassificationsAsync(
        SoftwareClassificationBatchWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwareClassificationBatchResponse>(
            HttpMethod.Put,
            "/api/inventory/software/classifications",
            request,
            cancellationToken);

    public Task PutLicenseSourceAsync(
        string deviceCode,
        string softwareName,
        DeviceSoftwareLicenseSourceWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Put,
            $"/api/inventory/devices/{Uri.EscapeDataString(deviceCode)}/software/license-source",
            new DeviceSoftwareLicenseSourceWriteRequest(request.LicenseSource, softwareName),
            cancellationToken);

    public Task PutDeviceProfileAsync(
        string deviceCode,
        DeviceProfileWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Put,
            $"/api/inventory/devices/{Uri.EscapeDataString(deviceCode)}",
            request,
            cancellationToken);

    public Task DeleteDeviceAsync(long pcId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"/api/inventory/pcs/{pcId}", body: null, cancellationToken);

    public Task<ViolationListResponse> GetViolationsAsync(string query, CancellationToken cancellationToken = default) =>
        GetAsync<ViolationListResponse>($"/api/violations?{query}", cancellationToken);

    public Task<PolicyListResponse> GetPoliciesAsync(string query, CancellationToken cancellationToken = default) =>
        GetAsync<PolicyListResponse>($"/api/policies?{query}", cancellationToken);

    public Task<SoftwarePolicyEntry> GetPolicyByIdAsync(long id, CancellationToken cancellationToken = default) =>
        GetAsync<SoftwarePolicyEntry>($"/api/policies/{id}", cancellationToken);

    public Task<EntitlementListResponse> GetEntitlementsAsync(string query, CancellationToken cancellationToken = default) =>
        GetAsync<EntitlementListResponse>($"/api/entitlements?{query}", cancellationToken);

    public Task<SoftwareEntitlementPreviewResponse> PreviewEntitlementAsync(
        SoftwareEntitlementPreviewRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwareEntitlementPreviewResponse>(HttpMethod.Post, "/api/entitlements/preview", request, cancellationToken);

    public Task<SoftwareEntitlementEntry> CreateEntitlementAsync(
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwareEntitlementEntry>(HttpMethod.Post, "/api/entitlements", request, cancellationToken);

    public Task<SoftwareEntitlementEntry> UpdateEntitlementAsync(
        long id,
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwareEntitlementEntry>(HttpMethod.Put, $"/api/entitlements/{id}", request, cancellationToken);

    public Task DeleteEntitlementAsync(long id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"/api/entitlements/{id}", body: null, cancellationToken);

    public Task<SoftwarePolicyPreviewResponse> PreviewPolicyAsync(
        SoftwarePolicyPreviewRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwarePolicyPreviewResponse>(HttpMethod.Post, "/api/policies/preview", request, cancellationToken);

    public Task<SoftwarePolicyEntry> CreatePolicyAsync(SoftwarePolicyWriteRequest request, CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwarePolicyEntry>(HttpMethod.Post, "/api/policies", request, cancellationToken);

    public Task<SoftwarePolicyEntry> UpdatePolicyAsync(long id, SoftwarePolicyWriteRequest request, CancellationToken cancellationToken = default) =>
        SendJsonAsync<SoftwarePolicyEntry>(HttpMethod.Put, $"/api/policies/{id}", request, cancellationToken);

    public Task DeletePolicyAsync(long id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, $"/api/policies/{id}", body: null, cancellationToken);

    public Task<UninstallRequestListResponse> GetUninstallRequestsAsync(string query, CancellationToken cancellationToken = default) =>
        GetAsync<UninstallRequestListResponse>($"/api/uninstall-requests?{query}", cancellationToken);

    public Task ApproveUninstallAsync(long id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"/api/uninstall-requests/{id}/approve", body: null, cancellationToken);

    public Task DenyUninstallAsync(long id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"/api/uninstall-requests/{id}/deny", body: null, cancellationToken);

    public Task CreateDirectedUninstallAsync(string deviceCode, CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Post,
            "/api/uninstall-requests",
            new UninstallRequestCreateRequest(deviceCode),
            cancellationToken);

    public Task SendDeviceUserMessageAsync(
        string deviceCode,
        UserMessageWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/inventory/devices/{Uri.EscapeDataString(deviceCode)}/user-messages",
            request,
            cancellationToken);

    public Task<UserMessageBroadcastResponse> BroadcastUserMessageAsync(
        UserMessageWriteRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<UserMessageBroadcastResponse>(
            HttpMethod.Post,
            "/api/inventory/user-messages/broadcast",
            request,
            cancellationToken);

    public Task CreateSoftwareRemovalAsync(
        string deviceCode,
        SoftwareRemovalCreateRequest request,
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/inventory/devices/{Uri.EscapeDataString(deviceCode)}/software-removals",
            request,
            cancellationToken);

    public Task CancelSoftwareRemovalAsync(string deviceCode, long id, CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Post,
            $"/api/inventory/devices/{Uri.EscapeDataString(deviceCode)}/software-removals/{id}/cancel",
            body: null,
            cancellationToken);

    public Task CancelDirectedUninstallAsync(long id, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"/api/uninstall-requests/{id}/cancel", body: null, cancellationToken);

    public Task<UpdateManifest> GetWorkerUpdatePinAsync(CancellationToken cancellationToken = default) =>
        GetAsync<UpdateManifest>("/api/updates/worker/manifest", cancellationToken);

    public Task<UpdateManifest> PutWorkerUpdatePinAsync(UpdateManifest request, CancellationToken cancellationToken = default) =>
        SendJsonAsync<UpdateManifest>(HttpMethod.Put, "/api/updates/worker/manifest", request, cancellationToken);

    public async Task<UpdateManifest?> GetInstallerDeploymentPinAsync(CancellationToken cancellationToken = default)
    {
        using var response = await GetResponseAsync("/api/updates/installer/manifest", cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        return await ReadJsonAsync<UpdateManifest>(response, cancellationToken);
    }

    public Task<UpdateManifest> PutInstallerDeploymentPinAsync(
        UpdateManifest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<UpdateManifest>(HttpMethod.Put, "/api/updates/installer/manifest", request, cancellationToken);

    public Task<GitHubClientPackagesImportResponse> ImportGitHubClientPackagesAsync(
        GitHubWorkerUpdateImportRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<GitHubClientPackagesImportResponse>(
            HttpMethod.Post,
            "/api/updates/worker/github",
            request,
            cancellationToken);

    public Task<CompanySetupAddress> GetCompanySetupAddressAsync(CancellationToken cancellationToken = default) =>
        GetAsync<CompanySetupAddress>("/api/updates/installer/company-base-url", cancellationToken);

    public Task<CompanySetupAddress> PutCompanySetupAddressAsync(
        CompanySetupAddress request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<CompanySetupAddress>(
            HttpMethod.Put,
            "/api/updates/installer/company-base-url",
            request,
            cancellationToken);

    public Task DownloadCompanySetupAsync(string version, CancellationToken cancellationToken = default)
    {
        var normalized = WorkerUpdatePackageNames.NormalizeVersion(version);
        return DownloadFileAsync(
            "/api/updates/installer/setup/" + Uri.EscapeDataString(normalized),
            "SwLicenseWatcher-Setup.exe",
            cancellationToken);
    }

    public Task<GitHubUpdateSourceResponse> GetGitHubUpdateSourceAsync(CancellationToken cancellationToken = default) =>
        GetAsync<GitHubUpdateSourceResponse>("/api/updates/worker/github", cancellationToken);

    public Task<ServerUpdateStatusResponse> GetServerUpdateStatusAsync(CancellationToken cancellationToken = default) =>
        GetAsync<ServerUpdateStatusResponse>("/api/updates/server", cancellationToken);

    public Task<ServerUpdateImportResponse> ImportServerUpdateAsync(
        ServerUpdateImportRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<ServerUpdateImportResponse>(HttpMethod.Post, "/api/updates/server/github", request, cancellationToken);

    public Task<ServerUpdateApplyResponse> ApplyServerUpdateAsync(
        ServerUpdateApplyRequest request,
        CancellationToken cancellationToken = default) =>
        SendJsonAsync<ServerUpdateApplyResponse>(HttpMethod.Post, "/api/updates/server/apply", request, cancellationToken);


    public Task DownloadCsvAsync(string path, string fileName, CancellationToken cancellationToken = default) =>
        DownloadFileAsync(path, fileName, cancellationToken);

    public async Task DownloadFileAsync(string path, string fileName, CancellationToken cancellationToken = default)
    {
        // Browser fetch, not HttpClient. The client timeout is 100 seconds, and buffering a
        // 100 MB+ body in the WebAssembly heap drops the file when that timer fires.
        var uri = CreateRequestUri(http.BaseAddress, path);
        string? result;
        try
        {
            result = await js.InvokeAsync<string>(
                "swlwDownloadFromUrl",
                cancellationToken,
                uri.ToString(),
                fileName,
                tokens.Token ?? "");
        }
        catch (JSException)
        {
            throw new AdminApiException(DescribeFailure(0, null), 0);
        }

        if (string.Equals(result, "ok", StringComparison.Ordinal))
        {
            return;
        }

        var (status, body) = SplitDownloadFailure(result);
        if (status == (int)HttpStatusCode.Unauthorized)
        {
            await tokens.ClearAsync();
        }

        throw new AdminApiException(DescribeFailure(status, body), status);
    }

    internal static (int Status, string Body) SplitDownloadFailure(string? result)
    {
        if (string.IsNullOrEmpty(result))
        {
            return (0, "");
        }

        var split = result.IndexOf('\n');
        if (split < 0 ||
            !int.TryParse(result[..split], NumberStyles.None, CultureInfo.InvariantCulture, out var status))
        {
            return (0, result);
        }

        return (status, result[(split + 1)..]);
    }

    internal static Uri CreateRequestUri(Uri? baseAddress, string path)
    {
        var options = new UriCreationOptions { DangerousDisablePathAndQueryCanonicalization = true };
        if (baseAddress is null)
        {
            return new Uri(path, UriKind.Relative);
        }

        var relative = path.StartsWith('/') ? path : "/" + path;
        return new Uri(baseAddress.GetLeftPart(UriPartial.Authority) + relative, options);
    }

    private Task<HttpResponseMessage> GetResponseAsync(string path, CancellationToken cancellationToken) =>
        SendCoreAsync(HttpMethod.Get, path, body: null, cancellationToken);

    private async Task<T> GetAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await GetResponseAsync(path, cancellationToken);
        return await ReadJsonAsync<T>(response, cancellationToken);
    }

    private async Task<T> SendJsonAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendCoreAsync(method, path, body, cancellationToken);
        return await ReadJsonAsync<T>(response, cancellationToken);
    }

    private async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendCoreAsync(method, path, body, cancellationToken);
        await EnsureSuccessAsync(response);
    }

    private Task<HttpResponseMessage> SendCoreAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        var request = new HttpRequestMessage(method, CreateRequestUri(http.BaseAddress, path));
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, body.GetType(), options: JsonOptions);
        }

        return http.SendAsync(request, cancellationToken);
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        await EnsureSuccessAsync(response);
        var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
        return value ?? throw new AdminApiException("응답 본문이 비어 있습니다.", (int)response.StatusCode);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NoContent)
        {
            return;
        }

        throw new AdminApiException(await ReadErrorAsync(response), (int)response.StatusCode);
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.InternalServerError
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.Unauthorized)
        {
            return DescribeFailure((int)response.StatusCode, null);
        }

        return DescribeFailure((int)response.StatusCode, (await response.Content.ReadAsStringAsync()).Trim());
    }

    internal static string DescribeFailure(int statusCode, string? body)
    {
        if (statusCode is (int)HttpStatusCode.InternalServerError or (int)HttpStatusCode.ServiceUnavailable)
        {
            return "데이터베이스에 연결할 수 없습니다";
        }

        if (statusCode == (int)HttpStatusCode.Unauthorized)
        {
            return "인증에 실패했습니다. 관리자 토큰 또는 JWT를 다시 입력하세요.";
        }

        if (statusCode == 0)
        {
            return "파일을 받는 동안 연결이 끊겼습니다. 다시 받아 주세요.";
        }

        var text = (body ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(text))
        {
            return $"요청에 실패했습니다 ({statusCode})";
        }

        if (text.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("<html", StringComparison.OrdinalIgnoreCase))
        {
            return "요청 주소가 서버에서 거절되었습니다. 검색어나 제품명에 주소로 쓸 수 없는 문자가 있습니다.";
        }

        try
        {
            using var parsed = JsonDocument.Parse(text);
            if (parsed.RootElement.ValueKind == JsonValueKind.String)
            {
                return parsed.RootElement.GetString() ?? text;
            }

            foreach (var name in new[] { "error", "Error", "detail", "Detail", "title", "Title", "reason", "Reason" })
            {
                if (parsed.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                {
                    return value.GetString() ?? text;
                }
            }
        }
        catch (JsonException)
        {
            /* plain text body */
        }

        return text;
    }
}
