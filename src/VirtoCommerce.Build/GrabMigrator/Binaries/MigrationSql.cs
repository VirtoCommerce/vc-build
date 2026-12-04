using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace GrabMigrator.Binaries
{
    /// <summary>
    /// Provider-independent pieces of migration script generation.
    /// </summary>
    internal static partial class MigrationSql
    {
        public const string SqlServerProvider = "Microsoft.EntityFrameworkCore.SqlServer";

        /// <summary>
        /// Migrations of a context not yet applied, and the migration to script from.
        /// <para>
        /// The history table is shared by all contexts of a database and may hold migrations this build doesn't
        /// contain (other contexts, or a database ahead of the binaries), so the script starts after the last applied
        /// migration that exists in the context's assembly ("0" when none of its migrations is applied).
        /// </para>
        /// </summary>
        public static (IReadOnlyList<string> Pending, string From) ComputeDelta(IReadOnlyList<string> all, IEnumerable<string> applied)
        {
            var appliedSet = new HashSet<string>(applied, StringComparer.OrdinalIgnoreCase);
            var pending = all.Where(x => !appliedSet.Contains(x)).ToList();
            var from = all.LastOrDefault(appliedSet.Contains) ?? "0";

            return (pending, from);
        }

        /// <summary>
        /// SQL Server compiles a whole batch before running it, and EF puts all commands of a migration into one
        /// batch. A migration that adds a column and then uses it (e.g. AddColumn followed by
        /// migrationBuilder.Sql("UPDATE ... SET [NewColumn] = ...")) fails as a script with "Invalid column name",
        /// although Database.Migrate() applies it fine: at startup EF runs each command separately. Putting each
        /// command in its own batch reproduces that. In an idempotent script every command is a self-contained
        /// IF NOT EXISTS (history) BEGIN ... END; block, and the migration's transaction spans batches.
        /// </summary>
        public static string SplitCommandsIntoBatches(string providerName, string script)
        {
            if (providerName != SqlServerProvider)
            {
                return script;
            }

            return CommandBoundaryRegex().Replace(script, "END;$1GO$1$1IF NOT EXISTS (");
        }

        /// <summary>
        /// Server and database of a connection string, for grouping scripts by target database. Never the
        /// credentials.
        /// </summary>
        public static (string Server, string Database) GetDatabase(string connectionString)
        {
            var builder = new DbConnectionStringBuilder();

            try
            {
                builder.ConnectionString = connectionString;
            }
            catch (ArgumentException)
            {
                return (null, null);
            }

            return (GetValue(builder, "Data Source", "Server", "Host", "Address", "Addr"),
                GetValue(builder, "Initial Catalog", "Database"));
        }

        private static string GetValue(DbConnectionStringBuilder builder, params string[] keys)
        {
            foreach (var key in keys)
            {
                var text = builder.TryGetValue(key, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;

                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }

            return null;
        }

        [GeneratedRegex(@"END;(\r?\n)\r?\nIF NOT EXISTS \((?=\r?\n\s*SELECT \* FROM \[__EFMigrationsHistory\])")]
        private static partial Regex CommandBoundaryRegex();
    }
}
