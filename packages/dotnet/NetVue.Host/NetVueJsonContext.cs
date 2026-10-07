using System.Text.Json.Serialization;
using NetVue.Core;

namespace NetVue.Host;

/// <summary>
/// Source-generated metadata for the handful of DTOs NetVue.Host itself
/// serializes: manifest.json, and the /startup-status, /plugin-health,
/// /plugin-settings and /background-services responses. Skips the
/// reflection-based type model System.Text.Json would otherwise build (and
/// cache) the first time each of these shapes is serialized — real, if
/// modest, since discovery serializes manifest.json on every plugin scan and
/// the shell polls /startup-status repeatedly during it.
///
/// Deliberately NOT used for a plugin's own API response
/// (NetVueHost.DispatchToPluginAsync's `Results.Json(result, JsonOptions)`):
/// that payload's type is whatever object a plugin's handler returned,
/// unknowable here at compile time, so it has to go through the reflection
/// fallback regardless — see NetVueHost.JsonOptions, which combines this
/// context with that fallback so both cases share one options instance.
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(PluginManifest))]
[JsonSerializable(typeof(PluginSettingsManifest))]
[JsonSerializable(typeof(PluginHealthReport[]))]
[JsonSerializable(typeof(StartupStatus))]
[JsonSerializable(typeof(BackgroundServiceReport[]))]
[JsonSerializable(typeof(LifecycleReport))]
[JsonSerializable(typeof(ReloadResult))]
internal sealed partial class NetVueJsonContext : JsonSerializerContext;
