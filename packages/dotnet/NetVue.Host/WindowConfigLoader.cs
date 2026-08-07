using Microsoft.Extensions.Configuration;

namespace NetVue.Host;

/// <summary>
/// Binds a WindowSpec from "Window.json" sitting next to the app's own
/// executable. Plain JSON, not ".config": that was the original name — read
/// by .NET's JSON config provider regardless of extension, so it worked at
/// the code level — but Visual Studio hard-associates ".config" with XML and
/// flags JSON content in one as an actual error (invalid root element), not
/// just a missing-syntax-highlighting inconvenience. ".json" avoids that
/// entirely and is what every editor already expects. Missing or malformed
/// file: falls back to WindowSpec's own defaults, silently — a fresh
/// scaffold with no Window.json at all is expected to still run.
/// </summary>
internal static class WindowConfigLoader
{
    private const string FileName = "Window.json";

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
