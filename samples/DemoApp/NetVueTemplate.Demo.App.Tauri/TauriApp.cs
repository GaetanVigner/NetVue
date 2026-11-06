using NetVue.Engine;
using NetVue.Host.Tauri;

namespace NetVueTemplate.Demo.App.Tauri;

/// <summary>
/// This app's whole .NET entry point under Tauri — the counterpart of
/// NetVueTemplate.Demo.App's Program.Main. A library has no Main: the shell's
/// first call (netvue_start, generated into this assembly) asks this method
/// for the options, then starts the engine.
/// </summary>
internal static class TauriApp
{
    [NetVueTauriApp]
    internal static NetVueEngineOptions Configure() => new()
    {
        // Same knobs as NetVueHostOptions (ConfigureServices, ConfigureRoutes,
        // ActivationStore, TwoPhaseStartup, ConfigureWindow, …) — the demo,
        // like its Photino twin, needs none of them.
    };
}
