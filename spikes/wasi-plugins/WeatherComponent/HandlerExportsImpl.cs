using System.Text;
using NetVue.Core;
using WeatherComponent;

namespace PluginWorld.wit.Exports.netvue.plugin.v0_1_0;

/// <summary>
/// The glue between the WIT export (netvue:plugin/handler) and an ordinary
/// IAppModule. Plugin-agnostic: in a real integration NetVue.Core's generator
/// would write this for whichever module the project contains.
/// </summary>
public sealed class HandlerExportsImpl : IHandlerExports
{
    private static readonly IAppModule Module = new WeatherModule();

    public static string Describe() => Encoding.UTF8.GetString(NetVueJson.SerializeToUtf8Bytes(new
    {
        name = Module.Name,
        clientEntryScript = Module.ClientEntryScript,
        routes = Module.GetRoutes(),
        requiredPlugins = Module.RequiredPlugins,
    }));

    public static byte[]? Handle(IHandlerExports.Request req)
    {
        var query = new Dictionary<string, string>(req.query.Count);
        foreach (var (key, value) in req.query)
        {
            query[key] = value;
        }

        try
        {
            var result = Module.HandleApiRequestAsync(new PluginApiRequest
            {
                Method = req.method,
                SubPath = req.subPath,
                Query = query,
                BodyUtf8 = req.body,
            }).GetAwaiter().GetResult();

            return result is null ? null : NetVueJson.SerializeToUtf8Bytes(result);
        }
        catch (Exception e)
        {
            return NetVueJson.SerializeToUtf8Bytes(new { error = e.Message });
        }
    }
}
