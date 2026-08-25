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

## Read `TransportBenchmarks` first

Every number below this line is a per-call cost inside the host process. The
2026-08 audit added `TransportBenchmarks`, which measures the cost of the call
*arriving*, and it reframes all of them:

| | Mean | Allocated |
|---|---:|---:|
| GET `/api/{plugin}/{subPath}` over the Kestrel loopback (today) | 182 µs | 4 305 B |
| POST + body over the Kestrel loopback (today) | 203 µs | 7 930 B |
| The same dispatch called in process, same JSON work | **232 ns** | **552 B** |
| The same, with a body | **437 ns** | **592 B** |

**786x.** The Vue shell reaches its plugins with `fetch('/api/...')` over a
Kestrel server bound to localhost — `grep -r SendWebMessage` over `packages/`
and `samples/` finds only comments, so Photino's IPC is unused and every plugin
call is a full HTTP round trip inside a single desktop process talking to
itself. `LoadProbe` (below) confirms the same at the distribution level: p50
180 µs over HTTP against 0–1 µs in process, and a 104x throughput gap.

That does not make the micro-optimizations pointless, but it does change what
they are *for*. See "What the micro-optimizations actually buy" below: under
concurrency the allocation reductions show up as **tail latency**, which on a
kiosk is the difference between a smooth card and a visible stutter. They are
not throughput work.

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

**Pass 3 — PUT/PATCH/DELETE/HEAD** ([PluginApiBuilder.cs](../NetVue.Core/PluginApiBuilder.cs),
[NetVueHost.cs](../NetVue.Host/NetVueHost.cs)): `IPluginApiBuilder`/`[PluginApi]`
only covered GET and POST; the dispatch dictionary itself (`(verb, subPath) ->
handler`) was always verb-agnostic, so adding four more verbs is four more
string literals, not new mechanism. Measured rather than assumed:

| Method | Mean | Allocated |
|---|---:|---:|
| DispatchViaAttribute_PostVerb | 771 ns | 2.48 KB |
| DispatchViaAttribute_PutVerb | 876 ns | 2.48 KB |

Identical allocation, and the ~100 ns timing gap is inside this pair's own
run-to-run noise (ShortRun's 3-iteration StdDev is ±10-40 ns on numbers this
size) — same operation (`ReadJson<Payload>` on the same body), same cost,
different verb string. That confirms the thing worth confirming: nothing
about PUT/PATCH/DELETE/HEAD costs more than POST for the same shape of work.
**Comparing either of these against a query-only GET benchmark above would
be the wrong comparison** — `PostVerb`/`PutVerb` are both ~300-400 ns costlier
than `DispatchViaAttribute`'s GET, and that gap is `ReadJson<T>`'s reflection-based
`JsonSerializer.Deserialize` (unavoidable — `T` is plugin-defined, so it can't
join `NetVueJsonContext`'s source-gen set, same reasoning as
"What was deliberately not changed" below), paid by every body-carrying verb
and no query-only one, not a dispatch cost.

No `MapOptions`: see `IPluginApiBuilder`'s doc comment for why OPTIONS is a
host/CORS-middleware concern rather than a plugin endpoint's, so there was
nothing to add or benchmark for it here.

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
| SerializeBackgroundServiceReports | 582.9 ns / 1048 B | **369.8 ns / 736 B** |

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
cost, which is exactly what changed. `BackgroundServiceReport` joined the
context in the same pass as `BackgroundServiceHostBenchmarks` below, for the
same reason: `GET /background-services` is in the same "asked repeatedly by
an operator screen" category as `/plugin-health`.

### `BackgroundServiceHostBenchmarks` — confirmed cheap enough as-is

`GET /background-services` calls `BackgroundServiceHost.GetStatus()` on every
poll from a diagnostics/management screen — the same category as
`/plugin-health` and `/plugin-settings`, not a per-plugin-request path.

| Method | ServiceCount=1 | ServiceCount=5 | ServiceCount=20 |
|---|---:|---:|---:|
| GetStatus | 222 ns / 568 B | 360 ns / 928 B | 1425 ns / 2376 B |
| IsRegistered | 20 ns / 0 B | 19 ns / 0 B | 19 ns / 0 B |

No "before/after" column here — nothing changed in
[BackgroundServiceHost.cs](../NetVue.Core/BackgroundServiceHost.cs)'s
implementation of `GetStatus`, and this benchmark is what confirms that's the
right call rather than an oversight. Unlike `ProviderRegistry.All`,
`GetStatus()` can't be a cached snapshot: `State`, `LastError` and
`FailureCount` genuinely change while the app runs (a service fails, retries,
finishes), so every call has to build a fresh, live copy — the ~70 ns and
~90 B per service here is that unavoidable minimum, not incidental overhead.
At a realistic service count (single digits — one or two per plugin that has
any) it's sub-microsecond; even the deliberately generous 20-service row is
cheap enough for a screen an operator opens occasionally. `IsRegistered` is a
flat `ConcurrentDictionary.ContainsKey` and already as fast as it gets.
The same caveat as `PluginActivationBenchmarks`' below applies if this ever
changes: if a future per-request path starts calling `GetStatus()` (rather
than an operator-facing poll), re-benchmark before assuming it's still free.

**Correctness note, not a performance one:** `BackgroundServiceHost.Entry`'s
`State`, `LastError` and `Task` fields are written from a service's own
`Task.Run` continuation and read from `GetStatus()`/`StopAllAsync()` on
whatever thread called those — a genuine cross-thread read/write, on every
field, every time. They're now `volatile` (matching `_stopped` in the same
class), closing a latent visibility gap that existing tests didn't catch
(their `while (...) await Task.Delay(10)` polling loops happen to introduce
enough incidental synchronization to mask it). Zero measurable cost, and more
likely to matter, not less, once this runs under real concurrent web load
rather than a kiosk's occasional local poll.

### `PluginActivationBenchmarks` — the price of deriving instead of storing

`PluginActivation` computes activation from the operator's intent plus the
dependency graph rather than persisting the cascade (see its class comment for
why writing it back would destroy their choices). That choice costs a graph
walk per read, so this is the number that says whether the choice is
affordable. `Resolve` runs per manifest emission (app start, settings save);
`PreviewChange` runs when an operator flips a switch and does two full
`Resolve`s plus a copy of the settings dictionary, with a human waiting.

First measurement (below, "Before") had no optimization yet. Pass 2 fixed the
one thing that measurement itself pointed at — see after the table.

| Method | 10 plugins (before → after) | 50 plugins (before → after) | 200 plugins (before → after) |
|---|---:|---:|---:|
| Resolve, chain root-first | 2.80 µs/5968 B → **1.44 µs/4848 B** | 21.1 µs/28912 B → **8.5 µs/23312 B** | 63.5 µs/123088 B → **31.0 µs/100688 B** |
| Resolve, chain leaf-first | 2.75 µs/5544 B → 1.45 µs/4424 B | 16.0 µs/26632 B → 8.0 µs/21032 B | 62.1 µs/116672 B → 31.7 µs/94272 B |
| Resolve, wide and flat | 2.96 µs/5968 B → 2.10 µs/4848 B | 16.0 µs/28912 B → 7.7 µs/23312 B | 60.5 µs/123088 B → 32.0 µs/100688 B |
| PreviewChange, disable chain root | 6.59 µs/13392 B → 5.02 µs/11040 B | 34.7 µs/63680 B → 17.0 µs/52368 B | 120.0 µs/268592 B → 77.7 µs/223680 B |
| PreviewChange, disable flat hub | 6.73 µs/13392 B → 5.14 µs/11040 B | 31.8 µs/63680 B → 16.5 µs/52368 B | 98.3 µs/268592 B → 70.0 µs/223680 B |
| PreviewChange, disable chain leaf | 7.11 µs/12592 B → 4.91 µs/10240 B | 32.8 µs/59824 B → 16.7 µs/48512 B | 94.8 µs/253216 B → 73.7 µs/208304 B |
| SettingKey (unchanged — see below) | 41.1 ns / 128 B | — | — |
| SettingKeyViaDescriptor (new, Pass 2) | **0.7-1.0 ns / 0 B** | — | — |

**Graph shape does not matter; plugin count does.** All three `Resolve` rows
agree within the run-to-run spread, including the leaf-first chain that really
does recurse `PluginCount` frames deep — `Resolve`'s memo means the recursion
is O(n) total work whatever order the descriptors arrive in, and 200 frames is
nowhere near a stack problem. Leaf-first even allocates slightly *less*: the
`Resolve` loop hands `Evaluate` a fresh `visiting` HashSet per descriptor, and
in leaf-first order all but the first find their answer already memoized and
leave that HashSet empty (no buckets allocated), where root-first puts an entry
in every one of them.

**Pass 2** ([PluginActivation.cs](../NetVue.Core/PluginActivation.cs)): the
"Before" measurement's own analysis named the exact cause — `SettingKey`
interpolates a new string over `ToUpperInvariant()` on every call, and
`IntendedEnabled` called it once per plugin per `Resolve`. Descriptors are
long-lived (built once at plugin discovery, then evaluated again on every
`Resolve()` for the rest of the process's life), so
`PluginActivationDescriptor` now computes and caches its own `SettingKey`
once, at construction, instead of recomputing it on every read.
`SettingKeyViaDescriptor`'s 0.7-1.0 ns / 0 B against the unchanged
`SettingKey` static method's 41.1 ns / 128 B is that fix in isolation; the
allocation drop in the table above is **exactly** 112 B × PluginCount at every
row and every plugin count (5968 → 4848 = 1120 B at 10; 123088 → 100688 =
22400 B at 200) — as clean a confirmation as a benchmark gets that the
allocation source was identified correctly and fully removed, not just
reduced. The static `PluginActivation.SettingKey(string)` method stays —
`NetVueHost`'s `POST /plugin-activation` handler only has a plugin NAME at
that point, not a descriptor, so it's still the right tool there; it just
isn't `IntendedEnabled`/`PreviewChange`'s tool anymore.

**`PreviewChange` costs about 2x `Resolve` in allocations regardless of what
cascades** — disabling a leaf that takes nothing down with it measures the same
as disabling the root that takes down all 200. The cost is the two `Resolve`s
and the settings copy, not the cascade, exactly as the shape of the code
implies. At a realistic install that is ~5 µs behind an operator's click, so
the two-full-Resolves design needs no defending on performance grounds.

The one thing to watch: 1.44 µs / 4848 B at ten plugins is still roughly
double what a whole plugin API request costs
(`PluginApiDispatchBenchmarks` above). That is fine per manifest emission and
would not be fine per HTTP request — if a future endpoint ever wants "the
active plugins" per request, cache the resolved map and invalidate it on a
settings write rather than calling `Resolve` from the request path.

**A candidate that turned out NOT to need fixing** (see
`StringCasingBenchmarks`, next section but worth naming here since it came
from looking at this same class of problem): `NetVueHost.cs`'s
`request.Method.ToUpperInvariant()`, on the dispatch hot path, looked exactly
like this same allocate-a-string-on-every-call shape. Measured before
touching it — it is not. See below.

### `StringCasingBenchmarks` — a plausible-looking candidate that measured clean

Prompted by the same question that found `SettingKey` above: "what other
recurring calls do the same shape of unnecessary work?" `NetVueHost.cs`'s
`DispatchToPluginAsync` calls `request.Method.ToUpperInvariant()` on every
plugin API request — structurally identical to `SettingKey`'s
interpolate-and-uppercase pattern, and on the actual hot path this time, not
a once-per-plugin-per-Resolve one.

| Method | Mean | Allocated |
|---|---:|---:|
| ToUpperInvariant, already-uppercase input | 1.77 ns | **0 B** |
| ToUpperInvariant, needs a case change | 11.21 ns | 32 B |

.NET already has the fast path this looked like it was missing: `string.ToUpperInvariant()` returns the original string reference, zero-allocation, when nothing actually needs to change case. `request.Method` is virtually always
already-canonical ("GET", "POST", ...) — ASP.NET Core/Kestrel hand back
cached canonical strings for a recognized HTTP verb — so the existing call
already costs ~1.8 ns and nothing allocated for the traffic this route
actually sees. Left unchanged: a hand-rolled switch over the six accepted
verbs would cost real code for a saving that doesn't exist, the opposite of
`SettingKey`'s case. Recorded here specifically so a future pass doesn't
re-discover the same dead end — this is what "measured, not assumed" caught
in the direction of *not* changing something, not just the direction of
finding a win.

### `WindowConfigLoaderBenchmarks` — a free win from the .NET SDK itself

Not a hand-written optimization: the [Configuration Binding Source
Generator](https://learn.microsoft.com/dotnet/core/extensions/configuration-generator)
ships in the .NET SDK for `Microsoft.Extensions.Configuration.Binder` and
only needed turning on.
[NetVue.Host.csproj](../NetVue.Host/NetVue.Host.csproj) now sets
`EnableConfigurationBindingGenerator`; the compiler intercepts
[WindowConfigLoader.cs](../NetVue.Host/WindowConfigLoader.cs)'s
`configuration.Bind(spec)` call with generated code specific to `WindowSpec`
— zero source changes at the call site itself, see `WindowConfigLoader.Bind`'s
doc comment for how that interception is tied to exactly that line.

| Method | Reflection (`ConfigurationBinder.Bind`) | Source-generated (interceptor) |
|---|---:|---:|
| Bind a full WindowSpec | 4301 ns / 4521 B | **355 ns / 424 B** |

**~12x faster, ~10.7x less allocated** — a bigger win than anything else in
this document, on a call that runs exactly once per app launch, so in
absolute terms it doesn't matter (roughly 4 µs saved, once, at startup).
Worth doing anyway for three reasons: it cost one MSBuild property line and
zero risk (`WindowConfigLoaderTests` pins down the generated binding behaves
identically — every key applied, missing keys leaving `WindowSpec`'s own
defaults, nullable `Left`/`Top`/`IconPath` included); it's the kind of
free win a framework should simply have; and unlike reflection-based
`ConfigurationBinder.Bind`, the generated code has no trimming/Native AOT
warnings — relevant if this framework's eventual web port wants that
deployment model, the same reasoning as `NetVueJsonContext`'s source-gen
JSON. `Bind_Reflection`'s benchmark method is deliberately written inside
NetVue.Benchmarks itself (which does not set the property) rather than
inside NetVue.Host, since interception is per call site, not per type — that
keeps a permanent, always-available "before" measurement next to the
"after" one instead of needing to toggle the property back and forth.

### `PluginLoaderOrderingBenchmarks` — confirmed not worth touching

| PluginCount | Mean |
|---|---:|
| 10 | 1.1-1.8 µs |
| 100 | 10-17 µs |

Unchanged across both passes. Startup-only, and a real deployment — even a
generous multi-tenant web scenario — is nowhere near 100 plugins. Left as
plain LINQ/recursion for readability; re-benchmark here first if that ever
stops being true rather than assuming it needs work.

### `RouteKeyBenchmarks` — where the dav1d question actually lands

dav1d is fast because it specialises: per block size, per instruction set, with
runtime dispatch, and hand-written assembly in the inner loops. The question
"can that approach go further here" is worth answering with measurements rather
than an opinion, so here is the answer in three parts.

**There is no loop to vectorise.** `grep` for a byte or char loop across
NetVue.Core and NetVue.Host returns nothing. The only bulk byte movement in the
whole stack is `Stream.ReadExactly` and `Span.CopyTo` in the fork's custom-scheme
handler, and both land in `Buffer.Memmove` — already the most tuned routine on
the machine, with AVX paths. Hand-writing that would mean competing with Intel
and Microsoft on their own ground, to move bytes that are already moving at
memory bandwidth.

**The generalisable lesson does apply, once.** dav1d's real principle is that *a
general routine which does not know what you know is doing work you can delete*.
The dispatch path has exactly one instance of that: every request hashes
`request.Method` with `OrdinalIgnoreCase`, when there are six possible verbs, all
ASCII, all at most seven characters, and Kestrel hands back an interned canonical
string for each one it recognises.

| Per verb | Mean |
|---|---:|
| Hash the string, `OrdinalIgnoreCase` (today) | 5.6 ns |
| Length + one discriminating character | **3.1 ns** |
| 64-bit load + compare | **3.1 ns** |

| Full key lookup | Mean |
|---|---:|
| `(string, string)`, both hashed IgnoreCase | 33.7 ns |
| `(Verb, string)`, verb parsed then compared as a byte | **29.1 ns** |

**And the closest thing to the dav1d technique bought nothing.** Packing four
UTF-16 chars into one 64-bit word and comparing against precomputed constants —
branch-free on content, one load — measures identically to a plain `switch` on
length and first character. At three to six characters there is no width to
exploit; RyuJIT already emits good code for the switch, and the word-compare
version adds an unaligned read and a mask to arrive at the same place.

**Scale, stated plainly so nobody acts on this by mistake.** The saving is 4.6 ns
per request, on a dispatch that costs ~110 ns, delivered by an HTTP round trip
that costs ~182 000 ns. That is **0.0025 %** of a plugin API call. It is real, it
is measured, and it is not worth the code until the transport changes — at which
point it becomes 4 % of what remains, and worth revisiting.

**Not adopted, deliberately.** The benchmark stays as the record of why, so the
next person asking "could we hand-optimise the dispatch key" gets a number
instead of an argument.

## What was deliberately not changed, and why

- **Span<T>/unsafe/SIMD**: still true, and now measured rather than asserted —
  see `RouteKeyBenchmarks` above, where the one specialisable spot on the hot
  path saves 4.6 ns per request and the widest-register variant saves nothing at
  all over a plain switch. No bulk byte/char/numeric processing exists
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


## Audit additions, 2026-08

Six benchmark classes added in one pass, with a different question each. Same
environment as above (12th Gen Intel i7-12800H, .NET SDK 10.0.302, .NET
10.0.10); these were run with `--warmupCount 5 --iterationCount 15` rather than
`--job short`, because `--job short`'s three iterations produced error bars
wider than the effects being measured on several of them — see the two
retractions at the end of this section for where that actually bit.

### `TransportBenchmarks` — the call arriving costs 786x the call

See the table at the top of this file. The in-process rows materialize the JSON
response as a string on purpose, so the comparison is transport-versus-transport
and not "one row skipped serialization".

What this does **not** measure: the WebView's own `fetch` is not `HttpClient`,
so the client half of the round trip differs. The server half — socket accept,
request parse, routing, middleware, response write — is identical, and it is
the half a transport change would remove.

### `PluginApiDispatchBenchmarks` — the deferred item, done

The previous pass ended with: *"Caching that too would mean changing what is
currently a documented, public dispatch contract — worth doing if/when the web
port makes it worth the compatibility conversation."* Done, with an opt-out:

| Method | Rebuild per request (old default) | Cached frozen table (now) | |
|---|---:|---:|---:|
| MapApi | 604 ns / 2 368 B | **59 ns / 280 B** | 10.2x / 8.5x |
| `[PluginApi]` | 561 ns / 2 320 B | **83 ns / 232 B** | 6.7x / 10.0x |
| Unmatched sub-path | 492 ns / 2 296 B | **74 ns / 208 B** | 6.7x / 11.0x |

`IAppModule.HandleApiRequestAsync`'s default implementation now calls
`PluginApiBuilder.DispatchAsync(this, request)`, which keeps one built,
`FrozenDictionary`-backed table per module instance in a
`ConditionalWeakTable` — weak because the key is a plugin-authored object in a
collectible `AssemblyLoadContext`, and a strong static reference from
NetVue.Core would pin that context for the process's life, turning the cache
into a leak and defeating `PluginLoadContext`'s entire purpose.

A route miss also stopped allocating a `Task` per call (one shared
`Task.FromResult<object?>(null)`), which is why the miss row improves most in
relative terms — a probe loop or a stale client hitting a removed endpoint is
exactly the traffic that hit it.

**The one behaviour that changes**, and why it is opt-out rather than
unconditional: a `MapApi` that captures a *value* at map time rather than
reading it at call time now keeps its map-time value.
`IAppModule.RemapApiPerRequest` restores the old rebuild for such a module
alone. Every `MapApi` in `samples/DemoApp` takes everything it needs from its
`PluginApiRequest` argument, so none of them need it.
`Dispatch_ByDefault_FreezesValuesCapturedAtMapTime` and
`Dispatch_WithRemapApiPerRequest_RebuildsEveryTimeAsBefore` pin both halves
down, and `Dispatch_ByDefault_RunsMapApiOncePerModuleInstance` asserts the
*count* rather than a timing so a regression fails a test instead of merely
getting slower.

### `RequestBodyBenchmarks` — a GC fix, not a throughput fix

`NetVueHost.DispatchToPluginAsync` read the body with a `StreamReader` into a
`string`; `PluginApiRequest.ReadJson<T>` then handed that string to
System.Text.Json, which transcodes it straight back to UTF-8 because UTF-8 is
the only thing its reader consumes. Three representations per write request, two
of which no plugin looks at.

| | Small body (~1.4 KB) | Large body (~45 KB) |
|---|---:|---:|
| `StreamReader` → string → `Deserialize(string)` | 5.44 µs / 6.30 KB | 83.8 µs / 90.88 KB |
| Pooled `byte[]` → `Deserialize(ReadOnlySpan<byte>)` | **3.91 µs / 1.84 KB** | **78.8 µs / 32.96 KB** |
| `PipeReader` → `Deserialize(ReadOnlySequence<byte>)` | 4.68 µs / 2.16 KB | 151.3 µs / 33.59 KB |

**Allocation is the win: 3.4x on a small body, 2.8x on a large one, and at
45 KB it stops putting an ~90 KB string on the LOH** (Gen1 collections per 1000
ops drop from 0.98 to 0.12). The CPU win is 6–28% and payload-dependent. The
two "transcode only" rows in the class isolate why: transcoding itself costs
only 3–4%, so anyone reading this as a throughput optimization will be
disappointed and anyone reading it as a GC-pressure fix will not.

**`PipeReader` is a regression here** — 1.8x slower on a large body — and the
row stays in the class so the next person does not rediscover it. Kestrel
exposing the body as a pipe does not mean routing it through
`PipeReader.Create(Stream)` and buffering to completion is cheaper than one
sized read.

`PluginApiRequest` now carries `BodyUtf8` alongside `Body`, each deriving the
other lazily, so a test built from a string and a host built from bytes both
work and neither pays for a conversion nobody asked for.
`NetVueHost.ReadBodyUtf8Async` allocates one exactly-sized array rather than
renting from `ArrayPool`, deliberately: nothing stops a plugin from holding the
`PluginApiRequest` past the handler's return, and returning a still-referenced
buffer corrupts whatever rents it next, silently. One array per write request is
the cheaper mistake to not make.

### `PhotinoLogBenchmarks` — Photino logs on every interop call, by default

`PhotinoWindow.LogVerbosity` defaults to **2**, and its private `Log` tests that
value *inside* itself — so all 57 `Log($".SetTitle({value})")`-style call sites
build their interpolated string whether or not anything reads it. At verbosity
2 each one then writes to `Console`, and the line it writes interpolates
`Title`, whose getter is a native round trip through `Photino_GetTitle` once
the window exists.

| | Today | With an interpolated string handler |
|---|---:|---:|
| `SendWebMessage`, verbosity off | 28.1 ns / **280 B** | 15.9 ns / **0 B** |
| `SetPosition(int, int)`, verbosity off | 33.9 ns / **64 B** | 14.4 ns / **0 B** |

**Read the allocation column, not the timing column.** At 15–35 ns these rows
sit inside their own run-to-run spread — one run had "verbosity on" measuring
*faster* than "verbosity off" for identical formatting work, which is not a
result, it is noise. The allocation figures are deterministic, and going to 0 B
is the finding. The handler is the pattern `Debug.Assert` and `ILogger`'s
`LogInformation($"...")` use: a constructor taking `out bool shouldAppend`,
which makes the compiler skip every `Append` call rather than formatting into a
buffer that gets discarded.

The handler is a fix for Photino to make. What NetVue can do without touching
Photino is stop opting into the cost: `WindowSpec.LogVerbosity` now exists and
defaults to **0**, assigned as a property rather than through
`SetLogVerbosity(...)` — that fluent method logs its own call before applying
the new value, so calling it emits the one line the setting exists to prevent.

### `CustomSchemeBenchmarks` — the path that would replace Kestrel for assets

If NetVue ever serves its own assets through a custom scheme instead of an HTTP
server, this becomes the hottest path in the process: every script, stylesheet,
font and image of the shell plus every plugin bundle. Measured as it stands
today in `PhotinoWindow.OnCustomScheme`:

| | Today | Better | |
|---|---:|---:|---:|
| Scheme lookup (`Substring` + `ToLower` + two probes) | 32–68 ns / 32 B | **9–16 ns / 0 B** | ~4x |
| Body copy, 4 KB asset | 676 ns / 4 248 B | **169 ns / 64 B** | 4.0x / 66x |
| Body copy, 256 KB asset | 123 494 ns / 262 324 B | **6 413 ns / 64 B** | **19.3x / 4 098x** |

The scheme fix is `Dictionary.GetAlternateLookup<ReadOnlySpan<char>>()` (.NET 9)
over the URL the caller already holds — no `Substring`, no `ToLower`, one probe
instead of `ContainsKey` followed by an indexer. The body fix is one copy into
`NativeMemory` via `Stream.ReadExactly(Span<byte>)` instead of
`CopyTo(MemoryStream)` then `Marshal.Copy` out of `GetBuffer()`. At 256 KB the
current code puts the whole asset on the **LOH** and triggers 83 Gen2
collections per 1000 requests; the single-copy version keeps the bytes off the
GC heap entirely.

**Also a leak, not just a copy:** `OnCustomScheme` allocates the response with
`Marshal.AllocHGlobal` and the line that would track it for freeing —
`//_hGlobalToFree.Add(buffer);` — is commented out. Every custom-scheme request
leaks its own body.

The third row (`pooled staging, length unknown`) exists for a non-seekable
stream. Its first version used a fresh `ArrayBufferWriter` per call and measured
*worse* than the code it was meant to improve (212 µs / 1 MB at 256 KB) — a bad
implementation measured honestly, not a bad idea. Renting from `ArrayPool` and
doubling gets it to 44 µs / 128 B.

### `WebMessageMarshallingBenchmarks` — half of this was wrong the first time

Photino declares the inbound callback as
`delegate void CppWebMessageReceivedDelegate(string message)`, so the runtime
builds a managed string for every message before any C# code sees it; outbound,
`Photino_SendWebMessage` takes a `string` its generated stub transcodes back to
UTF-8. The obvious conclusion was that going straight to/from
`ReadOnlySpan<byte>` wins in both directions. It does not:

| | Mean | Allocated |
|---|---:|---:|
| Inbound: marshal to string, then parse (today) | **996 ns** | 1 440 B |
| Inbound: parse the UTF-8 span in place | 1 132 ns | 1 192 B |
| Inbound: UTF-8 span + source-gen | 1 698 ns | **1 120 B** |
| Outbound: serialize to string, re-encode (today) | 746 ns | 560 B |
| Outbound: `SerializeToUtf8Bytes` | 988 ns | 448 B |
| Outbound: pooled `Utf8JsonWriter` + source-gen | **431 ns** | **136 B** |

**Outbound**: the pooled writer is a clean 1.7x faster and 4.1x lighter, and was
consistent across every run. Take it.

**Inbound**: the span path is 14% *slower* and source-gen 70% slower, while
allocating 17–22% less. Reproduced across three runs, so it is a result and not
noise. For a ~110-byte payload the transcode is trivial and the string is a
cheap Gen0 bump, which matches what `RequestBodyBenchmarks` found
independently. **Do not adopt the inbound span path on the strength of the
outbound number** — they are separate decisions with opposite answers.

An earlier `--job short` run of this same class reported the inbound span path
as 22% *faster*. It was wrong. Recorded here because the retraction is the
useful part: on this class, three iterations produced error bars of ±37% of the
mean.

### `LoadProbe` — what the micro-optimizations actually buy

Not a BenchmarkDotNet class: concurrency and latency *distribution* are what
matters here, and BDN reports a mean for one caller at a time. It now lives in
[`NetVue.Probes`](../NetVue.Probes/README.md) — `dotnet run --project
packages/dotnet/NetVue.Probes -c Release -- load kestrel 20000` — and drives the real
`IAppModule.HandleApiRequestAsync` behind the same catch-all route, over a
`CreateSlimBuilder` host with logging cleared so the numbers are the transport's
own floor rather than the default host's penalty.

Throughput and tail, 20 000 requests per level:

| Concurrency | HTTP loopback | In process | | HTTP p50 / p99 | In-process p50 / p99 |
|---|---:|---:|---|---:|---:|
| 1 | 5 500 rps | 573 442 rps | 104x | 180 / 351 µs | 0 / 2 µs |
| 8 | 54 971 rps | 3 254 679 rps | 59x | 134 / 288 µs | 1 / 8 µs |
| 64 | 74 906 rps | 5 131 626 rps | 69x | 734 / 2 605 µs | 1 / 12 µs |

Throughput plateaus near 75 000 rps with zero errors at every level, which is
far more than any desktop UI asks for — **capacity is not this framework's
problem.** The tail is: at concurrency 1, over HTTP, p99.9 is 642 µs and the
worst single request in the run was 4.4 ms.

And the cached dispatch table against the rebuild it replaced, same harness:

| Concurrency | Throughput (cached → remap) | p99 (cached → remap) | Gen0 per 20k |
|---|---:|---:|---:|
| 4 | 34 333 → 31 770 rps | 246 → 291 µs | 26 → 33 |
| 8 | **54 971 → 44 168 rps** | **288 → 779 µs** | 16 → 23 |
| 16 | 64 800 → 56 708 rps | 1 357 → 1 300 µs | 17 → 12 |

**+24% throughput and a 2.7x better p99 at concurrency 8**, with ~30% fewer Gen0
collections. At concurrency 1 the two are indistinguishable (180 vs 179 µs)
because HTTP dominates completely — which is the honest framing for this whole
document: the transport is heavy enough to mask every managed-side optimization
until either concurrency or a transport change exposes it.

### `netvue-client/src/shell.bench.ts` — the same lesson, in the shell

**Applied since these were measured.** The three read paths now cache a
copy-on-write snapshot, and the bench's "shipped" rows call the real exported
functions rather than a local model — so this section is a regression guard, not
a proposal. Measured against the shipped code: `getExtensions` 1.29x,
`getCards` 5.08x, `getMenu` 15.23x. Slightly below the model rows below, because
the real functions also do a Map lookup and a null check.


`vitest bench --run` in `packages/js/netvue-client`. The .NET side already
learned this once: `ProviderRegistry.All` allocated an O(n) snapshot per read
and was replaced by a copy-on-write frozen one. `getExtensions`, `getCards` and
`getMenu` are the identical shape, except they are called from Vue render
functions, so "per request" becomes "per render".

| Read path (per render) | Today | Copy-on-write snapshot | |
|---|---:|---:|---:|
| `getExtensions` | 11.5 M ops/s | 17.6 M ops/s | 1.5x |
| `getCards` | 2.9 M ops/s | 18.5 M ops/s | 6.4x |
| `getMenu` | 1.0 M ops/s | 19.3 M ops/s | **18.4x** |

`getMenu` at ~0.96 µs per call rebuilds and re-sorts every category on every
call, and its own doc comment already says registration is not reactive — so
the result cannot change between registrations, and caching it is free
correctness-wise.

| Write path (per plugin, at startup) | Today | Deferred / indexed |
|---|---:|---:|
| `registerExtension` x10 | 2.52 µs | **0.38 µs** |
| `registerExtension` x50 | 23.6 µs | **1.07 µs** |
| `registerMenuEntry` x50 | 9.25 µs | 7.11 µs |

`registerExtension` sorts the whole array on every registration: 5x the
registrations costs 9.4x the time, which is the quadratic showing. Sorting once
on first read is 6.7x at ten plugins and **22x at fifty**.

`runEvent` is the measured-and-left-alone row: a chain of ten hooks costs 0.18 µs
against 0.06 µs for none. Recorded so nobody optimizes it.

## What the micro-optimizations actually buy

Stated plainly, because the transport number makes it easy to conclude the wrong
thing in either direction:

- They do **not** buy throughput a desktop app will ever notice. 75 000 rps is
  already 1 000x what a kiosk UI asks for.
- They **do** buy tail latency, via allocation. Every measurement above that
  reports a large allocation ratio is a GC-pause reduction, and GC pauses are
  what a 4.4 ms worst-case request is made of. On a UI, the p99.9 is the number
  a person perceives.
- The one change that moves the mean by an order of magnitude is the transport,
  and it is not a micro-optimization.
