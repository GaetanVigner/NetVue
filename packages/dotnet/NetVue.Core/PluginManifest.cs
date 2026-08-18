namespace NetVue.Core;

/// <summary>Written to wwwroot/manifest.json at startup; fetched by the Vue shell before it mounts.</summary>
public sealed record PluginManifest(IReadOnlyList<PluginManifestEntry> Plugins);

public sealed record PluginManifestEntry(
    string Name,
    string EntryScript,
    IReadOnlyList<ModuleRoute> Routes,
    // Vite's library-mode build extracts a plugin's Vue SFC <style> blocks
    // (and any imported CSS, e.g. Tailwind's @import) into a separate
    // style.css next to the JS entry — importing the JS module does NOT
    // load it automatically, unlike a normal app build's HTML <link> tag.
    // Null if the plugin's build produced no CSS. See loader.ts, which
    // injects a <link> for this when present.
    string? StyleSheet = null);

/// <summary>
/// Served at /plugin-settings, deliberately NOT folded into
/// <see cref="PluginManifest"/>: manifest.json lists what the Vue shell must
/// *load*, so a plugin with no client bundle at all — a printer driver, a
/// payment terminal, a backend-only ads source — isn't in it. Those plugins
/// still have settings an operator must be able to edit, so the schema needs
/// a channel that doesn't depend on the plugin shipping UI. Different
/// consumer (the management screen, not the plugin loader), different
/// lifetime, different file.
/// </summary>
public sealed record PluginSettingsManifest(IReadOnlyList<PluginSettingsGroup> Plugins);

public sealed record PluginSettingsGroup(string Plugin, IReadOnlyList<PluginSettingsSection> Sections);
