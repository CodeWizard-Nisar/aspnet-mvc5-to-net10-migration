# 07 - EF6 to EF Core, one bounded context

Phase 7 moves **one** bounded context to EF Core 10 and leaves the rest on EF6, with both ORMs running against the same
tables in the same application. The interesting content is not the mapping; it is where the boundary had to be drawn,
and what the benchmark said after it was wrong once.

## Where the boundary is, and why it is there

| Data | ORM after Phase 7 | Why |
|---|---|---|
| **Talks** — read *and* write | **EF Core 10** | Only the admin portal touches Talks, and the admin portal is fully on .NET 10 (Phase 5) |
| **Registrations** — read | **EF Core 10** | Admin lists and detail screens, also .NET 10 only |
| **Registrations** — write | EF6 | The public wizard writes these, and it still runs on **.NET Framework 4.8**, where EF Core 10 cannot run at all |
| Attendees, Payments, AdminUsers, Settings | EF6 | Other aggregates; nothing in this phase needed them to move |

The second and third rows are the whole lesson of the phase. **The boundary was not chosen for tidiness; it is dictated
by the migration state.** `RegistrationService.PlaceHold` and `Pay` are used by the wizard, which Phase 5 deliberately
left on the old runtime, so their data access physically cannot move to EF Core until the wizard does. Talks had no such
constraint, so Talks moved completely.

That is a general rule worth stating plainly: **in a strangler migration, the ORM can only move for code paths whose
runtime has already moved.** Anyone planning "migrate the data layer" as a separate workstream from "migrate the apps"
has the dependency backwards.

## What had to change before the ORM could change

The real blocker was not EF6; it was the shape of the code. The capacity query used to be:

```csharp
public Dictionary<int, int> SeatsTaken(ConfRegContext ctx)   // EF6 type in a shared signature
```

No EF Core implementation can satisfy that, on any runtime. So Phase 7 begins by removing the ORM from the interface:

- `ITalkStore` — the capacity query, the schedule, find, add, update, delete
- `IRegistrationReader` — the admin list and detail reads

Both live in `Shared.Domain` and mention no ORM. There are two implementations of each: `Ef6TalkStore` /
`Ef6RegistrationReader` in `Shared.Data` (multi-targeted, so **Legacy.Web on .NET Framework still works**), and
`EfCoreTalkStore` / `EfCoreRegistrationReader` in the new `net10.0`-only `Shared.Data.EfCore`.

Which one a .NET 10 host uses is a setting, `Data:Provider` (`EfCore` by default, `Ef6` to roll back), for the same
reason page routing is a setting in Phase 5: an ORM swap should be reversible without a rebuild, and comparable without
guesswork.

```bash
DATA_PROVIDER=Ef6 CONFIG=Release tools/linux/host-stack.sh
```

### The entities did not change

One set of entity classes serves both ORMs on both runtimes, because **the EF Core mapping is fluent, in
`ConfRegCoreContext`, not attributes on the entities**. Two things would have broken otherwise:

- EF6's `[Index(IsUnique = true)]` on `Registration.ReferenceCode` is `System.ComponentModel.DataAnnotations.Schema`,
  which EF Core does not understand (it has its own, class-level `[Index]`);
- EF6's `HasPrecision` for the money columns has no attribute equivalent at all.

Two details that would silently misbehave if left to convention, and are therefore stated explicitly:

- **EF6 pluralises table names; EF Core does not.** Every entity gets an explicit `ToTable`, so a renamed `DbSet`
  property cannot quietly point at a table that does not exist.
- **No migrations, no `EnsureCreated`.** EF6 owns the schema; this context only maps onto what is already there.

### The boundary is enforced, not just documented

`ConfRegCoreContext` maps `Attendee`, `Payment` and `Registration` so that reads can join to them — and then overrides
`SaveChanges` to **throw** if any of them is Added, Modified or Deleted:

```
The EF Core context tried to write Attendee, which EF6 still owns. This context owns Talks and
RegistrationTalks only; see docs/07-efcore.md for the boundary and why it is drawn there.
```

With two ORMs over one database, "we agreed not to write that through EF Core" is not a boundary, it is a hope. One
stray assignment is enough to have two write models disagreeing about the truth. A test asserts the guard fires.

## The generated SQL, before and after

Full output, both queries, in [`results/capacity-query-sql.md`](results/capacity-query-sql.md), produced by
`dotnet run --project tools/SqlDump` rather than transcribed.

The talk-capacity query — seats held per talk, the most-executed query in the application:

**EF6**

```sql
SELECT
    [GroupBy1].[K1] AS [TalkId],
    [GroupBy1].[A1] AS [C1]
    FROM ( SELECT
        [Extent1].[TalkId] AS [K1],
        COUNT(1) AS [A1]
        FROM  [dbo].[RegistrationTalks] AS [Extent1]
        INNER JOIN [dbo].[Registrations] AS [Extent2] ON [Extent1].[RegistrationId] = [Extent2].[Id]
        WHERE (0 = [Extent2].[Status]) OR (1 = [Extent2].[Status])
        GROUP BY [Extent1].[TalkId]
    )  AS [GroupBy1]
```

**EF Core 10**

```sql
SELECT [r].[TalkId], COUNT(*) AS [Count]
FROM [RegistrationTalks] AS [r]
INNER JOIN [Registrations] AS [r0] ON [r].[RegistrationId] = [r0].[Id]
WHERE [r0].[Status] IN (0, 1)
GROUP BY [r].[TalkId]
```

Same plan shape, materially tidier text: EF Core drops the wrapping derived table and the aliasing, and folds
`(0 = Status) OR (1 = Status)` into `Status IN (0, 1)`. Readability is a real benefit when the query is the one you end
up reading in a slow-query log, but **the execution plan is the same join-and-group**, so nobody should expect a
performance change from this, and none was measured.

The registrations list shows the bigger behavioural difference: EF6 turns `Include` into one JOIN-ed query that
duplicates the parent row per child; **EF Core 10 splits a collection `Include` into separate queries** by default,
precisely to avoid that. Different SQL, same objects out — asserted, not assumed, by `ProviderParityTests`.

## Did it move the benchmark? No — and the first answer was wrong

Both providers, the two endpoints that lean on the moved queries, **alternating per repeat** so neither gets all the
warm runs. Raw output: [before](results/provider-bench-before-pooling.txt), [after](results/provider-bench-after-pooling.txt).

| | EF6 | EF Core (first attempt) | EF Core (after the fix) |
|---|---|---|---|
| `/Admin` throughput | 550 rps | 487 rps (**−19%**) | 536 rps (**−3%**) |
| `/Admin` p95 | 26.4 ms | 27.1 ms | 25.2 ms |
| `/Talks` throughput | 1451 rps | 1191 rps (**−9%**) | 1461 rps (**+1%**) |
| `/Talks` p95 | 8.8 ms | 10.5 ms | 8.6 ms |

The first run said EF Core was 9–19% slower. That was **my mistake, not EF Core's**: the context built its
`DbContextOptions` inside `OnConfiguring`, so every single context re-resolved EF Core's internal service provider.
Replacing that with options built once and a `PooledDbContextFactory` closed the entire gap.

So the honest answer to the brief's question is: **moving this bounded context to EF Core did not move the benchmark**
— the difference is within run-to-run noise on this box. The value of the move is not throughput. It is being on a
supported, actively developed ORM, with `ExecuteUpdate`/`ExecuteDelete`, split queries and readable SQL available from
here on.

Two things that measurement is worth more than the numbers:

1. **A first measurement that flatters your prior is the one to distrust.** "EF Core is slower than EF6" would have been
   a striking, quotable, *wrong* finding, and it was two runs away from being published here.
2. **An ORM comparison measures the configuration as much as the ORM.** The pooling fix is a four-line change with a
   19% swing behind it.

One unexplained residue, recorded rather than smoothed over: `/Admin`'s **worst-case** latency stays higher under EF Core
(155 ms against 61 ms) even after the fix, while its p50 and p95 are equal or better. The likely cause is that the two
ORMs use **different ADO.NET providers** — EF6 uses `System.Data.SqlClient`, EF Core uses `Microsoft.Data.SqlClient`,
both shipped in the output — so a mixed-ORM process maintains **two separate connection pools**, and the second one is
cold more often. That is a real operational consequence of running two ORMs at once, and it is an argument for finishing
a migration rather than living in the middle of one. Not verified, hence stated as a hypothesis.

## Verification

| Suite | Result |
|---|---|
| Characterization, `Data:Provider=EfCore` | **101 / 101**, snapshots unchanged |
| Characterization, `Data:Provider=Ef6` | **101 / 101**, snapshots unchanged |
| `Libraries.Net10` (now including 12 parity tests) | **41 / 41** |
| Solution build, Release | 0 warnings, 0 errors |

The parity tests are the ones that matter here. Rather than asserting hard-coded values, they run **both**
implementations against the same database and assert the results are equal: the capacity query, the schedule, find,
the registrations list for four status filters, the detail query across all three `Include`s, add/update/delete through
each ORM while the *other* one observes the write, and the boundary guard refusing a forbidden write.

That the same 36 snapshot files pass under both providers is the phase's actual claim: **the ORM changed and nothing on
the wire did.**

## Also fixed in this phase

A **high-severity advisory** (`GHSA-ffhp-5cmr-mj35`) was published against `Microsoft.AspNetCore.Mvc.NewtonsoftJson`
10.0.15 between Phase 6 and Phase 7, and surfaced as a build warning. Bumped to 10.0.16. Worth noting that a pinned
dependency can become vulnerable without anything in the repository changing, which is why the build treats these as
warnings to read rather than noise.

## What this phase deliberately did not do

| Not done | Why |
|---|---|
| Move the registration **write** path | The public wizard still runs on .NET Framework 4.8. This is the real constraint, not a preference, and it is the main thing Phase 7 demonstrates |
| Move Attendees, Payments, AdminUsers, Settings | Outside the bounded context. Moving them would be the same work again with nothing new learned |
| EF Core migrations | EF6 owns the schema. Two tools managing one schema is how you get a migration history nobody trusts |
| Retire EF6 | It still serves four aggregates and all of Legacy.Web. It goes when the wizard moves |
| Fix E1 (the last-seat race) | Phase 7 moved the ORM, not the locking. The capacity check and the insert are still separate statements, now possibly through different ORMs, so the race is unchanged and still documented |
| Compare EF Core against EF6 **on .NET Framework** | EF Core 10 does not run there, so the comparison does not exist |
