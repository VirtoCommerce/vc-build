using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;

namespace GrabMigrator.Binaries
{
    /// <summary>
    /// Calls the platform's own EF Core (loaded in <see cref="PlatformAssemblyLoadContext"/>) by reflection:
    /// its types are not vc-build's types, so they cannot be referenced at compile time.
    /// </summary>
    internal sealed class EfReflection
    {
        private readonly Type _factoryInterface;
        private readonly MethodInfo _getAppliedMigrations;
        private readonly MethodInfo _getMigrations;
        private readonly MethodInfo _setConnectionString;
        private readonly MethodInfo _getMigrator;
        private readonly MethodInfo _generateScript;
        private readonly object _idempotentOptions;

        public EfReflection(PlatformAssemblyLoadContext context)
        {
            var efCore = context.LoadFromAssemblyName(new AssemblyName("Microsoft.EntityFrameworkCore"));
            var efRelational = context.LoadFromAssemblyName(new AssemblyName("Microsoft.EntityFrameworkCore.Relational"));

            DbContextType = GetType(efCore, "Microsoft.EntityFrameworkCore.DbContext");
            _factoryInterface = GetType(efCore, "Microsoft.EntityFrameworkCore.Design.IDesignTimeDbContextFactory`1");

            var databaseFacade = GetType(efCore, "Microsoft.EntityFrameworkCore.Infrastructure.DatabaseFacade");
            var relationalExtensions = GetType(efRelational, "Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions");
            _getAppliedMigrations = relationalExtensions.GetMethod("GetAppliedMigrations", new[] { databaseFacade });
            _getMigrations = relationalExtensions.GetMethod("GetMigrations", new[] { databaseFacade });
            _setConnectionString = relationalExtensions.GetMethod("SetConnectionString", new[] { databaseFacade, typeof(string) });

            var migratorType = GetType(efRelational, "Microsoft.EntityFrameworkCore.Migrations.IMigrator");
            var accessorExtensions = GetType(efCore, "Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions");
            _getMigrator = accessorExtensions.GetMethods()
                .Single(x => x.Name == "GetService" && x.IsGenericMethodDefinition && x.GetParameters().Length == 1)
                .MakeGenericMethod(migratorType);

            // EF Core 5+: GenerateScript(string fromMigration, string toMigration, MigrationsSqlGenerationOptions options)
            var optionsType = efRelational.GetType("Microsoft.EntityFrameworkCore.Migrations.MigrationsSqlGenerationOptions");
            if (optionsType != null)
            {
                _generateScript = migratorType.GetMethod("GenerateScript", new[] { typeof(string), typeof(string), optionsType });
                _idempotentOptions = Enum.Parse(optionsType, "Idempotent");
            }
            else
            {
                // EF Core 3.x: GenerateScript(string fromMigration, string toMigration, bool idempotent)
                _generateScript = migratorType.GetMethod("GenerateScript", new[] { typeof(string), typeof(string), typeof(bool) });
                _idempotentOptions = true;
            }
        }

        public Type DbContextType { get; }

        /// <summary>
        /// The DbContext types a design-time factory type creates (a factory may serve several contexts).
        /// </summary>
        public IEnumerable<Type> GetFactoryContextTypes(Type factoryType)
        {
            if (!factoryType.IsClass || factoryType.IsAbstract || factoryType.ContainsGenericParameters)
            {
                return Enumerable.Empty<Type>();
            }

            return factoryType.GetInterfaces()
                .Where(x => x.IsGenericType && x.GetGenericTypeDefinition() == _factoryInterface)
                .Select(x => x.GetGenericArguments()[0]);
        }

        /// <summary>
        /// Creates the context with its design-time factory (as dotnet-ef does) and points it to the given database.
        /// Some factories ignore their arguments and use a hard-coded connection string, hence SetConnectionString.
        /// </summary>
        public DbContextHandle CreateContext(Type factoryType, Type contextType, string connectionString)
        {
            var factory = Activator.CreateInstance(factoryType, nonPublic: true);
            var createMethod = _factoryInterface.MakeGenericType(contextType).GetMethod("CreateDbContext");
            var context = Invoke(createMethod, factory, new object[] { new[] { connectionString } });

            var database = context.GetType().GetProperty("Database").GetValue(context);
            if (_setConnectionString != null && !string.IsNullOrEmpty(connectionString))
            {
                Invoke(_setConnectionString, null, database, connectionString);
            }

            var providerName = (string)database.GetType().GetProperty("ProviderName").GetValue(database);

            return new DbContextHandle(this, context, database, providerName);
        }

        internal IReadOnlyList<string> GetMigrations(object database) =>
            ((IEnumerable<string>)Invoke(_getMigrations, null, database)).ToList();

        internal IReadOnlyList<string> GetAppliedMigrations(object database) =>
            ((IEnumerable<string>)Invoke(_getAppliedMigrations, null, database)).ToList();

        internal string GenerateIdempotentScript(object context, string fromMigration)
        {
            var migrator = Invoke(_getMigrator, null, context);
            return (string)Invoke(_generateScript, migrator, fromMigration, null, _idempotentOptions);
        }

        private static object Invoke(MethodInfo method, object target, params object[] args)
        {
            try
            {
                return method.Invoke(target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        private static Type GetType(Assembly assembly, string name) =>
            assembly.GetType(name, throwOnError: true);
    }

    /// <summary>
    /// A DbContext of the platform's EF Core, used through <see cref="EfReflection"/>.
    /// </summary>
    internal sealed class DbContextHandle : IDisposable
    {
        private readonly EfReflection _ef;
        private readonly object _context;
        private readonly object _database;

        public DbContextHandle(EfReflection ef, object context, object database, string providerName)
        {
            _ef = ef;
            _context = context;
            _database = database;
            ProviderName = providerName;
        }

        public string ProviderName { get; }

        public IReadOnlyList<string> GetMigrations() => _ef.GetMigrations(_database);

        public IReadOnlyList<string> GetAppliedMigrations() => _ef.GetAppliedMigrations(_database);

        public string GenerateIdempotentScript(string fromMigration) => _ef.GenerateIdempotentScript(_context, fromMigration);

        public void Dispose() => (_context as IDisposable)?.Dispose();
    }
}
