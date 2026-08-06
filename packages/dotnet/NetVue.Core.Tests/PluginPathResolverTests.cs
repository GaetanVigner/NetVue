using NetVue.Core;
using Xunit;

namespace NetVue.Core.Tests;

// Mutates a process-wide environment variable — xUnit runs different test
// classes in parallel by default but tests within one class sequentially,
// and every touch here is wrapped in try/finally to restore the prior
// value, so this stays safe alongside the rest of the suite.
public class PluginPathResolverTests
{
    private const string EnvVarName = "NETVUE_PLUGINS_DIR";

    [Fact]
    public void Resolve_UsesEnvironmentVariable_WhenSet()
    {
        var original = Environment.GetEnvironmentVariable(EnvVarName);
        try
        {
            var expected = Path.Combine(Path.GetTempPath(), "netvue-plugins-env-test");
            Environment.SetEnvironmentVariable(EnvVarName, expected);

            Assert.Equal(expected, PluginPathResolver.Resolve());
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvVarName, original);
        }
    }

    [Fact]
    public void Resolve_IgnoresWhitespaceOnlyEnvironmentVariable()
    {
        var original = Environment.GetEnvironmentVariable(EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(EnvVarName, "   ");

            var result = PluginPathResolver.Resolve();

            Assert.NotEqual("   ", result);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvVarName, original);
        }
    }

    [Fact]
    public void Resolve_FallsBackToPluginsUnderBaseDirectory_WhenEnvironmentVariableUnset()
    {
        var original = Environment.GetEnvironmentVariable(EnvVarName);
        try
        {
            Environment.SetEnvironmentVariable(EnvVarName, null);

            var result = PluginPathResolver.Resolve();

            // No "plugins" folder exists anywhere up the tree from the test
            // runner's output directory in a fresh checkout, so this should
            // land on the final fallback: <BaseDirectory>/plugins.
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "plugins"), result);
        }
        finally
        {
            Environment.SetEnvironmentVariable(EnvVarName, original);
        }
    }
}
