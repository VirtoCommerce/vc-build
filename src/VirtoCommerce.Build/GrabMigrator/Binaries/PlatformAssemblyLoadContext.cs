using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

namespace GrabMigrator.Binaries
{
    /// <summary>
    /// Loads the binaries of a deployed platform and its modules in isolation from vc-build's own dependencies.
    /// <para>
    /// Resolution order mirrors a real platform start: the platform's own assets (by its .deps.json) win, as host
    /// assemblies do; then the ASP.NET Core shared framework the platform runs on; then each module's assets
    /// (by the module's .deps.json), in module dependency order. Anything else (System.*) comes from the runtime.
    /// </para>
    /// </summary>
    internal sealed class PlatformAssemblyLoadContext : AssemblyLoadContext
    {
        private const string AspNetCoreFramework = "Microsoft.AspNetCore.App";

        private readonly AssemblyDependencyResolver _platformResolver;
        private readonly string _sharedFrameworkDirectory;
        private readonly List<AssemblyDependencyResolver> _moduleResolvers = new();
        private readonly List<string> _moduleDirectories = new();

        public PlatformAssemblyLoadContext(string platformMainAssemblyPath)
            : base("vc-build-platform", isCollectible: false)
        {
            _platformResolver = new AssemblyDependencyResolver(platformMainAssemblyPath);
            _sharedFrameworkDirectory = FindSharedFrameworkDirectory();
        }

        public string SharedFrameworkDirectory => _sharedFrameworkDirectory;

        /// <summary>
        /// Adds a module: its main assembly (with .deps.json) and its binaries folder.
        /// </summary>
        public void AddModule(string moduleMainAssemblyPath, string moduleDirectory)
        {
            if (moduleMainAssemblyPath != null && File.Exists(Path.ChangeExtension(moduleMainAssemblyPath, ".deps.json")))
            {
                _moduleResolvers.Add(new AssemblyDependencyResolver(moduleMainAssemblyPath));
            }

            _moduleDirectories.Add(moduleDirectory);
        }

        protected override Assembly Load(AssemblyName assemblyName)
        {
            var path = _platformResolver.ResolveAssemblyToPath(assemblyName);

            if (path == null && _sharedFrameworkDirectory != null)
            {
                var candidate = Path.Combine(_sharedFrameworkDirectory, assemblyName.Name + ".dll");
                path = File.Exists(candidate) ? candidate : null;
            }

            path ??= _moduleResolvers.Select(x => x.ResolveAssemblyToPath(assemblyName)).FirstOrDefault(x => x != null);

            path ??= _moduleDirectories
                .Select(x => Path.Combine(x, assemblyName.Name + ".dll"))
                .FirstOrDefault(File.Exists);

            // null: fall back to the runtime (System.* and the rest of Microsoft.NETCore.App)
            return path != null ? LoadFromAssemblyPath(path) : null;
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _platformResolver.ResolveUnmanagedDllToPath(unmanagedDllName)
                ?? _moduleResolvers.Select(x => x.ResolveUnmanagedDllToPath(unmanagedDllName)).FirstOrDefault(x => x != null);

            return path != null ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;
        }

        /// <summary>
        /// The platform runs on the ASP.NET Core shared framework, which is not part of vc-build's own runtime.
        /// Take the highest installed version with the same major version as the running runtime (what the
        /// platform's roll-forward would pick on this runtime), else the highest installed.
        /// </summary>
        private static string FindSharedFrameworkDirectory()
        {
            // <dotnet root>/shared/Microsoft.NETCore.App/<version>/System.Private.CoreLib.dll
            var coreDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            var sharedRoot = coreDirectory != null ? Path.GetDirectoryName(Path.GetDirectoryName(coreDirectory)) : null;
            var frameworkRoot = sharedRoot != null ? Path.Combine(sharedRoot, AspNetCoreFramework) : null;

            if (frameworkRoot == null || !Directory.Exists(frameworkRoot))
            {
                return null;
            }

            var versions = Directory.GetDirectories(frameworkRoot)
                .Select(x => (Path: x, Version: Version.TryParse(Path.GetFileName(x).Split('-')[0], out var v) ? v : null))
                .Where(x => x.Version != null)
                .OrderByDescending(x => x.Version)
                .ToList();

            var runtimeMajor = Environment.Version.Major;

            return versions.FirstOrDefault(x => x.Version.Major == runtimeMajor).Path
                ?? versions.FirstOrDefault().Path;
        }
    }
}
