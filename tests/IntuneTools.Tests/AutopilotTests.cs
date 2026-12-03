using System.Text.Json;
using IntuneTools.Shared;
using Xunit;

namespace IntuneTools.Tests;

public class AutopilotTests
{
    private static readonly ErrorCodes Codes = ErrorCodes.LoadEmbedded();

    [Theory]
    [InlineData("0x801C03EA", "TPM attestation failed")]
    [InlineData("0x800705B4", "Timeout")]
    [InlineData("0xC1036501", "several MDM configurations")]
    [InlineData("0x80180014", "enrollment restriction")]
    [InlineData("0x80180018", "license")]
    [InlineData("0x801C03F3", "device object")]
    [InlineData("2147943860", "Timeout")]   // errorCode of a CloudExperienceHost event, decimal
    public void AutopilotCodes_AreExplained(string input, string expected) =>
        Assert.Contains(expected, Codes.Explain(input).Reason);

    [Fact]
    public void Sections_ListAutopilotAndEventErrors()
    {
        Assert.Equal("Autopilot / ESP", Sections.Find(Sections.Autopilot).Title);
        Assert.Equal("Event log errors", Sections.Find(Sections.EventErrors).Title);
    }

    [Fact]
    public void Search_FindsFailedEspApp_AndEventReasons()
    {
        var idx = new SettingSearchIndex(ReportDocument.Load(Samples.Path("device-b.json")), SettingCatalog.LoadEmbedded());

        var esp = idx.Search("Contoso VPN Client").Where(r => r.SectionKey == Sections.Autopilot).ToList();
        Assert.Contains(esp, r => r.State == RowState.Error);
        Assert.Contains(idx.Search("Autopilot User Driven", new SearchOptions { InValues = true }), r => r.SectionKey == Sections.Autopilot && r.State == RowState.Ok);

        var events = idx.Search("TPM attestation", new SearchOptions { InValues = true }).Where(r => r.SectionKey == Sections.EventErrors).ToList();
        Assert.NotEmpty(events);
        Assert.All(events, r => Assert.Equal(RowState.Error, r.State));
    }

    [Fact]
    public void Redact_ReplacesAutopilotTenant_Everywhere()
    {
        var output = new ReportRedactor().Redact(File.ReadAllText(Samples.Path("device-b.json")));

        Assert.DoesNotContain("contoso.example", output, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("0000000000aa", output, StringComparison.OrdinalIgnoreCase);
        var doc = ReportDocument.Parse(output);
        var tenantRow = doc[Sections.Autopilot].Rows.Single(r => r["Check"] == "Tenant");
        Assert.StartsWith("TENANT-", tenantRow["Value"]);
        Assert.Equal("WIN - Autopilot User Driven", doc[Sections.Autopilot].Rows.Single(r => r["Check"] == "Profile name")["Value"]);
    }

    /// <summary>The collector reads the dummy event export: important errors only, each with a reason.</summary>
    [Fact]
    public void Collector_ReadsEventExport_WithReasons()
    {
        var ps = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!OperatingSystem.IsWindows() || !File.Exists(ps)) return;

        var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{Repo.Path("scripts", "Get-IntuneClientReport.ps1")}\" -EventsOnly " +
                   $"-EventLogPath \"{Repo.Path("tests", "samples", "events")}\" -Days 36500 -ErrorCodesPath \"{Repo.Path("data", "mdm-error-codes.json")}\"";
        var psi = new System.Diagnostics.ProcessStartInfo(ps, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, stderr);

        using var json = JsonDocument.Parse(stdout);
        var rows = json.RootElement.GetProperty("EventErrors").EnumerateArray()
            .Select(r => new
            {
                Log = r.GetProperty("Log").GetString(), Id = r.GetProperty("Id").GetInt32(), Level = r.GetProperty("Level").GetString(),
                Code = r.GetProperty("Code").GetString(), Reason = r.GetProperty("Reason").GetString(),
                Message = r.GetProperty("Message").GetString(), Count = r.GetProperty("Count").GetInt32(),
            }).ToList();

        // Info events, a successful OOBE step, an event id outside the list and an unknown log are left out.
        Assert.Equal(10, rows.Count);
        Assert.DoesNotContain(rows, r => r.Log is "Unrelated" || r.Id is 101 or 1074 || r.Message.Contains("ESPProgress_Page_Exiting"));
        Assert.All(rows, r => Assert.False(string.IsNullOrWhiteSpace(r.Reason)));

        Assert.Equal(2, rows.Single(r => r.Log == "Autopilot" && r.Id == 807).Count);
        var timeout = rows.Single(r => r.Message.Contains("PolicyProvidersInstallation_TimedOut"));
        Assert.Equal(("Shell-Core", "Error", "0x800705B4"), (timeout.Log, timeout.Level, timeout.Code));
        Assert.Contains("policy providers", timeout.Reason);
        var tpm = rows.Single(r => r.Id == 171);
        Assert.Contains("Code 0x801C03EA", tpm.Reason);
        Assert.Contains("enrollment restriction", rows.Single(r => r.Log == "Provisioning").Reason);
        Assert.Equal("A Windows update failed to install.", rows.Single(r => r.Log == "WindowsUpdate").Reason);   // unknown code: no "Unknown code" tail
        Assert.Equal("Critical", rows.Single(r => r.Id == 41).Level);
    }
}
