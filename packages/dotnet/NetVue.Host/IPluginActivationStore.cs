namespace NetVue.Host;

/// <summary>
/// The host's window onto whatever settings store the application already
/// owns, for plugin activation only.
///
/// Two methods, deliberately: activation has to be READ on every manifest
/// emission and WRITTEN when an operator flips a switch, and nothing else
/// about the app's settings is the framework's business. Anything wider would
/// be NetVue growing a settings service it has always refused to impose.
/// </summary>
public interface IPluginActivationStore
{
    /// <summary>
    /// Every setting the host may consult. Only the
    /// <c>PLUGIN_&lt;NAME&gt;_ENABLED</c> keys are read; returning the whole
    /// bag is simply cheaper than filtering on the app's side.
    /// </summary>
    IReadOnlyDictionary<string, string> Read();

    /// <summary>
    /// Records ONE operator decision.
    ///
    /// One key, never a cascade: the host derives which dependents follow, and
    /// writing their keys too would erase the operator's own choices about them
    /// — see NetVue.Core's PluginActivation.
    /// </summary>
    void Write(string key, string value);
}
