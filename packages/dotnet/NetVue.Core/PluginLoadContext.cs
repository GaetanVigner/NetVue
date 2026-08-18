using System.Reflection;
using System.Runtime.Loader;

namespace NetVue.Core;

/// <summary>
/// Isolates each plugin in its own collectible load context so plugins can carry
/// their own (possibly conflicting) dependency versions, while any assembly the
/// HOST has already loaded into the Default context — NetVue.Core itself, but
/// also, critically, any app-specific "shared contracts" assembly like a
/// Domain project a plugin references the same way it references NetVue.Core —
/// is reused rather than duplicated. That reuse is not just an optimization:
/// a type loaded twice (once by the host's Default context, once by this
/// plugin's own isolated context) is NOT the same type to the CLR even if the
/// assembly is byte-identical, so any static state that type owns (a registry
/// singleton, for instance) would silently split into two disconnected
/// copies — a plugin registering into "its" copy would never be seen by the
/// host reading from "its" copy. Checking the Default context's already-loaded
/// assemblies by name (rather than hard-coding a single expected shared
/// assembly) is what makes this work for whatever shared assembly an app
/// built on this host happens to have, without NetVue.Core needing to know
/// its name. See
/// https://learn.microsoft.com/dotnet/core/tutorials/creating-app-with-plugins
/// for the base pattern this generalizes.
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginAssemblyPath)
        : base(name: Path.GetFileNameWithoutExtension(pluginAssemblyPath), isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var alreadyLoadedInDefault = Default.Assemblies.Any(a => a.GetName().Name == assemblyName.Name);
        if (alreadyLoadedInDefault)
        {
            // Returning null defers resolution to the runtime's normal
            // fallback chain, which finds the Default context's copy — the
            // host (or a project it references, like a Domain assembly) has
            // already loaded this, so reuse that instance instead of loading
            // a second, type-incompatible copy from this plugin's own bin/.
            return null;
        }

        var assemblyPath = _resolver.ResolveAssemblyToPath(assemblyName);
        return assemblyPath is not null ? LoadFromAssemblyPath(assemblyPath) : null;
    }

    protected override nint LoadUnmanagedDll(string unmanagedDllName)
    {
        var libraryPath = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        return libraryPath is not null ? LoadUnmanagedDllFromPath(libraryPath) : nint.Zero;
    }
}
