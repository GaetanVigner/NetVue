using Microsoft.Extensions.Configuration;

namespace NetVue.Host;

/// <summary>
/// Binds a WindowSpec from "Window.config" (a plain JSON file — the ".config"
/// extension is a naming convention, not a format signal; .NET's JSON config
/// provider reads whatever path it's given regardless of extension) sitting
/// next to the app's own executable. Missing or malformed file: falls back
/// to WindowSpec's own defaults, silently — a fresh scaffold with no
/// Window.config at all is expected to still run.
/// </summary>
internal static class WindowConfigLoader
{
    private const string FileName = "Window.config";

    public static WindowSpec Load()
    {
        var spec = new WindowSpec();
        var path = Path.Combine(AppContext.BaseDirectory, FileName);

        if (!File.Exists(path))
        {
            return spec;
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(path, optional: true)
                .Build();
            configuration.Bind(spec);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to read '{FileName}': {ex.Message}. Using default window settings.");
        }

        return spec;
    }
}
