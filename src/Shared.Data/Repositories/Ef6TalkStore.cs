using System;
using System.Collections.Generic;
using System.Data.Entity;
using System.Linq;
using ConfReg.Data.Infrastructure;
using ConfReg.Data.Services;
using ConfReg.Domain.Abstractions;
using ConfReg.Domain.Entities;

namespace ConfReg.Data.Repositories
{
    /// <summary>
    /// ITalkStore on EF6. Multi-targeted, so this is the implementation Legacy.Web uses on .NET Framework 4.8 and the
    /// one Modern.Web uses when Data:Provider is Ef6. It is the behavioural reference the EF Core implementation is
    /// compared against: the same characterization tests run against both.
    /// </summary>
    public class Ef6TalkStore : ITalkStore
    {
        private readonly IConfRegContextFactory _db;
        public Ef6TalkStore(IConfRegContextFactory db) { _db = db; }

        public Dictionary<int, int> SeatsTaken()
        {
            using (var ctx = _db.Create())
            {
                return SeatCounts.For(ctx);
            }
        }

        public IReadOnlyList<Talk> All()
        {
            using (var ctx = _db.Create())
            {
                // Lazy loading off: these entities outlive the context, and a lazy navigation touched afterwards throws.
                ctx.Configuration.LazyLoadingEnabled = false;
                return ctx.Talks.OrderBy(t => t.StartsUtc).ThenBy(t => t.Id).ToList();
            }
        }

        public Talk Find(int id)
        {
            using (var ctx = _db.Create())
            {
                ctx.Configuration.LazyLoadingEnabled = false;
                return ctx.Talks.FirstOrDefault(t => t.Id == id);
            }
        }

        public void Add(Talk talk)
        {
            using (var ctx = _db.Create())
            {
                ctx.Talks.Add(new Talk
                {
                    Title = talk.Title, Speaker = talk.Speaker, Track = talk.Track, StartsUtc = talk.StartsUtc,
                    DurationMinutes = talk.DurationMinutes, Room = talk.Room, Capacity = talk.Capacity
                });
                ctx.SaveChanges();
            }
        }

        public bool Update(Talk talk)
        {
            using (var ctx = _db.Create())
            {
                var row = ctx.Talks.Find(talk.Id);
                if (row == null) return false;
                row.Title = talk.Title; row.Speaker = talk.Speaker; row.Track = talk.Track;
                row.StartsUtc = talk.StartsUtc; row.DurationMinutes = talk.DurationMinutes;
                row.Room = talk.Room; row.Capacity = talk.Capacity;
                ctx.SaveChanges();
                return true;
            }
        }

        public bool Delete(int id)
        {
            using (var ctx = _db.Create())
            {
                var row = ctx.Talks.Find(id);
                if (row == null) return false;
                ctx.RegistrationTalks.RemoveRange(ctx.RegistrationTalks.Where(rt => rt.TalkId == id));
                ctx.Talks.Remove(row);
                ctx.SaveChanges();
                return true;
            }
        }
    }
}
