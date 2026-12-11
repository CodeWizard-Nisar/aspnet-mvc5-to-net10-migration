using System;
using System.Linq;
using System.Web.Mvc;
using ConfReg.Domain.Abstractions;
using ConfReg.Data.Services;
using ConfReg.Domain.Entities;
using ConfReg.ViewModels;

namespace ConfReg.Legacy.Controllers
{
    // Protected by the global AdminAuthorizeFilter (BASELINE-PROBLEM #6, fixed in Phase 5).
    public class TalksController : AppController
    {
        // Phase 7: no DbContext factory here any more. Talks data access goes through ITalkStore, so this
        // controller is identical whether EF6 or EF Core is serving it.
        private readonly ITalkStore _talks;
        public TalksController(ITalkStore talks) { _talks = talks; }

        public ActionResult Index()
        {
            {
                var seats = _talks.SeatsTaken();
                var rows = _talks.All()
                    .Select(t => new TalkRow
                    {
                        Id = t.Id, Title = t.Title, Speaker = t.Speaker, Track = t.Track,
                        StartsUtc = t.StartsUtc, DurationMinutes = t.DurationMinutes, Room = t.Room,
                        Capacity = t.Capacity, Taken = seats.ContainsKey(t.Id) ? seats[t.Id] : 0
                    }).ToList();
                return Respond(rows);
            }
        }

        [HttpGet]
        public ActionResult Create()
        {
            return Respond(new TalkForm { StartsUtc = DateTime.UtcNow.Date.AddDays(30).AddHours(9), DurationMinutes = 60, Capacity = 50 });
        }

        [HttpPost]
        public ActionResult Create(TalkForm form)
        {
            Validate(form, null);
            if (form.Errors.Count > 0) return Respond(form);

            _talks.Add(new Talk
            {
                Title = form.Title, Speaker = form.Speaker, Track = form.Track, StartsUtc = form.StartsUtc,
                DurationMinutes = form.DurationMinutes, Room = form.Room, Capacity = form.Capacity
            });
            return RedirectToAction("Index");
        }

        [HttpGet]
        public ActionResult Edit(int id)
        {
            var t = _talks.Find(id);
            if (t == null) return HttpNotFound();
            return Respond(new TalkForm
            {
                Id = t.Id, Title = t.Title, Speaker = t.Speaker, Track = t.Track, StartsUtc = t.StartsUtc,
                DurationMinutes = t.DurationMinutes, Room = t.Room, Capacity = t.Capacity
            });
        }

        [HttpPost]
        public ActionResult Edit(TalkForm form)
        {
            Validate(form, form.Id);
            if (form.Errors.Count > 0) return Respond(form);

            bool updated = _talks.Update(new Talk
            {
                Id = form.Id, Title = form.Title, Speaker = form.Speaker, Track = form.Track,
                StartsUtc = form.StartsUtc, DurationMinutes = form.DurationMinutes, Room = form.Room,
                Capacity = form.Capacity
            });
            if (!updated) return HttpNotFound();
            return RedirectToAction("Index");
        }

        [HttpPost]
        public ActionResult Delete(int id)
        {
            var t = _talks.Find(id);
            if (t == null) return HttpNotFound();

            // Business rule, so it stays in the controller rather than in storage: a talk whose seats are held cannot
            // be deleted. Historical join rows from cancelled or expired registrations are cleared by the store.
            var seats = _talks.SeatsTaken();
            int holders = seats.ContainsKey(id) ? seats[id] : 0;
            if (holders > 0)
            {
                TempData["Notice"] = "Cannot delete \"" + t.Title + "\": " + holders + " seat(s) are held or paid. Cancel those registrations first.";
                return RedirectToAction("Index");
            }

            _talks.Delete(id);
            return RedirectToAction("Index");
        }

        // Capacity management lives here: capacity may not drop below the seats already held or paid.
        private void Validate(TalkForm form, int? id)
        {
            if (!ModelState.IsValid)
                foreach (var e in ModelState.Values.SelectMany(v => v.Errors))
                    form.Errors.Add(string.IsNullOrEmpty(e.ErrorMessage) ? "Invalid value." : e.ErrorMessage);

            if (id.HasValue && form.Errors.Count == 0)
            {
                var seats = _talks.SeatsTaken();
                int taken = seats.ContainsKey(id.Value) ? seats[id.Value] : 0;
                if (form.Capacity < taken)
                    form.Errors.Add("Capacity cannot be lower than the " + taken + " seat(s) already held or paid.");
            }
        }
    }
}
