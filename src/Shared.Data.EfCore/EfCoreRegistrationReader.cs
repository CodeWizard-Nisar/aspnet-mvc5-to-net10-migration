using ConfReg.Domain.Abstractions;
using ConfReg.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ConfReg.Data.EfCore;

/// <summary>
/// IRegistrationReader on EF Core 10.
///
/// The interesting difference from EF6 is Include translation. EF6 turns Include into a single query with JOINs, which
/// duplicates the parent row once per child and inflates the payload; EF Core 10 splits a collection Include into
/// separate queries by default for exactly that reason. Same objects out, different SQL - see docs/07-efcore.md.
/// </summary>
public class EfCoreRegistrationReader(IConfRegCoreContextFactory db) : IRegistrationReader
{
    public IReadOnlyList<Registration> Recent(RegistrationStatus? status, int take)
    {
        using var ctx = db.Create();
        var query = ctx.Registrations.Include(r => r.Attendee).AsQueryable();
        if (status.HasValue) query = query.Where(r => r.Status == status.Value);
        return query.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(take).ToList();
    }

    public Registration Detail(int id)
    {
        using var ctx = db.Create();
        return ctx.Registrations
            .Include(r => r.Attendee)
            .Include(r => r.RegistrationTalks).ThenInclude(rt => rt.Talk)
            .Include(r => r.Payments)
            .FirstOrDefault(r => r.Id == id);
    }

    public string RecentSql(RegistrationStatus? status, int take)
    {
        using var ctx = db.Create();
        var query = ctx.Registrations.Include(r => r.Attendee).AsQueryable();
        if (status.HasValue) query = query.Where(r => r.Status == status.Value);
        return query.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(take).ToQueryString();
    }
}
