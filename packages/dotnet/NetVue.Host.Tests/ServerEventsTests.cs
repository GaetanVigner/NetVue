using System.Net.Http.Json;
using System.Text.Json;
using NetVue.Core;

namespace NetVue.Host.Tests;

/// <summary>
/// The server-to-client channel, over a real connection: what the shell
/// receives when the bus publishes, and what the application can keep away
/// from it.
/// </summary>
[Collection(HostCollection.Name)]
public class ServerEventsTests
{
    private sealed record Envelope(string Name, JsonElement Payload, DateTimeOffset OccurredAt);

    [Fact]
    public async Task AnEventPublishedOnTheBus_ReachesAConnectedClient_AsAnSseFrame()
    {
        var dirs = Temp();
        await using var app = await NetVueHost.StartHeadlessAsync(new NetVueHostOptions { Args = [], PluginsRoot = dirs.plugins, WebRoot = dirs.web });
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };
        using var stream = await http.GetStreamAsync("/events");
        using var reader = new StreamReader(stream);
        Assert.Equal(": connected", await ReadLineAsync(reader));
        Assert.Equal("", await ReadLineAsync(reader));

        await AppEventBus.Instance.PublishAsync("Devices.BarcodeRead", new { code = "3017620422003" });

        Assert.Equal("event: Devices.BarcodeRead", await ReadLineAsync(reader));
        var data = await ReadLineAsync(reader);
        Assert.StartsWith("data: ", data);
        var envelope = JsonSerializer.Deserialize<Envelope>(data["data: ".Length..], new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("Devices.BarcodeRead", envelope!.Name);
        Assert.Equal("3017620422003", envelope.Payload.GetProperty("code").GetString());
    }

    [Fact]
    public async Task TheApplicationFilter_KeepsAnEventAwayFromTheClient_ButNotLifecycleEvents()
    {
        var dirs = Temp();
        await using var app = await NetVueHost.StartHeadlessAsync(new NetVueHostOptions
        {
            Args = [],
            PluginsRoot = dirs.plugins,
            WebRoot = dirs.web,
            ForwardEventToClient = e => !e.Name.StartsWith("Secret.", StringComparison.Ordinal),
        });
        await app.Ready;
        using var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) };
        using var stream = await http.GetStreamAsync("/events");
        using var reader = new StreamReader(stream);
        await ReadLineAsync(reader);
        await ReadLineAsync(reader);

        await AppEventBus.Instance.PublishAsync("Secret.Thing", new { card = "4970..." });
        await AppEventBus.Instance.PublishAsync("Public.Thing");

        // The secret one never arrives; the public one is the first frame.
        Assert.Equal("event: Public.Thing", await ReadLineAsync(reader));
    }

    [Fact]
    public async Task AClientThatDisconnects_IsForgotten()
    {
        var dirs = Temp();
        await using var app = await NetVueHost.StartHeadlessAsync(new NetVueHostOptions { Args = [], PluginsRoot = dirs.plugins, WebRoot = dirs.web });
        await app.Ready;
        var events = app.Services.GetService(typeof(ServerEvents)) as ServerEvents;
        Assert.NotNull(events);

        using (var http = new HttpClient { BaseAddress = new Uri(app.BaseUrl) })
        using (var stream = await http.GetStreamAsync("/events"))
        using (var reader = new StreamReader(stream))
        {
            await ReadLineAsync(reader);
            Assert.Equal(1, events!.ClientCount);
        }

        // Disconnection is observed by the server on its next write (the
        // heartbeat guarantees one within 15 s); publishing forces it sooner.
        // A closed socket may accept the first write and fail the second, so
        // this keeps writing for a while rather than once.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (events!.ClientCount > 0 && DateTime.UtcNow < deadline)
        {
            events.Publish("tick", null, DateTimeOffset.UtcNow);
            await Task.Delay(50);
        }

        Assert.Equal(0, events!.ClientCount);
    }

    private static async Task<string> ReadLineAsync(StreamReader reader)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await reader.ReadLineAsync(timeout.Token) ?? throw new EndOfStreamException();
    }

    private static (string plugins, string web) Temp()
    {
        var root = Path.Combine(Path.GetTempPath(), "netvue-host-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(root, "plugins"));
        Directory.CreateDirectory(Path.Combine(root, "wwwroot"));
        return (Path.Combine(root, "plugins"), Path.Combine(root, "wwwroot"));
    }
}
