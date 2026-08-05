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
