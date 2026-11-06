using System.Runtime.CompilerServices;
using NetVue.Host;

// These types moved to NetVue.Engine, keeping their namespace, so the engine
// can be shared with NetVue.Host.Tauri. The forwards keep an app compiled
// against an older NetVue.Host binary-compatible; source never noticed, since
// the namespace did not change.
[assembly: TypeForwardedTo(typeof(WindowSpec))]
[assembly: TypeForwardedTo(typeof(IPluginActivationStore))]
[assembly: TypeForwardedTo(typeof(SwappableServiceProvider))]
