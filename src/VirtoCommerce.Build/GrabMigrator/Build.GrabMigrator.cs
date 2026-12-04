using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GrabMigrator.Binaries;
using Microsoft.Extensions.Configuration;
using Nuke.Common;
using Nuke.Common.IO;
using PlatformTools;
using PlatformTools.Modules;
using VirtoCommerce.Platform.Core.Common;
using GrabMigratorNamespace = GrabMigrator;

namespace VirtoCommerce.Build
{
    internal partial class Build
    {
        [Parameter("Grab-migrator config file (legacy mode: grab from source code / apply)")]
        public static string GrabMigratorConfig { get; set; }

        [Parameter("Output folder for the grabbed migration scripts (default: <platform>/migration-scripts)")]
        public static AbsolutePath GrabMigratorOutput { get; set; }

        [Parameter("Script only the migrations not yet applied: reads the migration history of the target databases (read-only). Default: full idempotent scripts without database access")]
        public static bool GrabMigratorPendingOnly { get; set; }

        [Parameter("With --grab-migrator-pending-only: also write files for contexts with no pending migrations")]
        public static bool GrabMigratorIncludeEmpty { get; set; }

        [Parameter("Database provider: SqlServer, PostgreSql or MySql. Default: DatabaseProvider from the platform configuration (appsettings.json, environment), then SqlServer")]
        public static string GrabMigratorDatabaseProvider { get; set; }

        public Target GrabMigrator => _ => _
            .Executes(() =>
            {
                if (!string.IsNullOrEmpty(GrabMigratorConfig))
                {
                    GrabMigratorNamespace.GrabMigrator.Do(GrabMigratorConfig);
                    return;
                }

                // Grab from the binaries of the deployed platform in the current folder
                var configuration = GetPlatformConfiguration(PlatformRootDirectory, GrabMigratorDatabaseProvider);
                var discoveryPath = DiscoveryPath.EmptyToNull() ?? configuration.GetModulesDiscoveryPath();
                var catalog = LocalModuleCatalog.GetCatalog(Path.GetFullPath(discoveryPath, PlatformRootDirectory), ProbingPath);

                new BinaryMigrationGrabber(PlatformRootDirectory, catalog.Modules, configuration)
                    .Grab(GrabMigratorOutput ?? PlatformRootDirectory / "migration-scripts", GrabMigratorIncludeEmpty, GrabMigratorPendingOnly);
            });

        /// <summary>
        /// The configuration the platform reads at startup: appsettings.json, appsettings.{environment}.json and
        /// environment variables (e.g. DatabaseProvider, ConnectionStrings__VirtoCommerce).
        /// A database provider given on the command line overrides all of them.
        /// </summary>
        private static IConfiguration GetPlatformConfiguration(string platformPath, string databaseProvider)
        {
            var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT").EmptyToNull() ?? "Production";

            var builder = new ConfigurationBuilder()
                .SetBasePath(platformPath)
                .AddJsonFile("appsettings.json", optional: true)
                .AddJsonFile($"appsettings.{environment}.json", optional: true)
                .AddEnvironmentVariables();

            if (!string.IsNullOrEmpty(databaseProvider))
            {
                builder.AddInMemoryCollection([new KeyValuePair<string, string>("DatabaseProvider", GetSupportedDatabaseProvider(databaseProvider))]);
            }

            return builder.Build();
        }

        private static string GetSupportedDatabaseProvider(string databaseProvider)
        {
            string[] supported = ["SqlServer", "PostgreSql", "MySql"];

            return supported.FirstOrDefault(x => x.Equals(databaseProvider, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown database provider '{databaseProvider}'. Supported: {string.Join(", ", supported)}.");
        }
    }
}
