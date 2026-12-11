using System.Linq;
using ConfReg.Data;
using ConfReg.Data.Configuration;
using ConfReg.Data.EfCore;
using ConfReg.Domain.Entities;

// Writes the generated SQL for the queries Phase 7 moved, from both ORMs, to stdout as markdown.
var connectionString = Environment.GetEnvironmentVariable("ConfReg__ConnectionString")
    ?? "Server=localhost,1433;Database=ConfReg;User Id=sa;Password=ConfReg_Dev_Passw0rd!;TrustServerCertificate=True;";
var settings = new ConfRegSettings(new ConfRegOptions { ConnectionString = connectionString });

Console.WriteLine("# Generated SQL: EF6 against EF Core 10");
Console.WriteLine();
Console.WriteLine("Produced by `dotnet run --project tools/SqlDump`. Same database, same tables, same results");
Console.WriteLine("(asserted by `tests/Libraries.Net10/ProviderParityTests.cs`); only the SQL differs.");

// ---- the talk-capacity query ----------------------------------------------------------------------------------------
Console.WriteLine();
Console.WriteLine("## The talk-capacity query");
Console.WriteLine();
Console.WriteLine("Seats held per talk: `Pending` and `Paid` hold a seat, `Cancelled` and `Expired` do not. This is the");
Console.WriteLine("most-executed query in the application (dashboard, admin talk list, the wizard's talk picker, the");
Console.WriteLine("nightly report).");

using (var ef6 = new ConfRegContext(connectionString))
{
    var query = ef6.RegistrationTalks
        .Where(rt => rt.Registration.Status == RegistrationStatus.Pending
                  || rt.Registration.Status == RegistrationStatus.Paid)
        .GroupBy(rt => rt.TalkId)
        .Select(g => new { TalkId = g.Key, Count = g.Count() });

    Console.WriteLine();
    Console.WriteLine("### EF6");
    Console.WriteLine();
    Console.WriteLine("```sql");
    Console.WriteLine(query.ToString().Trim());
    Console.WriteLine("```");
}

var core = new EfCoreTalkStore(new ConfRegCoreContextFactory(settings));
Console.WriteLine();
Console.WriteLine("### EF Core 10");
Console.WriteLine();
Console.WriteLine("```sql");
Console.WriteLine(core.SeatsTakenSql().Trim());
Console.WriteLine("```");

// ---- the registrations list -----------------------------------------------------------------------------------------
Console.WriteLine();
Console.WriteLine("## The registrations list (with the attendee joined)");

using (var ef6 = new ConfRegContext(connectionString))
{
    var query = ef6.Registrations
        .Include("Attendee")
        .Where(r => r.Status == RegistrationStatus.Paid)
        .OrderByDescending(r => r.CreatedUtc).ThenByDescending(r => r.Id)
        .Take(200);

    Console.WriteLine();
    Console.WriteLine("### EF6");
    Console.WriteLine();
    Console.WriteLine("```sql");
    Console.WriteLine(query.ToString().Trim());
    Console.WriteLine("```");
}

var reader = new EfCoreRegistrationReader(new ConfRegCoreContextFactory(settings));
Console.WriteLine();
Console.WriteLine("### EF Core 10");
Console.WriteLine();
Console.WriteLine("```sql");
Console.WriteLine(reader.RecentSql(RegistrationStatus.Paid, 200).Trim());
Console.WriteLine("```");
