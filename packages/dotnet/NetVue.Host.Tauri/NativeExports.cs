using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using NetVue.Engine;

namespace NetVue.Host.Tauri;

/// <summary>One request, as the shell hands it over. Mirrors <c>FfiRequest</c> in netvue-shell (Rust, #[repr(C)]).</summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct NetVueFfiRequest
{
    public byte* Method;
    public int MethodLength;
    public byte* Path;
    public int PathLength;
    public byte* Query;
    public int QueryLength;
    public byte* Body;
    public int BodyLength;
    /// <summary>"Name: value\n" lines.</summary>
    public byte* Headers;
    public int HeadersLength;
}

/// <summary>
/// One response. Every pointer is allocated here and released by the shell
/// through <c>netvue_free</c>. Mirrors <c>FfiResponse</c> in netvue-shell.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public unsafe struct NetVueFfiResponse
{
    public int Status;
    public byte* ContentType;
    public int ContentTypeLength;
    public byte* Headers;
    public int HeadersLength;
    public byte* Body;
    public int BodyLength;
}

/// <summary>
/// The C ABI the Tauri shell calls. Five functions, all UTF-8, all returning
/// 0 on success — kept this small so the Rust side stays generic and never
/// changes when an app does.
///
/// **Exported from the APP's assembly, not this one.** NetVue.Core's source
/// generator writes five [UnmanagedCallersOnly] methods into the app project
/// (it sees a reference to NetVue.Host.Tauri) that forward here. Two reasons:
/// NativeAOT exports the root assembly's entry points by default; and, more
/// importantly, calling into the app assembly is what lets the generated
/// netvue_start register the app's plugins (StaticPluginCatalog) and read its
/// options ([NetVueTauriApp]) explicitly — a module initializer in an assembly
/// nothing calls into never runs, which is exactly how a library-only design
/// came up with zero plugins.
///
/// Pointers travel as <see cref="nint"/> so the generated forwarders need no
/// unsafe code in the app project.
///
/// No exception may cross this boundary — one would abort the shell — so each
/// entry point catches everything and reports a status instead.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static unsafe class NativeExports
{
    /// <summary>Starts the engine for the app living in <paramref name="contentRoot"/>.</summary>
    public static int Start(nint contentRootUtf8, int contentRootLength)
    {
        try
        {
            var contentRoot = (byte*)contentRootUtf8;
            var root = contentRootLength > 0
                ? Encoding.UTF8.GetString(contentRoot, contentRootLength)
                : AppContext.BaseDirectory;
            NetVueTauriHost.Start(root);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] start failed: {e}");
            return -1;
        }
    }

    /// <summary>The window to open, as WindowSpec JSON (Window.json, then ConfigureWindow).</summary>
    public static int WindowSpec(nint jsonOut, nint jsonLengthOut)
    {
        var json = (byte**)jsonOut;
        var jsonLength = (int*)jsonLengthOut;
        try
        {
            var bytes = EngineJson.Serialize(NetVueTauriHost.WindowSpec());
            *json = Copy(bytes, out *jsonLength);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] window spec failed: {e}");
            *json = null;
            *jsonLength = 0;
            return -1;
        }
    }

    /// <summary>Answers one netvue:// request. Blocking; call from a worker thread.</summary>
    public static int Handle(nint requestPointer, nint responsePointer)
    {
        var request = (NetVueFfiRequest*)requestPointer;
        var response = (NetVueFfiResponse*)responsePointer;
        try
        {
            var method = Encoding.UTF8.GetString(request->Method, request->MethodLength).ToUpperInvariant();
            var path = Encoding.UTF8.GetString(request->Path, request->PathLength);
            var query = request->QueryLength > 0 ? Encoding.UTF8.GetString(request->Query, request->QueryLength) : null;

            // Copied: the shell frees its buffer as soon as this returns, while
            // a plugin may keep the request (see PluginApiRequest.BodyUtf8).
            var body = request->BodyLength > 0
                ? new ReadOnlySpan<byte>(request->Body, request->BodyLength).ToArray()
                : [];

            var result = NetVueTauriHost.Handle(new NetVueRequest
            {
                Method = method,
                Path = path.Length == 0 ? "/" : path,
                Query = NetVueRequest.ParseQuery(query),
                Headers = NetVueRequest.ParseHeaders(request->HeadersLength > 0
                    ? Encoding.UTF8.GetString(request->Headers, request->HeadersLength)
                    : null),
                BodyUtf8 = body,
            });

            response->Status = result.StatusCode;
            response->ContentType = Copy(Encoding.UTF8.GetBytes(result.ContentType), out response->ContentTypeLength);
            response->Headers = Copy(Encoding.UTF8.GetBytes(NetVueTauriHost.FormatHeaders(result.Headers)), out response->HeadersLength);
            response->Body = Copy(result.Body.Span, out response->BodyLength);
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] request failed: {e}");
            *response = default;
            response->Status = 500;
            return -1;
        }
    }

    /// <summary>Releases a buffer this library returned.</summary>
    public static void Free(nint pointer)
    {
        if (pointer != 0)
        {
            NativeMemory.Free((void*)pointer);
        }
    }

    /// <summary>Stops background services, waiting a bounded moment for them. Call when the window closes.</summary>
    public static int Stop()
    {
        try
        {
            NetVueTauriHost.Stop();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[netvue] stop failed: {e}");
            return -1;
        }
    }

    private static byte* Copy(ReadOnlySpan<byte> source, out int length)
    {
        length = source.Length;
        if (source.IsEmpty)
        {
            return null;
        }

        var target = (byte*)NativeMemory.Alloc((nuint)source.Length);
        source.CopyTo(new Span<byte>(target, source.Length));
        return target;
    }
}
