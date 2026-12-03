using GrabMigrator.Binaries;
using VirtoCommerce.Build.Tests.Modularity;

namespace VirtoCommerce.Build.Tests.GrabMigrator;

public class BinaryMigrationGrabberTests : ModularityTestsBase
{
    [Fact]
    public void SortByDependencies_PutsDependenciesFirst()
    {
        // Arrange: C depends on B, B depends on A; ids are deliberately not in dependency order
        WriteManifest("C.Module", "1.0.0", dependencies: ["B.Module:1.0.0"]);
        WriteManifest("B.Module", "1.0.0", dependencies: ["A.Module:1.0.0"]);
        WriteManifest("A.Module", "1.0.0");
        WriteManifest("0.Independent", "1.0.0");

        // Act
        var sorted = BinaryMigrationGrabber.SortByDependencies(GetLocalModuleCatalog().Modules.ToList()).Select(x => x.Id).ToList();

        // Assert
        Assert.True(sorted.IndexOf("A.Module") < sorted.IndexOf("B.Module"));
        Assert.True(sorted.IndexOf("B.Module") < sorted.IndexOf("C.Module"));
        Assert.Equal(4, sorted.Count);
    }

    [Fact]
    public void SortByDependencies_MissingDependency_IsIgnored()
    {
        // Arrange
        WriteManifest("B.Module", "1.0.0", dependencies: ["NotInstalled:1.0.0"]);

        // Act
        var sorted = BinaryMigrationGrabber.SortByDependencies(GetLocalModuleCatalog().Modules.ToList());

        // Assert
        Assert.Equal("B.Module", Assert.Single(sorted).Id);
    }
}

public class MigrationSqlTests
{
    [Fact]
    public void ComputeDelta_NothingApplied_AllPendingFromZero()
    {
        var (pending, from) = MigrationSql.ComputeDelta(["1_A", "2_B"], []);

        Assert.Equal(["1_A", "2_B"], pending);
        Assert.Equal("0", from);
    }

    [Fact]
    public void ComputeDelta_PartiallyApplied_StartsAfterLastApplied()
    {
        var (pending, from) = MigrationSql.ComputeDelta(["1_A", "2_B", "3_C"], ["1_A", "2_B"]);

        Assert.Equal(["3_C"], pending);
        Assert.Equal("2_B", from);
    }

    [Fact]
    public void ComputeDelta_HistoryHasUnknownMigrations_IgnoresThem()
    {
        // The history table is shared by all contexts, and the database may be ahead of the binaries
        var (pending, from) = MigrationSql.ComputeDelta(["1_A", "2_B"], ["0_OtherContext", "1_A", "2_B", "9_FromNewerBinaries"]);

        Assert.Empty(pending);
        Assert.Equal("2_B", from);
    }

    [Fact]
    public void SplitCommandsIntoBatches_SqlServer_PutsEachCommandInItsOwnBatch()
    {
        var script = string.Join("\n",
            "BEGIN TRANSACTION;",
            "IF NOT EXISTS (",
            "    SELECT * FROM [__EFMigrationsHistory]",
            "    WHERE [MigrationId] = N'1_A'",
            ")",
            "BEGIN",
            "    ALTER TABLE [T] ADD [C] int NULL;",
            "END;",
            "",
            "IF NOT EXISTS (",
            "    SELECT * FROM [__EFMigrationsHistory]",
            "    WHERE [MigrationId] = N'1_A'",
            ")",
            "BEGIN",
            "    UPDATE [T] SET [C] = 1;",
            "END;",
            "",
            "COMMIT;",
            "GO");

        var result = MigrationSql.SplitCommandsIntoBatches(MigrationSql.SqlServerProvider, script);

        Assert.Contains("    ALTER TABLE [T] ADD [C] int NULL;\nEND;\nGO\n\nIF NOT EXISTS (", result);
        Assert.Equal(2, result.Split('\n').Count(x => x == "GO"));
    }

    [Fact]
    public void SplitCommandsIntoBatches_OtherProvider_LeavesScriptAsIs()
    {
        const string script = "END;\n\nIF NOT EXISTS (\n    SELECT * FROM [__EFMigrationsHistory]";

        Assert.Equal(script, MigrationSql.SplitCommandsIntoBatches("Npgsql.EntityFrameworkCore.PostgreSQL", script));
    }

    [Theory]
    [InlineData("Data Source=srv,1433;Initial Catalog=VC;User ID=sa;Password=secret", "srv,1433", "VC")]
    [InlineData("Server=srv;Database=VC;Uid=root;Pwd=secret", "srv", "VC")]
    [InlineData("Host=pg;Port=5432;Database=vc;Username=x;Password=secret", "pg", "vc")]
    public void GetDatabase_ReturnsServerAndDatabaseOnly(string connectionString, string server, string database)
    {
        Assert.Equal((server, database), MigrationSql.GetDatabase(connectionString));
    }

    [Fact]
    public void GetDatabase_Invalid_ReturnsNulls()
    {
        Assert.Equal((null, null), MigrationSql.GetDatabase("not a connection string"));
    }
}
