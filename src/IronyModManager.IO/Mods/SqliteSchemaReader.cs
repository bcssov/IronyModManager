using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using RepoDb;
using RepoDb.DbHelpers;
using RepoDb.Extensions;
using RepoDb.Interfaces;
using RepoDb.Resolvers;
namespace IronyModManager.IO.Mods;

// RepoDb leaves its schema command open. When the garbage collector takes such a command before the connection
// closes, the connection no longer knows it, and the file stays open until the finalizer has run.
// This reader gives the same columns and closes the command and its reader itself.
internal sealed class SqliteSchemaReader(IDbSetting setting) : IDbHelper
{
    private readonly SqLiteDbHelper library = new(setting, new MdsSqLiteDbTypeNameToClientTypeResolver());

    public IResolver<string, Type> DbTypeResolver => library.DbTypeResolver;

    public IEnumerable<DbField> GetFields(IDbConnection connection, string tableName, IDbTransaction transaction = null)
    {
        using var command = connection.CreateCommand();
        // A new command already has the transaction of its connection.
        if (transaction != null) command.Transaction = transaction;
        command.CommandText = "SELECT name, type, \"notnull\", dflt_value, pk FROM pragma_table_info($table)";
        var table = command.CreateParameter();
        table.ParameterName = "$table";
        table.Value = tableName.AsUnquoted(true, setting);
        command.Parameters.Add(table);
        var columns = new List<(string Name, string Type, bool Required, bool Default, bool Key)>();
        using (var rows = command.ExecuteReader())
            while (rows.Read())
                columns.Add((rows.GetString(0), rows.IsDBNull(1) ? "text" : rows.GetString(1), rows.GetBoolean(2), !rows.IsDBNull(3), rows.GetInt64(4) != 0));
        // No key that Irony writes is numbered by SQLite. The library finds none in the tables of the launcher either.
        return columns.Select(c => new DbField(c.Name, c.Key, false, !c.Required, DbTypeResolver.Resolve(c.Type),
            null, null, null, null, c.Default, "MSSQLITE")).ToList();
    }

    // SQLite itself has no asynchronous reading.
    public Task<IEnumerable<DbField>> GetFieldsAsync(IDbConnection connection, string tableName, IDbTransaction transaction = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetFields(connection, tableName, transaction));
    }

    public T GetScopeIdentity<T>(IDbConnection connection, IDbTransaction transaction = null) =>
        library.GetScopeIdentity<T>(connection, transaction);

    public Task<T> GetScopeIdentityAsync<T>(IDbConnection connection, IDbTransaction transaction = null, CancellationToken cancellationToken = default) =>
        library.GetScopeIdentityAsync<T>(connection, transaction, cancellationToken);

    public void DynamicHandler<TEventInstance>(TEventInstance instance, string key) => library.DynamicHandler(instance, key);
}
