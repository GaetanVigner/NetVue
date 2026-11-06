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
/// Now also every response NetVueEngine writes for itself — under NativeAOT
/// there is no reflection fallback for these, so each one must be listed.
///
/// Deliberately NOT used for a plugin's own API response
/// (the /api/{plugin}/… route): that payload's type is whatever object a
/// plugin's handler returned, unknowable here at compile time — see
/// NetVue.Engine.EngineJson for how it is written instead (System.Text.Json
/// reflection under the JIT, NetVue.Core.NetVueJson under NativeAOT).
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(PluginManifest))]
[JsonSerializable(typeof(PluginSettingsManifest))]
[JsonSerializable(typeof(PluginHealthReport[]))]
[JsonSerializable(typeof(StartupStatus))]
[JsonSerializable(typeof(BackgroundServiceReport[]))]
[JsonSerializable(typeof(PluginActivationReport[]))]
[JsonSerializable(typeof(PluginActivationImpact))]
[JsonSerializable(typeof(PluginActivationChange))]
[JsonSerializable(typeof(NetVue.Engine.ActivationChangeResult))]
[JsonSerializable(typeof(NetVue.Engine.ProblemDetails))]
[JsonSerializable(typeof(WindowSpec))]
internal sealed partial class NetVueJsonContext : JsonSerializerContext;
