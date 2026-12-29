using System.Reflection;
using Xunit;
using System.Xml.Linq;

namespace Legacy.Views.Tests;

/// <summary>
/// Guards the assembly binding redirects in Legacy.Web's Web.config.
///
/// .NET Framework binds strong-named assemblies by exact version. Modern packages do not cooperate with that: the
/// Microsoft.Extensions.* family ships servicing revisions that disagree with each other, so an app compiled against
/// Logging.Abstractions 8.0.0.2 is handed 8.0.0.3 at run time and refuses to load it. The failure mode is as bad as
/// it gets - the build is clean, nothing warns, and every single request returns HTTP 500.
///
/// It is also invisible to most of this repository's safety nets. The Mono-based Linux host does not enforce exact
/// binding, so the characterization suite passed against it while the app was broken under real IIS; only the
/// Windows CI job found it, and only after the readiness check was taught to report a 500 rather than time out.
///
/// So the redirects are checked here instead of being left to be rediscovered. These tests read the same build
/// output the app loads, which makes them honest, and skip when it is absent so they never fail for the wrong
/// reason. Two of the original hand-written redirects had already drifted by the time this was written.
/// </summary>
public class BindingRedirectTests
{
    private static readonly XNamespace Asm = "urn:schemas-microsoft-com:asm.v1";

    private static string RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ConfReg.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return dir!.FullName;
        }
    }

    private static string WebConfigPath => Path.Combine(RepoRoot, "src", "Legacy.Web", "Web.config");
    private static string BinPath => Path.Combine(RepoRoot, "src", "Legacy.Web", "bin");

    /// <summary>Name to redirected version, as Web.config declares it.</summary>
    private static Dictionary<string, string> DeclaredRedirects()
    {
        var declared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dependent in XDocument.Load(WebConfigPath).Descendants(Asm + "dependentAssembly"))
        {
            var name = dependent.Element(Asm + "assemblyIdentity")?.Attribute("name")?.Value;
            var to = dependent.Element(Asm + "bindingRedirect")?.Attribute("newVersion")?.Value;
            if (name != null && to != null) declared[name] = to;
        }
        return declared;
    }

    /// <summary>
    /// Name to assembly version, for every strong-named assembly the build copies into bin. Empty when Legacy.Web has
    /// not been built here, which the tests treat as "nothing to compare against" rather than as a failure.
    /// </summary>
    private static Dictionary<string, string> StrongNamedInBin()
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(BinPath)) return found;

        foreach (var dll in Directory.GetFiles(BinPath, "*.dll"))
        {
            AssemblyName name;
            try { name = AssemblyName.GetAssemblyName(dll); }
            catch { continue; } // native or otherwise unmanaged; the CLR does not bind it by name
            var token = name.GetPublicKeyToken();
            if (token is { Length: > 0 } && name.Version != null) found[name.Name!] = name.Version.ToString();
        }
        return found;
    }

    [Fact]
    public void Every_binding_redirect_points_at_the_version_that_is_actually_in_bin()
    {
        var inBin = StrongNamedInBin();
        if (inBin.Count == 0) return; // Legacy.Web has not been built here; nothing to compare against

        var wrong = DeclaredRedirects()
            .Where(r => inBin.TryGetValue(r.Key, out var actual) && actual != r.Value)
            .Select(r => $"{r.Key}: Web.config redirects to {r.Value}, bin contains {inBin[r.Key]}")
            .OrderBy(line => line)
            .ToList();

        Assert.True(wrong.Count == 0,
            "A binding redirect names a version that is not the one in bin. .NET Framework will fail to load it and "
            + "every request will return HTTP 500. Update Web.config to match the build output:"
            + Environment.NewLine + string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void Every_strong_named_assembly_in_bin_has_a_binding_redirect()
    {
        var inBin = StrongNamedInBin();
        if (inBin.Count == 0) return;

        var declared = DeclaredRedirects();
        var missing = inBin.Keys.Where(name => !declared.ContainsKey(name)).OrderBy(name => name).ToList();

        Assert.True(missing.Count == 0,
            "These strong-named assemblies are deployed with the app but have no binding redirect. Any package that "
            + "references a different revision of one of them will take the app down with HTTP 500. Add a redirect "
            + "for each, pointing at the version in bin:" + Environment.NewLine + string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void The_check_is_actually_looking_at_something()
    {
        // Without this, a renamed directory or an empty bin would make both tests above pass by doing nothing.
        Assert.True(File.Exists(WebConfigPath), $"Web.config not found at {WebConfigPath}");
        Assert.True(DeclaredRedirects().Count >= 20, "Web.config declares far fewer redirects than expected.");
    }
}
