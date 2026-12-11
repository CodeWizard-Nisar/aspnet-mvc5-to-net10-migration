using ConfReg.Data.Infrastructure;
using ConfReg.Data.Repositories;
using ConfReg.Domain.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ConfReg.Data.EfCore;

public enum DataProvider
{
    /// <summary>EF6 everywhere, exactly as Phases 1 to 6 ran. The rollback position.</summary>
    Ef6,
    /// <summary>EF Core for the Talks + Registrations bounded context; EF6 for everything else.</summary>
    EfCore
}

/// <summary>
/// Registers the Talks + Registrations bounded context on one ORM or the other, for a .NET 10 host.
///
/// It is a configuration switch (Data:Provider) for the same reason page routing is in Phase 5: an ORM change is the
/// sort of thing that needs to be reversible without a rebuild, and comparable without guesswork. The characterization
/// suite runs against both settings, and docs/06-results.md style measurements can be taken for both.
///
/// Everything NOT in the bounded context (Attendees, Payments, AdminUsers, Settings, and every registration WRITE)
/// stays on EF6 under either setting.
/// </summary>
public static class DataProviderSetup
{
    public const string ConfigKey = "Data:Provider";

    public static DataProvider AddConfRegData(this IServiceCollection services, IConfiguration configuration)
    {
        var provider = configuration.GetValue(ConfigKey, DataProvider.EfCore);

        // Always present: the EF6 context factory. The bounded context may move, the rest of the data layer has not.
        services.AddSingleton<IConfRegContextFactory, ConfRegContextFactory>();

        switch (provider)
        {
            case DataProvider.EfCore:
                services.AddSingleton<IConfRegCoreContextFactory, ConfRegCoreContextFactory>();
                services.AddSingleton<ITalkStore, EfCoreTalkStore>();
                services.AddSingleton<IRegistrationReader, EfCoreRegistrationReader>();
                break;

            case DataProvider.Ef6:
                services.AddSingleton<ITalkStore, Ef6TalkStore>();
                services.AddSingleton<IRegistrationReader, Ef6RegistrationReader>();
                break;
        }

        return provider;
    }
}
