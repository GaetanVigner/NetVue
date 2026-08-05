using System.Reflection;
using System.Runtime.Loader;

namespace NetVue.Core;

/// <summary>
/// Isolates each plugin in its own collectible load context so plugins can carry
/// their own (possibly conflicting) dependency versions, while the shared
/// contracts assembly (this one) is always resolved from the Default context.
/// That's what makes a plugin's <see cref="IAppModule"/> instance
/// type-compatible with the host's <see cref="IAppModule"/> — see
/// https://learn.microsoft.com/dotnet/core/tutorials/creating-app-with-plugins
/// for the pattern this follows.
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private static readonly string SharedAssemblyName = typeof(IAppModule).Assembly.GetName().Name!;

    private readonly AssemblyDependencyResolver _resolver;

    public PluginLoadContext(string pluginAssemblyPath)
        : base(name: Path.GetFileNameWithoutExtension(pluginAssemblyPath), isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(pluginAssemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name == SharedAssemblyName)
        {
            // Fall back to the Default context, where the host already loaded this.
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
