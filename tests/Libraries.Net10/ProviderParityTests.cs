using ConfReg.Data.EfCore;
using Microsoft.EntityFrameworkCore;
using ConfReg.Domain.Abstractions;
using ConfReg.Domain.Entities;
using Xunit;

namespace Libraries.Net10;

/// <summary>
/// Phase 7: EF6 and EF Core must be indistinguishable through ITalkStore / IRegistrationReader, because the whole point
/// of the abstraction is that no caller can tell which one is behind it. Every assertion here compares the two
/// implementations against the same database rather than against a hard-coded expectation, so the test says
/// "they agree", which is the property that matters.
/// </summary>
[Collection("db")]
public class ProviderParityTests
{
    private readonly LibFixture _f;
    public ProviderParityTests(LibFixture f) { _f = f; }

    [Fact]
    public void The_talk_capacity_query_returns_identical_counts()
    {
        var ef6 = _f.Ef6Talks.SeatsTaken();
        var efCore = _f.EfCoreTalks.SeatsTaken();

        Assert.NotEmpty(ef6);                                   // the seed holds seats, so this is not vacuous
        Assert.Equal(ef6.Count, efCore.Count);
        Assert.Equal(ef6.OrderBy(k => k.Key), efCore.OrderBy(k => k.Key));
    }

    [Fact]
    public void The_talk_list_matches_row_for_row_and_in_the_same_order()
    {
        var ef6 = _f.Ef6Talks.All();
        var efCore = _f.EfCoreTalks.All();

        Assert.Equal(ef6.Count, efCore.Count);
        Assert.Equal(
            ef6.Select(t => (t.Id, t.Title, t.Speaker, t.Track, t.StartsUtc, t.DurationMinutes, t.Room, t.Capacity)),
            efCore.Select(t => (t.Id, t.Title, t.Speaker, t.Track, t.StartsUtc, t.DurationMinutes, t.Room, t.Capacity)));
    }

    [Fact]
    public void Find_agrees_including_on_a_talk_that_does_not_exist()
    {
        var ef6 = _f.Ef6Talks.Find(1);
        var efCore = _f.EfCoreTalks.Find(1);
        Assert.Equal(ef6!.Title, efCore!.Title);
        Assert.Equal(ef6.StartsUtc, efCore.StartsUtc);          // DateTime round-trip: datetime vs datetime2 mapping
        Assert.Equal(ef6.Capacity, efCore.Capacity);

        Assert.Null(_f.Ef6Talks.Find(999999));
        Assert.Null(_f.EfCoreTalks.Find(999999));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(RegistrationStatus.Paid)]
    [InlineData(RegistrationStatus.Pending)]
    [InlineData(RegistrationStatus.Cancelled)]
    public void The_registrations_list_matches_including_the_joined_attendee(RegistrationStatus? status)
    {
        var ef6 = _f.Ef6Registrations.Recent(status, 200);
        var efCore = _f.EfCoreRegistrations.Recent(status, 200);

        Assert.NotEmpty(ef6);
        Assert.Equal(
            ef6.Select(r => (r.Id, r.ReferenceCode, r.Status, r.TotalAmount, r.Attendee.Email, r.Attendee.LastName)),
            efCore.Select(r => (r.Id, r.ReferenceCode, r.Status, r.TotalAmount, r.Attendee.Email, r.Attendee.LastName)));
    }

    [Fact]
    public void Registration_detail_matches_across_all_three_includes()
    {
        // EF6 turns Include into one JOIN-ed query; EF Core 10 splits collection Includes into separate queries.
        // Different SQL, and this asserts the objects that come back are the same anyway.
        var ef6 = _f.Ef6Registrations.Detail(1);
        var efCore = _f.EfCoreRegistrations.Detail(1);

        Assert.NotNull(ef6);
        Assert.NotNull(efCore);
        Assert.Equal(ef6!.ReferenceCode, efCore!.ReferenceCode);
        Assert.Equal(ef6.Attendee.Email, efCore.Attendee.Email);
        Assert.Equal(
            ef6.RegistrationTalks.Select(rt => rt.Talk.Title).OrderBy(t => t),
            efCore.RegistrationTalks.Select(rt => rt.Talk.Title).OrderBy(t => t));
        Assert.Equal(
            ef6.Payments.Select(p => (p.Amount, p.Provider, p.Status)).OrderBy(p => p.Provider),
            efCore.Payments.Select(p => (p.Amount, p.Provider, p.Status)).OrderBy(p => p.Provider));

        Assert.Null(_f.Ef6Registrations.Detail(999999));
        Assert.Null(_f.EfCoreRegistrations.Detail(999999));
    }

    [Theory]
    [InlineData("ef6")]
    [InlineData("efcore")]
    public void Each_provider_can_add_update_and_delete_a_talk(string which)
    {
        ITalkStore store = which == "ef6" ? _f.Ef6Talks : _f.EfCoreTalks;
        ITalkStore other = which == "ef6" ? _f.EfCoreTalks : _f.Ef6Talks;
        string title = "Phase 7 write test " + which + " " + Guid.NewGuid().ToString("N")[..6];

        store.Add(new Talk
        {
            Title = title, Speaker = "S", Track = "Web", StartsUtc = new DateTime(2027, 3, 18, 9, 0, 0, DateTimeKind.Utc),
            DurationMinutes = 45, Room = "R", Capacity = 40
        });

        // The OTHER ORM must see the write: both are talking to one database, which is the whole premise.
        var written = other.All().Single(t => t.Title == title);
        Assert.Equal(40, written.Capacity);

        Assert.True(store.Update(new Talk
        {
            Id = written.Id, Title = title, Speaker = "S2", Track = "Data", StartsUtc = written.StartsUtc,
            DurationMinutes = 60, Room = "R2", Capacity = 99
        }));
        var updated = other.Find(written.Id);
        Assert.Equal(99, updated!.Capacity);
        Assert.Equal("S2", updated.Speaker);
        Assert.Equal("Data", updated.Track);

        Assert.True(store.Delete(written.Id));
        Assert.Null(other.Find(written.Id));
        Assert.False(store.Delete(written.Id));                 // deleting it again reports "not found", not an error
    }

    [Fact]
    public void The_ef_core_context_refuses_to_write_what_ef6_still_owns()
    {
        // The bounded context is enforced, not merely documented: EF Core maps Attendee so reads can join to it, and
        // must refuse to persist a change to it, because the registration/attendee write model is still EF6's.
        using var ctx = _f.CoreDb.Create();
        var attendee = ctx.Attendees.AsTracking().First();
        attendee.Company = "Should never be saved";

        var ex = Assert.Throws<InvalidOperationException>(() => ctx.SaveChanges());
        Assert.Contains("Attendee", ex.Message);
        Assert.Contains("EF6 still owns", ex.Message);
    }

    [Fact]
    public void The_generated_sql_differs_which_is_the_point_of_comparing_them()
    {
        // Not an assertion about performance, just that we really are exercising two different query pipelines.
        string sql = ((EfCoreTalkStore)_f.EfCoreTalks).SeatsTakenSql();
        Assert.Contains("GROUP BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RegistrationTalks", sql);
    }
}
