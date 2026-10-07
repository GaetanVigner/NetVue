using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;

namespace NetVue.Host;

/// <summary>
/// The server-to-client channel: Server-Sent Events on <c>GET /events</c>.
///
/// **Why it exists.** Until now the only direction was client-to-server.
/// Anything the server learned on its own — a card terminal answering, a
/// scanner reading, a scale settling, the host about to reload — reached the
/// shell only because the shell kept asking. Polling every 300 ms is both
/// too slow for a hardware event and too chatty for an appliance that runs
/// all day. One long-lived response per shell page, written to whenever the
/// <see cref="NetVue.Core.AppEventBus"/> publishes, replaces all of it.
///
/// **Why SSE and not Photino's SendWebMessage or a WebSocket.** SendWebMessage
/// crashes when called off the window's own thread (reproduced; see
/// StartupProgress), and every event here originates on some other thread. A
/// WebSocket would work but buys nothing for one-directional traffic and costs
/// a handshake, a framing protocol and reconnection logic the browser already
/// implements for EventSource — including automatic reconnection, which is
/// what makes a reload survivable: the page reloads, EventSource reconnects.
///
/// One bounded queue per connected client. A client that stops reading (a
/// frozen tab) loses the oldest events rather than growing the server's memory
/// without bound; the shell is expected to re-read state it cares about on
/// reconnect, not to replay history.
/// </summary>
public sealed class ServerEvents
{
    private const int QueueCapacity = 256;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    private readonly JsonSerializerOptions _json;
    private readonly ConcurrentDictionary<Guid, Channel<string>> _clients = new();

    public ServerEvents(JsonSerializerOptions json)
    {
        _json = json;
    }

    /// <summary>How many shells are currently connected. Diagnostics only.</summary>
    public int ClientCount => _clients.Count;

    /// <summary>
    /// Hands one event to every connected client. Never blocks: a full queue
    /// drops its oldest entry. Serialization happens once, here, not once per
    /// client.
    /// </summary>
    public void Publish(string name, object? payload, DateTimeOffset occurredAt)
    {
        if (_clients.IsEmpty)
        {
            return;
        }

        string frame;
        try
        {
            var data = JsonSerializer.Serialize(new ServerEventEnvelope(name, payload, occurredAt), _json);
            // Event names are a single line by construction; data is JSON,
            // which never contains a raw newline.
            frame = $"event: {name}\ndata: {data}\n\n";
        }
        catch (Exception e)
        {
            // A payload the serializer cannot handle must not take the
            // channel down for every other event.
            Console.Error.WriteLine($"[events] Cannot serialize '{name}': {e.Message}");
            return;
        }

        foreach (var client in _clients.Values)
        {
            client.Writer.TryWrite(frame);
        }
    }

    /// <summary>
    /// Serves one client until it disconnects or the server stops. Mapped by
    /// the host on <c>GET /events</c>.
    /// </summary>
    public async Task ServeAsync(HttpContext context)
    {
        var response = context.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers.Connection = "keep-alive";
        // Chromium buffers small responses behind a proxy-style heuristic
        // unless told otherwise; this header is the documented opt-out.
        response.Headers["X-Accel-Buffering"] = "no";

        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
        _clients[id] = channel;

        try
        {
            await WriteAsync(response, ": connected\n\n", context.RequestAborted).ConfigureAwait(false);

            while (!context.RequestAborted.IsCancellationRequested)
            {
                using var heartbeat = new CancellationTokenSource(Heartbeat);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, heartbeat.Token);

                string frame;
                try
                {
                    frame = await channel.Reader.ReadAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (heartbeat.IsCancellationRequested && !context.RequestAborted.IsCancellationRequested)
                {
                    // Nothing to say for a while: a comment line keeps the
                    // connection from being reaped by anything in between.
                    frame = ": ping\n\n";
                }

                await WriteAsync(response, frame, context.RequestAborted).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The client went away. Expected on every page reload.
        }
        catch (IOException)
        {
            // Connection reset mid-write. Same thing.
        }
        finally
        {
            _clients.TryRemove(id, out _);
        }
    }

    private static async Task WriteAsync(HttpResponse response, string frame, CancellationToken cancellationToken)
    {
        await response.Body.WriteAsync(Encoding.UTF8.GetBytes(frame), cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>What one SSE frame's <c>data:</c> line carries.</summary>
public sealed record ServerEventEnvelope(string Name, object? Payload, DateTimeOffset OccurredAt);
