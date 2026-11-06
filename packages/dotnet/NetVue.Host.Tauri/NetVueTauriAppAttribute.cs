namespace NetVue.Host.Tauri;

/// <summary>
/// Marks the one static, parameterless method returning
/// <see cref="NetVue.Engine.NetVueEngineOptions"/> that configures a Tauri
/// app — the counterpart of the <c>NetVueHost.Run(new NetVueHostOptions { … })</c>
/// call in a Photino app's Main:
///
/// <code>
/// internal static class TauriApp
/// {
///     [NetVueTauriApp]
///     internal static NetVueEngineOptions Configure() =&gt; new()
///     {
///         ConfigureServices = services =&gt; …,
///     };
/// }
/// </code>
///
/// NetVue.Core's generator finds it and calls it from the generated
/// <c>netvue_start</c>, before the engine starts. Optional: an app without one
/// runs with default options.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class NetVueTauriAppAttribute : Attribute;
