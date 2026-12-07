using System.Data;
using System.Data.Common;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Infrastructure.Relational;

public sealed partial class RelationalDataContext
{
    public async Task<SoftwareRemovalCreateResult> CreateSoftwareRemovalAsync(
        string deviceCode,
        SoftwareRemovalCreateRequest request,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var pcId = await FindPcIdAsync(connection, transaction, deviceCode, cancellationToken);
        if (pcId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new SoftwareRemovalCreateResult(SoftwareRemovalCreateOutcome.DeviceMissing, null);
        }

        var now = DateTimeOffset.UtcNow;
        await ExpireSoftwareRemovalsAsync(connection, transaction, pcId.Value, now, cancellationToken);
        if (await HasActiveSoftwareRemovalAsync(connection, transaction, pcId.Value, cancellationToken))
        {
            await transaction.RollbackAsync(cancellationToken);
            return new SoftwareRemovalCreateResult(SoftwareRemovalCreateOutcome.Conflict, null);
        }

        var match = await FindRemovableSoftwareAsync(connection, transaction, pcId.Value, request, cancellationToken);
        if (match is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return new SoftwareRemovalCreateResult(SoftwareRemovalCreateOutcome.SoftwareMissing, null);
        }

        var expiresAt = now.Add(SoftwareRemovalGrant.PendingLifetime);
        var table = options.SoftwareRemovalTable;
        var id = await ExecuteInsertReturningIdAsync(
            connection,
            transaction,
            InsertReturningId(
                Name(options.SchemaName, table.TableName),
                $"""
                {Name(table.PcForeignKeyColumn)}, {Name(table.StatusColumn)}, {Name(table.ProductKeyColumn)},
                {Name(table.RegistryViewColumn)}, {Name(table.DiscoveryScopeColumn)}, {Name(table.DisplayNameColumn)},
                {Name(table.DisplayVersionColumn)}, {Name(table.PublisherColumn)}, {Name(table.RemovalModeColumn)},
                {Name(table.RequestedAtUtcColumn)}, {Name(table.ExpiresAtUtcColumn)}
                """,
                "@pcId, @status, @productKey, @registryView, @scope, @name, @version, @publisher, @mode, @requestedAt, @expiresAt",
                table.PrimaryKeyColumn),
            cancellationToken,
            ("@pcId", pcId.Value),
            ("@status", SoftwareRemovalGrant.Pending),
            ("@productKey", match.ProductKey),
            ("@registryView", match.RegistryView),
            ("@scope", match.DiscoveryScope),
            ("@name", match.Name),
            ("@version", DbValue(match.Version)),
            ("@publisher", DbValue(match.Publisher)),
            ("@mode", match.RemovalMode),
            ("@requestedAt", now),
            ("@expiresAt", expiresAt));
        var aliases = await ReadDeviceAliasesAsync(connection, transaction, pcId.Value, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new SoftwareRemovalCreateResult(
            SoftwareRemovalCreateOutcome.Created,
            new EnqueuedSoftwareRemoval(
                new AgentSoftwareRemovalCommand(
                    id,
                    match.ProductKey!,
                    match.RegistryView!,
                    match.DiscoveryScope,
                    match.Name,
                    match.Version,
                    match.Publisher,
                    match.RemovalMode!),
                aliases,
                expiresAt));
    }

    public async Task<bool> CancelSoftwareRemovalAsync(
        long id,
        string deviceCode,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var pcId = await FindPcIdAsync(connection, transaction, deviceCode, cancellationToken);
        if (pcId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await ExpireSoftwareRemovalsAsync(connection, transaction, pcId.Value, DateTimeOffset.UtcNow, cancellationToken);
        var changed = await ExecuteAsync(
            connection,
            transaction,
            BuildSoftwareRemovalStatusSql(SoftwareRemovalGrant.Pending, setCompleted: true),
            [
                ("@id", id),
                ("@deviceCode", deviceCode),
                ("@fromStatus", SoftwareRemovalGrant.Pending),
                ("@status", SoftwareRemovalGrant.Cancelled),
                ("@message", DBNull.Value),
                ("@completedAt", DateTimeOffset.UtcNow)
            ],
            cancellationToken);
        if (changed == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<List<SoftwareRemovalSummary>> ListSoftwareRemovalsAsync(
        long pcId,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        await ExpireSoftwareRemovalsAsync(connection, transaction, pcId, DateTimeOffset.UtcNow, cancellationToken);
        var table = options.SoftwareRemovalTable;
        var sql = $"""
            SELECT {Name(table.PrimaryKeyColumn)}, {Name(table.ProductKeyColumn)}, {Name(table.RegistryViewColumn)},
                   {Name(table.DiscoveryScopeColumn)}, {Name(table.DisplayNameColumn)}, {Name(table.DisplayVersionColumn)},
                   {Name(table.PublisherColumn)}, {Name(table.RemovalModeColumn)}, {Name(table.StatusColumn)},
                   {Name(table.ResultMessageColumn)}, {Name(table.RequestedAtUtcColumn)}
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE {Name(table.PcForeignKeyColumn)} = @pcId
            ORDER BY {Name(table.RequestedAtUtcColumn)} DESC, {Name(table.PrimaryKeyColumn)} DESC;
            """;
        await using var command = CreateCommand(connection, transaction, sql);
        Bind(command, ("@pcId", pcId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<SoftwareRemovalSummary>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadSoftwareRemovalSummary(reader));
        }

        await reader.CloseAsync();
        await transaction.CommitAsync(cancellationToken);
        return items;
    }

    public async Task<List<AgentSoftwareRemovalCommand>> ListPendingSoftwareRemovalsAsync(
        string deviceCode,
        int take,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var pcId = await FindPcIdAsync(connection, transaction, deviceCode, cancellationToken);
        if (pcId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return [];
        }

        await ExpireSoftwareRemovalsAsync(connection, transaction, pcId.Value, DateTimeOffset.UtcNow, cancellationToken);
        var table = options.SoftwareRemovalTable;
        var sql = $"""
            SELECT {TakePrefix("@take")} {Name(table.PrimaryKeyColumn)}, {Name(table.ProductKeyColumn)}, {Name(table.RegistryViewColumn)},
                   {Name(table.DiscoveryScopeColumn)}, {Name(table.DisplayNameColumn)}, {Name(table.DisplayVersionColumn)},
                   {Name(table.PublisherColumn)}, {Name(table.RemovalModeColumn)}
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE {Name(table.PcForeignKeyColumn)} = @pcId
              AND {Name(table.StatusColumn)} = @status
            ORDER BY {Name(table.RequestedAtUtcColumn)}, {Name(table.PrimaryKeyColumn)}{TakeSuffix("@take")};
            """;
        await using var command = CreateCommand(connection, transaction, sql);
        Bind(command, ("@pcId", pcId.Value), ("@status", SoftwareRemovalGrant.Pending), ("@take", take));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<AgentSoftwareRemovalCommand>();
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadSoftwareRemovalCommand(reader));
        }

        await reader.CloseAsync();
        await transaction.CommitAsync(cancellationToken);
        return items;
    }

    public async Task<AgentSoftwareRemovalCommand?> GetOldestPendingSoftwareRemovalAsync(
        string deviceCode,
        CancellationToken cancellationToken)
    {
        var items = await ListPendingSoftwareRemovalsAsync(deviceCode, 1, cancellationToken);
        return items.Count == 0 ? null : items[0];
    }

    public async Task<bool> ConsumeSoftwareRemovalAsync(
        long id,
        string deviceCode,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var table = options.SoftwareRemovalTable;
        var pc = options.PcTable;
        // MySQL and MariaDB apply SET left to right and later assignments see earlier
        // updates. consumed_at has to be chosen while status is still the original row.
        // SQL Server and PostgreSQL read the original row either way.
        var sql = dialect.Provider switch
        {
            StorageProvider.PostgreSql => $"""
                UPDATE {Name(options.SchemaName, table.TableName)} AS r
                SET {Name(table.ConsumedAtUtcColumn)} = CASE
                        WHEN r.{Name(table.StatusColumn)} = @pending THEN @consumedAt
                        ELSE r.{Name(table.ConsumedAtUtcColumn)}
                    END,
                    {Name(table.StatusColumn)} = @running
                FROM {Name(options.SchemaName, pc.TableName)} AS p
                WHERE p.{Name(pc.PrimaryKeyColumn)} = r.{Name(table.PcForeignKeyColumn)}
                  AND r.{Name(table.PrimaryKeyColumn)} = @id
                  AND p.{Name(pc.PrimaryKeyColumn)} = ({PreferredPcIdSql()})
                  AND r.{Name(table.StatusColumn)} IN (@pending, @running);
                """,
            StorageProvider.MySql => $"""
                UPDATE {Name(options.SchemaName, table.TableName)} AS r
                INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                    ON p.{Name(pc.PrimaryKeyColumn)} = r.{Name(table.PcForeignKeyColumn)}
                SET r.{Name(table.ConsumedAtUtcColumn)} = CASE
                        WHEN r.{Name(table.StatusColumn)} = @pending THEN @consumedAt
                        ELSE r.{Name(table.ConsumedAtUtcColumn)}
                    END,
                    r.{Name(table.StatusColumn)} = @running
                WHERE r.{Name(table.PrimaryKeyColumn)} = @id
                  AND p.{Name(pc.PrimaryKeyColumn)} = ({PreferredPcIdSql()})
                  AND r.{Name(table.StatusColumn)} IN (@pending, @running);
                """,
            _ => $"""
                UPDATE r
                SET {Name(table.ConsumedAtUtcColumn)} = CASE
                        WHEN r.{Name(table.StatusColumn)} = @pending THEN @consumedAt
                        ELSE r.{Name(table.ConsumedAtUtcColumn)}
                    END,
                    {Name(table.StatusColumn)} = @running
                FROM {Name(options.SchemaName, table.TableName)} AS r
                INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                    ON p.{Name(pc.PrimaryKeyColumn)} = r.{Name(table.PcForeignKeyColumn)}
                WHERE r.{Name(table.PrimaryKeyColumn)} = @id
                  AND p.{Name(pc.PrimaryKeyColumn)} = ({PreferredPcIdSql()})
                  AND r.{Name(table.StatusColumn)} IN (@pending, @running);
                """
        };
        await using var command = CreateCommand(connection, null, sql);
        Bind(command,
            ("@id", id),
            ("@deviceCode", deviceCode),
            ("@pending", SoftwareRemovalGrant.Pending),
            ("@running", SoftwareRemovalGrant.Running),
            ("@consumedAt", DateTimeOffset.UtcNow));
        return await command.ExecuteNonQueryAsync(cancellationToken) > 0;
    }

    public async Task<bool> CompleteSoftwareRemovalAsync(
        long id,
        string deviceCode,
        string status,
        string? message,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var changed = await ExecuteAsync(
            connection,
            transaction: null,
            BuildSoftwareRemovalStatusSql("", setCompleted: true, statusInList: true),
            [
                ("@id", id),
                ("@deviceCode", deviceCode),
                ("@status", status),
                ("@message", DbValue(Truncate(message, SoftwareRemovalGrant.MaxResultMessageLength))),
                ("@completedAt", DateTimeOffset.UtcNow)
            ],
            cancellationToken);
        return changed > 0;
    }

    internal async Task ExpireSoftwareRemovalsAsync(
        string deviceCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var pcId = await FindPcIdAsync(connection, transaction, deviceCode, cancellationToken);
        if (pcId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return;
        }

        await ExpireSoftwareRemovalsAsync(connection, transaction, pcId.Value, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task ExpireSoftwareRemovalsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long pcId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var table = options.SoftwareRemovalTable;
        var pending = $"""
            UPDATE {Name(options.SchemaName, table.TableName)}
            SET {Name(table.StatusColumn)} = @expired,
                {Name(table.CompletedAtUtcColumn)} = @now
            WHERE {Name(table.PcForeignKeyColumn)} = @pcId
              AND {Name(table.StatusColumn)} = @pending
              AND {Name(table.ExpiresAtUtcColumn)} <= @now;
            """;
        await ExecuteAsync(connection, transaction, pending,
        [
            ("@pcId", pcId),
            ("@expired", SoftwareRemovalGrant.Expired),
            ("@pending", SoftwareRemovalGrant.Pending),
            ("@now", now)
        ], cancellationToken);

        var running = $"""
            UPDATE {Name(options.SchemaName, table.TableName)}
            SET {Name(table.StatusColumn)} = @failed,
                {Name(table.ResultMessageColumn)} = @message,
                {Name(table.CompletedAtUtcColumn)} = @now
            WHERE {Name(table.PcForeignKeyColumn)} = @pcId
              AND {Name(table.StatusColumn)} = @running
              AND ({Name(table.ConsumedAtUtcColumn)} IS NULL OR {Name(table.ConsumedAtUtcColumn)} <= @stale);
            """;
        await ExecuteAsync(connection, transaction, running,
        [
            ("@pcId", pcId),
            ("@failed", SoftwareRemovalGrant.Failed),
            ("@running", SoftwareRemovalGrant.Running),
            ("@message", "timed out"),
            ("@now", now),
            ("@stale", now.Subtract(SoftwareRemovalGrant.RunningLifetime))
        ], cancellationToken);
    }

    private async Task<bool> HasActiveSoftwareRemovalAsync(
        DbConnection connection,
        DbTransaction transaction,
        long pcId,
        CancellationToken cancellationToken)
    {
        var table = options.SoftwareRemovalTable;
        var sql = $"""
            SELECT COUNT(*)
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE {Name(table.PcForeignKeyColumn)} = @pcId
              AND {Name(table.StatusColumn)} IN (@pending, @running);
            """;
        await using var command = CreateCommand(connection, transaction, sql);
        Bind(command,
            ("@pcId", pcId),
            ("@pending", SoftwareRemovalGrant.Pending),
            ("@running", SoftwareRemovalGrant.Running));
        var value = await command.ExecuteScalarAsync(cancellationToken);
        return value is not null and not DBNull && Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private async Task<InstalledSoftwareEntry?> FindRemovableSoftwareAsync(
        DbConnection connection,
        DbTransaction transaction,
        long pcId,
        SoftwareRemovalCreateRequest request,
        CancellationToken cancellationToken)
    {
        var installed = await ReadInstalledSoftwareAsync(connection, transaction, pcId, classification: null, cancellationToken);
        return installed.FirstOrDefault(entry =>
            SoftwareRemovalModes.CanRequest(entry.RemovalMode) &&
            string.Equals(entry.ProductKey, request.ProductKey?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.RegistryView, request.RegistryView?.Trim(), StringComparison.Ordinal) &&
            string.Equals(entry.DiscoveryScope, request.DiscoveryScope?.Trim(), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(entry.Name.Trim(), request.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private string BuildSoftwareRemovalStatusSql(string fromStatus, bool setCompleted, bool statusInList = false)
    {
        var table = options.SoftwareRemovalTable;
        var pc = options.PcTable;
        var from = statusInList
            ? $"r.{Name(table.StatusColumn)} IN ('{SoftwareRemovalGrant.Pending}', '{SoftwareRemovalGrant.Running}')"
            : $"r.{Name(table.StatusColumn)} = @fromStatus";
        var assignments = $"""
            {Name(table.StatusColumn)} = @status,
            {Name(table.ResultMessageColumn)} = @message,
            {Name(table.CompletedAtUtcColumn)} = @completedAt
            """;
        if (!setCompleted)
        {
            assignments = $"{Name(table.StatusColumn)} = @status";
        }

        var filter = $"""
            r.{Name(table.PrimaryKeyColumn)} = @id
              AND p.{Name(pc.PrimaryKeyColumn)} = ({PreferredPcIdSql()})
              AND {from}
            """;
        if (dialect.Provider == StorageProvider.PostgreSql)
        {
            return $"""
                UPDATE {Name(options.SchemaName, table.TableName)} AS r
                SET {assignments}
                FROM {Name(options.SchemaName, pc.TableName)} AS p
                WHERE p.{Name(pc.PrimaryKeyColumn)} = r.{Name(table.PcForeignKeyColumn)}
                  AND {filter};
                """;
        }

        if (dialect.Provider == StorageProvider.MySql)
        {
            return $"""
                UPDATE {Name(options.SchemaName, table.TableName)} AS r
                INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                    ON p.{Name(pc.PrimaryKeyColumn)} = r.{Name(table.PcForeignKeyColumn)}
                SET {assignments}
                WHERE {filter};
                """;
        }

        return $"""
            UPDATE r
            SET {assignments}
            FROM {Name(options.SchemaName, table.TableName)} AS r
            INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                ON p.{Name(pc.PrimaryKeyColumn)} = r.{Name(table.PcForeignKeyColumn)}
            WHERE {filter};
            """;
    }

    private SoftwareRemovalSummary ReadSoftwareRemovalSummary(DbDataReader reader)
    {
        var table = options.SoftwareRemovalTable;
        return new SoftwareRemovalSummary(
            reader.GetInt64(reader.GetOrdinal(table.PrimaryKeyColumn)),
            reader.GetString(reader.GetOrdinal(table.ProductKeyColumn)),
            reader.GetString(reader.GetOrdinal(table.RegistryViewColumn)),
            reader.GetString(reader.GetOrdinal(table.DiscoveryScopeColumn)),
            reader.GetString(reader.GetOrdinal(table.DisplayNameColumn)),
            ReadNullableString(reader, table.DisplayVersionColumn),
            ReadNullableString(reader, table.PublisherColumn),
            reader.GetString(reader.GetOrdinal(table.RemovalModeColumn)),
            reader.GetString(reader.GetOrdinal(table.StatusColumn)),
            ReadNullableString(reader, table.ResultMessageColumn),
            reader.GetFieldValue<DateTimeOffset>(reader.GetOrdinal(table.RequestedAtUtcColumn)));
    }

    private AgentSoftwareRemovalCommand ReadSoftwareRemovalCommand(DbDataReader reader)
    {
        var table = options.SoftwareRemovalTable;
        return new AgentSoftwareRemovalCommand(
            reader.GetInt64(reader.GetOrdinal(table.PrimaryKeyColumn)),
            reader.GetString(reader.GetOrdinal(table.ProductKeyColumn)),
            reader.GetString(reader.GetOrdinal(table.RegistryViewColumn)),
            reader.GetString(reader.GetOrdinal(table.DiscoveryScopeColumn)),
            reader.GetString(reader.GetOrdinal(table.DisplayNameColumn)),
            ReadNullableString(reader, table.DisplayVersionColumn),
            ReadNullableString(reader, table.PublisherColumn),
            reader.GetString(reader.GetOrdinal(table.RemovalModeColumn)));
    }
}
