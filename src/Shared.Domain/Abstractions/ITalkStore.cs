using System.Collections.Generic;
using ConfReg.Domain.Entities;

namespace ConfReg.Domain.Abstractions
{
    /// <summary>
    /// Everything the application does with Talks. Introduced in Phase 7 so the Talks aggregate's data access can be
    /// swapped between EF6 and EF Core without any caller knowing which is in use.
    ///
    /// Note what is NOT here: a DbContext. Phase 1 to 6 had callers passing a ConfRegContext around
    /// (SeatsTaken(ConfRegContext)), which is an EF6 type in a shared signature; no EF Core implementation could ever
    /// satisfy it. Removing the ORM from the interface is the actual prerequisite for changing the ORM.
    /// </summary>
    public interface ITalkStore
    {
        /// <summary>
        /// THE talk-capacity query: seats currently held per talk id. Pending and Paid hold seats; Cancelled and Expired
        /// do not. Called by the dashboard, the admin talk list, the wizard's talk picker and the nightly report, so it
        /// is the most-executed query in the application and the one Phase 7 compares SQL and throughput for.
        /// Talks with no seats taken are absent from the dictionary rather than present with zero.
        /// </summary>
        Dictionary<int, int> SeatsTaken();

        /// <summary>The whole schedule, ordered by start time then id.</summary>
        IReadOnlyList<Talk> All();

        /// <summary>One talk, or null. Fully loaded: usable after the store's own unit of work has gone.</summary>
        Talk Find(int id);

        void Add(Talk talk);

        /// <summary>Copies the editable fields of <paramref name="talk"/> onto the stored row. False if it is gone.</summary>
        bool Update(Talk talk);

        /// <summary>
        /// Deletes the talk and any historical join rows that would otherwise block it through the foreign key.
        /// The caller is responsible for refusing to delete a talk whose seats are held (a business rule, not storage).
        /// </summary>
        bool Delete(int id);
    }
}
