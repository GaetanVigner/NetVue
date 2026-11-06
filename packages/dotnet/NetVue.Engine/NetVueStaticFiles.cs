namespace NetVue.Engine;

/// <summary>
/// Serves the shell and plugin bundles from a folder, for transports that have
/// no static-file server of their own (a Tauri custom protocol). NetVue.Host
/// keeps ASP.NET Core's static files middleware instead.
///
/// Whole files for the shell's small assets; a Range request (a video
/// seeking) gets 206 with just the bytes asked for.
/// </summary>
public sealed class NetVueStaticFiles(string root)
{
    private readonly string _root = Path.GetFullPath(root);

    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8",
        [".htm"] = "text/html; charset=utf-8",
        [".js"] = "text/javascript; charset=utf-8",
        [".mjs"] = "text/javascript; charset=utf-8",
        [".css"] = "text/css; charset=utf-8",
        [".json"] = "application/json; charset=utf-8",
        [".map"] = "application/json; charset=utf-8",
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".avif"] = "image/avif",
        [".ico"] = "image/x-icon",
        [".woff"] = "font/woff",
        [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf",
        [".otf"] = "font/otf",
        [".wasm"] = "application/wasm",
        [".mp4"] = "video/mp4",
        [".webm"] = "video/webm",
        [".mp3"] = "audio/mpeg",
        [".ogg"] = "audio/ogg",
        [".wav"] = "audio/wav",
        [".txt"] = "text/plain; charset=utf-8",
        [".xml"] = "application/xml",
        [".glb"] = "model/gltf-binary",
        [".gltf"] = "model/gltf+json",
        [".data"] = "application/octet-stream",
    };

    /// <summary>The file for a GET/HEAD of <paramref name="path"/>, or null when there is none.</summary>
    public NetVueResponse? TryServe(NetVueRequest request)
    {
        if (request.Method is not ("GET" or "HEAD"))
        {
            return null;
        }

        var file = Resolve(request.Path);
        if (file is null)
        {
            return null;
        }

        var length = new FileInfo(file).Length;
        if (request.Headers.TryGetValue("Range", out var rangeHeader)
            && TryParseRange(rangeHeader, length, out var start, out var end))
        {
            // A media element seeking, or asking for a file in pieces: send
            // just those bytes, not the whole file per request.
            return new NetVueResponse
            {
                StatusCode = 206,
                ContentType = ContentTypeOf(file),
                Body = request.Method == "HEAD" ? ReadOnlyMemory<byte>.Empty : ReadSlice(file, start, end - start + 1),
                Headers = new Dictionary<string, string>
                {
                    ["Accept-Ranges"] = "bytes",
                    ["Content-Range"] = $"bytes {start}-{end}/{length}",
                },
            };
        }

        if (rangeHeader is not null && length > 0 && rangeHeader.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)
            && !TryParseRange(rangeHeader, length, out _, out _))
        {
            return new NetVueResponse
            {
                StatusCode = 416,
                ContentType = "text/plain; charset=utf-8",
                Headers = new Dictionary<string, string> { ["Content-Range"] = $"bytes */{length}" },
            };
        }

        return new NetVueResponse
        {
            ContentType = ContentTypeOf(file),
            Body = request.Method == "HEAD" ? ReadOnlyMemory<byte>.Empty : File.ReadAllBytes(file),
            Headers = AcceptRanges,
        };
    }

    private static readonly IReadOnlyDictionary<string, string> AcceptRanges =
        new Dictionary<string, string> { ["Accept-Ranges"] = "bytes" };

    /// <summary>
    /// One range of "bytes=a-b", "bytes=a-" or "bytes=-n" (the last n bytes).
    /// Several ranges in one header are not supported; only the first is used,
    /// which browsers accept for media.
    /// </summary>
    internal static bool TryParseRange(string header, long length, out long start, out long end)
    {
        start = end = 0;
        if (length == 0 || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var spec = header.AsSpan("bytes=".Length);
        var comma = spec.IndexOf(',');
        if (comma >= 0)
        {
            spec = spec[..comma];
        }

        var dash = spec.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        var first = spec[..dash].Trim();
        var last = spec[(dash + 1)..].Trim();

        if (first.IsEmpty)
        {
            if (!long.TryParse(last, out var suffix) || suffix <= 0)
            {
                return false;
            }

            start = Math.Max(0, length - suffix);
            end = length - 1;
            return true;
        }

        if (!long.TryParse(first, out start) || start >= length)
        {
            return false;
        }

        end = last.IsEmpty || !long.TryParse(last, out var parsedEnd) ? length - 1 : Math.Min(parsedEnd, length - 1);
        return end >= start;
    }

    private static byte[] ReadSlice(string file, long start, long count)
    {
        var buffer = new byte[count];
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        stream.Seek(start, SeekOrigin.Begin);
        stream.ReadExactly(buffer);
        return buffer;
    }

    public static string ContentTypeOf(string path) =>
        ContentTypes.GetValueOrDefault(Path.GetExtension(path), "application/octet-stream");

    private string? Resolve(string urlPath)
    {
        var relative = Uri.UnescapeDataString(urlPath).TrimStart('/');
        if (relative.Length == 0)
        {
            relative = "index.html";
        }

        var full = Path.GetFullPath(Path.Combine(_root, relative));

        // Never outside the root, whatever "../" the URL carried.
        if (!full.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Directory.Exists(full))
        {
            full = Path.Combine(full, "index.html");
        }

        return File.Exists(full) ? full : null;
    }
}
