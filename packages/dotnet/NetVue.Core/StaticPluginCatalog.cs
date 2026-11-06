using System.ComponentModel;

namespace NetVue.Core;

/// <summary>A plugin compiled into the application rather than discovered on disk.</summary>
/// <param name="FolderName">
/// What the plugin answers to under <c>/api/{FolderName}/…</c> and
/// <c>/plugins/{FolderName}/…</c> — its assembly name, which is also its folder
/// name in the dynamic layout, so a plugin keeps the same URLs in both modes.
/// </param>
/// <param name="Factory">Creates the module. Called once, by discovery.</param>
public sealed record StaticPluginRegistration(string FolderName, Func<IAppModule> Factory);

/// <summary>
/// The plugins an application was built with, for hosts that cannot load
/// assemblies at run time — NativeAOT, and therefore iOS and Android.
///
/// **How it fills.** An application project that sets
/// <c>&lt;NetVueStaticPlugins&gt;true&lt;/NetVueStaticPlugins&gt;</c> gets a
/// module initializer from NetVue.Core's source generator that registers every
/// <see cref="IAppModule"/> implementation found in the assemblies it
/// references. Referencing a plugin project is therefore the whole act of
/// installing it: no list to maintain, the same "drop it in" property the
/// <c>plugins/</c> folder has in the dynamic layout, moved to build time.
///
/// Everything after discovery — activation, dependency ordering,
/// InitializeAsync, the manifest — is shared with dynamic loading; see
/// <see cref="PluginLoader.DiscoverStatic"/>.
/// </summary>
public static class StaticPluginCatalog
{
    private static readonly Lock Gate = new();
    private static readonly List<StaticPluginRegistration> Items = [];

    /// <summary>Called by generated code; a second registration of the same folder name is ignored.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Register(string folderName, Func<IAppModule> factory)
    {
        lock (Gate)
        {
            if (Items.All(i => !string.Equals(i.FolderName, folderName, StringComparison.OrdinalIgnoreCase)))
            {
                Items.Add(new StaticPluginRegistration(folderName, factory));
            }
        }
    }

    /// <summary>Every registered plugin, in registration order.</summary>
    public static IReadOnlyList<StaticPluginRegistration> Registrations
    {
        get
        {
            lock (Gate)
            {
                return [.. Items];
            }
        }
    }
}
