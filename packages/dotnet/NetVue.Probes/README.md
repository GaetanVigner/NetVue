# NetVue.Probes

Two measurement harnesses that answer questions BenchmarkDotNet structurally
cannot. `NetVue.Benchmarks` measures what one call costs; these measure what
happens under concurrency, and what a whole process costs.

```bash
dotnet run --project packages/dotnet/NetVue.Probes -c Release -- load kestrel 20000
```

```bash
dotnet run --project packages/dotnet/NetVue.Probes -c Release -- host slim 4000
```

Both write to **stderr**, so `2>&1 >/dev/null` gives you just the table.

## `load` — throughput and the latency distribution

BenchmarkDotNet drives one caller at a time and reports a mean. That is a
latency number, and it says nothing about the WebView issuing twenty fetches at
once — which is exactly what NetVue's own startup does. Under concurrency the
interesting failures are different in kind: thread-pool starvation, loopback
socket exhaustion, contention on the shared dispatch dictionaries, and a p99
that bears no relation to the mean.

Three flavours, and the comparison between them is the point:

| | |
|---|---|
| `kestrel` | the shipped dispatch, over the HTTP loopback |
| `kestrel-remap` | the same, with `IAppModule.RemapApiPerRequest = true` — the behaviour before the dispatch table was cached |
| `inproc` | no HTTP at all, same JSON work — the floor a direct transport would approach |

Reference numbers, 20 000 requests per level on a 12th Gen i7-12800H:

| Concurrency | `kestrel` | `inproc` | | `kestrel` p50 / p99 | `inproc` p50 / p99 |
|---|---:|---:|---|---:|---:|
| 1 | 5 500 rps | 573 442 rps | 104x | 180 / 351 µs | 0 / 2 µs |
| 8 | 54 971 rps | 3 254 679 rps | 59x | 134 / 288 µs | 1 / 8 µs |
| 64 | 74 906 rps | 5 131 626 rps | 69x | 734 / 2 605 µs | 1 / 12 µs |

**Capacity is not this framework's problem.** Throughput plateaus near 75 000 rps
with zero errors, which is orders of magnitude more than a desktop UI asks for.
The tail is: at concurrency 1, over HTTP, the worst single request in a run was
4.4 ms. On a UI that is the number a person perceives.

And the dispatch cache against what it replaced, same harness:

| Concurrency | throughput (cached → remap) | p99 (cached → remap) | Gen0 per 20k |
|---|---:|---:|---:|
| 8 | **54 971 → 44 168 rps** | **288 → 779 µs** | 16 → 23 |

At concurrency 1 the two are indistinguishable, because HTTP dominates
completely. That is the honest framing for every micro-optimisation in this
repository: the transport is heavy enough to mask them until either concurrency
or a transport change exposes them.

## `host` — time to ready, and working set

A per-process property, which BDN's in-process iteration model cannot isolate,
so each flavour runs in its own process invocation.

| | |
|---|---|
| `full` | `WebApplication.CreateBuilder` plus the default logging providers — what `PhotinoServer.CreateStaticFileServer` did |
| `full-nolog` | the same builder, providers cleared |
| `slim` | `CreateSlimBuilder`, providers cleared — what `NetVueStaticFileServer` ships |

Three interleaved runs, 4 000 requests each:

| | ready | per request | working set |
|---|---:|---:|---:|
| `full` | 219–352 ms | 317–642 µs | 76–83 MB |
| `full-nolog` | 147–421 ms | 200–481 µs | 74–81 MB |
| `slim` | **145–215 ms** | **224–294 µs** | **71.6–72.0 MB** |

The per-request timings are noisy on a Windows loopback and the ranges overlap;
their ordering held on every run, and the working set is stable and clear.

## Reading these numbers honestly

- **Not run by CI on every push.** They take minutes, and their absolute values
  move with whatever else the machine is doing. The `Probes` workflow runs them
  on demand.
- **Compare within one sitting.** A number from today against one from last week
  is comparing two machine states, not two implementations. Every comparison in
  this file comes from interleaved runs.
- **The allocation and working-set columns are deterministic; the timings are
  not.** Where a conclusion rests on a timing, it rests on the ordering holding
  across repeats, and this file says so.
