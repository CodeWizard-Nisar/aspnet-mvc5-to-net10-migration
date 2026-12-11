using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using ConfReg.Data.Infrastructure;
using ConfReg.Domain.Abstractions;
using ConfReg.Domain.Entities;

namespace ConfReg.Data.Repositories
{
    /// <summary>IRegistrationReader on EF6: the reference implementation, and the only one that works on .NET Framework.</summary>
    public class Ef6RegistrationReader : IRegistrationReader
    {
        private readonly IConfRegContextFactory _db;
        public Ef6RegistrationReader(IConfRegContextFactory db) { _db = db; }

        public IReadOnlyList<Registration> Recent(RegistrationStatus? status, int take)
        {
            using (var ctx = _db.Create())
            {
                ctx.Configuration.LazyLoadingEnabled = false;
                var query = ctx.Registrations.Include(r => r.Attendee).AsQueryable();
                if (status.HasValue) query = query.Where(r => r.Status == status.Value);
                return query.OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id).Take(take).ToList();
            }
        }

        public Registration Detail(int id)
        {
            using (var ctx = _db.Create())
            {
                ctx.Configuration.LazyLoadingEnabled = false;
                return ctx.Registrations
                    .Include(r => r.Attendee)
                    .Include(r => r.RegistrationTalks.Select(rt => rt.Talk))
                    .Include(r => r.Payments)
                    .FirstOrDefault(r => r.Id == id);
            }
        }
    }
}
