using System.ComponentModel.DataAnnotations;

namespace SwLicenseWatcher.Core;

public sealed class WorkerAgentOptions
{
    [Required]
    public string DeviceCode { get; set; } = Environment.MachineName;

    [Required]
    public string ServerBaseUrl { get; set; } = "http://localhost:5080";

    public string SnapshotPath { get; set; } = "/api/inventory/snapshots";

    public string HeartbeatPath { get; set; } = "/api/agents/heartbeats";

    public string DomainName { get; set; } = "WORKGROUP";

    public string EventsPath { get; set; } = "/api/agents/events";

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMinutes(15);

    public TimeSpan MaxJitter { get; set; } = TimeSpan.FromMinutes(5);

    public bool RunOnceForDiagnostics { get; set; }

    public string ApiToken { get; set; } = string.Empty;

    public string HealthFilePath { get; set; } = @"C:\ProgramData\SwLicenseWatcher\state\worker-health.json";
}

public sealed class WatchdogOptions
{
    [Required]
    public string DeviceCode { get; set; } = Environment.MachineName;

    [Required]
    public string ServerBaseUrl { get; set; } = "http://localhost:5080";

    public string ManifestPath { get; set; } = "/api/updates/worker/manifest";

    public string WorkerServiceName { get; set; } = "SwLicenseWatcher.Agent.Worker";

    public string StagingDirectory { get; set; } = @"C:\ProgramData\SwLicenseWatcher\staging";

    public string BackupDirectory { get; set; } = @"C:\ProgramData\SwLicenseWatcher\backup";

    public string WorkerInstallDirectory { get; set; } = @"C:\Program Files\SwLicenseWatcher\Agent.Worker";

    public string WorkerHealthFilePath { get; set; } = @"C:\ProgramData\SwLicenseWatcher\state\worker-health.json";

    public string ApiToken { get; set; } = string.Empty;

    public TimeSpan CheckInterval { get; set; } = TimeSpan.FromHours(4);

    public TimeSpan MaxJitter { get; set; } = TimeSpan.FromMinutes(60);

    public long MaxPackageBytes { get; set; } = 512 * 1024 * 1024;

    public long MaxExtractedBytes { get; set; } = 1024 * 1024 * 1024;

    public bool RunOnceForDiagnostics { get; set; }
}

public sealed class LocalStateStoreOptions
{
    public string InstanceName { get; set; } = "SwLicenseWatcher";

    public string QueueDirectory { get; set; } = @"C:\ProgramData\SwLicenseWatcher\state\queue";

    public string DpapiScope { get; set; } = "LocalMachine";

    public int MaxQueuedSnapshots { get; set; } = 48;

    public long MaxQueueBytes { get; set; } = 64 * 1024 * 1024;
}

public sealed class ApiSecurityOptions
{
    public string Token { get; set; } = string.Empty;

    public string AgentToken { get; set; } = string.Empty;

    public string AdminToken { get; set; } = string.Empty;

    public bool RequireHttps { get; set; } = true;

    public ApiJwtOptions Jwt { get; set; } = new();
}

public sealed class ApiJwtOptions
{
    public string Authority { get; set; } = string.Empty;

    public string Audience { get; set; } = string.Empty;

    public string MetadataAddress { get; set; } = string.Empty;

    public string RequiredScope { get; set; } = string.Empty;

    public string RequiredRole { get; set; } = string.Empty;

    public string RoleClaimType { get; set; } = "roles";

    public string NameClaimType { get; set; } = "name";

    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromMinutes(5);

    public bool IsEnabled => !string.IsNullOrWhiteSpace(Authority);

    public string ResolveMetadataAddress()
    {
        if (!string.IsNullOrWhiteSpace(MetadataAddress))
        {
            return MetadataAddress.TrimEnd('/');
        }

        return string.Concat(Authority.TrimEnd('/'), "/.well-known/openid-configuration");
    }
}

public static class ApiSecurityOptionsValidator
{
    public const int MinimumTokenLength = 32;

    public static bool HasUsableToken(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length >= MinimumTokenLength;

    public static bool HasRequiredRoleTokens(ApiSecurityOptions options) =>
        HasUsableToken(options.AgentToken) &&
        HasUsableToken(options.AdminToken);

    public static bool HasValidConfiguredTokenLengths(ApiSecurityOptions options) =>
        IsMissingOrUsable(options.AgentToken) &&
        IsMissingOrUsable(options.AdminToken);

    public static bool RejectsLegacySharedToken(ApiSecurityOptions options) =>
        string.IsNullOrWhiteSpace(options.Token);

    public static bool HasDistinctRoleTokens(ApiSecurityOptions options) =>
        !string.Equals(options.AgentToken, options.AdminToken, StringComparison.Ordinal);

    public static bool HasValidJwt(ApiSecurityOptions options)
    {
        var jwt = options.Jwt;
        if (!jwt.IsEnabled)
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(jwt.Audience) || jwt.ClockSkew < TimeSpan.Zero)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(jwt.RequiredScope) && string.IsNullOrWhiteSpace(jwt.RequiredRole))
        {
            return false;
        }

        return IsHttpsAbsoluteUri(jwt.Authority) &&
            (string.IsNullOrWhiteSpace(jwt.MetadataAddress) ||
             IsHttpsAbsoluteUri(jwt.MetadataAddress));
    }

    private static bool IsMissingOrUsable(string? value) =>
        string.IsNullOrWhiteSpace(value) || value.Length >= MinimumTokenLength;

    private static bool IsHttpsAbsoluteUri(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps;
}

public sealed class UpdateManifestOptions
{
    public string TargetServiceName { get; set; } = "SwLicenseWatcher.Agent.Worker";

    public string Version { get; set; } = "1.0.0";

    [Required]
    public string PackageUrl { get; set; } = "https://updates.example.local/sw-license-watcher/worker-1.0.0.zip";

    public string Sha256 { get; set; } = "REPLACE_WITH_RELEASE_SHA256";

    public bool RequireAuthenticode { get; set; } = true;

    public int RollbackAfterMinutes { get; set; } = 10;

    public UpdateManifest ToManifest() =>
        new(TargetServiceName, Version, PackageUrl, Sha256, RequireAuthenticode, RollbackAfterMinutes);
}

public sealed class GitHubUpdateOptions
{
    public string Owner { get; set; } = string.Empty;

    public string Repository { get; set; } = string.Empty;

    public string Token { get; set; } = string.Empty;

    public string PackageDirectory { get; set; } = "update-packages";

    public long MaxPackageBytes { get; set; } = 512 * 1024 * 1024;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    public int ReleaseListLimit { get; set; } = 15;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Owner) && !string.IsNullOrWhiteSpace(Repository);
}

public sealed class ArtifactSigningOptions
{
    public bool Enabled { get; set; }

    public bool SignClientPackages { get; set; }

    public bool SignServerPackages { get; set; }

    public string Endpoint { get; set; } = string.Empty;

    public string AccountName { get; set; } = string.Empty;

    public string CertificateProfileName { get; set; } = string.Empty;

    public string TimestampUrl { get; set; } = "http://timestamp.acs.microsoft.com";

    public string SignToolPath { get; set; } = string.Empty;

    public string DlibPath { get; set; } = string.Empty;

    public string TenantId { get; set; } = string.Empty;

    public string ClientId { get; set; } = string.Empty;

    public string ClientSecret { get; set; } = string.Empty;

    public string ClientCertificatePath { get; set; } = string.Empty;

    public string ClientCertificatePassword { get; set; } = string.Empty;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(10);

    public bool HasCredentialOverride =>
        !string.IsNullOrWhiteSpace(TenantId) ||
        !string.IsNullOrWhiteSpace(ClientId) ||
        !string.IsNullOrWhiteSpace(ClientSecret) ||
        !string.IsNullOrWhiteSpace(ClientCertificatePath) ||
        !string.IsNullOrWhiteSpace(ClientCertificatePassword);

    public bool IsConfigured =>
        Enabled &&
        !string.IsNullOrWhiteSpace(Endpoint) &&
        !string.IsNullOrWhiteSpace(AccountName) &&
        !string.IsNullOrWhiteSpace(CertificateProfileName) &&
        !string.IsNullOrWhiteSpace(SignToolPath) &&
        !string.IsNullOrWhiteSpace(DlibPath);

    public bool ShouldSignClient => SignClientPackages && IsConfigured;

    public bool ShouldSignServer => SignServerPackages && IsConfigured;

    public TimeSpan EffectiveTimeout => Timeout > TimeSpan.Zero ? Timeout : TimeSpan.FromMinutes(10);

    public string EffectiveTimestampUrl =>
        string.IsNullOrWhiteSpace(TimestampUrl) ? "http://timestamp.acs.microsoft.com" : TimestampUrl.Trim();
}

public enum StorageProvider
{
    SqlServer,
    MySql,
    PostgreSql
}

public static class StorageProviders
{
    public static bool TryParse(string? value, out StorageProvider provider)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Equals("SqlServer", StringComparison.OrdinalIgnoreCase))
        {
            provider = StorageProvider.SqlServer;
            return true;
        }

        if (value.Equals("MySql", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("MariaDB", StringComparison.OrdinalIgnoreCase))
        {
            provider = StorageProvider.MySql;
            return true;
        }

        if (value.Equals("PostgreSql", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("Postgres", StringComparison.OrdinalIgnoreCase) ||
            value.Equals("PgSql", StringComparison.OrdinalIgnoreCase))
        {
            provider = StorageProvider.PostgreSql;
            return true;
        }

        provider = StorageProvider.SqlServer;
        return false;
    }

    public static StorageProvider Parse(string? value) =>
        TryParse(value, out var provider)
            ? provider
            : throw new InvalidOperationException(
                "Storage:Provider must be SqlServer, MySql, MariaDB, or PostgreSql.");

    public static string SectionName(StorageProvider provider) => provider switch
    {
        StorageProvider.MySql => "MySql",
        StorageProvider.PostgreSql => "PostgreSql",
        _ => "SqlServer"
    };

    public static int IdentifierMaxLength(StorageProvider provider) => provider switch
    {
        StorageProvider.MySql => SqlIdentifierValidator.MySqlMaxLength,
        StorageProvider.PostgreSql => SqlIdentifierValidator.PostgreSqlMaxLength,
        _ => SqlIdentifierValidator.SqlServerMaxLength
    };

    public static string EngineName(StorageProvider provider) => provider switch
    {
        StorageProvider.MySql => "MySQL",
        StorageProvider.PostgreSql => "PostgreSQL",
        _ => "SQL Server"
    };
}

public sealed class StorageProviderOptions
{
    public string Provider { get; set; } = "SqlServer";
}

public sealed class DatabaseOptions
{
    public bool ApplySchemaOnStartup { get; set; }

    public bool ApplySchemaInBackground { get; set; } = true;

    public TimeSpan SchemaReconcileRetry { get; set; } = TimeSpan.FromSeconds(30);
}

public sealed class SqlServerStorageOptions
{
    public string ConnectionString { get; set; } = string.Empty;

    [Required]
    public string SchemaName { get; set; } = "inventory";

    public PcTableOptions PcTable { get; set; } = new();

    public InstalledSoftwareTableOptions InstalledSoftwareTable { get; set; } = new();

    public SoftwarePolicyTableOptions SoftwarePolicyTable { get; set; } = new();

    public SoftwareViolationTableOptions SoftwareViolationTable { get; set; } = new();

    public StaleHeartbeatNotificationTableOptions StaleHeartbeatNotificationTable { get; set; } = new();

    public UninstallRequestTableOptions UninstallRequestTable { get; set; } = new();

    public SoftwareLicenseTableOptions SoftwareLicenseTable { get; set; } = new();

    public WorkerUpdatePinTableOptions WorkerUpdatePinTable { get; set; } = new();

    public UserMessageTableOptions UserMessageTable { get; set; } = new();

    public SoftwareRemovalTableOptions SoftwareRemovalTable { get; set; } = new();

    public DeviceCaTableOptions DeviceCaTable { get; set; } = new();

    public SoftwareEntitlementTableOptions SoftwareEntitlementTable { get; set; } = new();

    public SoftwareEntitlementPatternTableOptions SoftwareEntitlementPatternTable { get; set; } = new();

    public SoftwareEntitlementSeatTableOptions SoftwareEntitlementSeatTable { get; set; } = new();

    public SoftwareEntitlementSeatPcTableOptions SoftwareEntitlementSeatPcTable { get; set; } = new();
}

public sealed class PcTableOptions
{
    public string TableName { get; set; } = "pc_entity";

    public string PrimaryKeyColumn { get; set; } = "pc_id";

    public string DeviceCodeColumn { get; set; } = "device_code";

    public string HostNameColumn { get; set; } = "host_name";

    public string DomainNameColumn { get; set; } = "domain_name";

    public string OperatingSystemColumn { get; set; } = "operating_system";

    public string AgentVersionColumn { get; set; } = "agent_version";

    public string LastHeartbeatUtcColumn { get; set; } = "last_heartbeat_utc";

    public string LastInventoryUtcColumn { get; set; } = "last_inventory_utc";

    public string AssignedHostNameColumn { get; set; } = "assigned_host_name";

    public string AdminNotesColumn { get; set; } = "admin_notes";

    public string AssignedDeviceCodeColumn { get; set; } = "assigned_device_code";

    public string DeviceIdColumn { get; set; } = "device_id";

    public string DevicePublicKeyColumn { get; set; } = "device_public_key";

    public string DeviceCertificateColumn { get; set; } = "device_certificate";

    public string DeviceKeySha256Column { get; set; } = "device_key_sha256";

    public string InstalledAtUtcColumn { get; set; } = "installed_at_utc";

    public string SupersededAtUtcColumn { get; set; } = "superseded_at_utc";
}

public sealed class DeviceEnrollmentOptions
{
    public string CaKeyPath { get; set; } = "device-ca.mldsa87.json";
}

public sealed class InstalledSoftwareTableOptions
{
    public string TableName { get; set; } = "pc_installed_sw";

    public string PrimaryKeyColumn { get; set; } = "installed_sw_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string DisplayNameColumn { get; set; } = "display_name";

    public string DisplayVersionColumn { get; set; } = "display_version";

    public string PublisherColumn { get; set; } = "publisher";

    public string InstallLocationColumn { get; set; } = "install_location";

    public string DiscoveryScopeColumn { get; set; } = "discovery_scope";

    public string DiscoverySourceColumn { get; set; } = "discovery_source";

    public string ClassificationColumn { get; set; } = "classification";

    public string CollectedAtUtcColumn { get; set; } = "collected_at_utc";

    public string InstalledAtUtcColumn { get; set; } = "installed_at_utc";

    public string ProductKeyColumn { get; set; } = "product_key";

    public string RegistryViewColumn { get; set; } = "registry_view";

    public string RemovalModeColumn { get; set; } = "removal_mode";
}

public sealed class SoftwarePolicyTableOptions
{
    public string TableName { get; set; } = "software_policy_list";

    public string PrimaryKeyColumn { get; set; } = "policy_id";

    public string ClassificationColumn { get; set; } = "classification";

    public string ProductNameColumn { get; set; } = "product_name";

    public string PublisherColumn { get; set; } = "publisher";

    public string VersionPatternColumn { get; set; } = "version_pattern";

    public string NotesColumn { get; set; } = "notes";

    public string EnabledColumn { get; set; } = "enabled";

    public string UpdatedAtUtcColumn { get; set; } = "updated_at_utc";

    public string DefaultLicenseSourceColumn { get; set; } = "default_license_source";
}

public sealed class SoftwareViolationTableOptions
{
    public string TableName { get; set; } = "software_violation";

    public string PrimaryKeyColumn { get; set; } = "violation_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string PolicyForeignKeyColumn { get; set; } = "policy_id";

    public string DisplayNameColumn { get; set; } = "display_name";

    public string DisplayVersionColumn { get; set; } = "display_version";

    public string PublisherColumn { get; set; } = "publisher";

    public string DetectedAtUtcColumn { get; set; } = "detected_at_utc";

    public string LastSeenAtUtcColumn { get; set; } = "last_seen_at_utc";
}

public sealed class StaleHeartbeatNotificationTableOptions
{
    public string TableName { get; set; } = "stale_heartbeat_notification";

    public string PrimaryKeyColumn { get; set; } = "stale_heartbeat_notification_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string NotifiedAtUtcColumn { get; set; } = "notified_at_utc";
}

public sealed class UninstallRequestTableOptions
{
    public string TableName { get; set; } = "pc_uninstall_request";

    public string PrimaryKeyColumn { get; set; } = "uninstall_request_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string StatusColumn { get; set; } = "status";

    public string RequestedAtUtcColumn { get; set; } = "requested_at_utc";

    public string ApprovedAtUtcColumn { get; set; } = "approved_at_utc";

    public string ConsumedAtUtcColumn { get; set; } = "consumed_at_utc";

    public string ExpiresAtUtcColumn { get; set; } = "expires_at_utc";

    public string CodeHashColumn { get; set; } = "code_hash";

    public string CodeColumn { get; set; } = "code";

    public string OriginColumn { get; set; } = "origin";
}

public sealed class SoftwareLicenseTableOptions
{
    public string TableName { get; set; } = "pc_sw_license";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string SoftwareNameColumn { get; set; } = "sw_name";

    public string LicenseSourceColumn { get; set; } = "license_source";

    public string UpdatedAtUtcColumn { get; set; } = "updated_at_utc";
}

public sealed class WorkerUpdatePinTableOptions
{
    public string TableName { get; set; } = "worker_update_pin";

    public string TargetServiceNameColumn { get; set; } = "target_service_name";

    public string VersionColumn { get; set; } = "version";

    public string PackageUrlColumn { get; set; } = "package_url";

    public string Sha256Column { get; set; } = "sha256";

    public string RequireAuthenticodeColumn { get; set; } = "require_authenticode";

    public string RollbackAfterMinutesColumn { get; set; } = "rollback_after_minutes";

    public string UpdatedAtUtcColumn { get; set; } = "updated_at_utc";
}

public sealed class UserMessageTableOptions
{
    public string TableName { get; set; } = "pc_user_message";

    public string PrimaryKeyColumn { get; set; } = "user_message_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string TitleColumn { get; set; } = "title";

    public string BodyColumn { get; set; } = "body";

    public string StatusColumn { get; set; } = "status";

    public string CreatedAtUtcColumn { get; set; } = "created_at_utc";

    public string ConsumedAtUtcColumn { get; set; } = "consumed_at_utc";
}

public sealed class SoftwareRemovalTableOptions
{
    public string TableName { get; set; } = "pc_software_removal";

    public string PrimaryKeyColumn { get; set; } = "software_removal_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";

    public string StatusColumn { get; set; } = "status";

    public string ProductKeyColumn { get; set; } = "product_key";

    public string RegistryViewColumn { get; set; } = "registry_view";

    public string DiscoveryScopeColumn { get; set; } = "discovery_scope";

    public string DisplayNameColumn { get; set; } = "display_name";

    public string DisplayVersionColumn { get; set; } = "display_version";

    public string PublisherColumn { get; set; } = "publisher";

    public string RemovalModeColumn { get; set; } = "removal_mode";

    public string RequestedAtUtcColumn { get; set; } = "requested_at_utc";

    public string ExpiresAtUtcColumn { get; set; } = "expires_at_utc";

    public string ConsumedAtUtcColumn { get; set; } = "consumed_at_utc";

    public string CompletedAtUtcColumn { get; set; } = "completed_at_utc";

    public string ResultMessageColumn { get; set; } = "result_message";
}

public sealed class DeviceCaTableOptions
{
    public string TableName { get; set; } = "device_ca";

    public string SlotColumn { get; set; } = "ca_slot";

    public string AlgorithmColumn { get; set; } = "algorithm";

    public string PublicKeyColumn { get; set; } = "public_key";

    public string PrivateKeyColumn { get; set; } = "private_key";
}

public sealed class SoftwareEntitlementTableOptions
{
    public string TableName { get; set; } = "software_entitlement";

    public string PrimaryKeyColumn { get; set; } = "entitlement_id";

    public string NameColumn { get; set; } = "entitlement_name";

    public string QuantityColumn { get; set; } = "quantity";

    public string PcsPerLicenseColumn { get; set; } = "pcs_per_license";

    public string AllowMultipleVersionsColumn { get; set; } = "allow_multiple_versions";

    public string GrantKindColumn { get; set; } = "grant_kind";

    public string UserQuantityColumn { get; set; } = "user_quantity";

    public string DevicesPerUserColumn { get; set; } = "devices_per_user";

    public string DeviceQuantityColumn { get; set; } = "device_quantity";

    public string DevicesPerDeviceColumn { get; set; } = "devices_per_device";

    public string UpdatedAtUtcColumn { get; set; } = "updated_at_utc";
}

public sealed class SoftwareEntitlementSeatTableOptions
{
    public string TableName { get; set; } = "software_entitlement_seat";

    public string PrimaryKeyColumn { get; set; } = "entitlement_seat_id";

    public string EntitlementForeignKeyColumn { get; set; } = "entitlement_id";

    public string HolderNameColumn { get; set; } = "holder_name";
}

public sealed class SoftwareEntitlementSeatPcTableOptions
{
    public string TableName { get; set; } = "software_entitlement_seat_pc";

    public string PrimaryKeyColumn { get; set; } = "entitlement_seat_pc_id";

    public string SeatForeignKeyColumn { get; set; } = "entitlement_seat_id";

    public string PcForeignKeyColumn { get; set; } = "pc_id";
}

public sealed class SoftwareEntitlementPatternTableOptions
{
    public string TableName { get; set; } = "software_entitlement_pattern";

    public string PrimaryKeyColumn { get; set; } = "entitlement_pattern_id";

    public string EntitlementForeignKeyColumn { get; set; } = "entitlement_id";

    public string ProductNameColumn { get; set; } = "product_name";

    public string PublisherColumn { get; set; } = "publisher";

    public string VersionPatternColumn { get; set; } = "version_pattern";
}

public static class UserMessageGrant
{
    public const string Pending = "pending";

    public const string Consumed = "consumed";

    public const int MaxTitleLength = 128;

    public const int MaxBodyLength = 1024;

    public const int PendingFlushLimit = 5;
}

public sealed class NotificationOptions
{
    public WebhookNotificationOptions Webhook { get; set; } = new();

    public SmtpNotificationOptions Smtp { get; set; } = new();

    public NotificationEventOptions Events { get; set; } = new();

    public TimeSpan StaleHeartbeatThreshold { get; set; } = TimeSpan.FromHours(24);

    public TimeSpan StaleHeartbeatCheckInterval { get; set; } = TimeSpan.FromMinutes(15);

    public bool HasEnabledChannel => Webhook.Enabled || Smtp.Enabled;
}

public sealed class WebhookNotificationOptions
{
    public bool Enabled { get; set; }

    public string Url { get; set; } = string.Empty;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

public sealed class SmtpNotificationOptions
{
    public bool Enabled { get; set; }

    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 587;

    public bool EnableSsl { get; set; } = true;

    public string[] AllowedCertificateThumbprints { get; set; } = [];

    public string UserName { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public string From { get; set; } = string.Empty;

    public string[] Recipients { get; set; } = [];
}

public sealed class NotificationEventOptions
{
    public bool NewSoftware { get; set; } = true;

    public bool StaleHeartbeat { get; set; } = true;

    public bool BlacklistViolation { get; set; } = true;

    public bool UnsignedPackage { get; set; } = true;
}
