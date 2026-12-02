using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using SwLicenseWatcher.Application;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Infrastructure.Relational;

public sealed partial class RelationalDataContext
{
    public async Task<(int TotalCount, List<SoftwarePolicyEntry> Items)> ListPoliciesAsync(
        int skip,
        int take,
        string? search,
        string? classification,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = CreateCommand(connection, null, BuildListPoliciesSql(sort, sortDescending));
        Bind(command, ("@search", DbValue(ToContainsPattern(search))));
        Bind(command, ("@classification", DbValue(classification)));
        Bind(command, ("@skip", skip));
        Bind(command, ("@take", take));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<SoftwarePolicyEntry>();
        var totalCount = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            var policy = ReadPolicy(reader);
            if (policy is null)
            {
                continue;
            }

            if (items.Count == 0)
            {
                totalCount = ReadInt32(reader, "total_count");
            }

            items.Add(policy);
        }

        return (totalCount, items);
    }

    public async Task<SoftwarePolicyEntry?> GetPolicyAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        return await GetPolicyAsync(connection, transaction: null, id, cancellationToken);
    }

    public async Task<SoftwarePolicyEntry> CreatePolicyAsync(SoftwarePolicyWriteRequest request, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var created = await InsertPolicyAsync(connection, transaction, request, cancellationToken);
        await SyncPolicyChangeAsync(connection, transaction, previous: null, created, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return created;
    }

    public async Task<SoftwarePolicyEntry?> UpdatePolicyAsync(long id, SoftwarePolicyWriteRequest request, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var existing = await GetPolicyAsync(connection, transaction, id, cancellationToken);
        if (existing is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        var updated = await UpdatePolicyRowAsync(connection, transaction, id, existing, request, cancellationToken);
        if (updated is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        await SyncPolicyChangeAsync(connection, transaction, existing, updated, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return updated;
    }

    public async Task<bool> DeletePolicyAsync(long id, CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var existing = await GetPolicyAsync(connection, transaction, id, cancellationToken);
        if (existing is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var table = options.SoftwarePolicyTable;
        var sql = $"DELETE FROM {Name(options.SchemaName, table.TableName)} WHERE {Name(table.PrimaryKeyColumn)} = @id;";
        var deleted = await ExecuteAsync(connection, transaction, sql, [("@id", id)], cancellationToken);
        if (deleted == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        await SyncPolicyChangeAsync(connection, transaction, existing, current: null, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<SoftwarePolicyPreviewResponse> PreviewPolicyAsync(
        SoftwarePolicyPreviewRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var draft = ToDraftPolicy(request);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var policies = await ListEnabledPoliciesAsync(connection, transaction, cancellationToken);
        if (request.ReplacingPolicyId is long replacingId)
        {
            policies.RemoveAll(policy => policy.Id == replacingId);
        }

        if (draft.Enabled)
        {
            policies.Add(draft);
        }

        var rows = await LoadInstalledPolicyRowsAsync(connection, transaction, previous: null, draft, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        var installs = new List<PolicyPreviewInstall>(rows.Count);
        foreach (var row in rows)
        {
            installs.Add(new PolicyPreviewInstall(row.PcId, row.Entry));
        }

        return SoftwarePolicyPreview.Evaluate(draft, policies, installs);
    }

    public async Task<SoftwarePolicyEntry> UpsertSoftwareClassificationAsync(
        string productName,
        SoftwareClassificationWriteRequest request,
        CancellationToken cancellationToken)
    {
        var saved = await UpsertSoftwareClassificationsAsync([(productName, request)], cancellationToken);
        return saved[0];
    }

    public async Task<IReadOnlyList<SoftwarePolicyEntry>> UpsertSoftwareClassificationsAsync(
        IReadOnlyList<(string Name, SoftwareClassificationWriteRequest Request)> items,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        var saved = new List<SoftwarePolicyEntry>(items.Count);
        try
        {
            foreach (var (productName, request) in items)
            {
                saved.Add(await UpsertSoftwareClassificationInTransactionAsync(
                    connection, transaction, productName, request, cancellationToken));
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }

        return saved;
    }

    private async Task<SoftwarePolicyEntry> UpsertSoftwareClassificationInTransactionAsync(
        DbConnection connection,
        DbTransaction transaction,
        string productName,
        SoftwareClassificationWriteRequest request,
        CancellationToken cancellationToken)
    {
        LicenseSourceNames.TryParse(request.DefaultLicenseSource, out var defaultLicenseSource);
        var write = new SoftwarePolicyWriteRequest(
            productName.Trim(),
            Publisher: null,
            VersionPattern: null,
            request.Classification,
            Notes: request.Notes,
            Enabled: true,
            defaultLicenseSource);

        var existing = await FindEnabledExactNamePolicyAsync(connection, transaction, write.ProductName, cancellationToken);
        SoftwarePolicyEntry saved;
        if (existing is null)
        {
            saved = await InsertPolicyAsync(connection, transaction, write, cancellationToken);
        }
        else
        {
            write = write with
            {
                Notes = request.Notes is null ? existing.Notes : NullIfWhiteSpace(request.Notes),
                Publisher = null,
                VersionPattern = null
            };
            saved = await UpdatePolicyRowAsync(connection, transaction, existing.Id, existing, write, cancellationToken)
                ?? throw new InvalidOperationException("The software classification update did not return a row.");
        }

        await SyncProductNameAsync(connection, transaction, saved.ProductName, saved.Id, cancellationToken);
        return saved;
    }

    public async Task<bool> SetDeviceSoftwareLicenseSourceAsync(
        string deviceCode,
        string softwareName,
        string? licenseSource,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var pcId = await FindPcIdAsync(connection, transaction, deviceCode, cancellationToken);
        if (pcId is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        var name = Truncate(softwareName.Trim(), 256)!;
        if (licenseSource is null)
        {
            await ExecuteAsync(
                connection,
                transaction,
                BuildDeleteSoftwareLicenseSql(),
                [("@pcId", pcId.Value), ("@name", name)],
                cancellationToken);
        }
        else
        {
            await ExecuteAsync(
                connection,
                transaction,
                BuildUpsertSoftwareLicenseSql(),
                [
                    ("@pcId", pcId.Value),
                    ("@name", name),
                    ("@licenseSource", licenseSource),
                    ("@updatedAt", DateTimeOffset.UtcNow)
                ],
                cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<(int TotalCount, List<SoftwareViolationEntry> Items)> ListViolationsAsync(
        int skip,
        int take,
        string? search,
        DateTimeOffset? since,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = CreateCommand(connection, null, BuildListViolationsSql(sort, sortDescending));
        Bind(command, ("@search", DbValue(ToContainsPattern(search))));
        Bind(command, ("@since", DbValue(since)));
        Bind(command, ("@skip", skip));
        Bind(command, ("@take", take));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var items = new List<SoftwareViolationEntry>();
        var totalCount = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            if (!SoftwarePolicyClassificationNames.TryParse(reader.GetString(reader.GetOrdinal("classification")), out var classification))
            {
                continue;
            }

            if (items.Count == 0)
            {
                totalCount = ReadInt32(reader, "total_count");
            }

            items.Add(new SoftwareViolationEntry(
                reader.GetInt64(reader.GetOrdinal("id")),
                reader.GetString(reader.GetOrdinal("deviceCode")),
                reader.GetString(reader.GetOrdinal("hostName")),
                reader.GetString(reader.GetOrdinal("softwareName")),
                ReadNullableString(reader, "softwareVersion"),
                ReadNullableString(reader, "publisher"),
                reader.GetInt64(reader.GetOrdinal("policyId")),
                reader.GetString(reader.GetOrdinal("policyProductName")),
                classification,
                ReadDateTimeOffset(reader, reader.GetOrdinal("detectedAtUtc")),
                ReadDateTimeOffset(reader, reader.GetOrdinal("lastSeenAtUtc")),
                reader.GetInt64(reader.GetOrdinal("pcId"))));
        }

        return (totalCount, items);
    }

    private async Task DeleteViolationsForPolicyAsync(
        DbConnection connection,
        DbTransaction transaction,
        long policyId,
        CancellationToken cancellationToken)
    {
        var violation = options.SoftwareViolationTable;
        await ExecuteAsync(connection, transaction,
            $"DELETE FROM {Name(options.SchemaName, violation.TableName)} WHERE {Name(violation.PolicyForeignKeyColumn)} = @policyId;",
            [("@policyId", policyId)],
            cancellationToken);
    }

    private async Task<List<SoftwarePolicyEntry>> ListEnabledPoliciesAsync(
        DbConnection connection,
        DbTransaction? transaction,
        CancellationToken cancellationToken) =>
        await ListPoliciesAsync(connection, transaction, enabledOnly: true, cancellationToken);

    private async Task<List<SoftwarePolicyEntry>> ListPoliciesAsync(
        DbConnection connection,
        DbTransaction? transaction,
        bool enabledOnly,
        CancellationToken cancellationToken)
    {
        var table = options.SoftwarePolicyTable;
        var sql = $"""
            SELECT {PolicySelectList()}
            FROM {Name(options.SchemaName, table.TableName)}
            {(enabledOnly ? $"WHERE {Name(table.EnabledColumn)} = {TrueSql}" : string.Empty)}
            ORDER BY {Name(table.ProductNameColumn)}, {Name(table.PrimaryKeyColumn)};
            """;
        await using var command = transaction is null
            ? CreateCommand(connection, null, sql)
            : CreateCommand(connection, transaction, sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var policies = new List<SoftwarePolicyEntry>();
        while (await reader.ReadAsync(cancellationToken))
        {
            var policy = ReadPolicy(reader);
            if (policy is not null)
            {
                policies.Add(policy);
            }
        }

        return policies;
    }

    private async Task<SoftwarePolicyEntry?> GetPolicyAsync(
        DbConnection connection,
        DbTransaction? transaction,
        long id,
        CancellationToken cancellationToken)
    {
        var table = options.SoftwarePolicyTable;
        var sql = $"""
            SELECT {PolicySelectList()}
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE {Name(table.PrimaryKeyColumn)} = @id;
            """;
        await using var command = transaction is null
            ? CreateCommand(connection, null, sql)
            : CreateCommand(connection, transaction, sql);
        Bind(command, ("@id", id));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPolicy(reader) : null;
    }

    private async Task<SoftwarePolicyEntry> InsertPolicyAsync(
        DbConnection connection,
        DbTransaction? transaction,
        SoftwarePolicyWriteRequest request,
        CancellationToken cancellationToken)
    {
        var updatedAt = DateTimeOffset.UtcNow;
        await using (var command = CreateCommand(connection, transaction, BuildInsertPolicySql()))
        {
            AddPolicyWriteParameters(command, request, updatedAt);
            if (dialect.DmlReturnsRows)
            {
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new InvalidOperationException("The software policy insert did not return a row.");
                }

                return ReadPolicy(reader) ?? throw new InvalidOperationException("The software policy insert returned an invalid classification.");
            }

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var table = options.SoftwarePolicyTable;
        var sql = $"""
            SELECT {PolicySelectList()}
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE {Name(table.PrimaryKeyColumn)} = LAST_INSERT_ID();
            """;
        await using var inserted = CreateCommand(connection, transaction, sql);
        await using var insertedReader = await inserted.ExecuteReaderAsync(cancellationToken);
        if (!await insertedReader.ReadAsync(cancellationToken))
        {
            throw new InvalidOperationException("The software policy insert did not return a row.");
        }

        return ReadPolicy(insertedReader) ?? throw new InvalidOperationException("The software policy insert returned an invalid classification.");
    }

    private async Task<SoftwarePolicyEntry?> UpdatePolicyRowAsync(
        DbConnection connection,
        DbTransaction transaction,
        long id,
        SoftwarePolicyEntry existing,
        SoftwarePolicyWriteRequest request,
        CancellationToken cancellationToken)
    {
        var updatedAt = DateTimeOffset.UtcNow;
        await using var command = CreateCommand(connection, transaction, BuildUpdatePolicySql());
        Bind(command, ("@id", id));
        AddPolicyWriteParameters(command, request, updatedAt);
        SoftwarePolicyEntry? updated;
        if (!dialect.DmlReturnsRows)
        {
            if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
            {
                return null;
            }

            updated = await GetPolicyAsync(connection, transaction, id, cancellationToken);
        }
        else
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return null;
            }

            updated = ReadPolicy(reader);
        }

        if (updated is null)
        {
            throw new InvalidOperationException("The software policy update returned an invalid classification.");
        }

        return updated;
    }

    private async Task<SoftwarePolicyEntry?> FindEnabledExactNamePolicyAsync(
        DbConnection connection,
        DbTransaction transaction,
        string productName,
        CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction, BuildFindEnabledExactNamePolicySql());
        Bind(command, ("@productName", productName));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadPolicy(reader) : null;
    }

    private async Task SyncProductNameAsync(
        DbConnection connection,
        DbTransaction transaction,
        string productName,
        long policyId,
        CancellationToken cancellationToken)
    {
        var policies = await ListEnabledPoliciesAsync(connection, transaction, cancellationToken);
        var rows = await ReadInstalledPolicyRowsAsync(connection, transaction, [productName], cancellationToken);
        if (rows.Count == 0)
        {
            await DeleteViolationsForPolicyAsync(connection, transaction, policyId, cancellationToken);
            return;
        }

        await ApplyPolicyMatchesAsync(connection, transaction, rows, affectedIds: null, policies, policyId, cancellationToken);
    }

    private async Task SyncPolicyChangeAsync(
        DbConnection connection,
        DbTransaction transaction,
        SoftwarePolicyEntry? previous,
        SoftwarePolicyEntry? current,
        CancellationToken cancellationToken)
    {
        var policies = await ListEnabledPoliciesAsync(connection, transaction, cancellationToken);
        var rows = await LoadInstalledPolicyRowsAsync(connection, transaction, previous, current, cancellationToken);
        var relevant = SelectRelevantInstalls(rows, previous, current, out var affectedIds);
        if (affectedIds.Count == 0)
        {
            if (current is not null)
            {
                await DeleteViolationsForPolicyAsync(connection, transaction, current.Id, cancellationToken);
            }

            return;
        }

        await ApplyPolicyMatchesAsync(
            connection, transaction, relevant, affectedIds, policies, current?.Id, cancellationToken);
    }

    private async Task ApplyPolicyMatchesAsync(
        DbConnection connection,
        DbTransaction transaction,
        IReadOnlyList<InstalledPolicyRow> rows,
        HashSet<long>? affectedIds,
        IReadOnlyList<SoftwarePolicyEntry> policies,
        long? prunePolicyId,
        CancellationToken cancellationToken)
    {
        var evaluated = new List<(InstalledPolicyRow Row, SoftwarePolicyMatch? Match)>(rows.Count);
        foreach (var row in rows)
        {
            var affected = affectedIds is null || affectedIds.Contains(row.Id);
            if (!affected)
            {
                evaluated.Add((row, null));
                continue;
            }

            var match = SoftwarePolicyMatcher.Match(row.Entry, policies);
            if (!string.Equals(row.Classification, match.StoredClassification, StringComparison.Ordinal))
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    BuildUpdateInstalledClassificationSql(),
                    [("@id", row.Id), ("@classification", Truncate(match.StoredClassification, 32)!)],
                    cancellationToken);
            }

            evaluated.Add((row, match));
        }

        var keep = new HashSet<(long PcId, string Name)>(PcSoftwareNameComparer.Instance);
        foreach (var group in evaluated.GroupBy(
            item => (item.Row.PcId, Name: item.Row.Entry.Name.Trim()),
            PcSoftwareNameComparer.Instance))
        {
            if (affectedIds is not null && group.All(item => !affectedIds.Contains(item.Row.Id)))
            {
                continue;
            }

            SoftwarePolicyMatch? black = null;
            var unaffectedBlack = false;
            foreach (var item in group)
            {
                if (item.Match is { IsBlacklisted: true })
                {
                    black ??= item.Match;
                }
                else if (item.Match is null &&
                    string.Equals(item.Row.Classification, SoftwarePolicyClassificationNames.Black, StringComparison.Ordinal))
                {
                    unaffectedBlack = true;
                }
            }

            if (black is not null)
            {
                await UpsertViolationAsync(
                    connection,
                    transaction,
                    group.Key.PcId,
                    black.Software,
                    black.Policy!,
                    DateTimeOffset.UtcNow,
                    cancellationToken);
                if (prunePolicyId is long policyId && black.Policy!.Id == policyId)
                {
                    keep.Add(group.Key);
                }
            }
            else if (!unaffectedBlack)
            {
                await DeleteViolationByInstallAsync(connection, transaction, group.Key.PcId, group.Key.Name, cancellationToken);
            }
        }

        if (prunePolicyId is long pruneId)
        {
            await DeletePolicyViolationsExceptAsync(connection, transaction, pruneId, keep, cancellationToken);
        }
    }

    private async Task DeleteViolationByInstallAsync(
        DbConnection connection,
        DbTransaction transaction,
        long pcId,
        string softwareName,
        CancellationToken cancellationToken)
    {
        var violation = options.SoftwareViolationTable;
        await ExecuteAsync(
            connection,
            transaction,
            $"""
            DELETE FROM {Name(options.SchemaName, violation.TableName)}
            WHERE {Name(violation.PcForeignKeyColumn)} = @pcId
              AND {Name(violation.DisplayNameColumn)} = @name;
            """,
            [("@pcId", pcId), ("@name", Truncate(softwareName.Trim(), 256))],
            cancellationToken);
    }

    private async Task DeletePolicyViolationsExceptAsync(
        DbConnection connection,
        DbTransaction transaction,
        long policyId,
        HashSet<(long PcId, string Name)> keep,
        CancellationToken cancellationToken)
    {
        if (keep.Count == 0)
        {
            await DeleteViolationsForPolicyAsync(connection, transaction, policyId, cancellationToken);
            return;
        }

        var violation = options.SoftwareViolationTable;
        var sql = $"""
            SELECT {Name(violation.PrimaryKeyColumn)}, {Name(violation.PcForeignKeyColumn)}, {Name(violation.DisplayNameColumn)}
            FROM {Name(options.SchemaName, violation.TableName)}
            WHERE {Name(violation.PolicyForeignKeyColumn)} = @policyId;
            """;
        var staleIds = new List<long>();
        await using (var command = CreateCommand(connection, transaction, sql))
        {
            Bind(command, ("@policyId", policyId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var pcId = reader.GetInt64(1);
                var name = reader.GetString(2);
                if (!keep.Contains((pcId, name)))
                {
                    staleIds.Add(reader.GetInt64(0));
                }
            }
        }

        var deleteSql = $"""
            DELETE FROM {Name(options.SchemaName, violation.TableName)}
            WHERE {Name(violation.PrimaryKeyColumn)} = @id;
            """;
        foreach (var id in staleIds)
        {
            await ExecuteAsync(connection, transaction, deleteSql, [("@id", id)], cancellationToken);
        }
    }

    private async Task<List<InstalledPolicyRow>> LoadInstalledPolicyRowsAsync(
        DbConnection connection,
        DbTransaction? transaction,
        SoftwarePolicyEntry? previous,
        SoftwarePolicyEntry? current,
        CancellationToken cancellationToken)
    {
        if (RequiresInstalledScan(previous) || RequiresInstalledScan(current))
        {
            return await ReadInstalledPolicyRowsAsync(connection, transaction, names: null, cancellationToken);
        }

        return await ReadInstalledPolicyRowsAsync(connection, transaction, ExactProductNames(previous, current), cancellationToken);
    }

    private static bool RequiresInstalledScan(SoftwarePolicyEntry? policy) =>
        policy is not null && SoftwarePolicyMatcher.IsPattern(policy.ProductName);

    private static List<string> ExactProductNames(SoftwarePolicyEntry? previous, SoftwarePolicyEntry? current)
    {
        var names = new List<string>(2);
        Add(previous);
        Add(current);
        return names;

        void Add(SoftwarePolicyEntry? policy)
        {
            if (policy is null || SoftwarePolicyMatcher.IsPattern(policy.ProductName))
            {
                return;
            }

            var name = policy.ProductName.Trim();
            if (names.Exists(existing => existing.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            names.Add(name);
        }
    }

    private static List<InstalledPolicyRow> SelectRelevantInstalls(
        List<InstalledPolicyRow> rows,
        SoftwarePolicyEntry? previous,
        SoftwarePolicyEntry? current,
        out HashSet<long> affectedIds)
    {
        affectedIds = [];
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!PolicyAffectsInstall(row, previous, current))
            {
                continue;
            }

            affectedIds.Add(row.Id);
            names.Add(row.Entry.Name.Trim());
        }

        if (affectedIds.Count == 0 || affectedIds.Count == rows.Count)
        {
            return rows;
        }

        var relevant = new List<InstalledPolicyRow>();
        foreach (var row in rows)
        {
            if (names.Contains(row.Entry.Name.Trim()))
            {
                relevant.Add(row);
            }
        }

        return relevant;
    }

    private static bool PolicyAffectsInstall(
        InstalledPolicyRow row,
        SoftwarePolicyEntry? previous,
        SoftwarePolicyEntry? current) =>
        (previous is not null && SoftwarePolicyMatcher.Applies(row.Entry, previous)) ||
        (current is not null && SoftwarePolicyMatcher.Applies(row.Entry, current));

    private async Task<List<InstalledPolicyRow>> ReadInstalledPolicyRowsAsync(
        DbConnection connection,
        DbTransaction? transaction,
        IReadOnlyList<string>? names,
        CancellationToken cancellationToken)
    {
        if (names is { Count: 0 })
        {
            return [];
        }

        var software = options.InstalledSoftwareTable;
        var sql = $"""
            SELECT {Name(software.PrimaryKeyColumn)}, {Name(software.PcForeignKeyColumn)},
                   {Name(software.DisplayNameColumn)}, {Name(software.DisplayVersionColumn)},
                   {Name(software.PublisherColumn)}, {Name(software.InstallLocationColumn)},
                   {Name(software.DiscoveryScopeColumn)}, {Name(software.DiscoverySourceColumn)},
                   {Name(software.ClassificationColumn)}
            FROM {Name(options.SchemaName, software.TableName)}
            """;
        (string Name, object? Value)[] parameters = [];
        if (names is not null)
        {
            var filters = new string[names.Count];
            parameters = new (string Name, object? Value)[names.Count];
            var column = Name(software.DisplayNameColumn);
            for (var index = 0; index < names.Count; index++)
            {
                var parameter = "@name" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                filters[index] = $"LOWER({column}) = LOWER({parameter})";
                parameters[index] = (parameter, names[index]);
            }

            sql += " WHERE " + string.Join(" OR ", filters);
        }

        var rows = new List<InstalledPolicyRow>();
        await using var command = CreateCommand(connection, transaction, sql);
        if (parameters.Length > 0)
        {
            Bind(command, parameters);
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            rows.Add(new InstalledPolicyRow(
                reader.GetInt64(reader.GetOrdinal(software.PrimaryKeyColumn)),
                reader.GetInt64(reader.GetOrdinal(software.PcForeignKeyColumn)),
                reader.GetString(reader.GetOrdinal(software.ClassificationColumn)),
                new InstalledSoftwareEntry(
                    reader.GetString(reader.GetOrdinal(software.DisplayNameColumn)),
                    ReadNullableString(reader, software.DisplayVersionColumn),
                    ReadNullableString(reader, software.PublisherColumn),
                    ReadNullableString(reader, software.InstallLocationColumn),
                    reader.GetString(reader.GetOrdinal(software.DiscoveryScopeColumn)),
                    reader.GetString(reader.GetOrdinal(software.DiscoverySourceColumn)))));
        }

        return rows;
    }

    private static SoftwarePolicyEntry ToDraftPolicy(SoftwarePolicyPreviewRequest request)
    {
        LicenseSourceNames.TryParse(request.DefaultLicenseSource, out var licenseSource);
        var classification = request.Classification!.Value;
        return new SoftwarePolicyEntry(
            request.ReplacingPolicyId ?? -1,
            request.ProductName.Trim(),
            NullIfWhiteSpace(request.Publisher),
            NullIfWhiteSpace(request.VersionPattern),
            classification,
            NullIfWhiteSpace(request.Notes),
            request.Enabled,
            DateTimeOffset.UtcNow,
            LicenseSourceNames.ForManagedPolicy(classification, licenseSource));
    }

    private readonly record struct InstalledPolicyRow(
        long Id,
        long PcId,
        string Classification,
        InstalledSoftwareEntry Entry);

    private sealed class PcSoftwareNameComparer : IEqualityComparer<(long PcId, string Name)>
    {
        public static readonly PcSoftwareNameComparer Instance = new();

        public bool Equals((long PcId, string Name) x, (long PcId, string Name) y) =>
            x.PcId == y.PcId && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((long PcId, string Name) obj) =>
            HashCode.Combine(obj.PcId, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    internal string BuildInsertPolicySql()
    {
        var table = options.SoftwarePolicyTable;
        var insert = $"""
            INSERT INTO {Name(options.SchemaName, table.TableName)}
            ({Name(table.ClassificationColumn)}, {Name(table.ProductNameColumn)}, {Name(table.PublisherColumn)},
             {Name(table.VersionPatternColumn)}, {Name(table.NotesColumn)}, {Name(table.EnabledColumn)},
             {Name(table.UpdatedAtUtcColumn)}, {Name(table.DefaultLicenseSourceColumn)})
            """;
        var values = "VALUES (@classification, @productName, @publisher, @versionPattern, @notes, @enabled, @updatedAt, @defaultLicenseSource)";
        return dialect.Provider switch
        {
            StorageProvider.PostgreSql => $"{insert}\n{values}\nRETURNING {PolicySelectList()};",
            StorageProvider.MySql => $"{insert}\n{values};",
            _ => $"{insert}\nOUTPUT {PolicySelectList("INSERTED")}\n{values};"
        };
    }

    internal string BuildUpdatePolicySql()
    {
        var table = options.SoftwarePolicyTable;
        var update = $"""
            UPDATE {Name(options.SchemaName, table.TableName)}
            SET {Name(table.ClassificationColumn)} = @classification,
                {Name(table.ProductNameColumn)} = @productName,
                {Name(table.PublisherColumn)} = @publisher,
                {Name(table.VersionPatternColumn)} = @versionPattern,
                {Name(table.NotesColumn)} = @notes,
                {Name(table.EnabledColumn)} = @enabled,
                {Name(table.UpdatedAtUtcColumn)} = @updatedAt,
                {Name(table.DefaultLicenseSourceColumn)} = @defaultLicenseSource
            """;
        var where = $"WHERE {Name(table.PrimaryKeyColumn)} = @id";
        return dialect.Provider switch
        {
            StorageProvider.PostgreSql => $"{update}\n{where}\nRETURNING {PolicySelectList()};",
            StorageProvider.MySql => $"{update}\n{where};",
            _ => $"{update}\nOUTPUT {PolicySelectList("INSERTED")}\n{where};"
        };
    }

    internal string BuildFindEnabledExactNamePolicySql()
    {
        var table = options.SoftwarePolicyTable;
        return $"""
            SELECT {PolicySelectList()}
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE {Name(table.EnabledColumn)} = {TrueSql}
              AND {Name(table.ProductNameColumn)} = @productName
              AND ({Name(table.VersionPatternColumn)} IS NULL OR {Name(table.VersionPatternColumn)} = {Empty})
              AND ({Name(table.PublisherColumn)} IS NULL OR {Name(table.PublisherColumn)} = {Empty})
            ORDER BY {Name(table.PrimaryKeyColumn)};
            """;
    }

    internal string BuildUpdateInstalledClassificationSql()
    {
        var software = options.InstalledSoftwareTable;
        return $"""
            UPDATE {Name(options.SchemaName, software.TableName)}
            SET {Name(software.ClassificationColumn)} = @classification
            WHERE {Name(software.PrimaryKeyColumn)} = @id;
            """;
    }

    internal string BuildUpsertSoftwareLicenseSql()
    {
        var license = options.SoftwareLicenseTable;
        var table = Name(options.SchemaName, license.TableName);
        if (dialect.Provider == StorageProvider.PostgreSql)
        {
            return $"""
                INSERT INTO {table}
                ({Name(license.PcForeignKeyColumn)}, {Name(license.SoftwareNameColumn)},
                 {Name(license.LicenseSourceColumn)}, {Name(license.UpdatedAtUtcColumn)})
                VALUES (@pcId, @name, @licenseSource, @updatedAt)
                ON CONFLICT ({Name(license.PcForeignKeyColumn)}, {Name(license.SoftwareNameColumn)}) DO UPDATE SET
                    {Name(license.LicenseSourceColumn)} = EXCLUDED.{Name(license.LicenseSourceColumn)},
                    {Name(license.UpdatedAtUtcColumn)} = EXCLUDED.{Name(license.UpdatedAtUtcColumn)};
                """;
        }

        if (dialect.Provider == StorageProvider.MySql)
        {
            return $"""
                INSERT INTO {table}
                ({Name(license.PcForeignKeyColumn)}, {Name(license.SoftwareNameColumn)},
                 {Name(license.LicenseSourceColumn)}, {Name(license.UpdatedAtUtcColumn)})
                VALUES (@pcId, @name, @licenseSource, @updatedAt)
                ON DUPLICATE KEY UPDATE
                    {Name(license.LicenseSourceColumn)} = VALUES({license.LicenseSourceColumn}),
                    {Name(license.UpdatedAtUtcColumn)} = VALUES({license.UpdatedAtUtcColumn});
                """;
        }

        return $"""
            UPDATE {table}
            SET {Name(license.LicenseSourceColumn)} = @licenseSource,
                {Name(license.UpdatedAtUtcColumn)} = @updatedAt
            WHERE {Name(license.PcForeignKeyColumn)} = @pcId
              AND {Name(license.SoftwareNameColumn)} = @name;
            IF @@ROWCOUNT = 0
            BEGIN
                INSERT INTO {table}
                ({Name(license.PcForeignKeyColumn)}, {Name(license.SoftwareNameColumn)},
                 {Name(license.LicenseSourceColumn)}, {Name(license.UpdatedAtUtcColumn)})
                VALUES (@pcId, @name, @licenseSource, @updatedAt);
            END;
            """;
    }

    internal string BuildDeleteSoftwareLicenseSql()
    {
        var license = options.SoftwareLicenseTable;
        return $"""
            DELETE FROM {Name(options.SchemaName, license.TableName)}
            WHERE {Name(license.PcForeignKeyColumn)} = @pcId
              AND {Name(license.SoftwareNameColumn)} = @name;
            """;
    }

    internal string BuildListPoliciesSql(string? sort = null, bool sortDescending = false)
    {
        var table = options.SoftwarePolicyTable;
        var id = Name(table.PrimaryKeyColumn);
        var productName = Name(table.ProductNameColumn);
        var orderBy = OrderByColumn(PolicyOrderExpression(table, sort), sortDescending, $"{productName}, {id}");
        return $"""
            SELECT
                COUNT(*) OVER() AS total_count,
                {PolicySelectList()}
            FROM {Name(options.SchemaName, table.TableName)}
            WHERE (@search IS NULL
                OR {productName} LIKE @search{LikeEscape}
                OR {Name(table.VersionPatternColumn)} LIKE @search{LikeEscape}
                OR {Name(table.PublisherColumn)} LIKE @search{LikeEscape})
              AND (@classification IS NULL OR {Name(table.ClassificationColumn)} = @classification)
            ORDER BY {orderBy}
            {Pagination};
            """;
    }

    private string? PolicyOrderExpression(SoftwarePolicyTableOptions table, string? sort) => sort switch
    {
        AdminListSort.Id => Name(table.PrimaryKeyColumn),
        AdminListSort.ProductName => Name(table.ProductNameColumn),
        AdminListSort.Publisher => Name(table.PublisherColumn),
        AdminListSort.VersionPattern => Name(table.VersionPatternColumn),
        AdminListSort.Classification => Name(table.ClassificationColumn),
        AdminListSort.DefaultLicenseSource => Name(table.DefaultLicenseSourceColumn),
        AdminListSort.Enabled => Name(table.EnabledColumn),
        AdminListSort.UpdatedAtUtc => Name(table.UpdatedAtUtcColumn),
        _ => null
    };

    internal string BuildListViolationsSql(string? sort = null, bool sortDescending = false)
    {
        var violation = options.SoftwareViolationTable;
        var pc = options.PcTable;
        var policy = options.SoftwarePolicyTable;
        var fallback = $"v.{Name(violation.LastSeenAtUtcColumn)} DESC, v.{Name(violation.PrimaryKeyColumn)} DESC";
        var orderBy = OrderByColumn(ViolationOrderExpression(violation, pc, policy, sort), sortDescending, fallback);
        return $"""
            SELECT
                COUNT(*) OVER() AS total_count,
                v.{Name(violation.PrimaryKeyColumn)} AS id,
                p.{Name(pc.DeviceCodeColumn)} AS {Name("deviceCode")},
                {DisplayHostNameSql("p")} AS {Name("hostName")},
                v.{Name(violation.DisplayNameColumn)} AS {Name("softwareName")},
                v.{Name(violation.DisplayVersionColumn)} AS {Name("softwareVersion")},
                v.{Name(violation.PublisherColumn)} AS publisher,
                v.{Name(violation.PolicyForeignKeyColumn)} AS {Name("policyId")},
                pol.{Name(policy.ProductNameColumn)} AS {Name("policyProductName")},
                pol.{Name(policy.ClassificationColumn)} AS classification,
                v.{Name(violation.DetectedAtUtcColumn)} AS {Name("detectedAtUtc")},
                v.{Name(violation.LastSeenAtUtcColumn)} AS {Name("lastSeenAtUtc")},
                p.{Name(pc.PrimaryKeyColumn)} AS {Name("pcId")}
            FROM {Name(options.SchemaName, violation.TableName)} AS v
            INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                ON p.{Name(pc.PrimaryKeyColumn)} = v.{Name(violation.PcForeignKeyColumn)}
            INNER JOIN {Name(options.SchemaName, policy.TableName)} AS pol
                ON pol.{Name(policy.PrimaryKeyColumn)} = v.{Name(violation.PolicyForeignKeyColumn)}
            WHERE (@search IS NULL
                OR {HostNameSearchSql("p")}
                OR v.{Name(violation.DisplayNameColumn)} LIKE @search{LikeEscape})
              AND (@since IS NULL OR v.{Name(violation.DetectedAtUtcColumn)} >= @since)
            ORDER BY {orderBy}
            {Pagination};
            """;
    }

    private string? ViolationOrderExpression(
        SoftwareViolationTableOptions violation,
        PcTableOptions pc,
        SoftwarePolicyTableOptions policy,
        string? sort) => sort switch
    {
        AdminListSort.DeviceCode => $"p.{Name(pc.DeviceCodeColumn)}",
        AdminListSort.HostName => DisplayHostNameSql("p"),
        AdminListSort.SoftwareName => $"v.{Name(violation.DisplayNameColumn)}",
        AdminListSort.SoftwareVersion => $"v.{Name(violation.DisplayVersionColumn)}",
        AdminListSort.PolicyProductName => $"pol.{Name(policy.ProductNameColumn)}",
        AdminListSort.Classification => $"pol.{Name(policy.ClassificationColumn)}",
        AdminListSort.DetectedAtUtc => $"v.{Name(violation.DetectedAtUtcColumn)}",
        AdminListSort.LastSeenAtUtc => $"v.{Name(violation.LastSeenAtUtcColumn)}",
        _ => null
    };

    private string PolicySelectList(string? qualifier = null)
    {
        var table = options.SoftwarePolicyTable;
        string Column(string name) => qualifier is null ? Name(name) : $"{qualifier}.{Name(name)}";
        return $"""
            {Column(table.PrimaryKeyColumn)}, {Column(table.ProductNameColumn)}, {Column(table.PublisherColumn)},
            {Column(table.VersionPatternColumn)}, {Column(table.ClassificationColumn)}, {Column(table.NotesColumn)},
            {Column(table.EnabledColumn)}, {Column(table.UpdatedAtUtcColumn)}, {Column(table.DefaultLicenseSourceColumn)}
            """;
    }

    private SoftwarePolicyEntry? ReadPolicy(DbDataReader reader)
    {
        var table = options.SoftwarePolicyTable;
        if (!SoftwarePolicyClassificationNames.TryParse(reader.GetString(reader.GetOrdinal(table.ClassificationColumn)), out var classification))
        {
            return null;
        }

        LicenseSourceNames.TryParse(ReadNullableString(reader, table.DefaultLicenseSourceColumn), out var defaultLicenseSource);
        return new SoftwarePolicyEntry(
            reader.GetInt64(reader.GetOrdinal(table.PrimaryKeyColumn)),
            reader.GetString(reader.GetOrdinal(table.ProductNameColumn)),
            ReadNullableString(reader, table.PublisherColumn),
            ReadNullableString(reader, table.VersionPatternColumn),
            classification,
            ReadNullableString(reader, table.NotesColumn),
            reader.GetBoolean(reader.GetOrdinal(table.EnabledColumn)),
            ReadDateTimeOffset(reader, reader.GetOrdinal(table.UpdatedAtUtcColumn)),
            LicenseSourceNames.ForManagedPolicy(classification, defaultLicenseSource));
    }

    private void AddPolicyWriteParameters(DbCommand command, SoftwarePolicyWriteRequest request, DateTimeOffset updatedAt)
    {
        LicenseSourceNames.TryParse(request.DefaultLicenseSource, out var defaultLicenseSource);
        Bind(command, ("@classification", SoftwarePolicyClassificationNames.ToStorage(request.Classification!.Value)));
        Bind(command, ("@productName", Truncate(request.ProductName.Trim(), 256)));
        Bind(command, ("@publisher", DbValue(Truncate(NullIfWhiteSpace(request.Publisher), 256))));
        Bind(command, ("@versionPattern", DbValue(Truncate(NullIfWhiteSpace(request.VersionPattern), 64))));
        Bind(command, ("@notes", DbValue(Truncate(NullIfWhiteSpace(request.Notes), 1024))));
        Bind(command, ("@enabled", request.Enabled));
        Bind(command, ("@updatedAt", updatedAt));
        Bind(command, (
            "@defaultLicenseSource",
            DbValue(LicenseSourceNames.ForManagedPolicy(request.Classification.Value, defaultLicenseSource))));
    }

}
