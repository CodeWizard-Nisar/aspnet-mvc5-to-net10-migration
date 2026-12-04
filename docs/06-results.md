# 06 - Measurements

Every number here was measured on this repository's code. Nothing is estimated, and where a measurement does not
support the conclusion people usually want from it, that is said rather than glossed.

Raw output is committed next to this file so the tables can be checked:
[`results/load-release.txt`](results/load-release.txt), [`results/coldstart-release.txt`](results/coldstart-release.txt),
[`results/session-cost.txt`](results/session-cost.txt), [`results/micro-release.md`](results/micro-release.md).

## Read this before the numbers

**The legacy app was hosted on Mono, not IIS.** `Legacy.Web` targets .NET Framework 4.8 and is meant to run on IIS; this
whole repository was developed and measured in a Linux container, where the legacy app runs on Mono 6.8 behind nginx
(see [../tools/linux/README.md](../tools/linux/README.md)). Mono is an independent reimplementation of `System.Web` with
its own performance characteristics.

So: **the legacy-versus-modern throughput figures below are not a verdict on .NET Framework.** They measure Mono. The
real comparison needs one command on a Windows machine, and the harness is written to make that a one-liner. Until then,
treat the legacy column as "an old stack on a stand-in host" and read the parts that *are* sound:

| Measurement | Sound here? |
|---|---|
| Gateway (proxy) overhead | **Yes** — both sides are .NET 10 on the same host |
| Shared-session cost per request | **Shape yes, absolute no** — the session server is the Mono-hosted legacy app |
| Modern.Web throughput and latency | **Yes**, for this hardware |
| Cold start, .NET 10 processes | **Yes** |
| Memory, .NET 10 processes | **Yes** |
| Micro-benchmarks | **Yes** — all on .NET 10 |
| Legacy vs modern throughput | **No** — Mono, not IIS |

### Method

- **Host**: 4 logical cores (Intel Xeon 2.10GHz), 16 GB, Linux container. The load generator, both web apps, the gateway
  and SQL Server all share those 4 cores, so absolute throughput is a property of this box. Comparisons made *within the
  same round* are the meaningful part.
- **Release builds throughout.** An earlier pass used Debug builds; those numbers were discarded rather than published,
  because a performance claim from a Debug build is not a claim.
- **`wrk`** at 8 concurrent connections, 15 s per measurement, 5 s warm-up, **5 repeats**, closed loop. Percentiles come
  from `wrk`'s own latency histogram, so these are "p95 at 8 concurrent clients", not a fixed-rate test.
- **Round-robin order**: each repeat measures all three targets for one endpoint back to back. A first attempt ran each
  target as a block and produced the gateway appearing *faster* than talking to the same app directly — an impossibility
  that was pure warm-up artifact. Ordering was the fix.
- **Identical data**: the database is reset to the fixed Phase 2 seed once, before anything is measured, and every
  measured endpoint is a read-only GET. A checksum over every table is taken before and after the whole run; it matched,
  so all three targets measured byte-identical data.
- **Every non-200 fails the run.** An unauthenticated admin endpoint is very fast and completely meaningless; the
  reporter counts status codes and the harness refuses a run that saw any non-200.

Reproduce with:

```bash
CONFIG=Release tools/bench/bench.sh
```

## Throughput and latency

Median of 5 runs, 8 concurrent connections. All endpoints return the same JSON from both apps (Phase 2's snapshots
prove it), so this is the same work done by two stacks.

| endpoint | legacy (Mono) rps | legacy p95 | Modern.Web rps | Modern p95 | via gateway rps | gateway p95 |
|---|---|---|---|---|---|---|
| `/Admin` (dashboard, several queries + raw SQL) | 91 | 244 ms | 790 | 15.1 ms | 762 | 16.0 ms |
| `/Talks` (20 rows + seat counts) | 139 | 648 ms | 1594 | 8.2 ms | 1389 | 9.3 ms |
| `/Attendees` (paged, correlated sub-select) | 103 | 475 ms | 832 | 16.0 ms | 769 | 17.3 ms |
| `/Registrations/Details/1` (three Includes) | 183 | 804 ms | 2174 | 6.5 ms | 1926 | 7.1 ms |

Also recorded: **193 socket-level errors** across the legacy runs (connections refused or reset mid-run), against **0**
for Modern.Web and 0 through the gateway. The Mono/FastCGI host was saturated at 8 concurrent connections; its p95 of
244–804 ms is queueing, not work.

The ratio is 8–12× on throughput. **It is not reportable as ".NET 10 is 9× faster than .NET Framework"**, for the reason
in the preamble. What it does show is that the migrated stack is nowhere near its limits on the same box and the same data.

## Gateway overhead — the sound comparison

Both sides are .NET 10 on the same host, measured in the same round, so this one needs no caveat. It is the price of the
strangler arrangement itself: one extra hop for every request.

| endpoint | p50 added | p95 added | throughput |
|---|---|---|---|
| `/Admin` | +0.3 ms | +0.9 ms | −4% |
| `/Talks` | +0.7 ms | +1.1 ms | −13% |
| `/Attendees` | +0.8 ms | +1.3 ms | −8% |
| `/Registrations/Details/1` | +0.5 ms | +0.5 ms | −11% |

**Under a millisecond at p95, and 4–13% of throughput.** The percentage is largest on the *cheapest* endpoint, which is
the expected shape: the hop is a fixed cost, so it matters most where there is least work to dilute it. For a migration
that can move a page between runtimes by changing one setting, sub-millisecond latency is a good trade; for an endpoint
whose own work is a millisecond, the proxy is a third of the cost and worth removing once nothing needs it.

## The shared session is the real cost of the transition

While the login page still lives on `Legacy.Web`, every admin request served by `Modern.Web` must fetch the visitor's
session from the legacy app **over HTTP, synchronously, before authentication can run**
([05-strangler.md](05-strangler.md)). Same endpoint, same app, two configurations:

| configuration | rps | p50 | p95 |
|---|---|---|---|
| A — Modern's own cookie, no session fetch | 1765 | 4.3 ms | 7.3 ms |
| B — legacy session fetched on every request | 445 | 17.5 ms | 27.6 ms |
| C — the legacy session endpoint alone | 510 | 15.2 ms | 22.9 ms |

**The shared session costs ~13 ms at p50 and ~20 ms at p95, and cuts throughput by about 4×.** Comparing B with C shows
where it goes: essentially all of it is the legacy endpoint's own latency, and B's ceiling (445 rps) sits just under what
the session endpoint alone can serve (510 rps). The modern app is not the bottleneck; **it is pinned to the speed of the
app it is replacing.**

The absolute figures are Mono's, and on IIS the session endpoint would very likely be much faster. The architectural
point survives the caveat, because it is not about Mono:

1. **Shared session is a transition cost, not a destination.** It should be switched off as soon as the login page moves
   (`Auth:AcceptLegacySession=false`), which is exactly what the sequencing rule in Phase 5 already requires.
2. **Fetch it only where it is needed.** This is why the adapter is configured per endpoint rather than globally: with
   the switch off, only the diagnostics page asks for it, and the other pages pay nothing.
3. **It is a hard dependency while it is on.** If the legacy app is slow or down, migrated pages are slow or down too,
   which is the opposite of what "already migrated" suggests.

Reproduce with `tools/bench/session-cost.sh`.

## Cold start

Measured as **process start → login → dashboard returns 200**, which is the whole cost a first visitor pays: runtime
start, JIT, DI and route building, the EF6 model build, connection pool, and the first query. Measuring a trivial
endpoint instead would flatter everything and hide the EF6 model build, which dominates. Median of 4.

| process | cold start | runs |
|---|---|---|
| Gateway (YARP, no database) | **683 ms** | 683, 682, 657, 747 |
| Modern.Web (.NET 10) | **2307 ms** | 2648, 2267, 2327, 2287 |
| Legacy.Web (net48 on Mono) | **3239 ms** | 3387, 3259, 3133, 3218 |

The gateway starts in well under a second because it touches no database; the two application processes are dominated by
EF6 building its model and the first query, not by the runtime.

## Memory

Resident set size after the full load run:

| process | RSS |
|---|---|
| Gateway (YARP) | 124 MB |
| Modern.Web (.NET 10) | 241 MB |
| Legacy.Web (net48 on Mono) | 422 MB |

Server GC on .NET 10 trades memory for throughput, so 241 MB is a configuration choice as much as a measurement. The
legacy figure is Mono's allocator, not .NET Framework's.

## Micro-benchmarks

BenchmarkDotNet, .NET 10, full results in [`results/micro-release.md`](results/micro-release.md).

These exist to check two specific decisions, not to produce a league table.

### What preserving the legacy JSON format costs

Phase 5 chose Newtonsoft with explicit settings because it is the only option that reproduces `JavaScriptSerializer`'s
bytes (PascalCase, `"\/Date(ms)\/"`, integral decimals with no decimal point). `System.Text.Json` is faster on .NET 10
but writes a *different wire format*, so adopting it would break every existing caller.

Serializing the `/Talks` payload (20 rows), mean of many iterations:

| serializer | mean | vs shipped | allocated |
|---|---|---|---|
| **Newtonsoft, legacy shape (shipped)** | **14.80 µs** | 1.00× | 20.2 KB |
| Newtonsoft, default settings (wrong bytes) | 13.48 µs | 0.92× | 19.0 KB |
| System.Text.Json, defaults (wrong bytes) | 6.84 µs | 0.46× | 7.7 KB |

`System.Text.Json` is **2.2× faster and allocates 2.6× less** — and writes camelCase names with ISO 8601 dates, so it
is not a drop-in option. Reproducing the legacy bytes costs **8 µs per response** over that faster default.

Put against the request it lives in: `/Talks` has a measured p50 of **4.7 ms**, so those 8 µs are about **0.17% of the
request**, and the whole serialization step about 0.3%.

The cost of compatibility is visible but it is microseconds against a request that spends milliseconds in the database:
at `/Talks`'s measured 1594 rps the serializer is a small fraction of the request. **That is the justification for the
choice**: a breaking change to every client, to save time that the database dwarfs, would be a bad trade. Once no caller
depends on the old shape, switching is a one-line change in `LegacyJson`.

### Where request time does not go

| operation | mean | allocated |
|---|---|---|
| `TalkRules.Validate` (5 talks selected of 20: capacity, overlap, limit) | 268 ns | 552 B |
| `ReferenceCodes.Next` | 66 ns | 128 B |
| `TicketRules.IsEduEmail` | 16 ns | 40 B |
| `TalkRules.Overlaps` | 7.5 ns | none |

The shared business rules — the multi-targeted code that is the whole point of Phases 3 to 5 — are nanoseconds. The
migration's performance story is entirely about the host, the data layer and the session hop; the rules themselves are
free, and tuning them would be pointless.

## A measurement that was nearly published as a result

The first micro-benchmark run reported `NA` for every benchmark and **exited 0**. BenchmarkDotNet locates the project by
searching for a `.csproj` matching the *assembly* name, and the project had an `<AssemblyName>` override, so the
generated harness never built. "No result" and "success" looked identical from the outside. The project file now carries
a comment explaining why it must not set `AssemblyName`, and the run is only trusted when the output says
`executed benchmarks: N` with N greater than zero.

That is the same failure mode the whole phase is written against: a number that looks authoritative and measures nothing.

## What is still unverified

| Not verified | Why it matters |
|---|---|
| Any legacy figure on **IIS / .NET Framework on Windows** | Makes the headline legacy-vs-modern comparison real rather than indicative |
| The shared-session cost with the session server on IIS | The 13 ms is Mono's; IIS would likely be materially lower |
| Behaviour above 8 concurrent connections | This box saturates; a real capacity curve needs more cores and an off-box load generator |
| Anything over time (leaks, GC behaviour under sustained load) | Runs here are 15 s; a leak needs hours |
| Write throughput | Every measured endpoint is a read; the registration path writes and holds seats |

On Windows, run the same harness against IIS and the legacy column becomes a genuine comparison:

```bash
CONFIG=Release CONFREG_BASE_URL=http://localhost:5080 tools/bench/bench.sh
```
