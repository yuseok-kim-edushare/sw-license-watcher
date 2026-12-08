using System.Data;
using System.Data.Common;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Infrastructure.Relational;

public sealed partial class RelationalDataContext
{
    public async Task<(int TotalCount, List<SoftwareEntitlementEntry> Items)> ListEntitlementsAsync(
        int skip,
        int take,
        string? search,
        CancellationToken cancellationToken,
        string? sort = null,
        bool sortDescending = false)
    {
        var entries = await LoadEntitlementEntriesAsync(cancellationToken);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            entries = entries.Where(entry => MatchesEntitlementSearch(entry, term)).ToList();
        }

        var ordered = SortEntitlements(entries, sort, sortDescending).ToList();
        return (ordered.Count, ordered.Skip(skip).Take(take).ToList());
    }

    public async Task<SoftwareEntitlementEntry?> GetEntitlementAsync(long id, CancellationToken cancellationToken)
    {
        var entries = await LoadEntitlementEntriesAsync(cancellationToken);
        return entries.FirstOrDefault(entry => entry.Id == id);
    }

    public async Task<SoftwareEntitlementEntry> CreateEntitlementAsync(
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken)
    {
        var id = await InsertEntitlementAsync(request, cancellationToken);
        return await GetEntitlementAsync(id, cancellationToken)
            ?? throw new InvalidOperationException("The entitlement insert did not return a row.");
    }

    public async Task<SoftwareEntitlementEntry?> UpdateEntitlementAsync(
        long id,
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken)
    {
        var entitlement = options.SoftwareEntitlementTable;
        var pattern = options.SoftwareEntitlementPatternTable;
        var name = request.Name!.Trim();
        var patterns = NormalizeEntitlementPatterns(request);
        var updatedAt = DateTimeOffset.UtcNow;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var updated = await ExecuteAsync(
            connection,
            transaction,
            $"""
            UPDATE {Name(options.SchemaName, entitlement.TableName)}
            SET {Name(entitlement.NameColumn)} = @name,
                {Name(entitlement.QuantityColumn)} = @quantity,
                {Name(entitlement.UpdatedAtUtcColumn)} = @updatedAt
            WHERE {Name(entitlement.PrimaryKeyColumn)} = @id;
            """,
            [
                ("@name", name),
                ("@quantity", request.Quantity),
                ("@updatedAt", updatedAt),
                ("@id", id)
            ],
            cancellationToken);
        if (updated == 0)
        {
            await transaction.RollbackAsync(cancellationToken);
            return null;
        }

        await ReplaceEntitlementPatternsAsync(connection, transaction, pattern, id, patterns, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return await GetEntitlementAsync(id, cancellationToken);
    }

    public async Task<bool> DeleteEntitlementAsync(long id, CancellationToken cancellationToken)
    {
        var entitlement = options.SoftwareEntitlementTable;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var deleted = await ExecuteAsync(
            connection,
            null,
            $"DELETE FROM {Name(options.SchemaName, entitlement.TableName)} WHERE {Name(entitlement.PrimaryKeyColumn)} = @id;",
            [("@id", id)],
            cancellationToken);
        return deleted > 0;
    }

    public async Task<SoftwareEntitlementPreviewResponse> PreviewEntitlementAsync(
        SoftwareEntitlementPreviewRequest request,
        CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var definitions = await ReadEntitlementDefinitionsAsync(connection, cancellationToken);
        if (request.ReplacingEntitlementId is long replacingId)
        {
            definitions.RemoveAll(definition => definition.Id == replacingId);
        }

        var installs = await ReadEntitlementInstallsAsync(connection, cancellationToken);
        var patterns = NormalizeEntitlementPatterns(new SoftwareEntitlementWriteRequest(
            request.Name,
            request.Quantity,
            request.Patterns));
        var coverage = SoftwareEntitlementMath.Cover(patterns, installs);
        var others = new List<(string Name, IReadOnlySet<long> Pcs)>(definitions.Count);
        foreach (var definition in definitions)
        {
            others.Add((definition.Name, SoftwareEntitlementMath.Cover(definition.Patterns, installs).InstalledPcs));
        }

        var overlap = SoftwareEntitlementMath.Overlap(coverage.InstalledPcs, others);
        return new SoftwareEntitlementPreviewResponse(
            coverage.CompanyCount,
            coverage.InstalledCount,
            SoftwareEntitlementMath.Gap(coverage.InstalledCount, request.Quantity ?? 0),
            overlap.DeviceCount,
            overlap.Names);
    }

    private async Task<long> InsertEntitlementAsync(
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken)
    {
        var entitlement = options.SoftwareEntitlementTable;
        var pattern = options.SoftwareEntitlementPatternTable;
        var patterns = NormalizeEntitlementPatterns(request);
        var updatedAt = DateTimeOffset.UtcNow;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
        var id = await ExecuteInsertReturningIdAsync(
            connection,
            transaction,
            InsertReturningId(
                Name(options.SchemaName, entitlement.TableName),
                $"{Name(entitlement.NameColumn)}, {Name(entitlement.QuantityColumn)}, {Name(entitlement.UpdatedAtUtcColumn)}",
                "@name, @quantity, @updatedAt",
                entitlement.PrimaryKeyColumn),
            cancellationToken,
            ("@name", request.Name!.Trim()),
            ("@quantity", request.Quantity),
            ("@updatedAt", updatedAt));
        await ReplaceEntitlementPatternsAsync(connection, transaction, pattern, id, patterns, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return id;
    }

    private async Task<List<SoftwareEntitlementEntry>> LoadEntitlementEntriesAsync(CancellationToken cancellationToken)
    {
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        var definitions = await ReadEntitlementDefinitionsAsync(connection, cancellationToken);
        var installs = await ReadEntitlementInstallsAsync(connection, cancellationToken);
        var entries = new List<SoftwareEntitlementEntry>(definitions.Count);
        foreach (var definition in definitions)
        {
            var coverage = SoftwareEntitlementMath.Cover(definition.Patterns, installs);
            entries.Add(new SoftwareEntitlementEntry(
                definition.Id,
                definition.Name,
                definition.Quantity,
                definition.Patterns,
                coverage.CompanyCount,
                coverage.InstalledCount,
                SoftwareEntitlementMath.Gap(coverage.InstalledCount, definition.Quantity),
                definition.UpdatedAtUtc));
        }

        return entries;
    }

    private async Task<List<EntitlementDefinition>> ReadEntitlementDefinitionsAsync(
        DbConnection connection,
        CancellationToken cancellationToken)
    {
        var entitlement = options.SoftwareEntitlementTable;
        var pattern = options.SoftwareEntitlementPatternTable;
        var definitions = new List<EntitlementDefinition>();
        var sql = $"""
            SELECT {Name(entitlement.PrimaryKeyColumn)}, {Name(entitlement.NameColumn)},
                   {Name(entitlement.QuantityColumn)}, {Name(entitlement.UpdatedAtUtcColumn)}
            FROM {Name(options.SchemaName, entitlement.TableName)}
            ORDER BY {Name(entitlement.PrimaryKeyColumn)};
            """;
        await using (var command = CreateCommand(connection, null, sql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                definitions.Add(new EntitlementDefinition(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    ReadInt32(reader, entitlement.QuantityColumn),
                    ReadDateTimeOffset(reader, reader.GetOrdinal(entitlement.UpdatedAtUtcColumn)),
                    []));
            }
        }

        var patternSql = $"""
            SELECT {Name(pattern.EntitlementForeignKeyColumn)}, {Name(pattern.ProductNameColumn)},
                   {Name(pattern.PublisherColumn)}, {Name(pattern.VersionPatternColumn)}
            FROM {Name(options.SchemaName, pattern.TableName)}
            ORDER BY {Name(pattern.PrimaryKeyColumn)};
            """;
        await using var patternCommand = CreateCommand(connection, null, patternSql);
        await using var patternReader = await patternCommand.ExecuteReaderAsync(cancellationToken);
        var byId = definitions.ToDictionary(definition => definition.Id);
        while (await patternReader.ReadAsync(cancellationToken))
        {
            var entitlementId = patternReader.GetInt64(0);
            if (!byId.TryGetValue(entitlementId, out var definition))
            {
                continue;
            }

            definition.Patterns.Add(new SoftwareEntitlementPattern(
                patternReader.GetString(1),
                patternReader.IsDBNull(2) ? null : patternReader.GetString(2),
                patternReader.IsDBNull(3) ? null : patternReader.GetString(3)));
        }

        return definitions;
    }

    private async Task<List<SoftwareEntitlementInstall>> ReadEntitlementInstallsAsync(
        DbConnection connection,
        CancellationToken cancellationToken)
    {
        var software = options.InstalledSoftwareTable;
        var pc = options.PcTable;
        var sql = $"""
            SELECT s.{Name(software.PcForeignKeyColumn)}, s.{Name(software.DisplayNameColumn)},
                   s.{Name(software.DisplayVersionColumn)}, s.{Name(software.PublisherColumn)},
                   s.{Name(software.ClassificationColumn)}
            FROM {Name(options.SchemaName, software.TableName)} AS s
            INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                ON p.{Name(pc.PrimaryKeyColumn)} = s.{Name(software.PcForeignKeyColumn)}
               AND {CurrentInstallationSql("p")};
            """;
        var rows = new List<(long PcId, string Name, string? Version, string? Publisher, string Classification)>();
        await using (var command = CreateCommand(connection, null, sql))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    ReadClassification(reader, software.ClassificationColumn)));
            }
        }

        var policies = await ListEnabledPoliciesAsync(connection, null, cancellationToken);
        var assignments = await ReadAllLicenseAssignmentsAsync(connection, cancellationToken);
        var installs = new List<SoftwareEntitlementInstall>(rows.Count);
        foreach (var row in rows)
        {
            string? assignment = null;
            if (assignments.TryGetValue(row.PcId, out var sources))
            {
                sources.TryGetValue(row.Name, out assignment);
            }

            var match = SoftwarePolicyMatcher.Match(
                new InstalledSoftwareEntry(row.Name, row.Version, row.Publisher, null, "entitlement", "entitlement", row.Classification),
                policies);
            var policyDefault = match.Classification == SoftwarePolicyClassification.Managed
                ? match.Policy?.DefaultLicenseSource
                : null;
            installs.Add(new SoftwareEntitlementInstall(
                row.PcId,
                row.Name,
                row.Version,
                row.Publisher,
                row.Classification,
                LicenseSourceNames.ResolveEffective(assignment, row.Classification, policyDefault)));
        }

        return installs;
    }

    private async Task<Dictionary<long, Dictionary<string, string>>> ReadAllLicenseAssignmentsAsync(
        DbConnection connection,
        CancellationToken cancellationToken)
    {
        var license = options.SoftwareLicenseTable;
        var pc = options.PcTable;
        var sql = $"""
            SELECT a.{Name(license.PcForeignKeyColumn)}, a.{Name(license.SoftwareNameColumn)}, a.{Name(license.LicenseSourceColumn)}
            FROM {Name(options.SchemaName, license.TableName)} AS a
            INNER JOIN {Name(options.SchemaName, pc.TableName)} AS p
                ON p.{Name(pc.PrimaryKeyColumn)} = a.{Name(license.PcForeignKeyColumn)}
               AND {CurrentInstallationSql("p")};
            """;
        var assignments = new Dictionary<long, Dictionary<string, string>>();
        await using var command = CreateCommand(connection, null, sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            LicenseSourceNames.TryParse(reader.GetString(2), out var source);
            if (source is null)
            {
                continue;
            }

            var pcId = reader.GetInt64(0);
            if (!assignments.TryGetValue(pcId, out var sources))
            {
                sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                assignments[pcId] = sources;
            }

            sources[reader.GetString(1)] = source;
        }

        return assignments;
    }

    private async Task ReplaceEntitlementPatternsAsync(
        DbConnection connection,
        DbTransaction transaction,
        SoftwareEntitlementPatternTableOptions pattern,
        long entitlementId,
        IReadOnlyList<SoftwareEntitlementPattern> patterns,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
            connection,
            transaction,
            $"""
            DELETE FROM {Name(options.SchemaName, pattern.TableName)}
            WHERE {Name(pattern.EntitlementForeignKeyColumn)} = @id;
            """,
            [("@id", entitlementId)],
            cancellationToken);
        var insert = $"""
            INSERT INTO {Name(options.SchemaName, pattern.TableName)}
                ({Name(pattern.EntitlementForeignKeyColumn)}, {Name(pattern.ProductNameColumn)},
                 {Name(pattern.PublisherColumn)}, {Name(pattern.VersionPatternColumn)})
            VALUES (@entitlementId, @productName, @publisher, @versionPattern);
            """;
        foreach (var item in patterns)
        {
            await ExecuteAsync(
                connection,
                transaction,
                insert,
                [
                    ("@entitlementId", entitlementId),
                    ("@productName", item.ProductName),
                    ("@publisher", DbValue(item.Publisher)),
                    ("@versionPattern", DbValue(item.VersionPattern))
                ],
                cancellationToken);
        }
    }

    private static List<SoftwareEntitlementPattern> NormalizeEntitlementPatterns(SoftwareEntitlementWriteRequest request)
    {
        var patterns = new List<SoftwareEntitlementPattern>(request.Patterns?.Count ?? 0);
        if (request.Patterns is null)
        {
            return patterns;
        }

        foreach (var pattern in request.Patterns)
        {
            patterns.Add(new SoftwareEntitlementPattern(
                pattern.ProductName.Trim(),
                NullIfWhiteSpace(pattern.Publisher),
                NullIfWhiteSpace(pattern.VersionPattern)));
        }

        return patterns;
    }

    private static bool MatchesEntitlementSearch(SoftwareEntitlementEntry entry, string term) =>
        entry.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        entry.Patterns.Any(pattern =>
            pattern.ProductName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            (pattern.Publisher?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));

    private static IEnumerable<SoftwareEntitlementEntry> SortEntitlements(
        List<SoftwareEntitlementEntry> items,
        string? sort,
        bool descending)
    {
        IOrderedEnumerable<SoftwareEntitlementEntry> ordered = sort switch
        {
            AdminListSort.Quantity => descending
                ? items.OrderByDescending(item => item.Quantity)
                : items.OrderBy(item => item.Quantity),
            AdminListSort.CompanyCount => descending
                ? items.OrderByDescending(item => item.CompanyCount)
                : items.OrderBy(item => item.CompanyCount),
            AdminListSort.InstalledCount => descending
                ? items.OrderByDescending(item => item.InstalledCount)
                : items.OrderBy(item => item.InstalledCount),
            AdminListSort.Gap => descending
                ? items.OrderByDescending(item => item.Gap)
                : items.OrderBy(item => item.Gap),
            AdminListSort.UpdatedAtUtc => descending
                ? items.OrderByDescending(item => item.UpdatedAtUtc)
                : items.OrderBy(item => item.UpdatedAtUtc),
            _ => descending
                ? items.OrderByDescending(item => item.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
        };
        return ordered.ThenBy(item => item.Id);
    }

    private sealed class EntitlementDefinition(
        long id,
        string name,
        int quantity,
        DateTimeOffset updatedAtUtc,
        List<SoftwareEntitlementPattern> patterns)
    {
        public long Id { get; } = id;

        public string Name { get; } = name;

        public int Quantity { get; } = quantity;

        public DateTimeOffset UpdatedAtUtc { get; } = updatedAtUtc;

        public List<SoftwareEntitlementPattern> Patterns { get; } = patterns;
    }
}
