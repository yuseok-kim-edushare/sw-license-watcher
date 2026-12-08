namespace SwLicenseWatcher.Core;

public sealed class PostgreSqlSchemaScriptBuilder : ISchemaScriptBuilder
{
    public string Build(SqlServerStorageOptions options) =>
        string.Join(Environment.NewLine + Environment.NewLine, BuildBatches(options));

    public IReadOnlyList<string> BuildBatches(SqlServerStorageOptions options)
    {
        SqlIdentifierValidator.Validate(options, SqlIdentifierValidator.PostgreSqlMaxLength);
        var schema = Q(options.SchemaName);
        var pc = options.PcTable;
        var installedSoftware = options.InstalledSoftwareTable;
        var policy = options.SoftwarePolicyTable;
        var violation = options.SoftwareViolationTable;
        var staleHeartbeat = options.StaleHeartbeatNotificationTable;
        var uninstall = options.UninstallRequestTable;
        var license = options.SoftwareLicenseTable;
        var workerPin = options.WorkerUpdatePinTable;
        var userMessage = options.UserMessageTable;
        var removal = options.SoftwareRemovalTable;
        var deviceCa = options.DeviceCaTable;
        var entitlement = options.SoftwareEntitlementTable;
        var entitlementPattern = options.SoftwareEntitlementPatternTable;
        var seat = options.SoftwareEntitlementSeatTable;
        var seatPc = options.SoftwareEntitlementSeatPcTable;
        var statements = new List<string>
        {
            $"CREATE SCHEMA IF NOT EXISTS {schema}",
            CreatePc(schema, pc),
            CreateInstalledSoftware(schema, installedSoftware, pc),
            CreatePolicy(schema, policy),
            CreateViolation(schema, violation, pc, policy),
            CreateStaleHeartbeat(schema, staleHeartbeat, pc),
            CreateUninstall(schema, uninstall, pc),
            CreateLicense(schema, license, pc),
            CreateWorkerPin(schema, workerPin),
            CreateUserMessage(schema, userMessage, pc),
            CreateSoftwareRemoval(schema, removal, pc),
            CreateDeviceCa(schema, deviceCa),
            CreateEntitlement(schema, entitlement),
            CreateEntitlementPattern(schema, entitlementPattern, entitlement),
            CreateEntitlementSeat(schema, seat, entitlement),
            CreateEntitlementSeatPc(schema, seatPc, seat, pc)
        };

        AddColumn(statements, schema, entitlement.TableName, entitlement.GrantKindColumn, $"varchar(16) NOT NULL DEFAULT '{EntitlementGrantKinds.Device}'");
        AddColumn(statements, schema, entitlement.TableName, entitlement.PcsPerLicenseColumn, "integer NOT NULL DEFAULT 1");
        AddColumn(statements, schema, entitlement.TableName, entitlement.AllowMultipleVersionsColumn, "boolean NOT NULL DEFAULT false");
        AddColumn(statements, schema, entitlement.TableName, entitlement.UserQuantityColumn, "integer NULL");
        AddColumn(statements, schema, entitlement.TableName, entitlement.DevicesPerUserColumn, "integer NULL");
        AddColumn(statements, schema, entitlement.TableName, entitlement.DeviceQuantityColumn, "integer NULL");
        AddColumn(statements, schema, entitlement.TableName, entitlement.DevicesPerDeviceColumn, "integer NULL");
        AddEntitlementTermBackfill(statements, schema, entitlement);
        AddColumn(statements, schema, policy.TableName, policy.DefaultLicenseSourceColumn, "varchar(16)");
        AddColumn(statements, schema, pc.TableName, pc.AssignedHostNameColumn, "varchar(128)");
        AddColumn(statements, schema, pc.TableName, pc.AdminNotesColumn, "varchar(1024)");
        AddColumn(statements, schema, pc.TableName, pc.AssignedDeviceCodeColumn, "varchar(128)");
        AddColumn(statements, schema, pc.TableName, pc.DeviceIdColumn, "varchar(36)");
        AddColumn(statements, schema, pc.TableName, pc.DevicePublicKeyColumn, "text");
        AddColumn(statements, schema, pc.TableName, pc.DeviceCertificateColumn, "text");
        AddColumn(statements, schema, pc.TableName, pc.DeviceKeySha256Column, "char(64)");
        AddColumn(statements, schema, pc.TableName, pc.InstalledAtUtcColumn, "timestamptz");
        AddColumn(statements, schema, pc.TableName, pc.SupersededAtUtcColumn, "timestamptz");
        AddColumn(statements, schema, installedSoftware.TableName, installedSoftware.InstalledAtUtcColumn, "timestamptz");
        AddColumn(statements, schema, installedSoftware.TableName, installedSoftware.ProductKeyColumn, "varchar(255)");
        AddColumn(statements, schema, installedSoftware.TableName, installedSoftware.RegistryViewColumn, "varchar(16)");
        AddColumn(statements, schema, installedSoftware.TableName, installedSoftware.RemovalModeColumn, "varchar(16)");
        statements.Add($"ALTER TABLE {schema}.{Q(pc.TableName)} DROP CONSTRAINT IF EXISTS {Q(Ident("UX", pc.TableName, pc.DeviceCodeColumn))}");
        statements.Add(
            $"ALTER TABLE {schema}.{Q(uninstall.TableName)} ADD COLUMN IF NOT EXISTS {Q(uninstall.OriginColumn)} varchar(16) NOT NULL DEFAULT '{UninstallGrant.OriginAgent}'");

        AddPartialUniqueIndex(statements, schema, pc.TableName, pc.DeviceIdColumn);
        AddPartialUniqueIndex(statements, schema, pc.TableName, pc.AssignedDeviceCodeColumn);
        AddPartialUniqueIndex(statements, schema, pc.TableName, pc.DeviceKeySha256Column);
        AddIndex(statements, schema, pc.TableName, pc.DeviceCodeColumn);
        statements.Add(BackfillInstalledAt(schema, pc));
        AddIndex(statements, schema, installedSoftware.TableName, installedSoftware.PcForeignKeyColumn);
        AddIndex(statements, schema, installedSoftware.TableName, installedSoftware.ClassificationColumn);
        AddIndex(statements, schema, policy.TableName, policy.ClassificationColumn);
        AddIndex(statements, schema, violation.TableName, violation.PolicyForeignKeyColumn);
        AddIndex(statements, schema, uninstall.TableName, uninstall.PcForeignKeyColumn);
        AddIndex(statements, schema, uninstall.TableName, uninstall.StatusColumn);
        AddIndex(statements, schema, license.TableName, license.PcForeignKeyColumn);
        AddIndex(statements, schema, userMessage.TableName, userMessage.PcForeignKeyColumn);
        AddIndex(statements, schema, userMessage.TableName, userMessage.StatusColumn);
        AddIndex(statements, schema, removal.TableName, removal.PcForeignKeyColumn);
        AddIndex(statements, schema, removal.TableName, removal.StatusColumn);
        AddIndex(statements, schema, entitlementPattern.TableName, entitlementPattern.EntitlementForeignKeyColumn);
        AddIndex(statements, schema, seat.TableName, seat.EntitlementForeignKeyColumn);
        AddIndex(statements, schema, seatPc.TableName, seatPc.PcForeignKeyColumn);
        return statements;
    }

    private static string CreatePc(string schema, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(pc.TableName)} (
            {Q(pc.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(pc.DeviceCodeColumn)} varchar(128) NOT NULL,
            {Q(pc.HostNameColumn)} varchar(128) NOT NULL,
            {Q(pc.DomainNameColumn)} varchar(128) NOT NULL,
            {Q(pc.OperatingSystemColumn)} varchar(128) NOT NULL,
            {Q(pc.AgentVersionColumn)} varchar(32) NOT NULL,
            {Q(pc.LastHeartbeatUtcColumn)} timestamptz NULL,
            {Q(pc.LastInventoryUtcColumn)} timestamptz NULL,
            {Q(pc.AssignedHostNameColumn)} varchar(128) NULL,
            {Q(pc.AdminNotesColumn)} varchar(1024) NULL,
            {Q(pc.AssignedDeviceCodeColumn)} varchar(128) NULL,
            {Q(pc.DeviceIdColumn)} varchar(36) NULL,
            {Q(pc.DevicePublicKeyColumn)} text NULL,
            {Q(pc.DeviceCertificateColumn)} text NULL,
            {Q(pc.DeviceKeySha256Column)} char(64) NULL,
            {Q(pc.InstalledAtUtcColumn)} timestamptz NULL,
            {Q(pc.SupersededAtUtcColumn)} timestamptz NULL
        )
        """;

    private static string CreateInstalledSoftware(string schema, InstalledSoftwareTableOptions software, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(software.TableName)} (
            {Q(software.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(software.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(software.DisplayNameColumn)} varchar(256) NOT NULL,
            {Q(software.DisplayVersionColumn)} varchar(64) NULL,
            {Q(software.PublisherColumn)} varchar(256) NULL,
            {Q(software.InstallLocationColumn)} varchar(512) NULL,
            {Q(software.DiscoveryScopeColumn)} varchar(256) NOT NULL,
            {Q(software.DiscoverySourceColumn)} varchar(64) NOT NULL,
            {Q(software.ClassificationColumn)} varchar(32) NOT NULL,
            {Q(software.CollectedAtUtcColumn)} timestamptz NOT NULL,
            {Q(software.InstalledAtUtcColumn)} timestamptz NULL,
            {Q(software.ProductKeyColumn)} varchar(255) NULL,
            {Q(software.RegistryViewColumn)} varchar(16) NULL,
            {Q(software.RemovalModeColumn)} varchar(16) NULL,
            CONSTRAINT {Q(Ident("FK", software.TableName, pc.TableName))} FOREIGN KEY ({Q(software.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)})
        )
        """;

    private static string CreatePolicy(string schema, SoftwarePolicyTableOptions policy) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(policy.TableName)} (
            {Q(policy.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(policy.ClassificationColumn)} varchar(32) NOT NULL,
            {Q(policy.ProductNameColumn)} varchar(256) NOT NULL,
            {Q(policy.PublisherColumn)} varchar(256) NULL,
            {Q(policy.VersionPatternColumn)} varchar(64) NULL,
            {Q(policy.NotesColumn)} varchar(1024) NULL,
            {Q(policy.EnabledColumn)} boolean NOT NULL DEFAULT TRUE,
            {Q(policy.UpdatedAtUtcColumn)} timestamptz NOT NULL,
            {Q(policy.DefaultLicenseSourceColumn)} varchar(16) NULL
        )
        """;

    private static string CreateViolation(
        string schema,
        SoftwareViolationTableOptions violation,
        PcTableOptions pc,
        SoftwarePolicyTableOptions policy) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(violation.TableName)} (
            {Q(violation.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(violation.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(violation.PolicyForeignKeyColumn)} bigint NOT NULL,
            {Q(violation.DisplayNameColumn)} varchar(256) NOT NULL,
            {Q(violation.DisplayVersionColumn)} varchar(64) NULL,
            {Q(violation.PublisherColumn)} varchar(256) NULL,
            {Q(violation.DetectedAtUtcColumn)} timestamptz NOT NULL,
            {Q(violation.LastSeenAtUtcColumn)} timestamptz NOT NULL,
            CONSTRAINT {Q(Ident("FK", violation.TableName, pc.TableName))} FOREIGN KEY ({Q(violation.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE,
            CONSTRAINT {Q(Ident("FK", violation.TableName, policy.TableName))} FOREIGN KEY ({Q(violation.PolicyForeignKeyColumn)}) REFERENCES {schema}.{Q(policy.TableName)} ({Q(policy.PrimaryKeyColumn)}) ON DELETE CASCADE,
            CONSTRAINT {Q(Ident("UX", violation.TableName, violation.PcForeignKeyColumn, violation.DisplayNameColumn))} UNIQUE ({Q(violation.PcForeignKeyColumn)}, {Q(violation.DisplayNameColumn)})
        )
        """;

    private static string CreateStaleHeartbeat(string schema, StaleHeartbeatNotificationTableOptions stale, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(stale.TableName)} (
            {Q(stale.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(stale.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(stale.NotifiedAtUtcColumn)} timestamptz NOT NULL,
            CONSTRAINT {Q(Ident("FK", stale.TableName, pc.TableName))} FOREIGN KEY ({Q(stale.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE,
            CONSTRAINT {Q(Ident("UX", stale.TableName, stale.PcForeignKeyColumn))} UNIQUE ({Q(stale.PcForeignKeyColumn)})
        )
        """;

    private static string CreateUninstall(string schema, UninstallRequestTableOptions uninstall, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(uninstall.TableName)} (
            {Q(uninstall.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(uninstall.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(uninstall.StatusColumn)} varchar(16) NOT NULL,
            {Q(uninstall.RequestedAtUtcColumn)} timestamptz NOT NULL,
            {Q(uninstall.ApprovedAtUtcColumn)} timestamptz NULL,
            {Q(uninstall.ConsumedAtUtcColumn)} timestamptz NULL,
            {Q(uninstall.ExpiresAtUtcColumn)} timestamptz NULL,
            {Q(uninstall.CodeHashColumn)} varchar(64) NULL,
            {Q(uninstall.CodeColumn)} varchar(16) NULL,
            {Q(uninstall.OriginColumn)} varchar(16) NOT NULL DEFAULT '{UninstallGrant.OriginAgent}',
            CONSTRAINT {Q(Ident("FK", uninstall.TableName, pc.TableName))} FOREIGN KEY ({Q(uninstall.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE
        )
        """;

    private static string CreateLicense(string schema, SoftwareLicenseTableOptions license, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(license.TableName)} (
            {Q(license.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(license.SoftwareNameColumn)} varchar(256) NOT NULL,
            {Q(license.LicenseSourceColumn)} varchar(16) NOT NULL,
            {Q(license.UpdatedAtUtcColumn)} timestamptz NOT NULL,
            CONSTRAINT {Q(Ident("UX", license.TableName, license.PcForeignKeyColumn, license.SoftwareNameColumn))} UNIQUE ({Q(license.PcForeignKeyColumn)}, {Q(license.SoftwareNameColumn)}),
            CONSTRAINT {Q(Ident("FK", license.TableName, pc.TableName))} FOREIGN KEY ({Q(license.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE
        )
        """;

    private static string CreateWorkerPin(string schema, WorkerUpdatePinTableOptions pin) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(pin.TableName)} (
            {Q(pin.TargetServiceNameColumn)} varchar(128) NOT NULL,
            {Q(pin.VersionColumn)} varchar(32) NOT NULL,
            {Q(pin.PackageUrlColumn)} varchar(2048) NOT NULL,
            {Q(pin.Sha256Column)} varchar(64) NOT NULL,
            {Q(pin.RequireAuthenticodeColumn)} boolean NOT NULL DEFAULT TRUE,
            {Q(pin.RollbackAfterMinutesColumn)} integer NOT NULL,
            {Q(pin.UpdatedAtUtcColumn)} timestamptz NOT NULL,
            CONSTRAINT {Q(Ident("PK", pin.TableName))} PRIMARY KEY ({Q(pin.TargetServiceNameColumn)})
        )
        """;

    private static string CreateSoftwareRemoval(string schema, SoftwareRemovalTableOptions removal, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(removal.TableName)} (
            {Q(removal.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(removal.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(removal.StatusColumn)} varchar(16) NOT NULL,
            {Q(removal.ProductKeyColumn)} varchar(255) NOT NULL,
            {Q(removal.RegistryViewColumn)} varchar(16) NOT NULL,
            {Q(removal.DiscoveryScopeColumn)} varchar(256) NOT NULL,
            {Q(removal.DisplayNameColumn)} varchar(256) NOT NULL,
            {Q(removal.DisplayVersionColumn)} varchar(64) NULL,
            {Q(removal.PublisherColumn)} varchar(256) NULL,
            {Q(removal.RemovalModeColumn)} varchar(16) NOT NULL,
            {Q(removal.RequestedAtUtcColumn)} timestamptz NOT NULL,
            {Q(removal.ExpiresAtUtcColumn)} timestamptz NOT NULL,
            {Q(removal.ConsumedAtUtcColumn)} timestamptz NULL,
            {Q(removal.CompletedAtUtcColumn)} timestamptz NULL,
            {Q(removal.ResultMessageColumn)} varchar(256) NULL,
            CONSTRAINT {Q(Ident("FK", removal.TableName, pc.TableName))} FOREIGN KEY ({Q(removal.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE
        )
        """;

    private static string CreateDeviceCa(string schema, DeviceCaTableOptions deviceCa) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(deviceCa.TableName)} (
            {Q(deviceCa.SlotColumn)} integer NOT NULL,
            {Q(deviceCa.AlgorithmColumn)} varchar(32) NOT NULL,
            {Q(deviceCa.PublicKeyColumn)} text NOT NULL,
            {Q(deviceCa.PrivateKeyColumn)} text NOT NULL,
            CONSTRAINT {Q(Ident("PK", deviceCa.TableName))} PRIMARY KEY ({Q(deviceCa.SlotColumn)})
        )
        """;

    private static string CreateEntitlement(string schema, SoftwareEntitlementTableOptions entitlement) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(entitlement.TableName)} (
            {Q(entitlement.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(entitlement.NameColumn)} varchar(256) NOT NULL,
            {Q(entitlement.QuantityColumn)} integer NOT NULL,
            {Q(entitlement.PcsPerLicenseColumn)} integer NOT NULL,
            {Q(entitlement.AllowMultipleVersionsColumn)} boolean NOT NULL,
            {Q(entitlement.GrantKindColumn)} varchar(16) NOT NULL,
            {Q(entitlement.UserQuantityColumn)} integer NULL,
            {Q(entitlement.DevicesPerUserColumn)} integer NULL,
            {Q(entitlement.DeviceQuantityColumn)} integer NULL,
            {Q(entitlement.DevicesPerDeviceColumn)} integer NULL,
            {Q(entitlement.UpdatedAtUtcColumn)} timestamptz NOT NULL
        )
        """;

    private static string CreateEntitlementPattern(
        string schema,
        SoftwareEntitlementPatternTableOptions pattern,
        SoftwareEntitlementTableOptions entitlement) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(pattern.TableName)} (
            {Q(pattern.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(pattern.EntitlementForeignKeyColumn)} bigint NOT NULL,
            {Q(pattern.ProductNameColumn)} varchar(256) NOT NULL,
            {Q(pattern.PublisherColumn)} varchar(256) NULL,
            {Q(pattern.VersionPatternColumn)} varchar(64) NULL,
            CONSTRAINT {Q(Ident("FK", pattern.TableName, entitlement.TableName))} FOREIGN KEY ({Q(pattern.EntitlementForeignKeyColumn)}) REFERENCES {schema}.{Q(entitlement.TableName)} ({Q(entitlement.PrimaryKeyColumn)}) ON DELETE CASCADE
        )
        """;

    private static string CreateEntitlementSeat(string schema, SoftwareEntitlementSeatTableOptions seat, SoftwareEntitlementTableOptions entitlement) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(seat.TableName)} (
            {Q(seat.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(seat.EntitlementForeignKeyColumn)} bigint NOT NULL,
            {Q(seat.HolderNameColumn)} varchar(256) NULL,
            CONSTRAINT {Q(Ident("FK", seat.TableName, entitlement.TableName))} FOREIGN KEY ({Q(seat.EntitlementForeignKeyColumn)}) REFERENCES {schema}.{Q(entitlement.TableName)} ({Q(entitlement.PrimaryKeyColumn)}) ON DELETE CASCADE
        )
        """;

    private static string CreateEntitlementSeatPc(
        string schema,
        SoftwareEntitlementSeatPcTableOptions seatPc,
        SoftwareEntitlementSeatTableOptions seat,
        PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(seatPc.TableName)} (
            {Q(seatPc.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(seatPc.SeatForeignKeyColumn)} bigint NOT NULL,
            {Q(seatPc.PcForeignKeyColumn)} bigint NOT NULL,
            CONSTRAINT {Q(Ident("FK", seatPc.TableName, seat.TableName))} FOREIGN KEY ({Q(seatPc.SeatForeignKeyColumn)}) REFERENCES {schema}.{Q(seat.TableName)} ({Q(seat.PrimaryKeyColumn)}) ON DELETE CASCADE,
            CONSTRAINT {Q(Ident("FK", seatPc.TableName, pc.TableName))} FOREIGN KEY ({Q(seatPc.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE,
            CONSTRAINT {Q(Ident("UX", seatPc.TableName, seatPc.SeatForeignKeyColumn, seatPc.PcForeignKeyColumn))} UNIQUE ({Q(seatPc.SeatForeignKeyColumn)}, {Q(seatPc.PcForeignKeyColumn)})
        )
        """;

    private static string CreateUserMessage(string schema, UserMessageTableOptions message, PcTableOptions pc) => $"""
        CREATE TABLE IF NOT EXISTS {schema}.{Q(message.TableName)} (
            {Q(message.PrimaryKeyColumn)} bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            {Q(message.PcForeignKeyColumn)} bigint NOT NULL,
            {Q(message.TitleColumn)} varchar(128) NOT NULL,
            {Q(message.BodyColumn)} varchar(1024) NOT NULL,
            {Q(message.StatusColumn)} varchar(16) NOT NULL,
            {Q(message.CreatedAtUtcColumn)} timestamptz NOT NULL,
            {Q(message.ConsumedAtUtcColumn)} timestamptz NULL,
            CONSTRAINT {Q(Ident("FK", message.TableName, pc.TableName))} FOREIGN KEY ({Q(message.PcForeignKeyColumn)}) REFERENCES {schema}.{Q(pc.TableName)} ({Q(pc.PrimaryKeyColumn)}) ON DELETE CASCADE
        )
        """;

    private static void AddEntitlementTermBackfill(List<string> statements, string schema, SoftwareEntitlementTableOptions entitlement)
    {
        // One statement per batch. A second UPDATE in the same command is a syntax error on PostgreSQL.
        var table = $"{schema}.{Q(entitlement.TableName)}";
        statements.Add($"""
            UPDATE {table}
            SET {Q(entitlement.UserQuantityColumn)} = {Q(entitlement.QuantityColumn)},
                {Q(entitlement.DevicesPerUserColumn)} = {Q(entitlement.PcsPerLicenseColumn)}
            WHERE {Q(entitlement.GrantKindColumn)} = '{EntitlementGrantKinds.User}'
              AND {Q(entitlement.UserQuantityColumn)} IS NULL
              AND {Q(entitlement.DeviceQuantityColumn)} IS NULL
            """);
        statements.Add($"""
            UPDATE {table}
            SET {Q(entitlement.DeviceQuantityColumn)} = {Q(entitlement.QuantityColumn)},
                {Q(entitlement.DevicesPerDeviceColumn)} = {Q(entitlement.PcsPerLicenseColumn)}
            WHERE {Q(entitlement.GrantKindColumn)} <> '{EntitlementGrantKinds.User}'
              AND {Q(entitlement.UserQuantityColumn)} IS NULL
              AND {Q(entitlement.DeviceQuantityColumn)} IS NULL
            """);
    }

    private static string BackfillInstalledAt(string schema, PcTableOptions pc)
    {
        var table = $"{schema}.{Q(pc.TableName)}";
        var certificate = Q(pc.DeviceCertificateColumn);
        var installed = Q(pc.InstalledAtUtcColumn);
        return $"""
            UPDATE {table}
            SET {installed} = to_timestamp(({certificate}::jsonb ->> 'iat')::double precision)
            WHERE {installed} IS NULL
              AND {certificate} IS NOT NULL
              AND left(btrim({certificate}), 1) = chr(123)
              AND ({certificate}::jsonb ->> 'iat') ~ '^[0-9]+$'
            """;
    }

    private static void AddColumn(List<string> statements, string schema, string table, string column, string definition) =>
        statements.Add($"ALTER TABLE {schema}.{Q(table)} ADD COLUMN IF NOT EXISTS {Q(column)} {definition}");

    private static void AddIndex(List<string> statements, string schema, string table, string column)
    {
        var name = Ident("IX", table, column);
        statements.Add($"CREATE INDEX IF NOT EXISTS {Q(name)} ON {schema}.{Q(table)} ({Q(column)})");
    }

    private static void AddPartialUniqueIndex(List<string> statements, string schema, string table, string column)
    {
        var name = Ident("UX", table, column);
        statements.Add($"CREATE UNIQUE INDEX IF NOT EXISTS {Q(name)} ON {schema}.{Q(table)} ({Q(column)}) WHERE {Q(column)} IS NOT NULL");
    }

    private static string Ident(string prefix, params string[] parts) =>
        SchemaIdentifiers.Build(prefix, SqlIdentifierValidator.PostgreSqlMaxLength, parts);

    private static string Q(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
