using Microsoft.Extensions.DependencyInjection;
using NetVue.Core;
using NetVue.Host;

namespace NetVue.Engine;

/// <summary>Where the engine finds its plugins.</summary>
public enum NetVuePluginSource
{
    /// <summary>
    /// Scan a <c>plugins/</c> folder and load each plugin's assembly at run time
    /// (see <see cref="PluginLoader.Discover"/>). JIT only — what NetVue.Host
    /// has always done.
    /// </summary>
    Folder,

    /// <summary>
    /// Use the plugins compiled into the application (see
    /// <see cref="StaticPluginCatalog"/>). Required under NativeAOT, which cannot
    /// load an assembly from disk; their bundles must already be under
    /// <c>wwwroot/plugins/{name}</c>, which NetVue.Host.Tauri's build targets do.
    /// </summary>
    Static,
}

/// <summary>
/// Everything that varies per application, independent of how requests reach
/// the engine. NetVue.Host's <c>NetVueHostOptions</c> maps onto this; a
/// NetVue.Host.Tauri application fills it directly. Each member means what the
/// <c>NetVueHostOptions</c> member of the same name always meant — see there
/// for the longer reasoning behind each.
/// </summary>
public sealed class NetVueEngineOptions
{
    /// <summary>The folder the app ships from: Window.json, wwwroot/. Defaults to the app's base directory.</summary>
    public string ContentRoot { get; init; } = AppContext.BaseDirectory;

    /// <summary>Where the shell's static files live. Defaults to <c>{ContentRoot}/wwwroot</c>.</summary>
    public string? WebRoot { get; init; }

    public NetVuePluginSource PluginSource { get; init; } = NetVuePluginSource.Folder;

    /// <summary>For <see cref="NetVuePluginSource.Folder"/>. Defaults to <see cref="PluginPathResolver.Resolve"/>.</summary>
    public string? PluginsRoot { get; init; }

    /// <summary>For <see cref="NetVuePluginSource.Static"/>. Defaults to <see cref="StaticPluginCatalog.Registrations"/>.</summary>
    public IReadOnlyList<StaticPluginRegistration>? StaticPlugins { get; init; }

    /// <summary>
    /// Also write manifest.json into the web root, as NetVue.Host always did.
    /// The engine serves it from memory either way; the file matters to a
    /// static-file server that answers before the engine does (Kestrel's), and
    /// is wrong for an app installed somewhere read-only — so off by default,
    /// and NetVue.Host turns it on.
    /// </summary>
    public bool WriteManifestFile { get; init; }

    public Action<IServiceCollection>? ConfigureServices { get; init; }

    /// <summary>
    /// The app's own endpoints, for any transport. Routes declared here are
    /// matched before the built-in ones and the plugin API.
    /// </summary>
    public Action<INetVueRouteBuilder, IServiceProvider>? ConfigureRoutes { get; init; }

    public IPluginActivationStore? ActivationStore { get; init; }

    public IReadOnlyList<IBackgroundService> BackgroundServices { get; init; } = [];

    public bool TwoPhaseStartup { get; init; }

    public Action<IServiceCollection>? ConfigureServicesOnLaunch { get; init; }

    public Func<IServiceProvider, IReadOnlyList<IBackgroundService>>? BackgroundServicesOnLaunch { get; init; }

    public Action<WindowSpec>? ConfigureWindow { get; init; }

    /// <summary>
    /// COOP/COEP on every response. The engine only reports it; each transport
    /// adds the headers (see NetVueHostOptions.CrossOriginIsolated for why).
    /// </summary>
    public bool CrossOriginIsolated { get; init; }

    internal string ResolveWebRoot() => WebRoot ?? Path.Combine(ContentRoot, "wwwroot");
}
