using NetVue.Engine;
using NetVue.Host.Tauri;

namespace NetVueApp.App.Tauri;

/// <summary>
/// The Tauri counterpart of NetVueApp.App's Program.Main: the shell's first
/// call into this library asks this method for the options.
/// </summary>
internal static class TauriApp
{
    [NetVueTauriApp]
    internal static NetVueEngineOptions Configure() => new()
    {
        // ConfigureServices, ConfigureRoutes (endpoints that work on both
        // hosts), ActivationStore, TwoPhaseStartup, ConfigureWindow, …
    };
}
