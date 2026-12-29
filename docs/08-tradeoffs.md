# 08 - Trade-offs

Every decision below was a choice between defensible options. This is the document I would want to read before trusting
somebody else's migration repository, because it is where the "it depends" lives.

It is organised by how much it should influence you:

1. **Engineering trade-offs** — real decisions, with the conditions under which I would decide the other way.
2. **Smaller deliberate choices** — defensible, lower stakes.
3. **Wrong on purpose** — the Phase 1 anti-patterns, and which of them are still unfixed.
4. **Demo shortcuts that must not be copied** — would be negligent in production.
5. **What a real engagement would add** — honestly missing, not hidden.

---

## 1. Engineering trade-offs

### 1.1 EF6 kept through the migration; the ORM moved last, and only partly

**Decision.** Phases 3 to 6 ran entirely on EF 6.5, including on .NET 10. Only Phase 7 moved one bounded context to
EF Core, and even then only the parts whose runtime had already moved.

**Why.** Moving runtime and ORM together changes two things at once: the host, and query translation, change tracking,
lazy loading and SQL generation. When a characterization test then fails you cannot tell which move broke it — and this
codebase leans on exactly the EF6 behaviours that differ most (lazy-loaded proxies, re-`Attach` of detached entities,
string-based `Include`). EF 6.5 supporting .NET 10 is what made "runtime first, ORM later" available at all.

**What it cost.** Carrying EF6 into the new stack means `System.Data.SqlClient` alongside `Microsoft.Data.SqlClient`,
hence **two connection pools** in one process (the suspected cause of the worst-case latency residue in
[07-efcore.md](07-efcore.md)). It also meant two mapping definitions for the same entities during Phase 7, and the
discipline of a `SaveChanges` guard to keep two write models apart.

**When I would choose differently.** If the application were small enough to convert in one sitting, or if it used EF6
plainly (no detached re-attach, no lazy loading across layers), I would move runtime and ORM together and save a phase.
If the app were on EF 6.1 or earlier, or on ObjectContext/EDMX, I would have to go to EF Core sooner because those do
not run on .NET 10 — the sequencing here is a luxury that EF 6.5 bought.

### 1.2 `Legacy.Web` runs on IIS and Windows; it was never containerised

**Decision.** The legacy app stays a .NET Framework 4.8 site on IIS. No Windows containers, no attempt to make it
portable.

**Why.** It is being retired. Containerising a dying app buys a nicer deployment story for code scheduled for deletion,
and Windows containers are large, slow to pull, and a separate operational skill set. The budget went to moving pages
off it instead.

**What it cost.** A sharp split in the development experience: the .NET 10 projects run anywhere, the legacy app needs
Windows. Everything in this repository was developed on Linux, so the legacy app ran under a **Mono test harness** —
which is why Phase 6's legacy-versus-modern numbers are not a verdict on .NET Framework, and why the first real IIS run
immediately surfaced a routing bug (`UrlRoutingModule`, see [00-setup.md](00-setup.md)) that the Linux host could never
have caught. **Five separate Windows-only defects surfaced only once the app ran on real IIS**, none of which the
Linux harness could reproduce.

The fifth is the clearest illustration of the gap, and it was found by the Windows CI job rather than by hand. Under
IIS Express every request returned HTTP 500:

```
Could not load file or assembly 'Microsoft.Extensions.Logging.Abstractions, Version=8.0.0.2' ...
The located assembly's manifest definition does not match the assembly reference.
```

.NET Framework binds strong-named assemblies by **exact** version. The packages that arrived with SystemWebAdapters
bring the whole `Microsoft.Extensions.*` family, and their servicing revisions do not agree with one another: the app
is compiled against `Logging.Abstractions` 8.0.0.2 and the build copies 8.0.0.3 into `bin`. On .NET Core that
difference does not exist — it rolls forward. Here it takes the application down completely, and:

- the build is clean, with zero warnings, even with `-warnaserror`;
- Mono does not enforce exact binding, so **the full 101-test characterization suite passed** against a stack that was
  dead under real IIS;
- the only symptom is a 500 on every page, which looks like a database or configuration problem.

Of the 59 strong-named assemblies deployed with the app, **52 had no binding redirect at all**, and checking the 7
that did exist found 2 that had silently drifted as package versions moved. Keeping several dozen redirects correct by
hand is a real, recurring tax on running modern libraries under .NET Framework — one that rarely appears on a
migration estimate. It is now checked by tests
([tests/Legacy.Views.Tests/BindingRedirectTests.cs](../tests/Legacy.Views.Tests/BindingRedirectTests.cs)) that read
`Web.config` and `bin` together, because the failure is invisible to every other safety net here.

The honest conclusion is narrower than "Mono is a reasonable stand-in": it is a reasonable stand-in **for behaviour**,
and no stand-in at all **for hosting and assembly loading**. A green suite against it says the migration is correct,
not that the app will start.

**When I would choose differently.** If the legacy app had years left, or if the team had no Windows build agents, I
would containerise it: a Windows container in CI would have caught the IIS routing bug on the first push. If I were
doing this again with a Windows machine available, I would run the characterization suite against IIS from Phase 2
onward rather than treating Windows as a final verification step.

### 1.3 The front end was left alone, and the wire format frozen

**Decision.** No HTML or JavaScript was modernised. `Modern.Web` reproduces the legacy JSON **byte for byte** —
PascalCase names, `"\/Date(ms)\/"` dates, integral decimals without a decimal point — using Newtonsoft with explicit
settings instead of the faster `System.Text.Json`.

**Why.** The front end is how you prove the migration was invisible. If the HTML and the JSON do not change, the
36 snapshot files are a real safety net, and a page can move between runtimes without anyone noticing. Rewriting the UI
at the same time would have destroyed that signal exactly when it was most useful.

**What it cost.** Measured in Phase 7's micro-benchmarks: compatibility costs **8 µs per response** against
`System.Text.Json`, about 0.17% of a `/Talks` request. It also means the modern app carries Newtonsoft, and that a
latent legacy quirk (dates with no timezone offset, assuming the server is UTC) is now a *deliberate*, tested
behaviour rather than an accident.

**When I would choose differently.** If the clients were all internal and could be changed in lockstep, I would switch
to `System.Text.Json` and camelCase in one coordinated release and delete `LegacyJson`. The one thing I would not do is
change the format *during* the migration, while the snapshots are the only thing standing between me and a silent
regression.

### 1.4 `Legacy.Web` is an SDK-style project, which is not how System.Web apps normally look

**Decision.** The net48 web project uses the modern SDK-style `.csproj` rather than the classic web-application format.

**Why.** It builds with `dotnet build` on Linux CI, so the legacy app is compiled and its views parsed on every push,
in an environment with no Visual Studio and no Windows.

**What it cost.** Visual Studio does not recognise it as a web project, so there is no F5 or IIS Express profile, and
running it means invoking IIS Express by hand. That bites on the very first run, and `docs/00-setup.md` exists
largely because of it. Razor views are also not compiled at build time, so a view error surfaces at first request.

**Revisited, and the conclusion changed.** An earlier version of this document said the CI convenience was worth less
than the developer-experience cost and that I would reverse this one. Examining what reversal would actually cost
changed the answer: a classic-format project **cannot be built by `dotnet build` at all** — it needs MSBuild with
Visual Studio's web targets. `tools/linux/host-legacy.sh` builds this project to host it on Mono, and the 101-test
characterization suite runs against that host. Converting would therefore make the repository's main safety net
unrunnable on anything except a Windows machine with Visual Studio installed, including in CI.

So the format stays, and the two costs were closed directly instead:

- **Views:** `tests/Legacy.Views.Tests` parses every `.cshtml` with the same Razor engine MVC 5 uses, naming the file
  and line of any syntax error. That is the protection build-time view compilation would have given, on any OS, in
  under a second.
- **Running and debugging:** documented in [00-setup.md](00-setup.md) — start it under IIS Express, then
  *Debug → Attach to Process*. Breakpoints work; what is missing is the F5 button, not the ability to debug.

**When I would still choose differently.** If the team never built outside Visual Studio on Windows, the classic format
would be the better fit and nothing of value would be lost. And if F5 specifically mattered, a second classic-format
project file beside this one would provide it — at the price of two file lists to keep in step, which is a real
maintenance trap for one application.

### 1.5 Shared session via `SystemWebAdapters`, read-only and per endpoint

**Decision.** The legacy app owns session; the modern app fetches it over HTTP, **read-only**, and only for endpoints
that ask.

**Why.** It is the only option that keeps a half-migrated admin portal working without changing the legacy app's session
model. Read-only means the modern app never takes the write lock on the legacy side, so it cannot corrupt legacy state.
Per-endpoint means pages that do not need session do not pay for it — which matters, because Phase 6 measured the cost
at **~13 ms at p50 and roughly 4× throughput**, with the modern app pinned to the speed of the app it is replacing.

**What it cost.** A synchronous network call on the hot path, a hard runtime dependency on the app being replaced, and a
configuration surface where five of six requirements fail *silently* ([05-strangler.md](05-strangler.md)).

**When I would choose differently.** If the session contents were small and non-secret, a signed cookie shared between
the apps would avoid the network hop entirely. If sessions were already in SQL Server or Redis, both apps could read the
store directly and skip the adapters. I would reach for `SystemWebAdapters` specifically when session is in-process and
the legacy app must not be touched — which was the case here, and is the common case.

### 1.6 Characterization tests are black-box HTTP, not unit tests

**Decision.** 101 tests that speak HTTP to a base URL and SQL to the database, referencing **no** ConfReg assembly.

**Why.** Tests that reference `ConfReg.Legacy.*` types cannot survive the move to ASP.NET Core, and a safety net that
has to be rewritten mid-migration is not a safety net. These same tests, unchanged, ran against the all-legacy app, a
half-migrated portal, the fully migrated portal, and both ORMs.

**What it cost.** They need a running app and a real database, so they are slow (~90 s) and cannot run in a plain unit-
test CI job. They also test *behaviour*, not units, so a failure says "the dashboard JSON changed", not which method
changed it. And snapshot tests are brittle by design: a form default derived from the clock broke one of them a day
after it was recorded.

**When I would choose differently.** For a greenfield codebase, unit tests at the seams, every time. Characterization
tests are a tool for code you do not understand and must not break; they are not a general testing strategy.

### 1.7 Security was fixed in the legacy app too, not only the new one

**Decision.** The global authorization filter (BASELINE-PROBLEM #6) was added to `Legacy.Web` as well as `Modern.Web`,
in Phase 5.

**Why.** During a strangler migration pages move one at a time. Securing only the migrated ones would leave the rest
open and make "migrated" and "secured" the same decision — so rolling a page back would also roll back its security.
With both apps secured, every topology behaves identically, which is also why the same tests pass against all three.

**What it cost.** Work on an application scheduled for deletion, and a deliberate behaviour change partway through a
migration whose whole premise is *not* changing behaviour. Five characterization tests had to be reversed, which is
exactly the kind of change this project is otherwise designed to prevent.

**When I would choose differently.** Essentially never. If a security hole is reachable in production, "it is in the old
app" is not a reason to leave it. The only question is whether to fix it before the migration starts rather than during.

### 1.8 Gateway routing is configuration plus a restart, not hot reload

**Decision.** `Migration:Pages:<Page>=Legacy|Modern`, read at start-up. YARP supports config reload; this does not use it.

**Why.** Moving a page between runtimes is a deployment decision. A restart leaves a record, and the gateway can refuse
an unsafe combination at start-up — which it does, for the case where `Account` has moved but another admin page has not.

**What it cost.** A cut-over or rollback needs a gateway restart, so it is not instant, and in a multi-instance
deployment it becomes a rolling restart.

**When I would choose differently.** If cut-overs needed to be per-user or percentage-based (canarying a page to 5% of
traffic), hot reload and a real feature-flag service would be necessary. For "move a page, watch it, move it back if
it is wrong", a restart is fine and the audit trail is worth more.

---

## 2. Smaller deliberate choices

| Decision | Instead of | Why | Cost |
|---|---|---|---|
| Hand-written composition root in `Legacy.Web` | A DI container | Every added assembly on .NET Framework is a potential binding redirect, and the graph fits on one screen | Manual wiring to maintain; no scoped lifetimes |
| `Jobs.Worker` uses Quartz's in-memory store, single instance | Clustered `AdoJobStore` | No scheduler tables to maintain; every job is idempotent, so a second instance is wasteful rather than harmful | Two workers double the work; a missed window is only recovered by the misfire policy |
| Confirmation emails claimed with one atomic `UPDATE` | A queue, or a transaction per batch | Exactly-once with no extra infrastructure, and it survives overlapping runs | A crash between claim and send loses that one email until the claim is released |
| Entities shared between both ORMs, mapped fluently | Separate entity classes per ORM | One set of classes serves both ORMs on both runtimes | The entities cannot use EF Core mapping attributes, and that constraint is invisible unless you read the context |
| `ITalkStore` / `IRegistrationReader` return entities | DTOs at the boundary | Minimal change to callers; the view models already exist a layer up | Entities leak past the data layer; callers can touch a navigation that was not loaded |
| Capacity rules live in pure static classes | A domain service with injected dependencies | Trivially testable, and measured at 7–268 ns, so they are free | Nowhere to put a rule that needs I/O |
| Seed data is deterministic (`Random(42)`) | Random or production-shaped data | Byte-identical snapshots on every machine | Not representative: 200 attendees, no skew, no awkward Unicode |
| `Setting` table added, plus `Registration.ConfirmationSentUtc` | Sticking to the brief's entity list | The admin Settings page and an idempotent email job need somewhere to put state | Deviates from the specification, so both are called out in [01-baseline.md](01-baseline.md) |

---

## 3. Wrong on purpose

Phase 1 was built with ten specific anti-patterns, each tagged `BASELINE-PROBLEM #n` in the code. **Nine are fixed**;
the remaining one is `Global.asax`, which stays because `HttpApplication` is how .NET Framework starts a web app, and
goes when `Legacy.Web` does. Status table: [01-baseline.md](01-baseline.md).

Seven further problems were found while writing it and recorded rather than quietly fixed (the "E list"). Where they
stand now:

| | Problem | Status |
|---|---|---|
| E1 | Last-seat race: capacity check and insert are separate statements | **Open.** Needs a transaction with the right isolation level, or a unique constraint plus retry. A data-layer change, and Phase 7 moved the ORM, not the locking |
| E2 | Stale session entity overwriting a fresher row | Fixed in Phase 5 (the row is the truth; paying an expired hold is refused and refunded) |
| E3 | Session id not regenerated at login | **Open on the legacy side.** Fixed on the modern side, which issues a fresh cookie per sign-in |
| E4 | Open redirect via `returnUrl` | Fixed in Phase 5 (local URLs only) |
| E5 | No clock abstraction | **Open.** `DateTime.UtcNow` inline, so tests back-date rows instead of moving time. Cheap to fix, never needed for a phase's goal |
| E6 | JSON shape an accident of `JavaScriptSerializer` | Now a tested contract (`LegacyJson`) rather than an accident |
| E7 | A `DbContext` per call | Partly: it goes through an injected factory now, and EF Core's is pooled. Still a context per unit of work, which is correct |

Two more gaps worth naming, both still open:

- **No role checks anywhere.** `Staff` can do everything `Admin` can, in both apps. The modern side now carries a role
  claim, so it is one authorization policy away; the legacy side would need the filter extended.
- **No antiforgery tokens** on the modern admin forms. The legacy app has none, and adding them would change the HTML
  that the Phase 2 snapshots pin. `SameSite=Lax` cookies are a partial defence. This is the clearest example of the
  migration's own safety net holding a security improvement back, and it should be the first thing done once
  `Legacy.Web` is retired.

**A warning about reading this repository:** it contains bad code on purpose, in a stack where that bad code was once
idiomatic. Everything deliberate is tagged and explained, but anyone copying from `src/Legacy.Web` should check whether
they are copying the problem or the fix.

---

## 4. Demo shortcuts that must not be copied

| Shortcut | What production needs |
|---|---|
| **Stub payment gateway** (`PaymentGateway`): a card ending `0002` is declined, nothing is ever charged | A real provider, idempotency keys, webhook reconciliation, and a settlement story. Never a bare synchronous call |
| **File-based email** (`FileEmailSender` writes `.eml` to disk) | A real sender behind `IEmailSender`, with bounce handling and a suppression list |
| **Made-up secrets committed** in `config/secrets.config.example` and the compose file | A secret store. The example file exists so the demo runs; every value is fake and labelled, and real secrets never belong in a repository, however "throwaway" |
| **Mono shims** (`tools/linux/MonoShims`, Cecil-patched adapter assemblies) | Nothing: this is a Linux test harness standing in for IIS. It patches a *copy* under `bin/`, is never deployed, and is documented in [../tools/linux/README.md](../tools/linux/README.md) |
| **Four `SystemWebAdapters` DI registrations removed, and its assemblies dropped as MVC application parts**, so the package starts on .NET 10 at all | A package release that targets .NET 10 properly: its own net10.0 build references a type .NET 10 removed. The workaround throws loudly if the package's shape changes, but it is surgery on someone else's registrations and the most fragile thing in the repo |
| **`CS0618` suppressed** for the obsolete session-server registration | The non-obsolete API, once it exposes session registration — it does not in 2.3.0 |
| **Cookies with `CookieSecurePolicy.SameAsRequest`**, no HTTPS, no HSTS | TLS everywhere, `Always`, HSTS, and a reverse proxy that terminates it |
| **`sa` as the database login** | A least-privilege account per application; the strangler arrangement would want separate logins per app to make the data boundary enforceable |

---

## 5. What a real engagement would add

Honestly absent, in the order I would add them:

1. **CI.** There is no pipeline. The build and all four suites run from the command line; nothing enforces it on push.
   A Windows job running the characterization suite against IIS would have caught every one of the Windows defects
   that instead turned up by hand.
2. **Observability.** `Jobs.Worker` has Serilog and health endpoints; the web apps have almost nothing. No distributed
   tracing across the gateway hop, which is exactly where a strangler migration goes wrong, and no alerting on the
   session-fetch latency that Phase 6 showed dominates a half-migrated request.
3. **Role-based authorization and antiforgery**, as above.
4. **A capacity story.** Phase 6 measured 8 concurrent connections on a shared 4-core box with the load generator
   on-board. That is enough to compare two configurations and nowhere near a capacity curve.
5. **Write-path and soak testing.** Every measured endpoint is a read. The registration path writes and holds seats, and
   nothing here has run for longer than 15 seconds, so leaks and GC behaviour under sustained load are unknown.
6. **Backup, restore and a rollback rehearsal for the database.** Page routing is reversible; a schema change is not, and
   nothing here has exercised that.
7. **Zero-downtime deployment.** Both apps are started by hand or by a script. No blue/green, no draining, no readiness
   gate on the gateway.

---

## The one I expected to reverse, and did not

Section 1.4, the SDK-style legacy project, was listed here as the decision I would undo. Costing the reversal properly
changed the conclusion: the classic project format cannot be built by `dotnet build`, so switching would have taken the
characterization suite — the thing the whole repository is built around — off every machine without Visual Studio,
including CI. The format stayed and its two costs were closed directly instead (a Razor parse test, and a documented
attach-to-process workflow).

The general lesson is the one decision **1.2** arrives at from another direction: **when an application can only really
run on one platform, test it there from the start, rather than making the code portable enough to compile somewhere
else and calling that verification.** Four Windows-only defects got through because compiling on Linux was treated as
evidence that it worked. The fix for that is a Windows CI job, not a different project file — which is why CI is first
on the list in section 5 and not last.
