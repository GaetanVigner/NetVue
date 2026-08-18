namespace NetVue.Core;

/// <summary>
/// Common shape of a plugin-suppliable implementation: something a host app
/// can have zero, one, or several of, selected at request time by a settings
/// key rather than resolved as a single constructor dependency.
///
/// This is the contract <see cref="ProviderRegistry{TProvider}"/> keys on.
/// Each concern's own interface (a payment provider, an ads source, a printer)
/// derives from it and adds its own operations — the registry stays completely
/// uninterested in what those are.
/// </summary>
public interface IKeyedProvider
{
    /// <summary>Stable identifier the host app's settings pick this provider by, e.g. "card-terminal", "mediaplanner".</summary>
    string Key { get; }

    /// <summary>Label a management/configuration screen can show in a provider dropdown.</summary>
    string DisplayName { get; }
}
