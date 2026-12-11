using System;
using System.Collections.Generic;
using System.Web.Mvc;
using ConfReg.Data.Configuration;
using ConfReg.Data.Infrastructure;
using ConfReg.Data.Repositories;
using ConfReg.Data.Services;
using ConfReg.Domain.Abstractions;
using ConfReg.Domain.Security;
using ConfReg.Domain.Services;
using ConfReg.Domain.Wizard;
using ConfReg.Legacy.Controllers;

namespace ConfReg.Legacy.Infrastructure
{
    /// <summary>
    /// The composition root: the one place that decides which implementation backs each interface.
    /// Phase 1's controllers each `new`ed their own services (BASELINE-PROBLEM #5, "no DI"). They now take them
    /// through their constructors and this class supplies them.
    ///
    /// Deliberately hand-written, no DI container. A container adds assemblies (and, on .NET Framework, binding
    /// redirects) to a legacy app for no benefit while the whole graph fits on one screen; the modern host gets
    /// Microsoft.Extensions.DependencyInjection for free in Phase 5. Everything here is a singleton because every
    /// service is stateless: each unit of work asks the context factory for a fresh DbContext.
    /// </summary>
    public class LegacyComposition : IDependencyResolver
    {
        private readonly Dictionary<Type, Func<object>> _map = new Dictionary<Type, Func<object>>();

        public static LegacyComposition Build(IPasswordHasher hasher)
        {
            // The only call that reads Web.config, secrets.config and the environment.
            ISettings settings = new ConfRegSettings(AppConfigLoader.Load());

            var db = new ConfRegContextFactory(settings);
            var session = new HttpSessionStore();
            var wizard = new WizardSession(session);
            var prices = new SettingsService(db, settings);
            // Phase 7: Legacy.Web always uses the EF6 implementations. EF Core 10 cannot run on .NET Framework 4.8, so
            // there is nothing to choose between here - which is itself the reason the Phase 7 boundary is drawn where
            // it is. See docs/07-efcore.md.
            ITalkStore talks = new Ef6TalkStore(db);
            IRegistrationReader registrations_ = new Ef6RegistrationReader(db);
            var gateway = new PaymentGateway(settings, new HttpClientInfo(), new ServerAppPaths());
            var registrations = new RegistrationService(db, settings, prices, gateway, talks);
            var reports = new ReportQueries(db);
            var auth = new AdminAuthService(db, hasher, new LegacyPasswordCipher(settings));

            var c = new LegacyComposition();
            // Controllers are transient (MVC makes one per request); the services they share are the singletons above.
            c._map[typeof(HomeController)] = () => new HomeController();
            c._map[typeof(RegisterController)] = () => new RegisterController(registrations, prices, wizard, db, settings);
            c._map[typeof(AccountController)] = () => new AccountController(auth);
            c._map[typeof(AdminController)] = () => new AdminController(db, registrations, reports, prices);
            c._map[typeof(AttendeesController)] = () => new AttendeesController(db);
            c._map[typeof(TalksController)] = () => new TalksController(talks);
            c._map[typeof(RegistrationsController)] = () => new RegistrationsController(db, gateway, registrations_);
            return c;
        }

        public object GetService(Type serviceType)
        {
            Func<object> factory;
            return _map.TryGetValue(serviceType, out factory) ? factory() : null; // null: MVC falls back to its default
        }

        public IEnumerable<object> GetServices(Type serviceType)
        {
            var one = GetService(serviceType);
            return one == null ? new object[0] : new[] { one };
        }
    }
}
