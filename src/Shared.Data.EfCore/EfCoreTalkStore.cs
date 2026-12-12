using ConfReg.Domain.Abstractions;
using ConfReg.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace ConfReg.Data.EfCore;

/// <summary>Creates the EF Core context per unit of work, mirroring how the EF6 side gets its context.</summary>
public interface IConfRegCoreContextFactory
{
    ConfRegCoreContext Create();
}

/// <summary>
/// Builds the options ONCE and pools the context instances.
///
/// This is the difference between measuring EF Core and measuring a mistake. The first version built
/// DbContextOptions inside OnConfiguring on every call, which makes EF Core rebuild its internal service provider per
/// context; it lost to EF6 by 10-23% in the Phase 7 benchmark because of that, not because of anything EF Core does.
/// PooledDbContextFactory reuses context instances, which is what short-lived per-request contexts want.
/// Queries are no-tracking by default because every result here outlives its context.
/// </summary>
public class ConfRegCoreContextFactory : IConfRegCoreContextFactory
{
    private readonly PooledDbContextFactory<ConfRegCoreContext> _pool;

    public ConfRegCoreContextFactory(ISettings settings)
    {
        var options = new DbContextOptionsBuilder<ConfRegCoreContext>()
            .UseSqlServer(settings.ConnectionString)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        _pool = new PooledDbContextFactory<ConfRegCoreContext>(options);
    }

    public ConfRegCoreContext Create() => _pool.CreateDbContext();
}

/// <summary>
/// ITalkStore on EF Core 10. Behaviour must be indistinguishable from Ef6TalkStore: the same characterization tests and
/// the same 36 snapshot files run against both, and Phase 7 is only done when they pass either way.
/// </summary>
public class EfCoreTalkStore(IConfRegCoreContextFactory db) : ITalkStore
{
    /// <summary>
    /// The talk-capacity query. Written to translate to one GROUP BY on the server, the same shape as the EF6 version;
    /// the generated SQL of both is in docs/results/capacity-query-sql.md.
    /// </summary>
    public Dictionary<int, int> SeatsTaken()
    {
        using var ctx = db.Create();
        return ctx.RegistrationTalks
            .Where(rt => rt.Registration.Status == RegistrationStatus.Pending
                      || rt.Registration.Status == RegistrationStatus.Paid)
            .GroupBy(rt => rt.TalkId)
            .Select(g => new { TalkId = g.Key, Count = g.Count() })
            .ToDictionary(x => x.TalkId, x => x.Count);
    }

    /// <summary>The query behind the SQL comparison, without executing it.</summary>
    public string SeatsTakenSql()
    {
        using var ctx = db.Create();
        return ctx.RegistrationTalks
            .Where(rt => rt.Registration.Status == RegistrationStatus.Pending
                      || rt.Registration.Status == RegistrationStatus.Paid)
            .GroupBy(rt => rt.TalkId)
            .Select(g => new { TalkId = g.Key, Count = g.Count() })
            .ToQueryString();
    }

    public IReadOnlyList<Talk> All()
    {
        using var ctx = db.Create();
        return ctx.Talks.OrderBy(t => t.StartsUtc).ThenBy(t => t.Id).ToList();
    }

    public Talk Find(int id)
    {
        using var ctx = db.Create();
        return ctx.Talks.FirstOrDefault(t => t.Id == id);
    }

    public void Add(Talk talk)
    {
        using var ctx = db.Create();
        // The context is NoTracking by default (reads outlive it), so an insert has to be tracked explicitly.
        ctx.Talks.Add(new Talk
        {
            Title = talk.Title, Speaker = talk.Speaker, Track = talk.Track, StartsUtc = talk.StartsUtc,
            DurationMinutes = talk.DurationMinutes, Room = talk.Room, Capacity = talk.Capacity
        });
        ctx.SaveChanges();
    }

    public bool Update(Talk talk)
    {
        using var ctx = db.Create();
        // ExecuteUpdate: one UPDATE statement, no load and no change tracking. EF6 has no equivalent; it must SELECT
        // the row, mutate it and let the tracker work out the UPDATE. Behaviour is the same here because the caller
        // already supplies every editable field, and "row is gone" is reported by the affected-row count.
        int affected = ctx.Talks.Where(t => t.Id == talk.Id).ExecuteUpdate(set => set
            .SetProperty(t => t.Title, talk.Title)
            .SetProperty(t => t.Speaker, talk.Speaker)
            .SetProperty(t => t.Track, talk.Track)
            .SetProperty(t => t.StartsUtc, talk.StartsUtc)
            .SetProperty(t => t.DurationMinutes, talk.DurationMinutes)
            .SetProperty(t => t.Room, talk.Room)
            .SetProperty(t => t.Capacity, talk.Capacity));
        return affected > 0;
    }

    public bool Delete(int id)
    {
        using var ctx = db.Create();
        // Historical join rows would block the delete through the foreign key. Two set-based statements, where EF6
        // loads every join row into memory to delete it.
        ctx.RegistrationTalks.Where(rt => rt.TalkId == id).ExecuteDelete();
        return ctx.Talks.Where(t => t.Id == id).ExecuteDelete() > 0;
    }
}
