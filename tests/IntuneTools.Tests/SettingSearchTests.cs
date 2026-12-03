using System.Diagnostics;
using System.Text.Json;
using IntuneTools.Shared;
using Xunit;

namespace IntuneTools.Tests;

public class SettingSearchTests
{
    private static readonly SettingCatalog Catalog = SettingCatalog.LoadEmbedded();

    private static SettingSearchIndex Index(string sample = "device-a.json") =>
        new(ReportDocument.Load(Samples.Path(sample)), Catalog);

    [Fact]
    public void EmbeddedCatalog_MapsPolicyCspPath()
    {
        var hit = Catalog.Find("Device", "camera", "ALLOWCAMERA");

        Assert.NotNull(hit);
        Assert.Equal("Allow Camera", hit.DisplayName);
        Assert.Equal("./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera", hit.CspPath);
    }

    [Fact]
    public void Catalog_FallsBackToUniqueName()
    {
        // Wrong area, but the setting name exists once in the catalog.
        Assert.Equal("Allow Camera", Catalog.Find("Device", "OtherArea", "AllowCamera")?.DisplayName);
    }

    [Fact]
    public void Camera_FindsAllowCameraWithDisplayNameValueAndSource()
    {
        var results = Index().Search("camera");

        var hit = Assert.Single(results, r => r.SectionKey == Sections.AppliedPolicies);
        Assert.Equal("Camera/AllowCamera", hit.Setting);
        Assert.Equal("Allow Camera", hit.DisplayName);
        Assert.Equal("0", hit.Value);
        Assert.Equal("MS DM Server", hit.Source);
        Assert.Equal("WIN - Device Restrictions", hit.PolicyName);
        Assert.Equal(RowState.Ok, hit.State);
    }

    [Theory]
    [InlineData("AllowCamera")]
    [InlineData("Allow Camera")]
    [InlineData("allowcamera")]
    [InlineData("./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera")]
    public void TechnicalDisplayAndPathNames_AllMatch(string term)
    {
        Assert.Contains(Index().Search(term), r => r.Setting == "Camera/AllowCamera" && r.RowIndex >= 0);
    }

    [Fact]
    public void IntuneUiLabel_MatchesThroughCatalogKeyword()
    {
        // The report row has its own FriendlyName; the update ring label comes from the catalog keywords.
        var results = Index().Search("Quality update deferral period");

        Assert.Contains(results, r => r.Setting == "Update/DeferQualityUpdatesPeriodInDays" && r.Value == "7");
    }

    [Fact]
    public void Exact_MatchesWholeNamesOnly()
    {
        var idx = Index();

        Assert.Empty(idx.Search("Camera", new SearchOptions { Exact = true, IncludeNotConfigured = false }));
        Assert.Single(idx.Search("AllowCamera", new SearchOptions { Exact = true, IncludeNotConfigured = false }));
    }

    [Fact]
    public void InValues_SearchesValuesAndSources()
    {
        var idx = Index();
        var opts = new SearchOptions { IncludeNotConfigured = false };

        Assert.Empty(idx.Search("XtsAes256", opts));
        Assert.Contains(idx.Search("XtsAes256", opts with { InValues = true }), r => r.Setting == "BitLocker");
    }

    [Fact]
    public void Conflict_IsReported()
    {
        var results = Index().Search("cortana", new SearchOptions { IncludeNotConfigured = false });

        Assert.Contains(results, r => r.SectionKey == Sections.AppliedPolicies && r.State == RowState.Conflict);
        Assert.Contains(results, r => r.SectionKey == Sections.Conflicts && r.State == RowState.Conflict);
    }

    [Fact]
    public void CatalogSettingNotOnDevice_IsListedAsNotConfigured()
    {
        var results = Index().Search("camera");

        var hint = Assert.Single(results, r => r.State == RowState.NotConfigured);
        Assert.Equal("Privacy/LetAppsAccessCamera", hint.Setting);
        Assert.Equal(-1, hint.RowIndex);
        Assert.DoesNotContain(results, r => r.State == RowState.NotConfigured && r.Setting == "Camera/AllowCamera");
    }

    [Fact]
    public void Search_OverThousandsOfRows_IsFast()
    {
        var rows = string.Join(",", Enumerable.Range(0, 5000).Select(i =>
            $$"""{ "Scope": "Device", "Area": "Area{{i % 50}}", "Setting": "Setting{{i}}", "Value": "{{i}}", "Sources": "MS DM Server" }"""));
        var doc = ReportDocument.Parse($$"""{ "AppliedPolicies": [ {{rows}} ] }""");
        var idx = new SettingSearchIndex(doc, Catalog);
        idx.Search("warm-up");

        var sw = Stopwatch.StartNew();
        var results = idx.Search("setting4", new SearchOptions { InValues = true });
        sw.Stop();

        Assert.True(idx.Count >= 2000);
        Assert.Equal(1111, results.Count(r => r.RowIndex >= 0)); // Setting4, Setting40-49, Setting400-499, Setting4000-4999
        Assert.True(sw.ElapsedMilliseconds < 200, $"Search took {sw.ElapsedMilliseconds} ms");
    }

    public static TheoryData<string, bool, bool> ParityCases => new()
    {
        { "camera", false, false },
        { "AllowCamera", true, false },
        { "Quality update deferral", false, false },
        { "cortana", false, false },
        { "MS DM Server", false, true },
        { "PC-DEMO", false, true },
        { "error", false, true },
    };

    /// <summary>tools/Find-IntuneSetting.ps1 must return exactly what the GUI search returns.</summary>
    [Theory]
    [MemberData(nameof(ParityCases))]
    public void PowerShellSearch_ReturnsIdenticalResults(string term, bool exact, bool inValues)
    {
        var ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(ps)) return;

        foreach (var sample in new[] { "device-a.json", "device-b.json" })
        {
            var expected = Index(sample).Search(term, new SearchOptions { Exact = exact, InValues = inValues })
                .Select(r => $"{r.Category}|{r.SectionKey}|{r.RowIndex}|{r.DisplayName}|{r.Setting}|{r.Value}|{r.Source}|{r.PolicyName}|{r.State}|{r.CspPath}")
                .ToList();

            var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{Repo.Path("tools", "Find-IntuneSetting.ps1")}\" " +
                       $"-Json \"{Samples.Path(sample)}\" -Name \"{term}\" -AsJson -CatalogPath \"{Repo.Path("data", "settings-catalog.json")}\"" +
                       (exact ? " -Exact" : "") + (inValues ? " -InValues" : "");
            var psi = new ProcessStartInfo(ps, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi);
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, stderr);

            using var json = JsonDocument.Parse(stdout);
            var actual = json.RootElement.EnumerateArray()
                .Select(e => string.Join("|", new[] { "Category", "SectionKey", "RowIndex", "DisplayName", "Setting", "Value", "Source", "PolicyName", "State", "CspPath" }
                    .Select(k => ReportDocument.Text(e.GetProperty(k)))))
                .ToList();

            Assert.Equal(expected, actual);
        }
    }
}

internal static class Repo
{
    public static string Path(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(System.IO.Path.Combine(dir.FullName, "IntuneTools.sln"))) dir = dir.Parent;
        if (dir == null) throw new DirectoryNotFoundException("Repository root (IntuneTools.sln) not found.");
        return System.IO.Path.Combine(new[] { dir.FullName }.Concat(parts).ToArray());
    }
}
