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

    public static WindowSpec Load() => Load(AppContext.BaseDirectory);

    /// <summary>Reads Window.json from <paramref name="contentRoot"/> — the folder the app ships from.</summary>
    public static WindowSpec Load(string contentRoot)
    {
        var path = Path.Combine(contentRoot, FileName);

        if (!File.Exists(path))
        {
            return new WindowSpec();
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddJsonFile(path, optional: true)
                .Build();
            return Bind(configuration);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Failed to read '{FileName}': {ex.Message}. Using default window settings.");
            return new WindowSpec();
        }
    }

    // Extracted so NetVue.Host.Tests and NetVue.Benchmarks can bind an
    // in-memory IConfiguration directly, without a real Window.json on disk.
    // Also the one call site that matters for the Configuration Binding
    // Source Generator (see NetVue.Engine.csproj's EnableConfigurationBindingGenerator
    // and NetVue.Benchmarks/README.md's WindowConfigLoaderBenchmarks section):
    // the compiler intercepts THIS `configuration.Bind(spec)` call with
    // generated, reflection-free code for WindowSpec specifically, because
    // this is where it's written in NetVue.Engine's own compilation — an
    // identical-looking call written in a different project (e.g. a
    // benchmark measuring the "before" reflection path on purpose) is a
    // different call site and is not affected by it.
    internal static WindowSpec Bind(IConfiguration configuration)
    {
        var spec = new WindowSpec();
        configuration.Bind(spec);
        return spec;
    }
}
