using System.Security.Cryptography;
using System.Text;

namespace SwLicenseWatcher.Core;

public interface ISchemaScriptBuilder
{
    string Build(SqlServerStorageOptions options);

    IReadOnlyList<string> BuildBatches(SqlServerStorageOptions options) =>
        SqlScriptBatchSplitter.Split(Build(options));
}

public sealed class SqlServerSchemaScriptBuilder : ISchemaScriptBuilder
{
    public string Build(SqlServerStorageOptions options)
    {
        SqlIdentifierValidator.Validate(options);
        var schema = Escape(options.SchemaName);
        var schemaLiteral = EscapeSqlLiteral(options.SchemaName);
        var schemaCommandIdentifier = EscapeSqlLiteral(schema);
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

        var sql = new StringBuilder();
        sql.AppendLine($"IF SCHEMA_ID(N'{schemaLiteral}') IS NULL EXEC(N'CREATE SCHEMA [{schemaCommandIdentifier}]');");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, pc.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(pc.TableName)}] (");
        sql.AppendLine($"    [{Escape(pc.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(pc.DeviceCodeColumn)}] NVARCHAR(128) NOT NULL,");
        sql.AppendLine($"    [{Escape(pc.HostNameColumn)}] NVARCHAR(128) NOT NULL,");
        sql.AppendLine($"    [{Escape(pc.DomainNameColumn)}] NVARCHAR(128) NOT NULL,");
        sql.AppendLine($"    [{Escape(pc.OperatingSystemColumn)}] NVARCHAR(128) NOT NULL,");
        sql.AppendLine($"    [{Escape(pc.AgentVersionColumn)}] NVARCHAR(32) NOT NULL,");
        sql.AppendLine($"    [{Escape(pc.LastHeartbeatUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(pc.LastInventoryUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(pc.AssignedHostNameColumn)}] NVARCHAR(128) NULL,");
        sql.AppendLine($"    [{Escape(pc.AdminNotesColumn)}] NVARCHAR(1024) NULL,");
        sql.AppendLine($"    [{Escape(pc.AssignedDeviceCodeColumn)}] NVARCHAR(128) NULL,");
        sql.AppendLine($"    [{Escape(pc.DeviceIdColumn)}] NVARCHAR(36) NULL,");
        sql.AppendLine($"    [{Escape(pc.DevicePublicKeyColumn)}] NVARCHAR(MAX) NULL,");
        sql.AppendLine($"    [{Escape(pc.DeviceCertificateColumn)}] NVARCHAR(MAX) NULL,");
        sql.AppendLine($"    [{Escape(pc.DeviceKeySha256Column)}] CHAR(64) NULL,");
        sql.AppendLine($"    [{Escape(pc.InstalledAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(pc.SupersededAtUtcColumn)}] DATETIMEOFFSET NULL");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, installedSoftware.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(installedSoftware.TableName)}] (");
        sql.AppendLine($"    [{Escape(installedSoftware.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(installedSoftware.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.DisplayNameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.DisplayVersionColumn)}] NVARCHAR(64) NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.PublisherColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.InstallLocationColumn)}] NVARCHAR(512) NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.DiscoveryScopeColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.DiscoverySourceColumn)}] NVARCHAR(64) NOT NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.ClassificationColumn)}] NVARCHAR(32) NOT NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.CollectedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.InstalledAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.ProductKeyColumn)}] NVARCHAR(255) NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.RegistryViewColumn)}] NVARCHAR(16) NULL,");
        sql.AppendLine($"    [{Escape(installedSoftware.RemovalModeColumn)}] NVARCHAR(16) NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", installedSoftware.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(installedSoftware.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}])");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, policy.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(policy.TableName)}] (");
        sql.AppendLine($"    [{Escape(policy.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(policy.ClassificationColumn)}] NVARCHAR(32) NOT NULL,");
        sql.AppendLine($"    [{Escape(policy.ProductNameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(policy.PublisherColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    [{Escape(policy.VersionPatternColumn)}] NVARCHAR(64) NULL,");
        sql.AppendLine($"    [{Escape(policy.NotesColumn)}] NVARCHAR(1024) NULL,");
        sql.AppendLine($"    [{Escape(policy.EnabledColumn)}] BIT NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", policy.TableName, policy.EnabledColumn))}] DEFAULT(1),");
        sql.AppendLine($"    [{Escape(policy.UpdatedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(policy.DefaultLicenseSourceColumn)}] NVARCHAR(16) NULL");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, violation.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(violation.TableName)}] (");
        sql.AppendLine($"    [{Escape(violation.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(violation.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(violation.PolicyForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(violation.DisplayNameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(violation.DisplayVersionColumn)}] NVARCHAR(64) NULL,");
        sql.AppendLine($"    [{Escape(violation.PublisherColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    [{Escape(violation.DetectedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(violation.LastSeenAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", violation.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(violation.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", violation.TableName, policy.TableName))}] FOREIGN KEY ([{Escape(violation.PolicyForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(policy.TableName)}]([{Escape(policy.PrimaryKeyColumn)}]) ON DELETE CASCADE,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("UX", violation.TableName, violation.PcForeignKeyColumn, violation.DisplayNameColumn))}] UNIQUE ([{Escape(violation.PcForeignKeyColumn)}], [{Escape(violation.DisplayNameColumn)}])");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, staleHeartbeat.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(staleHeartbeat.TableName)}] (");
        sql.AppendLine($"    [{Escape(staleHeartbeat.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(staleHeartbeat.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(staleHeartbeat.NotifiedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", staleHeartbeat.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(staleHeartbeat.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("UX", staleHeartbeat.TableName, staleHeartbeat.PcForeignKeyColumn))}] UNIQUE ([{Escape(staleHeartbeat.PcForeignKeyColumn)}])");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, uninstall.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(uninstall.TableName)}] (");
        sql.AppendLine($"    [{Escape(uninstall.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(uninstall.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(uninstall.StatusColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(uninstall.RequestedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(uninstall.ApprovedAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(uninstall.ConsumedAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(uninstall.ExpiresAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(uninstall.CodeHashColumn)}] NVARCHAR(64) NULL,");
        sql.AppendLine($"    [{Escape(uninstall.CodeColumn)}] NVARCHAR(16) NULL,");
        sql.AppendLine($"    [{Escape(uninstall.OriginColumn)}] NVARCHAR(16) NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", uninstall.TableName, uninstall.OriginColumn))}] DEFAULT(N'{UninstallGrant.OriginAgent}'),");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", uninstall.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(uninstall.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, license.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(license.TableName)}] (");
        sql.AppendLine($"    [{Escape(license.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(license.SoftwareNameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(license.LicenseSourceColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(license.UpdatedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("UX", license.TableName, license.PcForeignKeyColumn, license.SoftwareNameColumn))}] UNIQUE ([{Escape(license.PcForeignKeyColumn)}], [{Escape(license.SoftwareNameColumn)}]),");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", license.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(license.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, workerPin.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(workerPin.TableName)}] (");
        sql.AppendLine($"    [{Escape(workerPin.TargetServiceNameColumn)}] NVARCHAR(128) NOT NULL,");
        sql.AppendLine($"    [{Escape(workerPin.VersionColumn)}] NVARCHAR(32) NOT NULL,");
        sql.AppendLine($"    [{Escape(workerPin.PackageUrlColumn)}] NVARCHAR(2048) NOT NULL,");
        sql.AppendLine($"    [{Escape(workerPin.Sha256Column)}] NVARCHAR(64) NOT NULL,");
        sql.AppendLine($"    [{Escape(workerPin.RequireAuthenticodeColumn)}] BIT NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", workerPin.TableName, workerPin.RequireAuthenticodeColumn))}] DEFAULT(1),");
        sql.AppendLine($"    [{Escape(workerPin.RollbackAfterMinutesColumn)}] INT NOT NULL,");
        sql.AppendLine($"    [{Escape(workerPin.UpdatedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("PK", workerPin.TableName))}] PRIMARY KEY ([{Escape(workerPin.TargetServiceNameColumn)}])");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, userMessage.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(userMessage.TableName)}] (");
        sql.AppendLine($"    [{Escape(userMessage.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(userMessage.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(userMessage.TitleColumn)}] NVARCHAR(128) NOT NULL,");
        sql.AppendLine($"    [{Escape(userMessage.BodyColumn)}] NVARCHAR(1024) NOT NULL,");
        sql.AppendLine($"    [{Escape(userMessage.StatusColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(userMessage.CreatedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(userMessage.ConsumedAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", userMessage.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(userMessage.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, removal.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(removal.TableName)}] (");
        sql.AppendLine($"    [{Escape(removal.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(removal.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.StatusColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.ProductKeyColumn)}] NVARCHAR(255) NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.RegistryViewColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.DiscoveryScopeColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.DisplayNameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.DisplayVersionColumn)}] NVARCHAR(64) NULL,");
        sql.AppendLine($"    [{Escape(removal.PublisherColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    [{Escape(removal.RemovalModeColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.RequestedAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.ExpiresAtUtcColumn)}] DATETIMEOFFSET NOT NULL,");
        sql.AppendLine($"    [{Escape(removal.ConsumedAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(removal.CompletedAtUtcColumn)}] DATETIMEOFFSET NULL,");
        sql.AppendLine($"    [{Escape(removal.ResultMessageColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", removal.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(removal.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, deviceCa.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(deviceCa.TableName)}] (");
        sql.AppendLine($"    [{Escape(deviceCa.SlotColumn)}] INT NOT NULL,");
        sql.AppendLine($"    [{Escape(deviceCa.AlgorithmColumn)}] NVARCHAR(32) NOT NULL,");
        sql.AppendLine($"    [{Escape(deviceCa.PublicKeyColumn)}] NVARCHAR(MAX) NOT NULL,");
        sql.AppendLine($"    [{Escape(deviceCa.PrivateKeyColumn)}] NVARCHAR(MAX) NOT NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("PK", deviceCa.TableName))}] PRIMARY KEY ([{Escape(deviceCa.SlotColumn)}])");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, entitlement.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(entitlement.TableName)}] (");
        sql.AppendLine($"    [{Escape(entitlement.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(entitlement.NameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.QuantityColumn)}] INT NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.PcsPerLicenseColumn)}] INT NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.AllowMultipleVersionsColumn)}] BIT NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.GrantKindColumn)}] NVARCHAR(16) NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.UserQuantityColumn)}] INT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.DevicesPerUserColumn)}] INT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.DeviceQuantityColumn)}] INT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.DevicesPerDeviceColumn)}] INT NULL,");
        sql.AppendLine($"    [{Escape(entitlement.UpdatedAtUtcColumn)}] DATETIMEOFFSET NOT NULL");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, entitlementPattern.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(entitlementPattern.TableName)}] (");
        sql.AppendLine($"    [{Escape(entitlementPattern.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(entitlementPattern.EntitlementForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlementPattern.ProductNameColumn)}] NVARCHAR(256) NOT NULL,");
        sql.AppendLine($"    [{Escape(entitlementPattern.PublisherColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    [{Escape(entitlementPattern.VersionPatternColumn)}] NVARCHAR(64) NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", entitlementPattern.TableName, entitlement.TableName))}] FOREIGN KEY ([{Escape(entitlementPattern.EntitlementForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(entitlement.TableName)}]([{Escape(entitlement.PrimaryKeyColumn)}]) ON DELETE CASCADE");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendEntitlementSeats(sql, schema, options);
        AppendColumnIfMissing(
            sql,
            schema,
            entitlement.TableName,
            entitlement.GrantKindColumn,
            $"NVARCHAR(16) NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", entitlement.TableName, entitlement.GrantKindColumn))}] DEFAULT(N'{EntitlementGrantKinds.Device}')");
        AppendColumnIfMissing(
            sql,
            schema,
            entitlement.TableName,
            entitlement.PcsPerLicenseColumn,
            $"INT NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", entitlement.TableName, entitlement.PcsPerLicenseColumn))}] DEFAULT(1)");
        AppendColumnIfMissing(
            sql,
            schema,
            entitlement.TableName,
            entitlement.AllowMultipleVersionsColumn,
            $"BIT NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", entitlement.TableName, entitlement.AllowMultipleVersionsColumn))}] DEFAULT(0)");
        AppendColumnIfMissing(sql, schema, entitlement.TableName, entitlement.UserQuantityColumn, "INT NULL");
        AppendColumnIfMissing(sql, schema, entitlement.TableName, entitlement.DevicesPerUserColumn, "INT NULL");
        AppendColumnIfMissing(sql, schema, entitlement.TableName, entitlement.DeviceQuantityColumn, "INT NULL");
        AppendColumnIfMissing(sql, schema, entitlement.TableName, entitlement.DevicesPerDeviceColumn, "INT NULL");
        AppendColumnIfMissing(sql, schema, policy.TableName, policy.DefaultLicenseSourceColumn, "NVARCHAR(16) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.AssignedHostNameColumn, "NVARCHAR(128) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.AdminNotesColumn, "NVARCHAR(1024) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.AssignedDeviceCodeColumn, "NVARCHAR(128) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.DeviceIdColumn, "NVARCHAR(36) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.DevicePublicKeyColumn, "NVARCHAR(MAX) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.DeviceCertificateColumn, "NVARCHAR(MAX) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.DeviceKeySha256Column, "CHAR(64) NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.InstalledAtUtcColumn, "DATETIMEOFFSET NULL");
        AppendColumnIfMissing(sql, schema, pc.TableName, pc.SupersededAtUtcColumn, "DATETIMEOFFSET NULL");
        AppendColumnIfMissing(sql, schema, installedSoftware.TableName, installedSoftware.InstalledAtUtcColumn, "DATETIMEOFFSET NULL");
        AppendColumnIfMissing(sql, schema, installedSoftware.TableName, installedSoftware.ProductKeyColumn, "NVARCHAR(255) NULL");
        AppendColumnIfMissing(sql, schema, installedSoftware.TableName, installedSoftware.RegistryViewColumn, "NVARCHAR(16) NULL");
        AppendColumnIfMissing(sql, schema, installedSoftware.TableName, installedSoftware.RemovalModeColumn, "NVARCHAR(16) NULL");
        AppendColumnIfMissing(
            sql,
            schema,
            uninstall.TableName,
            uninstall.OriginColumn,
            $"NVARCHAR(16) NOT NULL CONSTRAINT [{Escape(BuildIdentifier("DF", uninstall.TableName, uninstall.OriginColumn))}] DEFAULT(N'{UninstallGrant.OriginAgent}')");
        sql.AppendLine();
        AppendDropDeviceCodeUniqueConstraint(sql, schema, pc);
        AppendUniqueIndexIfMissing(sql, schema, pc.TableName, pc.DeviceIdColumn);
        AppendUniqueIndexIfMissing(sql, schema, pc.TableName, pc.AssignedDeviceCodeColumn);
        AppendIndexIfMissing(sql, schema, pc.TableName, pc.DeviceCodeColumn);
        // SQL Server binds new column names when it compiles a batch. The index and
        // backfill must run after the ALTER TABLE above has been executed.
        sql.AppendLine("GO");
        AppendUniqueIndexIfMissing(sql, schema, pc.TableName, pc.DeviceKeySha256Column);
        AppendBackfillInstalledAt(sql, schema, pc);
        AppendBackfillDeviceKeySha256(sql, schema, pc);
        AppendEntitlementTermBackfill(sql, schema, options.SoftwareEntitlementTable);
        AppendIndexIfMissing(sql, schema, installedSoftware.TableName, installedSoftware.PcForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, installedSoftware.TableName, installedSoftware.ClassificationColumn);
        AppendIndexIfMissing(sql, schema, policy.TableName, policy.ClassificationColumn);
        AppendIndexIfMissing(sql, schema, violation.TableName, violation.PolicyForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, uninstall.TableName, uninstall.PcForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, uninstall.TableName, uninstall.StatusColumn);
        AppendIndexIfMissing(sql, schema, license.TableName, license.PcForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, userMessage.TableName, userMessage.PcForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, userMessage.TableName, userMessage.StatusColumn);
        AppendIndexIfMissing(sql, schema, removal.TableName, removal.PcForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, removal.TableName, removal.StatusColumn);
        AppendIndexIfMissing(sql, schema, entitlementPattern.TableName, entitlementPattern.EntitlementForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, options.SoftwareEntitlementSeatTable.TableName, options.SoftwareEntitlementSeatTable.EntitlementForeignKeyColumn);
        AppendIndexIfMissing(sql, schema, options.SoftwareEntitlementSeatPcTable.TableName, options.SoftwareEntitlementSeatPcTable.PcForeignKeyColumn);
        return sql.ToString();
    }

    private static void AppendEntitlementSeats(StringBuilder sql, string schema, SqlServerStorageOptions options)
    {
        var entitlement = options.SoftwareEntitlementTable;
        var pc = options.PcTable;
        var seat = options.SoftwareEntitlementSeatTable;
        var seatPc = options.SoftwareEntitlementSeatPcTable;
        AppendTableIfMissing(sql, schema, seat.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(seat.TableName)}] (");
        sql.AppendLine($"    [{Escape(seat.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(seat.EntitlementForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(seat.HolderNameColumn)}] NVARCHAR(256) NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", seat.TableName, entitlement.TableName))}] FOREIGN KEY ([{Escape(seat.EntitlementForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(entitlement.TableName)}]([{Escape(entitlement.PrimaryKeyColumn)}]) ON DELETE CASCADE");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
        AppendTableIfMissing(sql, schema, seatPc.TableName);
        sql.AppendLine($"CREATE TABLE [{schema}].[{Escape(seatPc.TableName)}] (");
        sql.AppendLine($"    [{Escape(seatPc.PrimaryKeyColumn)}] BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,");
        sql.AppendLine($"    [{Escape(seatPc.SeatForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    [{Escape(seatPc.PcForeignKeyColumn)}] BIGINT NOT NULL,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", seatPc.TableName, seat.TableName))}] FOREIGN KEY ([{Escape(seatPc.SeatForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(seat.TableName)}]([{Escape(seat.PrimaryKeyColumn)}]) ON DELETE CASCADE,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("FK", seatPc.TableName, pc.TableName))}] FOREIGN KEY ([{Escape(seatPc.PcForeignKeyColumn)}]) REFERENCES [{schema}].[{Escape(pc.TableName)}]([{Escape(pc.PrimaryKeyColumn)}]) ON DELETE CASCADE,");
        sql.AppendLine($"    CONSTRAINT [{Escape(BuildIdentifier("UX", seatPc.TableName, seatPc.SeatForeignKeyColumn, seatPc.PcForeignKeyColumn))}] UNIQUE ([{Escape(seatPc.SeatForeignKeyColumn)}], [{Escape(seatPc.PcForeignKeyColumn)}])");
        sql.AppendLine(");");
        sql.AppendLine("END");
        sql.AppendLine();
    }

    private static void AppendTableIfMissing(StringBuilder sql, string escapedSchema, string tableName)
    {
        var objectId = EscapeSqlLiteral($"[{escapedSchema}].[{Escape(tableName)}]");
        sql.AppendLine($"IF OBJECT_ID(N'{objectId}', N'U') IS NULL");
        sql.AppendLine("BEGIN");
    }

    private static void AppendColumnIfMissing(
        StringBuilder sql,
        string escapedSchema,
        string tableName,
        string columnName,
        string definition)
    {
        var objectId = EscapeSqlLiteral($"[{escapedSchema}].[{Escape(tableName)}]");
        var columnLiteral = EscapeSqlLiteral(columnName);
        sql.AppendLine($"IF COL_LENGTH(N'{objectId}', N'{columnLiteral}') IS NULL");
        sql.AppendLine($"ALTER TABLE [{escapedSchema}].[{Escape(tableName)}] ADD [{Escape(columnName)}] {definition};");
    }

    private static void AppendUniqueIndexIfMissing(StringBuilder sql, string escapedSchema, string tableName, string columnName)
    {
        var indexName = Escape(BuildIdentifier("UX", tableName, columnName));
        var objectId = EscapeSqlLiteral($"[{escapedSchema}].[{Escape(tableName)}]");
        var indexLiteral = EscapeSqlLiteral(indexName);
        var column = Escape(columnName);
        sql.AppendLine($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{indexLiteral}' AND object_id = OBJECT_ID(N'{objectId}'))");
        sql.AppendLine($"CREATE UNIQUE INDEX [{indexName}] ON [{escapedSchema}].[{Escape(tableName)}]([{column}]) WHERE [{column}] IS NOT NULL;");
    }

    private static void AppendDropDeviceCodeUniqueConstraint(StringBuilder sql, string escapedSchema, PcTableOptions pc)
    {
        var constraint = Escape(BuildIdentifier("UX", pc.TableName, pc.DeviceCodeColumn));
        var objectId = EscapeSqlLiteral($"[{escapedSchema}].[{Escape(pc.TableName)}]");
        var nameLiteral = EscapeSqlLiteral(constraint);
        sql.AppendLine($"IF EXISTS (SELECT 1 FROM sys.key_constraints WHERE name = N'{nameLiteral}' AND parent_object_id = OBJECT_ID(N'{objectId}'))");
        sql.AppendLine($"ALTER TABLE [{escapedSchema}].[{Escape(pc.TableName)}] DROP CONSTRAINT [{constraint}];");
    }

    private static void AppendBackfillInstalledAt(StringBuilder sql, string escapedSchema, PcTableOptions pc)
    {
        var table = $"[{escapedSchema}].[{Escape(pc.TableName)}]";
        var certificate = $"[{Escape(pc.DeviceCertificateColumn)}]";
        var installed = $"[{Escape(pc.InstalledAtUtcColumn)}]";
        sql.AppendLine($"UPDATE {table}");
        sql.AppendLine($"SET {installed} = DATEADD(SECOND, TRY_CONVERT(int, JSON_VALUE({certificate}, '$.iat')), CONVERT(datetimeoffset, '1970-01-01T00:00:00+00:00'))");
        sql.AppendLine($"WHERE {installed} IS NULL");
        sql.AppendLine($"  AND ISJSON({certificate}) = 1");
        sql.AppendLine($"  AND TRY_CONVERT(bigint, JSON_VALUE({certificate}, '$.iat')) BETWEEN 0 AND 2147483647;");
    }

    private static void AppendEntitlementTermBackfill(StringBuilder sql, string escapedSchema, SoftwareEntitlementTableOptions entitlement)
    {
        var table = $"[{escapedSchema}].[{Escape(entitlement.TableName)}]";
        var quantity = $"[{Escape(entitlement.QuantityColumn)}]";
        var pcs = $"[{Escape(entitlement.PcsPerLicenseColumn)}]";
        var grant = $"[{Escape(entitlement.GrantKindColumn)}]";
        var userQuantity = $"[{Escape(entitlement.UserQuantityColumn)}]";
        var devicesPerUser = $"[{Escape(entitlement.DevicesPerUserColumn)}]";
        var deviceQuantity = $"[{Escape(entitlement.DeviceQuantityColumn)}]";
        var devicesPerDevice = $"[{Escape(entitlement.DevicesPerDeviceColumn)}]";
        sql.AppendLine($"UPDATE {table}");
        sql.AppendLine($"SET {userQuantity} = {quantity}, {devicesPerUser} = {pcs}");
        sql.AppendLine($"WHERE {grant} = N'{EntitlementGrantKinds.User}' AND {userQuantity} IS NULL AND {deviceQuantity} IS NULL;");
        sql.AppendLine($"UPDATE {table}");
        sql.AppendLine($"SET {deviceQuantity} = {quantity}, {devicesPerDevice} = {pcs}");
        sql.AppendLine($"WHERE {grant} <> N'{EntitlementGrantKinds.User}' AND {userQuantity} IS NULL AND {deviceQuantity} IS NULL;");
    }

    private static void AppendBackfillDeviceKeySha256(StringBuilder sql, string escapedSchema, PcTableOptions pc)
    {
        var table = $"[{escapedSchema}].[{Escape(pc.TableName)}]";
        var publicKey = $"[{Escape(pc.DevicePublicKeyColumn)}]";
        var hash = $"[{Escape(pc.DeviceKeySha256Column)}]";
        sql.AppendLine($"UPDATE {table}");
        sql.AppendLine($"SET {hash} = LOWER(CONVERT(varchar(64), HASHBYTES('SHA2_256', CONVERT(varchar(8000), {publicKey})), 2))");
        sql.AppendLine($"WHERE {hash} IS NULL");
        sql.AppendLine($"  AND {publicKey} IS NOT NULL");
        sql.AppendLine($"  AND LEN({publicKey}) BETWEEN 1 AND 8000;");
    }

    private static void AppendIndexIfMissing(StringBuilder sql, string escapedSchema, string tableName, string columnName)
    {
        var indexName = Escape(BuildIdentifier("IX", tableName, columnName));
        var objectId = EscapeSqlLiteral($"[{escapedSchema}].[{Escape(tableName)}]");
        var indexLiteral = EscapeSqlLiteral(indexName);
        sql.AppendLine($"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{indexLiteral}' AND object_id = OBJECT_ID(N'{objectId}'))");
        sql.AppendLine($"CREATE INDEX [{indexName}] ON [{escapedSchema}].[{Escape(tableName)}]([{Escape(columnName)}]);");
    }

    private static string BuildIdentifier(string prefix, params string[] parts)
    {
        var identifier = string.Join('_', [prefix, .. parts]);
        if (identifier.Length <= 128)
        {
            return identifier;
        }

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identifier)))[..16];
        return $"{identifier[..(128 - hash.Length - 1)]}_{hash}";
    }

    internal static string Escape(string identifier) => identifier.Replace("]", "]]", StringComparison.Ordinal);

    internal static string EscapeSqlLiteral(string value) => value.Replace("'", "''", StringComparison.Ordinal);
}

public static class SqlIdentifierValidator
{
    public const int SqlServerMaxLength = 128;

    public const int MySqlMaxLength = 64;

    public const int PostgreSqlMaxLength = 63;

    public static bool IsValid(string? identifier) => IsValid(identifier, SqlServerMaxLength);

    public static bool IsValid(string? identifier, int maxLength) =>
        !string.IsNullOrWhiteSpace(identifier) &&
        identifier.Length <= maxLength &&
        (char.IsAsciiLetter(identifier[0]) || identifier[0] == '_') &&
        identifier.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');

    public static void Validate(SqlServerStorageOptions options) =>
        Validate(options, SqlServerMaxLength);

    public static void Validate(SqlServerStorageOptions options, int maxLength)
    {
        options.ApplyUnspecifiedColumnDefaults();
        var identifiers = new[]
        {
            options.SchemaName,
            options.PcTable.TableName, options.PcTable.PrimaryKeyColumn, options.PcTable.DeviceCodeColumn,
            options.PcTable.HostNameColumn, options.PcTable.DomainNameColumn, options.PcTable.OperatingSystemColumn,
            options.PcTable.AgentVersionColumn, options.PcTable.LastHeartbeatUtcColumn, options.PcTable.LastInventoryUtcColumn,
            options.PcTable.AssignedHostNameColumn, options.PcTable.AdminNotesColumn,
            options.PcTable.AssignedDeviceCodeColumn, options.PcTable.DeviceIdColumn,
            options.PcTable.DevicePublicKeyColumn, options.PcTable.DeviceCertificateColumn,
            options.PcTable.DeviceKeySha256Column, options.PcTable.InstalledAtUtcColumn,
            options.PcTable.SupersededAtUtcColumn,
            options.InstalledSoftwareTable.TableName, options.InstalledSoftwareTable.PrimaryKeyColumn,
            options.InstalledSoftwareTable.PcForeignKeyColumn, options.InstalledSoftwareTable.DisplayNameColumn,
            options.InstalledSoftwareTable.DisplayVersionColumn, options.InstalledSoftwareTable.PublisherColumn,
            options.InstalledSoftwareTable.InstallLocationColumn, options.InstalledSoftwareTable.DiscoveryScopeColumn,
            options.InstalledSoftwareTable.DiscoverySourceColumn, options.InstalledSoftwareTable.ClassificationColumn,
            options.InstalledSoftwareTable.CollectedAtUtcColumn, options.InstalledSoftwareTable.InstalledAtUtcColumn,
            options.InstalledSoftwareTable.ProductKeyColumn, options.InstalledSoftwareTable.RegistryViewColumn,
            options.InstalledSoftwareTable.RemovalModeColumn,
            options.SoftwarePolicyTable.TableName, options.SoftwarePolicyTable.PrimaryKeyColumn,
            options.SoftwarePolicyTable.ClassificationColumn, options.SoftwarePolicyTable.ProductNameColumn,
            options.SoftwarePolicyTable.PublisherColumn, options.SoftwarePolicyTable.VersionPatternColumn,
            options.SoftwarePolicyTable.NotesColumn, options.SoftwarePolicyTable.EnabledColumn,
            options.SoftwarePolicyTable.UpdatedAtUtcColumn, options.SoftwarePolicyTable.DefaultLicenseSourceColumn,
            options.SoftwareViolationTable.TableName, options.SoftwareViolationTable.PrimaryKeyColumn,
            options.SoftwareViolationTable.PcForeignKeyColumn, options.SoftwareViolationTable.PolicyForeignKeyColumn,
            options.SoftwareViolationTable.DisplayNameColumn, options.SoftwareViolationTable.DisplayVersionColumn,
            options.SoftwareViolationTable.PublisherColumn, options.SoftwareViolationTable.DetectedAtUtcColumn,
            options.SoftwareViolationTable.LastSeenAtUtcColumn,
            options.StaleHeartbeatNotificationTable.TableName, options.StaleHeartbeatNotificationTable.PrimaryKeyColumn,
            options.StaleHeartbeatNotificationTable.PcForeignKeyColumn, options.StaleHeartbeatNotificationTable.NotifiedAtUtcColumn,
            options.UninstallRequestTable.TableName, options.UninstallRequestTable.PrimaryKeyColumn,
            options.UninstallRequestTable.PcForeignKeyColumn, options.UninstallRequestTable.StatusColumn,
            options.UninstallRequestTable.RequestedAtUtcColumn, options.UninstallRequestTable.ApprovedAtUtcColumn,
            options.UninstallRequestTable.ConsumedAtUtcColumn, options.UninstallRequestTable.ExpiresAtUtcColumn,
            options.UninstallRequestTable.CodeHashColumn, options.UninstallRequestTable.CodeColumn,
            options.UninstallRequestTable.OriginColumn,
            options.SoftwareLicenseTable.TableName, options.SoftwareLicenseTable.PcForeignKeyColumn,
            options.SoftwareLicenseTable.SoftwareNameColumn, options.SoftwareLicenseTable.LicenseSourceColumn,
            options.SoftwareLicenseTable.UpdatedAtUtcColumn,
            options.WorkerUpdatePinTable.TableName, options.WorkerUpdatePinTable.TargetServiceNameColumn,
            options.WorkerUpdatePinTable.VersionColumn, options.WorkerUpdatePinTable.PackageUrlColumn,
            options.WorkerUpdatePinTable.Sha256Column, options.WorkerUpdatePinTable.RequireAuthenticodeColumn,
            options.WorkerUpdatePinTable.RollbackAfterMinutesColumn, options.WorkerUpdatePinTable.UpdatedAtUtcColumn,
            options.UserMessageTable.TableName, options.UserMessageTable.PrimaryKeyColumn,
            options.UserMessageTable.PcForeignKeyColumn, options.UserMessageTable.TitleColumn,
            options.UserMessageTable.BodyColumn, options.UserMessageTable.StatusColumn,
            options.UserMessageTable.CreatedAtUtcColumn, options.UserMessageTable.ConsumedAtUtcColumn,
            options.SoftwareRemovalTable.TableName, options.SoftwareRemovalTable.PrimaryKeyColumn,
            options.SoftwareRemovalTable.PcForeignKeyColumn, options.SoftwareRemovalTable.StatusColumn,
            options.SoftwareRemovalTable.ProductKeyColumn, options.SoftwareRemovalTable.RegistryViewColumn,
            options.SoftwareRemovalTable.DiscoveryScopeColumn, options.SoftwareRemovalTable.DisplayNameColumn,
            options.SoftwareRemovalTable.DisplayVersionColumn, options.SoftwareRemovalTable.PublisherColumn,
            options.SoftwareRemovalTable.RemovalModeColumn, options.SoftwareRemovalTable.RequestedAtUtcColumn,
            options.SoftwareRemovalTable.ExpiresAtUtcColumn, options.SoftwareRemovalTable.ConsumedAtUtcColumn,
            options.SoftwareRemovalTable.CompletedAtUtcColumn, options.SoftwareRemovalTable.ResultMessageColumn,
            options.DeviceCaTable.TableName, options.DeviceCaTable.SlotColumn, options.DeviceCaTable.AlgorithmColumn,
            options.DeviceCaTable.PublicKeyColumn, options.DeviceCaTable.PrivateKeyColumn,
            options.SoftwareEntitlementTable.TableName, options.SoftwareEntitlementTable.PrimaryKeyColumn,
            options.SoftwareEntitlementTable.NameColumn, options.SoftwareEntitlementTable.QuantityColumn,
            options.SoftwareEntitlementTable.PcsPerLicenseColumn, options.SoftwareEntitlementTable.AllowMultipleVersionsColumn,
            options.SoftwareEntitlementTable.GrantKindColumn,
            options.SoftwareEntitlementTable.UserQuantityColumn, options.SoftwareEntitlementTable.DevicesPerUserColumn,
            options.SoftwareEntitlementTable.DeviceQuantityColumn, options.SoftwareEntitlementTable.DevicesPerDeviceColumn,
            options.SoftwareEntitlementTable.UpdatedAtUtcColumn,
            options.SoftwareEntitlementPatternTable.TableName, options.SoftwareEntitlementPatternTable.PrimaryKeyColumn,
            options.SoftwareEntitlementPatternTable.EntitlementForeignKeyColumn,
            options.SoftwareEntitlementPatternTable.ProductNameColumn, options.SoftwareEntitlementPatternTable.PublisherColumn,
            options.SoftwareEntitlementPatternTable.VersionPatternColumn,
            options.SoftwareEntitlementSeatTable.TableName, options.SoftwareEntitlementSeatTable.PrimaryKeyColumn,
            options.SoftwareEntitlementSeatTable.EntitlementForeignKeyColumn, options.SoftwareEntitlementSeatTable.HolderNameColumn,
            options.SoftwareEntitlementSeatPcTable.TableName, options.SoftwareEntitlementSeatPcTable.PrimaryKeyColumn,
            options.SoftwareEntitlementSeatPcTable.SeatForeignKeyColumn, options.SoftwareEntitlementSeatPcTable.PcForeignKeyColumn
        };

        if (identifiers.Any(identifier => !IsValid(identifier, maxLength)))
        {
            throw new ArgumentException(
                $"SQL identifiers must start with a letter or underscore and contain only ASCII letters, digits, or underscores (maximum {maxLength} characters).");
        }
    }
}
