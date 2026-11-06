using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace NetVue.Core;

/// <summary>
/// One [PluginApi] method, bound at compile time by NetVue.Core's source
/// generator: the verb and sub-path from its attribute, and a direct call to
/// the method that needs no reflection to make.
/// </summary>
/// <param name="Method">The verb, as written in the attribute ("GET" by default).</param>
/// <param name="SubPath">The sub-path, as written in the attribute.</param>
/// <param name="Invoker">
/// Calls the method on a module instance. Null exactly when
/// <paramref name="InvalidSignatureError"/> is set.
/// </param>
/// <param name="InvalidSignatureError">
/// Why the method cannot be an endpoint, worded exactly as the reflection path
/// words it, so a malformed signature fails the same way whichever path built
/// the table.
/// </param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record PluginApiBinding(
    string Method,
    string SubPath,
    Func<object, PluginApiRequest, Task<object?>>? Invoker,
    string? InvalidSignatureError = null);

/// <summary>
/// Where the source generator puts the [PluginApi] bindings it wrote, so
/// <see cref="PluginApiBuilder"/> can use them instead of discovering the
/// same methods by reflection.
///
/// **Why this exists.** The reflection scan (<c>GetMethods</c>,
/// <c>GetCustomAttribute</c>, <c>CreateDelegate</c>) works under the JIT but
/// not reliably under NativeAOT: the trimmer cannot see which methods a
/// runtime attribute scan will want, and binding a delegate to an arbitrary
/// signature may need code that was never generated. The generator writes the
/// calls out in C# instead, in the plugin's own assembly, so NativeAOT compiles
/// them like any other code. The JIT benefits too: no scan on first request.
///
/// Registered from a module initializer the generator emits, which runs before
/// any type of the plugin assembly is touched, so the bindings are in place by
/// the time the host instantiates the module.
///
/// Weakly keyed for the same reason as <see cref="PluginApiBuilder"/>'s own
/// cache: the key is a type from a plugin's (possibly collectible) load
/// context, and a strong static reference would pin that context forever.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class PluginApiRegistry
{
    private static readonly ConditionalWeakTable<Type, PluginApiBinding[]> Bindings = new();

    /// <summary>Called by generated code. Replaces any earlier registration for the same type.</summary>
    public static void Register(Type moduleType, PluginApiBinding[] bindings) =>
        Bindings.AddOrUpdate(moduleType, bindings);

    internal static bool TryGet(Type moduleType, out PluginApiBinding[] bindings) =>
        Bindings.TryGetValue(moduleType, out bindings!);
}
