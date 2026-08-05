namespace NetVue.Core;

/// <summary>Locates the plugins directory for both F5 (dev) and published runs.</summary>
public static class PluginPathResolver
{
    public static string Resolve()
    {
        var fromEnv = Environment.GetEnvironmentVariable("NETVUE_PLUGINS_DIR");
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return fromEnv;
        }

        // Dev (F5 / dotnet run): walk up from bin/Debug/net10.0/... looking for
        // a "plugins" folder sitting at the solution root. Bounded so an
        // unrelated "plugins" folder higher up an unrelated tree can't match.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var depth = 0; dir is not null && depth < 8; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "plugins");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        // Published/deployed: expect a "plugins" folder copied next to the executable.
        return Path.Combine(AppContext.BaseDirectory, "plugins");
    }
}
