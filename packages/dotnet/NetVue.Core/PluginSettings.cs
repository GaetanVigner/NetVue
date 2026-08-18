namespace NetVue.Core;

/// <summary>
/// A settings tab/section a plugin contributes to the host app's management
/// screen. Shipped in manifest.json alongside the plugin's routes, so the
/// shell can render it without knowing the plugin exists at build time.
///
/// Why this is a framework concern and not each app's: a plugin that supplies
/// a swappable implementation (a card terminal, a loyalty system, an ads
/// source) almost always needs its own configuration — a port, an API key, a
/// polling interval. Without this, that configuration has to live in the host
/// app's own management UI, which means the host ships editors for hardware
/// it has no code for, and installing a plugin with different settings means
/// editing the host. That's the coupling the plugin system exists to remove.
///
/// Only the *description* travels here. The *values* stay wherever the host
/// app already keeps its settings — a flat string key/value store doesn't
/// care whose keys they are, so nothing about persistence has to change.
/// </summary>
/// <param name="Key">Stable identifier, also the tab's value in the UI. Prefix with the plugin name to avoid collisions.</param>
/// <param name="Label">Tab label shown to the operator.</param>
/// <param name="Fields">Editors to render, in order.</param>
/// <param name="Category">
/// Top-level tab this section belongs under — "Paiement", "Fidélité",
/// "Impression". Null leaves the section at the top level, which is what every
/// section did before this existed.
///
/// It belongs to the plugin, not to the host: once several plugins cover one
/// concern (three card terminals, two loyalty providers), a flat list of tabs
/// named after plugins is unusable, and the host cannot group them because it
/// does not know what any of them are for. Grouping is a fact about the
/// plugin, so the plugin states it.
/// </param>
/// <param name="Group">
/// Optional second level inside <paramref name="Category"/>, for the case
/// where one category holds several implementations — "Nepting" and "Yavin"
/// under "Paiement". Null renders the section directly in its category.
/// </param>
public sealed record PluginSettingsSection(
    string Key,
    string Label,
    IReadOnlyList<PluginSettingField> Fields,
    string? Category = null,
    string? Group = null);

/// <summary>
/// One editable setting. <paramref name="Key"/> is the key in the host app's
/// settings store — a plugin reads the same key back through whatever
/// settings service the host exposes, so this is the contract between the two
/// halves of the plugin.
/// </summary>
/// <param name="Key">Settings-store key, e.g. "ADS_MEDIAPLANNER_URL".</param>
/// <param name="Label">Field label shown to the operator.</param>
/// <param name="Type">Editor to render: "text", "password", "number", "toggle", "select", or "color".</param>
/// <param name="Default">Value to seed the store with when the key is absent.</param>
/// <param name="Options">Choices for <c>Type = "select"</c>; ignored otherwise.</param>
/// <param name="Help">Optional one-line hint rendered under the field.</param>
public sealed record PluginSettingField(
    string Key,
    string Label,
    string Type = "text",
    string Default = "",
    IReadOnlyList<PluginSettingOption>? Options = null,
    string? Help = null);

public sealed record PluginSettingOption(string Value, string Label);
