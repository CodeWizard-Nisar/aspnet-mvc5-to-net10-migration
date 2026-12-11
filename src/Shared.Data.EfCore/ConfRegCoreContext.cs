using ConfReg.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ConfReg.Data.EfCore;

/// <summary>
/// The EF Core context for the Talks + Registrations bounded context, over the SAME tables EF6 uses. No migrations, no
/// schema creation: EF6 owns the schema and this context only ever maps onto what is already there.
///
/// The entity classes are shared with EF6 unchanged. That works because the mapping lives here, in fluent
/// configuration, instead of in attributes on the entities. Two things would have broken had it been attribute-driven:
///  - EF6's [Index(IsUnique = true)] on Registration.ReferenceCode is System.ComponentModel.DataAnnotations.Schema,
///    which EF Core does not understand (it has its own class-level [Index]);
///  - EF6's HasPrecision for the money columns has no attribute at all.
/// Keeping the entities mapping-free is what let one set of classes serve both ORMs on two runtimes.
/// </summary>
public class ConfRegCoreContext : DbContext
{
    // Options are passed IN rather than built in OnConfiguring. Building them per instance makes EF Core re-resolve
    // its internal service provider on every context, which showed up as EF Core losing to EF6 in the Phase 7
    // benchmark until it was fixed. See docs/07-efcore.md: the first measurement was of this mistake, not of EF Core.
    public ConfRegCoreContext(DbContextOptions<ConfRegCoreContext> options) : base(options) { }

    // Owned by this context: written as well as read.
    public DbSet<Talk> Talks { get; set; }
    public DbSet<RegistrationTalk> RegistrationTalks { get; set; }

    // Read here, written by EF6. Registration's writes belong to the wizard, which still runs on .NET Framework;
    // Attendee and Payment belong to other aggregates entirely. SaveChanges below refuses to write them, so the
    // boundary is enforced by the code rather than just described in a comment.
    public DbSet<Registration> Registrations { get; set; }
    public DbSet<Attendee> Attendees { get; set; }
    public DbSet<Payment> Payments { get; set; }

    protected override void OnModelCreating(ModelBuilder model)
    {
        // EF6 pluralises table names by convention; EF Core does not. Stating them is what makes both ORMs address the
        // same tables, and it stops a renamed DbSet property from silently pointing at a table that does not exist.
        model.Entity<Talk>(t =>
        {
            t.ToTable("Talks");
            t.HasKey(x => x.Id);
            t.Ignore(x => x.EndsUtc);                 // computed; [NotMapped] would also work, but be explicit
            t.Ignore(x => x.RegistrationTalks);        // not needed by any query here
        });

        model.Entity<Attendee>(a =>
        {
            a.ToTable("Attendees");
            a.HasKey(x => x.Id);
            a.Ignore(x => x.Registrations);            // avoid a cycle the read queries never use
        });

        model.Entity<Registration>(r =>
        {
            r.ToTable("Registrations");
            r.HasKey(x => x.Id);
            r.Property(x => x.TotalAmount).HasPrecision(18, 2);
            r.HasOne(x => x.Attendee).WithMany().HasForeignKey(x => x.AttendeeId);
            r.HasMany(x => x.Payments).WithOne(p => p.Registration).HasForeignKey(p => p.RegistrationId);
        });

        model.Entity<Payment>(p =>
        {
            p.ToTable("Payments");
            p.HasKey(x => x.Id);
            p.Property(x => x.Amount).HasPrecision(18, 2);
        });

        model.Entity<RegistrationTalk>(rt =>
        {
            rt.ToTable("RegistrationTalks");
            rt.HasKey(x => new { x.RegistrationId, x.TalkId });
            rt.HasOne(x => x.Registration).WithMany(r => r.RegistrationTalks).HasForeignKey(x => x.RegistrationId);
            rt.HasOne(x => x.Talk).WithMany().HasForeignKey(x => x.TalkId);
        });
    }

    private static readonly Type[] NotOursToWrite = { typeof(Attendee), typeof(Payment), typeof(Registration) };

    /// <summary>
    /// Enforces the bounded context. EF Core here may write Talks and RegistrationTalks; everything else it maps is
    /// mapped so that reads can join to it, and is still owned by EF6. Without this check, one stray assignment on a
    /// read entity would start writing through the "wrong" ORM, and the two would quietly disagree about the truth.
    /// </summary>
    public override int SaveChanges()
    {
        var trespassing = ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Where(e => NotOursToWrite.Contains(e.Entity.GetType()))
            .Select(e => e.Entity.GetType().Name)
            .Distinct()
            .ToList();

        if (trespassing.Count > 0)
            throw new InvalidOperationException(
                $"The EF Core context tried to write {string.Join(", ", trespassing)}, which EF6 still owns. " +
                "This context owns Talks and RegistrationTalks only; see docs/07-efcore.md for the boundary and why it " +
                "is drawn there.");

        return base.SaveChanges();
    }
}
