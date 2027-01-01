using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using RepoDb;
using RepoDb.DbHelpers;
using RepoDb.Resolvers;
using Xunit;

namespace IronyModManager.IO.Tests;

// These tests share the service container and the settings of RepoDb with the whole process.
[CollectionDefinition("Launcher database", DisableParallelization = true)]
public class LauncherDatabaseCollection;

[Collection("Launcher database")]
public class SqliteSchemaReaderTests
{
    // As the launcher creates them. Its older and newer versions differ in the lists below.
    private const string Base = """
        CREATE TABLE `knex_migrations` (`id` integer not null primary key autoincrement, `name` varchar(255), `batch` integer, `migration_time` datetime);
        CREATE TABLE playsets (id char(36) not null, name varchar(255) not null, isActive boolean, loadOrder varchar(255), pdxId int, pdxUserId char(36),
            createdOn datetime not null, updatedOn datetime, syncedOn datetime, lastServerChecksum text, isRemoved boolean not null default false,
            `hasNotApprovedChanges` boolean not null default '0', `syncState` varchar(255), primary key (id), constraint uq_pdxId unique (pdxId));
        """;

    private static readonly string[] Names = ["knex_migrations", "mods", "playsets", "playsets_mods"];

    [Theory]
    [InlineData("text", true, false)]
    [InlineData("integer", true, false)]
    [InlineData("integer", true, true)]
    [InlineData("integer", false, true)]
    public async Task Columns_are_the_same_as_those_of_the_library(string position, bool key, bool descriptions)
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var create = connection.CreateCommand())
        {
            create.CommandText = Base + $"""
                CREATE TABLE `mods` (`id` char(36) not null, `pdxId` varchar(255), `steamId` varchar(255), `gameRegistryId` text, `name` varchar(255), `displayName` varchar(255),
                    {(descriptions ? "\"descriptionDeprecated\"" : "`description`")} text, `thumbnailUrl` text, `thumbnailPath` text, `version` varchar(255), `tags` json default '[]',
                    `requiredVersion` varchar(255), `arch` text, `os` text, `repositoryPath` text, `dirPath` text, `archivePath` text, `status` text not null, `source` text not null,
                    `cause` text null default null, `timeUpdated` integer, `isNew` boolean, `createdDate` datetime, `subscribedDate` datetime, `size` integer, `metadataId` varchar(255),
                    `isMetadataApplied` boolean not null default '0', `metadataStatus` text check (`metadataStatus` in ('not_applied', 'missing')) not null default 'not_applied'
                    {(descriptions ? ", `descriptionPdx` varchar(255), `descriptionSteam` varchar(255), `shortDescriptionPdx` varchar(255)" : "")}, primary key (`id`));
                CREATE TABLE `playsets_mods` (`playsetId` char(36) not null, `modId` char(36) not null, `enabled` boolean default '1', `position` {position},
                    foreign key(`playsetId`) references playsets(id) on delete CASCADE, foreign key(`modId`) references `mods`(`id`) on delete CASCADE{(key ? ", primary key (`playsetId`, `modId`)" : "")});
                """;
            create.ExecuteNonQuery();
        }
        await Compare(connection);
    }

    [Fact]
    public async Task Columns_of_the_empty_database_are_the_same_as_those_of_the_library()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(AppContext.BaseDirectory, "Databases", "empty_paradox_launcher.sqlite"), Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        await Compare(connection);
    }

    private static async Task Compare(SqliteConnection connection)
    {
        new OrmInitialization().OnPostStartup();
        var own = DbHelperMapper.Get<SqliteConnection>();
        Assert.IsNotType<SqLiteDbHelper>(own);
        var library = new SqLiteDbHelper(DbSettingMapper.Get<SqliteConnection>(), new MdsSqLiteDbTypeNameToClientTypeResolver());
        foreach (var name in Names.Append("missing"))
        {
            static string[] Text(IEnumerable<DbField> fields) => fields.Select(f =>
                $"{f.Name}|{f.IsPrimary}|{f.IsIdentity}|{f.IsNullable}|{f.Type}|{f.Size}|{f.Precision}|{f.Scale}|{f.DatabaseType}|{f.HasDefaultValue}|{f.Provider}").ToArray();
            var expected = Text(library.GetFields(connection, name));
            Assert.Equal(name == "missing", expected.Length == 0);
            Assert.Equal(expected, Text(own.GetFields(connection, name)));
            Assert.Equal(expected, Text(await own.GetFieldsAsync(connection, $"[{name}]")));
        }
    }
}
