# aspnet-mvc5-to-net10-migration

[![CI](https://github.com/CodeWizard-Nisar/aspnet-mvc5-to-net10-migration/actions/workflows/ci.yml/badge.svg)](https://github.com/CodeWizard-Nisar/aspnet-mvc5-to-net10-migration/actions/workflows/ci.yml)
[![CI (Windows, IIS Express)](https://github.com/CodeWizard-Nisar/aspnet-mvc5-to-net10-migration/actions/workflows/ci-windows.yml/badge.svg)](https://github.com/CodeWizard-Nisar/aspnet-mvc5-to-net10-migration/actions/workflows/ci-windows.yml)

> **Status of the two badges.** The Linux workflow is green: the solution builds with warnings as errors, and the
> whole test suite runs — including the 101 characterization tests through the complete strangler stack (gateway +
> legacy wizard + migrated admin portal) on *both* ORM providers.
>
> The Windows workflow, which hosts the legacy app on **real IIS Express**, is currently red, and deliberately left
> that way rather than quietly scoped down. It was added precisely to catch what a Mono-based Linux host cannot, and
> it immediately earned its place by finding two application-breaking defects that every other check passed over —
> 52 missing assembly binding redirects and a session module registered with a `preCondition` that stopped IIS
> serving the shared-session endpoint. Both are fixed; see
> [docs/08-tradeoffs.md](docs/08-tradeoffs.md#what-it-cost).
>
> What remains open: under real IIS the legacy public wizard throws `NullReferenceException` in
> `WizardSession.Load()`, and the shared-session endpoint returns 500 to the migrated admin pages. This is a genuine
> IIS-versus-Mono difference in how session state is made available to a request, not a CI configuration problem, and
> it is the next thing to fix. It is written down here rather than hidden because a red badge with a precise
> diagnosis is worth more than a green one that was arranged by testing less.

Migrating a legacy ASP.NET MVC 5 app to .NET 10 incrementally, with both
versions running behind a proxy while pages move across one at a time.

![Architecture](docs/architecture.svg)

## Background

.NET 8 went out of support on 10 November 2026. Plenty of production
systems are still on it, or still on .NET Framework, and most are too
large to rewrite. "Rewrite it in .NET Core" isn't something a business
can act on while the app is making money every day.

The alternative is a strangler-fig migration: old and new run at the same
time, and functionality moves across piece by piece. This repo works
through one.

## Scope

- Shared libraries multi-targeted to `net48` and `net10.0`, so both apps
  run the same business logic during the transition
- `System.Web` dependencies pulled out of business logic behind interfaces
- YARP plus `Microsoft.AspNetCore.SystemWebAdapters` for shared session
  state across the two runtimes
- Background jobs moved to a Worker Service first, as the lowest-risk step
- Characterization tests written before any code changed
- EF6 kept through the migration, with one bounded context moved to
  EF Core afterwards

## The sample app

ConfReg, a conference registration system. Four-step public registration
wizard, admin portal, three background jobs. Small, but it has the things
that make real migrations painful: state held in Session, a 30-minute
payment hold, seat capacity rules, and config spread through the codebase.

## Known problems in the baseline

The legacy app is built with the defects these codebases actually have:

| Problem | Where |
|---|---|
| `HttpContext.Current` inside business logic | `Shared.Domain` |
| Whole EF entities stored in Session | Registration wizard |
| `ConfigurationManager` reads scattered throughout | Everywhere |
| Secrets in plain text in Web.config | `Legacy.Web/Web.config` |
| No `[Authorize]`; login check in `_Layout.cshtml` | Admin portal |
| Reversible password encryption | `AdminUser` |
| Connections opened and never closed | `Shared.Data` |
| No tests | Whole solution |

Several more turned up during the build rather than being planned, including
an auth check that only runs when a Razor layout renders, and a race on the
last available seat. Those are listed separately in
[docs/01-baseline.md](docs/01-baseline.md).

## Phases

| Phase | What | Docs |
|---|---|---|
| 1 | Baseline legacy application | [01-baseline](docs/01-baseline.md) |
| 2 | Characterization tests | [02-tests](docs/02-tests.md) |
| 3 | Multi-target the libraries, remove System.Web | [03-libraries](docs/03-libraries.md) |
| 4 | Background jobs to a Worker Service | [04-jobs](docs/04-jobs.md) |
| 5 | Strangler-fig migration of the web tier | [05-strangler](docs/05-strangler.md) |
| 6 | Benchmarks | [06-results](docs/06-results.md) |
| 7 | EF6 to EF Core, one bounded context | [07-efcore](docs/07-efcore.md) |

## Results

Measured on a 4-core Linux container, Release builds, identical seeded data, full method and raw output in
**[docs/06-results.md](docs/06-results.md)**.

| | Legacy.Web (net48 **on Mono**) | Modern.Web (.NET 10) |
|---|---|---|
| `/Talks` throughput | 139 rps | **1594 rps** |
| `/Talks` p95 | 648 ms | **8.2 ms** |
| `/Admin` p95 | 244 ms | **15.1 ms** |
| cold start to first dashboard | 3.24 s | **2.31 s** |
| memory after load | 422 MB | 241 MB |
| socket errors under load | 193 | **0** |

**The legacy column is Mono, not IIS**, so it is not a verdict on .NET Framework; the harness turns that into a real
comparison with one command on Windows. The figures that need no such caveat:

- **The YARP gateway costs under 1 ms at p95** (+0.3 to +1.3 ms) and 4–13% of throughput — the price of being able to
  move a page between runtimes by changing one setting.
- **Shared session is the expensive part of the transition**: while login still lives on the legacy app, fetching the
  session over HTTP on every request costs ~13 ms at p50 and cuts throughput ~4×, and the migrated app is pinned to the
  speed of the app it is replacing. It is switched off as soon as the login page moves.
- **The shared business rules are free** — nanoseconds — so the performance story is about the host and the data layer,
  never the rules.
- **Moving a bounded context from EF6 to EF Core did not move the benchmark** (Phase 7). The first run said EF Core was
  9–19% slower; that was a misconfiguration of mine, and fixing it closed the gap entirely.

## Running locally

Full instructions, including IIS troubleshooting: **[docs/00-setup.md](docs/00-setup.md)**.

The quickest look, on Windows, with no IIS needed (the admin portal is the part that has been migrated, so it runs on
.NET 10; you only lose the public wizard):

```powershell
.\tools\windows\run-stack.ps1 -SkipLegacy
```

Everything, including the public wizard on .NET Framework 4.8 under IIS Express:

```powershell
.\tools\windows\run-stack.ps1
```

Then browse <http://localhost:5000> — the gateway is the only address a user should use. `/gateway/routes` shows which
app owns each page, and `Migration:Pages:<Page>=Legacy|Modern` moves a page across or back.

On Linux or macOS the .NET 10 projects run normally; `Legacy.Web` needs Windows, or the Mono test harness in
[tools/linux/README.md](tools/linux/README.md), which is a stand-in for IIS and not a deployment story.

## Tests

```bash
dotnet test tests/Legacy.Views.Tests  # every legacy Razor view parses (no infrastructure)
dotnet test tests/Strangler.Tests     # JSON wire format + migration routing table (no infrastructure)
dotnet test tests/Libraries.Net10     # the shared libraries on .NET 10, real SQL Server
dotnet test tests/Jobs.Worker.Tests   # the Worker hosted in-process
CONFREG_BASE_URL=http://localhost:5000 dotnet test tests/Characterization
```

CI runs all of this on every push and pull request: a Linux workflow (build with warnings as errors, then the suites,
then the whole strangler stack with the characterization suite on **both** ORM providers) and a separate Windows
workflow that hosts the legacy app on **real IIS Express** — the only environment that catches IIS-specific bugs, which
is why it has its own badge rather than being folded into the Linux result.

The characterization suite is the one that matters: the same 101 tests and the same 36 snapshot files pass against the
all-legacy app, against a half-migrated admin portal, and against the fully migrated one.

## Trade-offs

EF6 kept through the migration, and the ORM moved last. The legacy app left on IIS rather than containerised. The front
end and the JSON wire format frozen so the snapshots stayed meaningful. Shared session bought at ~13 ms a request.
Security fixed in the old app as well as the new one.

Each decision, the conditions under which I would decide the other way, the problems still open, the demo shortcuts that
must not be copied, and the decision I expected to reverse and did not: [docs/08-tradeoffs.md](docs/08-tradeoffs.md).
