using System.Data.Common;
using SwLicenseWatcher.Core;

namespace SwLicenseWatcher.Infrastructure.Relational;

public sealed partial class RelationalDataContext
{
    public async Task<DeviceCaStoredRow?> ReadDeviceCaAsync(CancellationToken cancellationToken)
    {
        var table = options.DeviceCaTable;
        var sql = $"""
            SELECT {Name(table.AlgorithmColumn)}, {Name(table.PublicKeyColumn)}, {Name(table.PrivateKeyColumn)}
            FROM {Name(options.SchemaName, table.TableName)};
            """;
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = CreateCommand(connection, null, sql);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        var row = new DeviceCaStoredRow(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        if (await reader.ReadAsync(cancellationToken))
        {
            throw new InvalidDeviceCaStoreException("The device CA table has more than one row.");
        }

        return row;
    }

    public async Task<bool> TryInsertDeviceCaAsync(DeviceCaKeyMaterial material, CancellationToken cancellationToken)
    {
        var table = options.DeviceCaTable;
        var sql = $"""
            INSERT INTO {Name(options.SchemaName, table.TableName)}
                ({Name(table.SlotColumn)}, {Name(table.AlgorithmColumn)}, {Name(table.PublicKeyColumn)}, {Name(table.PrivateKeyColumn)})
            VALUES (1, @algorithm, @publicKey, @privateKey);
            """;
        try
        {
            await using var connection = CreateConnection();
            await connection.OpenAsync(cancellationToken);
            await ExecuteAsync(
                connection,
                null,
                sql,
                [("@algorithm", material.Algorithm), ("@publicKey", material.PublicKey), ("@privateKey", material.PrivateKey)],
                cancellationToken);
            return true;
        }
        catch (DbException ex) when (dialect.IsUniqueViolation(ex))
        {
            return false;
        }
    }
}
