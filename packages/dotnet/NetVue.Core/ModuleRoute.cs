namespace NetVue.Core;

/// <summary>A route contributed by a plugin, serialized into manifest.json for the Vue shell.</summary>
public sealed record ModuleRoute(string Path, string ComponentName, string? Name = null);
