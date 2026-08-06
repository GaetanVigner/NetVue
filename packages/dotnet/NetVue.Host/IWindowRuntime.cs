namespace NetVue.Host;

/// <summary>
/// Adapter boundary between NetVueHost.Run and whatever native windowing
/// library actually opens the window — today <see cref="PhotinoWindowRuntime"/>
/// wrapping Photino, the only implementation. Internal on purpose: nothing
/// outside this package should depend on there being exactly one
/// implementation, or on Photino specifically. If that library is ever
/// swapped or a second one added (e.g. for a platform Photino doesn't cover
/// well), this is the one seam that needs a new implementation — WindowSpec,
/// Window.config, and NetVueHostOptions stay exactly as they are.
/// </summary>
internal interface IWindowRuntime
{
    /// <summary>Opens the window per <paramref name="spec"/> loading <paramref name="url"/>, and blocks until it's closed.</summary>
    void Run(WindowSpec spec, string url);
}
