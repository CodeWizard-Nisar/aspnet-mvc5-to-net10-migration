using System.Collections.Generic;
using ConfReg.Domain.Entities;

namespace ConfReg.Domain.Abstractions
{
    /// <summary>
    /// The READ side of the Registrations aggregate, as the admin screens need it.
    ///
    /// Reads only, deliberately. The registration WRITE path (place a seat hold, pay, expire) is still used by the
    /// public wizard, which in Phase 5 is still served by Legacy.Web on .NET Framework 4.8 - where EF Core 10 cannot
    /// run at all. So those writes cannot move until the wizard itself moves. See docs/07-efcore.md.
    ///
    /// Implementations must return objects that are fully loaded, because callers use them after the unit of work has
    /// been disposed: every navigation named below is populated eagerly, and lazy loading is off.
    /// </summary>
    public interface IRegistrationReader
    {
        /// <summary>Most recent registrations first, optionally one status only. Attendee is loaded.</summary>
        IReadOnlyList<Registration> Recent(RegistrationStatus? status, int take);

        /// <summary>One registration with Attendee, RegistrationTalks.Talk and Payments loaded, or null.</summary>
        Registration Detail(int id);
    }
}
