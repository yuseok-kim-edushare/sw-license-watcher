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
                {Name(entitlement.PcsPerLicenseColumn)} = @pcsPerLicense,
                {Name(entitlement.AllowMultipleVersionsColumn)} = @allowMultipleVersions,
                {Name(entitlement.GrantKindColumn)} = @grantKind,
                {Name(entitlement.UserQuantityColumn)} = @userQuantity,
                {Name(entitlement.DevicesPerUserColumn)} = @devicesPerUser,
                {Name(entitlement.DeviceQuantityColumn)} = @deviceQuantity,
                {Name(entitlement.DevicesPerDeviceColumn)} = @devicesPerDevice,
                {Name(entitlement.UpdatedAtUtcColumn)} = @updatedAt
            WHERE {Name(entitlement.PrimaryKeyColumn)} = @id;
            """,
            [
                ("@name", name),
                ..LegacyParameters(request),
                ("@allowMultipleVersions", request.AllowMultipleVersions),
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
        await ReplaceEntitlementSeatsAsync(connection, transaction, id, await ResolveSeatInputsAsync(connection, transaction, request, cancellationToken), cancellationToken);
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
        var write = new SoftwareEntitlementWriteRequest(
            request.Name,
            request.UserQuantity,
            request.DevicesPerUser,
            request.DeviceQuantity,
            request.DevicesPerDevice,
            request.AllowMultipleVersions,
            request.Patterns,
            request.Seats);
        var patterns = NormalizeEntitlementPatterns(write);
        var allowMultipleVersions = request.AllowMultipleVersions ?? false;
        var terms = Terms(write);
        var seats = await ResolveSeatInputsAsync(connection, null, write, cancellationToken);
        var coverage = SoftwareEntitlementMath.Cover(patterns, installs, allowMultipleVersions);
        var assignment = SoftwareEntitlementMath.Evaluate(coverage.InstalledPcs, seats, terms);
        var others = new List<(string Name, IReadOnlySet<long> Pcs)>(definitions.Count);
        foreach (var definition in definitions)
        {
            others.Add((definition.Name, SoftwareEntitlementMath.Cover(definition.Patterns, installs, definition.AllowMultipleVersions).InstalledPcs));
        }

        var overlap = SoftwareEntitlementMath.Overlap(coverage.InstalledPcs, others);
        return new SoftwareEntitlementPreviewResponse(
            coverage.CompanyCount,
            coverage.InstalledCount,
            assignment.UserSeatCount,
            assignment.UserGap,
            assignment.UserDeviceOverage,
            assignment.DeviceSeatCount,
            assignment.DeviceGap,
            assignment.DeviceSeatOverage,
            assignment.UnseatedCount,
            coverage.VersionOverage,
            overlap.DeviceCount,
            overlap.Names,
            assignment.DuplicateHolders);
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
        var parameters = new List<(string Name, object? Value)> { ("@name", request.Name!.Trim()) };
        parameters.AddRange(LegacyParameters(request));
        parameters.Add(("@allowMultipleVersions", request.AllowMultipleVersions));
        parameters.Add(("@updatedAt", updatedAt));
        var id = await ExecuteInsertReturningIdAsync(
            connection,
            transaction,
            InsertReturningId(
                Name(options.SchemaName, entitlement.TableName),
                $"{Name(entitlement.NameColumn)}, {Name(entitlement.QuantityColumn)}, {Name(entitlement.PcsPerLicenseColumn)}, {Name(entitlement.AllowMultipleVersionsColumn)}, {Name(entitlement.GrantKindColumn)}, {Name(entitlement.UserQuantityColumn)}, {Name(entitlement.DevicesPerUserColumn)}, {Name(entitlement.DeviceQuantityColumn)}, {Name(entitlement.DevicesPerDeviceColumn)}, {Name(entitlement.UpdatedAtUtcColumn)}",
                "@name, @quantity, @pcsPerLicense, @allowMultipleVersions, @grantKind, @userQuantity, @devicesPerUser, @deviceQuantity, @devicesPerDevice, @updatedAt",
                entitlement.PrimaryKeyColumn),
            cancellationToken,
            parameters.ToArray());
        await ReplaceEntitlementPatternsAsync(connection, transaction, pattern, id, patterns, cancellationToken);
        await ReplaceEntitlementSeatsAsync(connection, transaction, id, await ResolveSeatInputsAsync(connection, transaction, request, cancellationToken), cancellationToken);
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
            var coverage = SoftwareEntitlementMath.Cover(definition.Patterns, installs, definition.AllowMultipleVersions);
            var inputs = definition.Seats
                .Select(seat => new EntitlementSeatInput(seat.HolderName, seat.Pcs.Select(pc => pc.PcId).ToArray()))
                .ToArray();
            var assignment = SoftwareEntitlementMath.Evaluate(coverage.InstalledPcs, inputs, definition.Terms);
            entries.Add(new SoftwareEntitlementEntry(
                definition.Id,
                definition.Name,
                definition.Terms.UserQuantity,
                definition.Terms.DevicesPerUser,
                definition.Terms.DeviceQuantity,
                definition.Terms.DevicesPerDevice,
                definition.AllowMultipleVersions,
                definition.Patterns,
                definition.Seats,
                coverage.CompanyCount,
                coverage.InstalledCount,
                assignment.UserSeatCount,
                assignment.UserGap,
                assignment.UserDeviceOverage,
                assignment.DeviceSeatCount,
                assignment.DeviceGap,
                assignment.DeviceSeatOverage,
                assignment.UnseatedCount,
                coverage.VersionOverage,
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
                   {Name(entitlement.QuantityColumn)}, {Name(entitlement.PcsPerLicenseColumn)},
                   {Name(entitlement.AllowMultipleVersionsColumn)}, {Name(entitlement.GrantKindColumn)},
                   {Name(entitlement.UpdatedAtUtcColumn)},
                   {Name(entitlement.UserQuantityColumn)}, {Name(entitlement.DevicesPerUserColumn)},
                   {Name(entitlement.DeviceQuantityColumn)}, {Name(entitlement.DevicesPerDeviceColumn)}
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
                    EntitlementTerms.FromStored(
                        ReadNullableInt32(reader, entitlement.UserQuantityColumn),
                        ReadNullableInt32(reader, entitlement.DevicesPerUserColumn),
                        ReadNullableInt32(reader, entitlement.DeviceQuantityColumn),
                        ReadNullableInt32(reader, entitlement.DevicesPerDeviceColumn),
                        reader.GetString(reader.GetOrdinal(entitlement.GrantKindColumn)),
                        ReadInt32(reader, entitlement.QuantityColumn),
                        ReadInt32(reader, entitlement.PcsPerLicenseColumn)),
                    reader.GetBoolean(reader.GetOrdinal(entitlement.AllowMultipleVersionsColumn)),
                    ReadDateTimeOffset(reader, reader.GetOrdinal(entitlement.UpdatedAtUtcColumn)),
                    []));
            }
        }

        await ReadEntitlementSeatsAsync(connection, definitions, cancellationToken);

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
            (pattern.Publisher?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)) ||
        entry.Seats.Any(seat =>
            (seat.HolderName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
            seat.Pcs.Any(pc =>
                pc.DeviceCode.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                pc.HostName.Contains(term, StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<SoftwareEntitlementEntry> SortEntitlements(
        List<SoftwareEntitlementEntry> items,
        string? sort,
        bool descending)
    {
        IOrderedEnumerable<SoftwareEntitlementEntry> ordered = sort switch
        {
            AdminListSort.UserQuantity => descending
                ? items.OrderByDescending(item => item.UserQuantity ?? -1)
                : items.OrderBy(item => item.UserQuantity ?? -1),
            AdminListSort.UserGap => descending
                ? items.OrderByDescending(item => item.UserGap)
                : items.OrderBy(item => item.UserGap),
            AdminListSort.UserDeviceOverage => descending
                ? items.OrderByDescending(item => item.UserDeviceOverage)
                : items.OrderBy(item => item.UserDeviceOverage),
            AdminListSort.DeviceQuantity => descending
                ? items.OrderByDescending(item => item.DeviceQuantity ?? -1)
                : items.OrderBy(item => item.DeviceQuantity ?? -1),
            AdminListSort.DeviceGap => descending
                ? items.OrderByDescending(item => item.DeviceGap)
                : items.OrderBy(item => item.DeviceGap),
            AdminListSort.DeviceSeatOverage => descending
                ? items.OrderByDescending(item => item.DeviceSeatOverage)
                : items.OrderBy(item => item.DeviceSeatOverage),
            AdminListSort.VersionOverage => descending
                ? items.OrderByDescending(item => item.VersionOverage)
                : items.OrderBy(item => item.VersionOverage),
            AdminListSort.CompanyCount => descending
                ? items.OrderByDescending(item => item.CompanyCount)
                : items.OrderBy(item => item.CompanyCount),
            AdminListSort.InstalledCount => descending
                ? items.OrderByDescending(item => item.InstalledCount)
                : items.OrderBy(item => item.InstalledCount),
            AdminListSort.UnseatedCount => descending
                ? items.OrderByDescending(item => item.UnseatedCount)
                : items.OrderBy(item => item.UnseatedCount),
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
        EntitlementTerms terms,
        bool allowMultipleVersions,
        DateTimeOffset updatedAtUtc,
        List<SoftwareEntitlementPattern> patterns)
    {
        public long Id { get; } = id;

        public string Name { get; } = name;

        public EntitlementTerms Terms { get; } = terms;

        public bool AllowMultipleVersions { get; } = allowMultipleVersions;

        public DateTimeOffset UpdatedAtUtc { get; } = updatedAtUtc;

        public List<SoftwareEntitlementPattern> Patterns { get; } = patterns;

        public List<SoftwareEntitlementSeat> Seats { get; } = [];
    }

    private static EntitlementTerms Terms(SoftwareEntitlementWriteRequest request) =>
        new(request.UserQuantity, request.DevicesPerUser, request.DeviceQuantity, request.DevicesPerDevice);

    private static (string Name, object? Value)[] LegacyParameters(SoftwareEntitlementWriteRequest request)
    {
        var legacy = Terms(request).Legacy();
        return
        [
            ("@quantity", legacy.Quantity),
            ("@pcsPerLicense", legacy.PcsPerLicense),
            ("@grantKind", legacy.GrantKind),
            ("@userQuantity", request.UserQuantity),
            ("@devicesPerUser", request.DevicesPerUser),
            ("@deviceQuantity", request.DeviceQuantity),
            ("@devicesPerDevice", request.DevicesPerDevice)
        ];
    }

    private async Task<List<EntitlementSeatInput>> ResolveSeatInputsAsync(
        DbConnection connection,
        DbTransaction? transaction,
        SoftwareEntitlementWriteRequest request,
        CancellationToken cancellationToken)
    {
        var seats = request.Seats ?? [];
        if (seats.Count == 0)
        {
            return [];
        }

        var normalized = new List<(string? Holder, List<string> Codes)>(seats.Count);
        foreach (var seat in seats)
        {
            var codes = new List<string>();
            foreach (var code in seat.DeviceCodes ?? [])
            {
                if (!string.IsNullOrWhiteSpace(code))
                {
                    codes.Add(code.Trim());
                }
            }

            var userSeat = string.Equals(seat.Kind, EntitlementGrantKinds.User, StringComparison.OrdinalIgnoreCase);
            var holder = userSeat ? seat.HolderName?.Trim() : null;
            normalized.Add((holder, codes));
        }

        var wanted = normalized.SelectMany(seat => seat.Codes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var found = await ReadCurrentPcsByDeviceCodeAsync(connection, transaction, wanted, cancellationToken);
        var inputs = new List<EntitlementSeatInput>(normalized.Count);
        foreach (var seat in normalized)
        {
            var ids = new List<long>(seat.Codes.Count);
            foreach (var code in seat.Codes)
            {
                if (!found.TryGetValue(code, out var hits) || hits.Count == 0)
                {
                    throw new EntitlementSeatException($"Device code '{code}' is not a current PC.");
                }

                if (hits.Count > 1)
                {
                    throw new EntitlementSeatException($"Device code '{code}' matches more than one current PC.");
                }

                ids.Add(hits[0]);
            }

            inputs.Add(new EntitlementSeatInput(seat.Holder, ids));
        }

        return inputs;
    }

    private async Task<Dictionary<string, List<long>>> ReadCurrentPcsByDeviceCodeAsync(
        DbConnection connection,
        DbTransaction? transaction,
        IReadOnlyList<string> deviceCodes,
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        if (deviceCodes.Count == 0)
        {
            return found;
        }

        var pc = options.PcTable;
        for (var offset = 0; offset < deviceCodes.Count; offset += 80)
        {
            var count = Math.Min(80, deviceCodes.Count - offset);
            var parameters = new (string Name, object? Value)[count];
            var names = new string[count];
            for (var i = 0; i < count; i++)
            {
                names[i] = "@code" + i;
                parameters[i] = (names[i], deviceCodes[offset + i]);
            }

            var sql = $"""
                SELECT {Name(pc.PrimaryKeyColumn)}, {Name(pc.DeviceCodeColumn)}
                FROM {Name(options.SchemaName, pc.TableName)} AS p
                WHERE {CurrentInstallationSql("p")}
                  AND {Name(pc.DeviceCodeColumn)} IN ({string.Join(", ", names)});
                """;
            await using var command = CreateCommand(connection, transaction, sql);
            Bind(command, parameters);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var code = reader.GetString(1);
                if (!found.TryGetValue(code, out var ids))
                {
                    ids = [];
                    found[code] = ids;
                }

                ids.Add(reader.GetInt64(0));
            }
        }

        return found;
    }

    private async Task ReplaceEntitlementSeatsAsync(
        DbConnection connection,
        DbTransaction transaction,
        long entitlementId,
        IReadOnlyList<EntitlementSeatInput> seats,
        CancellationToken cancellationToken)
    {
        var seat = options.SoftwareEntitlementSeatTable;
        var seatPc = options.SoftwareEntitlementSeatPcTable;
        await ExecuteAsync(
            connection,
            transaction,
            $"""
            DELETE FROM {Name(options.SchemaName, seat.TableName)}
            WHERE {Name(seat.EntitlementForeignKeyColumn)} = @id;
            """,
            [("@id", entitlementId)],
            cancellationToken);
        foreach (var item in seats)
        {
            var seatId = await ExecuteInsertReturningIdAsync(
                connection,
                transaction,
                InsertReturningId(
                    Name(options.SchemaName, seat.TableName),
                    $"{Name(seat.EntitlementForeignKeyColumn)}, {Name(seat.HolderNameColumn)}",
                    "@entitlementId, @holder",
                    seat.PrimaryKeyColumn),
                cancellationToken,
                ("@entitlementId", entitlementId),
                ("@holder", DbValue(item.HolderName)));
            foreach (var pcId in item.PcIds)
            {
                await ExecuteAsync(
                    connection,
                    transaction,
                    $"""
                    INSERT INTO {Name(options.SchemaName, seatPc.TableName)}
                        ({Name(seatPc.SeatForeignKeyColumn)}, {Name(seatPc.PcForeignKeyColumn)})
                    VALUES (@seatId, @pcId);
                    """,
                    [("@seatId", seatId), ("@pcId", pcId)],
                    cancellationToken);
            }
        }
    }

    private async Task ReadEntitlementSeatsAsync(
        DbConnection connection,
        List<EntitlementDefinition> definitions,
        CancellationToken cancellationToken)
    {
        if (definitions.Count == 0)
        {
            return;
        }

        var seat = options.SoftwareEntitlementSeatTable;
        var seatPc = options.SoftwareEntitlementSeatPcTable;
        var pc = options.PcTable;
        var sql = $"""
            SELECT s.{Name(seat.PrimaryKeyColumn)}, s.{Name(seat.EntitlementForeignKeyColumn)}, s.{Name(seat.HolderNameColumn)},
                   sp.{Name(seatPc.PcForeignKeyColumn)}, p.{Name(pc.DeviceCodeColumn)}, p.{Name(pc.HostNameColumn)},
                   p.{Name(pc.SupersededAtUtcColumn)}
            FROM {Name(options.SchemaName, seat.TableName)} AS s
            LEFT JOIN {Name(options.SchemaName, seatPc.TableName)} AS sp
                ON sp.{Name(seatPc.SeatForeignKeyColumn)} = s.{Name(seat.PrimaryKeyColumn)}
            LEFT JOIN {Name(options.SchemaName, pc.TableName)} AS p
                ON p.{Name(pc.PrimaryKeyColumn)} = sp.{Name(seatPc.PcForeignKeyColumn)}
            ORDER BY s.{Name(seat.PrimaryKeyColumn)}, sp.{Name(seatPc.PrimaryKeyColumn)};
            """;
        var byEntitlement = definitions.ToDictionary(definition => definition.Id);
        var pcs = new Dictionary<long, List<SoftwareEntitlementSeatPc>>();
        var built = new List<(long SeatId, long EntitlementId, string? Holder)>();
        await using var command = CreateCommand(connection, null, sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var seatId = reader.GetInt64(0);
            if (!pcs.ContainsKey(seatId))
            {
                pcs[seatId] = [];
                built.Add((seatId, reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }

            if (reader.IsDBNull(3))
            {
                continue;
            }

            pcs[seatId].Add(new SoftwareEntitlementSeatPc(
                reader.GetInt64(3),
                reader.IsDBNull(4) ? "" : reader.GetString(4),
                reader.IsDBNull(5) ? "" : reader.GetString(5),
                reader.IsDBNull(6)));
        }

        foreach (var item in built)
        {
            if (byEntitlement.TryGetValue(item.EntitlementId, out var definition))
            {
                definition.Seats.Add(new SoftwareEntitlementSeat(item.SeatId, item.Holder, pcs[item.SeatId]));
            }
        }
    }
}
