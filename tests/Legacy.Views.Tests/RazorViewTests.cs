using System.Web.Razor;
using Xunit;

namespace Legacy.Views.Tests;

/// <summary>
/// Every .cshtml in Legacy.Web must parse. MVC 5 compiles views on demand at runtime, so without this a typo in a view
/// is only discovered by requesting the page — which, for an admin screen behind a login, can be a long time later.
/// </summary>
public class RazorViewTests
{
    private static string ViewsRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "ConfReg.sln"))) dir = dir.Parent;
            Assert.NotNull(dir);
            return Path.Combine(dir!.FullName, "src", "Legacy.Web", "Views");
        }
    }

    public static TheoryData<string> AllViews()
    {
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(ViewsRoot, "*.cshtml", SearchOption.AllDirectories).OrderBy(f => f))
            data.Add(Path.GetRelativePath(ViewsRoot, file));
        return data;
    }

    [Theory]
    [MemberData(nameof(AllViews))]
    public void The_view_parses(string relativePath)
    {
        var errors = Parse(Path.Combine(ViewsRoot, relativePath));
        Assert.True(errors.Count == 0,
            $"{relativePath} has Razor syntax errors:{Environment.NewLine}{string.Join(Environment.NewLine, errors)}");
    }

    [Fact]
    public void There_are_views_to_check_so_a_wrong_path_cannot_pass_silently()
    {
        // Without this, moving or renaming the Views folder would turn the whole suite into zero passing tests.
        Assert.True(Directory.GetFiles(ViewsRoot, "*.cshtml", SearchOption.AllDirectories).Length >= 20);
    }

    [Fact]
    public void The_parser_really_rejects_a_broken_view()
    {
        // Proves the check has teeth: an unclosed Razor block must be reported, not quietly accepted.
        string temp = Path.Combine(Path.GetTempPath(), "confreg-bad-view-" + Guid.NewGuid().ToString("N") + ".cshtml");
        File.WriteAllText(temp, "@model System.String\n@if (true) {\n    <p>never closed</p>\n");
        try
        {
            Assert.NotEmpty(Parse(temp));
        }
        finally { File.Delete(temp); }
    }

    private static List<string> Parse(string path)
    {
        var host = new RazorEngineHost(new CSharpRazorCodeLanguage());
        using var reader = new StreamReader(path);
        var result = new RazorTemplateEngine(host).GenerateCode(reader);
        return result.ParserErrors
            .Select(e => $"  line {e.Location.LineIndex + 1}: {e.Message}")
            .ToList();
    }
}
