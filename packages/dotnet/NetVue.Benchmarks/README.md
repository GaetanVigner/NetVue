# NetVue.Benchmarks

BenchmarkDotNet micro-benchmarks for NetVue.Core / NetVue.Host. Every
optimization in the framework was made against a number from here, not
intuition — and every number here is meant to stay accurate, so a later
change doesn't quietly undo one of these wins. **If you touch a file listed
below, re-run its benchmark class and update this file in the same change.**

```bash
dotnet run --project packages/dotnet/NetVue.Benchmarks -c Release -- --filter '*'
```

Filter to one class while iterating: `--filter '*ProviderRegistry*'`. Drop
`--filter` entirely for BenchmarkDotNet's interactive picker.

## Why this matters beyond the current Photino app

NetVue runs as a desktop kiosk today, but the same NetVue.Core contracts
(`IAppModule`, `ProviderRegistry<T>`, `[PluginApi]`) are the likely basis for
a future web port and for running individual plugins server-side. That
changes the cost/benefit of an optimization here: a few hundred nanoseconds
per request is invisible on a kiosk polling its own localhost occasionally,
but multiplies directly with concurrent request volume on the web. The
benchmarks and the two passes below were done with that in mind — favouring
zero-allocation hot paths even where the absolute nanosecond number already
looked small enough not to matter for a single kiosk.

That said: **not every function benefits from this**, and forcing
Span/unsafe/SIMD onto code that isn't CPU-bound would add risk for nothing.
`PluginLoaderOrderingBenchmarks` exists specifically to confirm that plugin
discovery and dependency ordering — I/O-bound, startup-only, single-digit
plugin counts even at a generous estimate — aren't worth touching, rather
than to justify a change. See "What was deliberately not changed" below for
the full reasoning, including why Span<T>/unsafe/SIMD have no honest
application anywhere in this codebase today.

## Results history

Environment for every run below: 12th Gen Intel i7-12800H, .NET SDK
10.0.302, .NET 10.0.10, `--job short`. Absolute numbers move a few percent
run to run (this is a shared laptop, not a dedicated benchmark rig) — judge
each pass by its ratio to the previous one, not by chasing the exact ns.

### `PluginApiDispatchBenchmarks` — the one real hot path

NetVue.Host's catch-all `/api/{plugin}/{subPath}` route calls
`IAppModule.HandleApiRequestAsync` once per incoming request, for as long as
the process runs — the only code here that scales with traffic rather than
with plugin count.

| Method | Baseline | Pass 1: cache `[PluginApi]` scan per `Type` | Pass 2: delegate fast-path (no `MethodInfo.Invoke`) |
|---|---:|---:|---:|
| DispatchViaMapApi | 8.13 µs / 4.91 KB | 0.67 µs / 1.52 KB | **0.51 µs / 1.55 KB** |
| DispatchViaAttribute | 7.75 µs / 4.87 KB | 0.82 µs / 1.47 KB | **0.68 µs / 1.50 KB** |
| DispatchViaAsyncAttribute | 10.39 µs / 4.90 KB | ~2.7 µs* / 1.50 KB | **1.15 µs / 1.53 KB** |
| DispatchUnmatchedSubPath | 7.66 µs / 4.84 KB | 0.71 µs / 1.45 KB | **0.39 µs / 1.48 KB** |

\* Pass 1's async number was noisy under ShortRun (async continuation
scheduling); Pass 2's is a clean, low-variance measurement and is the one to
trust.

**Pass 1** ([PluginApiBuilder.cs](../NetVue.Core/PluginApiBuilder.cs)):
`MapAttributed` used to re-walk `Type.GetMethods()` +
`GetCustomAttribute<PluginApiAttribute>()` on every single request. Cached
per `Type` in a `ConcurrentDictionary` instead — the scan only depends on the
plugin's Type, never the instance or the request.

**Pass 2** (same file): the cached path still called every method through
`MethodInfo.Invoke` with a freshly-allocated `object?[]` argument array. Now
binds an open-instance delegate straight to the `MethodInfo` at discovery
time (`CreateDelegate`, exploiting the CLR's covariant-return-type delegate
binding — a method returning `string` binds fine to a delegate declared to
return `object?`), and calls that directly. Falls back to the Pass 1
`MethodInfo.Invoke` path only for the shapes delegate binding can't cover: a
value-type return (would need a boxing conversion no delegate call site
inserts) or an async method whose `Task<T>` isn't exactly `Task<object?>`
(`Task<T>` itself isn't covariant) — see
`PluginApiAttribute_WithValueTypeReturn_DispatchesViaTheReflectionFallback`
in NetVue.Core.Tests for the regression coverage on that fallback.

The remaining ~0.4-1.5 µs / ~1.5 KB is the per-request `PluginApiBuilder` +
handler dictionary that `HandleApiRequestAsync`'s default implementation
still builds fresh on every call (see its own doc comment: plugin-authored
`MapApi` can legitimately close over per-call state, so this isn't cached
across requests). Caching that too would mean changing what is currently a
documented, public dispatch contract — worth doing if/when the web port
makes it worth the compatibility conversation, not silently as part of this
pass.

### `QueryDictionaryBenchmarks` — building `PluginApiRequest.Query`

| Method | LINQ `ToDictionary` (old) | `NetVueHost.ToQueryDictionary` (new) |
|---|---:|---:|
| No query string | 11.2 ns / 80 B | **1.7 ns / 0 B** |
| `?value=hello&page=2&sort=desc` | 70.0 ns / 272 B | 68.4 ns / 272 B |

A GET with no query string is the common case today (most sample-plugin
endpoints take none) and would stay common on a web port serving frequent,
mostly-parameterless polling requests — so
[NetVueHost.cs](../NetVue.Host/NetVueHost.cs)'s `ToQueryDictionary` special-cases
it to a single shared `FrozenDictionary<string,string>.Empty` instance,
genuinely zero-allocation. When there IS a query string, presizing the
`Dictionary` to `query.Count` turns out to be roughly a wash against LINQ's
own `ToDictionary` — .NET's LINQ implementation is already reasonably tight
here, so this row is really "confirmed not worth more effort," not a win.

### `ProviderRegistryBenchmarks` — `ConcurrentDictionary` → `FrozenDictionary`

A plugin's own endpoint handler calls `Get`/`Resolve`/`All` on every request
it serves — the second-hottest path in the framework.

| Method (ProviderCount=20) | Before | After |
|---|---:|---:|
| Get | 32.6 ns / 0 B | 39.0 ns / 0 B |
| Resolve | 36.7 ns / 0 B | 47.3 ns / 0 B |
| ResolveMissingFallsBackToDefault | 443.6 ns / 208 B | **5.4 ns / 0 B** |
| All | 464.2 ns / 392 B | **~0 ns / 0 B** |
| Register (rare, startup-time only) | 20.1 ns / 0 B | 2207.6 ns / 3512 B |

[ProviderRegistry.cs](../NetVue.Core/ProviderRegistry.cs): backing store is
now a copy-on-write `FrozenDictionary` snapshot instead of a
`ConcurrentDictionary`. `Default` used to call `.Values.FirstOrDefault()` —
an O(n) snapshot allocated just to read one element — so `Resolve` on an
unset/stale settings key and `All` (a plugin's settings/health-summary code)
paid for that on every call; both are now O(1)/zero-allocation reads of the
frozen snapshot's own backing array. `Register` got slower and now
allocates, on purpose: it runs a handful of times total, ever, while a
plugin is being loaded, never on a request path — a straightforward
read-optimized/write-rare trade that gets more favourable, not less, under
higher request volume.

### `JsonSerializationBenchmarks` — reflection vs source-generated

| Method | Reflection | Source-gen (combined with reflection fallback) |
|---|---:|---:|
| SerializeManifest | 3013.8 ns / 2416 B | **1725.7 ns / 1944 B** |
| SerializeHealthReports | 896.1 ns / 992 B | **521.3 ns / 680 B** |
| SerializeStartupStatus | 233.0 ns / 160 B | **131.7 ns / 160 B** |

[NetVueJsonContext.cs](../NetVue.Host/NetVueJsonContext.cs): a
`JsonSerializerContext` (source-generated at compile time — no runtime
reflection at all for these shapes) for the DTOs NetVue.Host itself
serializes, combined via `JsonTypeInfoResolver.Combine` with the ordinary
reflection resolver as a fallback. The fallback is required, not incidental:
`DispatchToPluginAsync` serializes whatever object a plugin's own handler
returned, a type unknowable here at compile time — `NetVueJsonContextTests`
pins down both that known shapes serialize byte-identically to the old
reflection path, and that an arbitrary plugin payload still serializes via
the fallback instead of throwing `NotSupportedException`. Also worth noting:
production code never materializes the intermediate string this benchmark
measures — `Results.Json(...)` already writes straight to the response
stream — so this benchmark is measuring the resolver's own CPU/allocation
cost, which is exactly what changed.

### `PluginLoaderOrderingBenchmarks` — confirmed not worth touching

| PluginCount | Mean |
|---|---:|
| 10 | 1.1-1.8 µs |
| 100 | 10-17 µs |

Unchanged across both passes. Startup-only, and a real deployment — even a
generous multi-tenant web scenario — is nowhere near 100 plugins. Left as
plain LINQ/recursion for readability; re-benchmark here first if that ever
stops being true rather than assuming it needs work.

## What was deliberately not changed, and why

- **Span<T>/unsafe/SIMD**: no bulk byte/char/numeric processing exists
  anywhere in this codebase to apply them to — no parsing, no hashing, no
  fixed-format buffers. Forcing them onto e.g. string comparisons that are
  already `Ordinal`/`OrdinalIgnoreCase` (already vectorized internally by
  the BCL) would add unsafe code for a saving that doesn't exist. If a web
  port later adds real byte-level work (a custom binary protocol, streaming
  large payloads), that's the point to revisit this section — not before.
- **`PluginLoader`/`PluginPathResolver`**: I/O-bound (`Directory.Exists`,
  assembly loading) and startup-only. See the ordering benchmark above.
- **`PluginApiRequest.ReadJson<T>()`**: `T` is a plugin-defined type loaded
  into its own `AssemblyLoadContext`, unknowable to NetVue.Core at compile
  time — can't source-generate for it the way `NetVueJsonContext` does for
  the host's own fixed set of DTOs. Reflection-based `System.Text.Json` is
  the correct tool here, not a gap.
- **Caching the whole per-request dispatch table** (see Pass 2's note on
  `PluginApiDispatchBenchmarks` above): would mean changing
  `IAppModule.HandleApiRequestAsync`'s documented per-request-rebuild
  contract, a bigger and more visible change than a private implementation
  swap. Worth a deliberate follow-up conversation once the web port is
  closer, not bundled into this pass.
