namespace NetVue.Core;

/// <summary>Whether a plugin is in a state to be used.</summary>
public enum PluginHealthState
{
    /// <summary>The plugin has not been asked, or does not answer. Treated as usable — see <see cref="PluginHealth.Unknown"/>.</summary>
    Unknown = 0,

    /// <summary>Everything it needs is present and reachable.</summary>
    Healthy = 1,

    /// <summary>Usable, but something is wrong that an operator should see (a printer low on paper, a stale cache).</summary>
    Degraded = 2,

    /// <summary>Cannot do its job right now. The host must not offer it.</summary>
    Unavailable = 3,

    /// <summary>
    /// Switched on, but missing something an operator has to supply — an
    /// address, a token, a printer name.
    ///
    /// Distinct from <see cref="Unavailable"/> because the action differs:
    /// finish the settings, versus go and look at the hardware. One shared
    /// "unhealthy" verdict for both is what sends an operator hunting in the
    /// wrong place, so the distinction belongs in the contract rather than in
    /// each plugin's choice of words.
    /// </summary>
    NotConfigured = 4,
}

/// <summary>
/// A plugin's own answer to "can you actually run?".
///
/// This exists because "installed" and "will work" are different things, and
/// only the plugin knows the difference: for a printer it means a printer is
/// present, for a card terminal it means the terminal answers a ping, for a
/// remote loyalty system it means the API responds. The host cannot ask any of
/// those questions itself, which is why it has to be part of the plugin
/// contract rather than an endpoint each plugin invents — see
/// <see cref="IAppModule.CheckHealthAsync"/>.
///
/// The host uses it to decide whether to OFFER a plugin: greying out an
/// activation it knows will fail, rather than letting an operator switch on a
/// terminal that is unplugged and discover it at the first sale.
/// </summary>
/// <param name="State">How usable the plugin is.</param>
/// <param name="Reason">
/// One short sentence for an operator, in the host app's language. Shown next
/// to the plugin in the management screen, so "Plus de papier" is useful where
/// "unhealthy" is not.
/// </param>
/// <param name="Details">
/// Optional extra facts for diagnostics — a resolved path, a probed address, a
/// version. Never required to be present.
/// </param>
public sealed record PluginHealth(
    PluginHealthState State,
    string Reason = "",
    IReadOnlyDictionary<string, string>? Details = null)
{
    public static PluginHealth Healthy(string reason = "") => new(PluginHealthState.Healthy, reason);

    public static PluginHealth Degraded(string reason) => new(PluginHealthState.Degraded, reason);

    public static PluginHealth Unavailable(string reason) => new(PluginHealthState.Unavailable, reason);

    /// <summary>Switched on but incomplete — an operator has a field to fill in.</summary>
    public static PluginHealth NotConfigured(string reason) => new(PluginHealthState.NotConfigured, reason);

    /// <summary>
    /// The default for a plugin that does not implement a check, and the right
    /// answer when a check itself fails.
    ///
    /// Deliberately NOT the same as Unavailable: refusing to offer a plugin
    /// because we could not ask it anything would disable every plugin written
    /// before this contract existed, and would turn a failed probe into a
    /// worse outage than the one it was meant to prevent.
    /// </summary>
    public static PluginHealth Unknown(string reason = "") => new(PluginHealthState.Unknown, reason);

    /// <summary>
    /// True when the host may offer this plugin.
    ///
    /// Unavailable and NotConfigured are both a no — an unconfigured plugin
    /// cannot work either — but they are reported apart so the operator knows
    /// which of the two problems they have.
    /// </summary>
    public bool IsUsable =>
        State is not (PluginHealthState.Unavailable or PluginHealthState.NotConfigured);
}

/// <summary>
/// One plugin's health as served by the host at <c>GET /plugin-health</c>.
///
/// A flat shape on purpose: the shell shows it next to a plugin's settings and
/// uses <see cref="Usable"/> to grey out an activation it knows would fail.
/// </summary>
public sealed record PluginHealthReport(string Plugin, string State, string Reason, bool Usable);
