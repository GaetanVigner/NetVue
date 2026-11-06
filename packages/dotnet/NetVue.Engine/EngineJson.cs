using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using NetVue.Core;
using NetVue.Host;

namespace NetVue.Engine;

/// <summary>
/// How the engine turns any value into a JSON body, in three tiers:
///
/// 1. A type the engine itself serializes (manifest, reports, statuses) goes
///    through the source-generated <see cref="NetVueJsonContext"/> — fast, and
///    the only option NativeAOT leaves for these.
/// 2. Anything else under the JIT — a plugin handler's anonymous object, say —
///    goes through System.Text.Json's reflection serializer with the same
///    camelCase options NetVue.Host always used, so a JIT host's output is
///    byte-for-byte what it was.
/// 3. Anything else under NativeAOT goes through <see cref="NetVueJson"/>,
///    which writes the same JSON without the generic instantiations STJ's
///    reflection path needs and NativeAOT cannot supply.
/// </summary>
public static class EngineJson
{
    private static readonly JsonSerializerOptions ReflectionOptions = CreateReflectionOptions();

    public static byte[] Serialize(object? value)
    {
        if (value is null)
        {
            return "null"u8.ToArray();
        }

        var known = NetVueJsonContext.Default.GetTypeInfo(value.GetType());
        if (known is not null)
        {
            return JsonSerializer.SerializeToUtf8Bytes(value, known);
        }

        return RuntimeFeature.IsDynamicCodeSupported
            ? SerializeWithReflection(value)
            : NetVueJson.SerializeToUtf8Bytes(value);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "JIT path only; NativeAOT takes NetVueJson.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "JIT path only; NativeAOT takes NetVueJson.")]
    private static byte[] SerializeWithReflection(object value) =>
        JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), ReflectionOptions);

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "JIT path only; NativeAOT takes NetVueJson.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "JIT path only; NativeAOT takes NetVueJson.")]
    private static JsonSerializerOptions CreateReflectionOptions() => new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = RuntimeFeature.IsDynamicCodeSupported
            ? JsonTypeInfoResolver.Combine(NetVueJsonContext.Default, new DefaultJsonTypeInfoResolver())
            : NetVueJsonContext.Default,
    };

    /// <summary>Reads a body into one of the engine's own request types.</summary>
    internal static T? Deserialize<T>(ReadOnlyMemory<byte> body, JsonTypeInfo<T> typeInfo)
    {
        if (body.IsEmpty)
        {
            return default;
        }

        try
        {
            return JsonSerializer.Deserialize(body.Span, typeInfo);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
