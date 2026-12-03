using IntuneTools.Shared;
using Xunit;

namespace IntuneTools.Tests;

public class CompareTests
{
    private static readonly SettingCatalog Catalog = SettingCatalog.LoadEmbedded();
    private static readonly IgnoreList Ignore = IgnoreList.LoadDefault();

    private static ReportDocument Load(string f) => ReportDocument.Load(Samples.Path(f));

    private static DiffResult AvsB() => DiffEngine.Compare(Load("device-a.json"), Load("device-b.json"), Catalog, Ignore);

    [Fact]
    public void AvsB_HasExpectedCounts()
    {
        var r = AvsB();

        // Policies 5 + app 1 + script 1 + enrollment 1 + Entra 7 + co-management 2 + hardware 8 + compliance 11
        Assert.Equal(36, r.Count(DiffStatus.Equal));
        // Camera, Win32 app 1, AzureAdPrt, BIOSVersion, BitLocker, OS, compliance bitLockerEnabled + storageRequireEncryption
        Assert.Equal(8, r.Count(DiffStatus.Different));
        Assert.Equal(2, r.Count(DiffStatus.OnlyInA));   // Browser/AllowSmartScreen, failed Experience/AllowCortana
        Assert.Equal(2, r.Count(DiffStatus.OnlyInB));   // InteractiveLogon_MachineInactivityLimit, failed Update/DeferQualityUpdatePeriodInDays
        Assert.Equal(1, r.Count(DiffStatus.Conflict));  // Experience/AllowCortana (conflict in A)
        Assert.Equal(49, r.Items.Count);
        Assert.True(r.HasDifferences);
        Assert.Equal("PC-DEMO01", r.NameA);
        Assert.Equal("PC-DEMO02", r.NameB);
    }

    [Fact]
    public void AvsB_ItemsCarryValuesSourcesAndStatusText()
    {
        var r = AvsB();

        var cam = r.Items.Single(i => i.Setting == "Camera/AllowCamera");
        Assert.Equal(("0", "1", DiffStatus.Different), (cam.ValueA, cam.ValueB, cam.Status));
        Assert.Equal("Allow Camera", cam.DisplayName);

        var cortana = r.Items.Single(i => i.Key == "policy|device|experience|allowcortana");
        Assert.Equal("Conflict in A", cortana.StatusText);

        var app = r.Items.Single(i => i.Key == "app|aaaaaaaa-0000-0000-0000-000000000001");
        Assert.Equal("Error (0x87D1041C)", app.ValueB);

        Assert.Equal(DiffStatus.OnlyInB, r.Items.Single(i => i.Setting.EndsWith("InteractiveLogon_MachineInactivityLimit")).Status);
        Assert.DoesNotContain(r.Items, i => i.Setting is "ComputerName" or "SerialNumber" or "LastBoot" or "DeviceId");
    }

    [Fact]
    public void Key_IsScopeAreaSetting_CaseInsensitive()
    {
        var a = ReportDocument.Parse("""{ "AppliedPolicies": [ { "Scope": "Device", "Area": "Camera", "Setting": "AllowCamera", "Value": "1" } ] }""");
        var b = ReportDocument.Parse("""
            { "AppliedPolicies": [ { "Scope": "device", "Area": "camera", "Setting": "ALLOWCAMERA", "Value": "1" },
                                   { "Scope": "User", "Area": "Camera", "Setting": "AllowCamera", "Value": "1" } ] }
            """);

        var r = DiffEngine.Compare(a, b);

        Assert.Equal(1, r.Count(DiffStatus.Equal));
        Assert.Equal(1, r.Count(DiffStatus.OnlyInB)); // same setting in user scope is a different key
    }

    [Fact]
    public void SameReport_IsEqual()
    {
        var r = DiffEngine.Compare(Load("device-a.json"), Load("device-a.json"), Catalog, Ignore);

        Assert.Equal(r.Items.Count - 1, r.Count(DiffStatus.Equal)); // only the known conflict
    }

    [Fact]
    public void IgnoreList_SupportsWildcards()
    {
        var ignore = IgnoreList.Parse("""{ "ignore": [ "Defender*", "*Version" ] }""");

        Assert.True(ignore.IsIgnored("DefenderRTP"));
        Assert.True(ignore.IsIgnored("biosversion"));
        Assert.False(ignore.IsIgnored("Model"));
    }

    [Fact]
    public void Matrix_ShowsWhichDeviceDiffers()
    {
        var m = DiffEngine.Matrix(new[] { Load("device-a.json"), Load("device-b.json"), Load("device-c.json") }, Catalog, Ignore);

        Assert.Equal(new[] { "PC-DEMO01", "PC-DEMO02", "PC-DEMO03" }, m.Devices);
        var cam = m.Rows.Single(r => r.Setting == "Camera/AllowCamera");
        Assert.Equal(new[] { "0", "1", "0" }, cam.Values);
        Assert.True(cam.Differs);
        var spotlight = m.Rows.Single(r => r.Setting == "Experience/AllowWindowsSpotlight");
        Assert.Null(spotlight.Values[2]);
        Assert.False(m.Rows.Single(r => r.Setting == "Update/DeferQualityUpdatesPeriodInDays").Differs);
    }

    [Fact]
    public void Baseline_RoundTrips_WithoutIdentities()
    {
        var a = Load("device-a.json");
        var json = BaselineWriter.ToJson(a, "Golden device", Ignore);
        var baseline = ReportDocument.Parse(json);

        Assert.True(baseline.IsBaseline);
        Assert.Equal("Golden device", baseline.DeviceName);
        Assert.DoesNotContain("PC-DEMO01", json);
        Assert.DoesNotContain("DEMO-SERIAL", json);
        Assert.DoesNotContain("user@contoso.com", json);

        var r = DiffEngine.Compare(baseline, a, Catalog, Ignore);
        Assert.Equal(r.Items.Count - 2, r.Count(DiffStatus.Equal)); // the known conflict and the failed setting
        Assert.Equal(DiffStatus.OnlyInB, r.Items.Single(i => i.Category == "Failed setting").Status);   // errors are not part of a baseline
        Assert.Contains(r.Items, i => i.Category == "Compliance" && i.Status == DiffStatus.Equal);
    }

    [Theory]
    [InlineData(ExportFormat.Html, "<td>Only in A</td>")]
    [InlineData(ExportFormat.Csv, "\"Only in A\"")]
    [InlineData(ExportFormat.Markdown, "| Only in A |")]
    public void Export_ContainsStatus(ExportFormat format, string expected)
    {
        var text = Exporters.Render(AvsB(), format, onlyDiff: true);

        Assert.Contains(expected, text);
        Assert.DoesNotContain("DeferQualityUpdatesPeriodInDays", text); // equal rows left out
    }
}

public class CompareCliTests
{
    private static int Run(out string stdout, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        int code = CompareCli.Run(args, o, e);
        stdout = o + e.ToString();
        return code;
    }

    [Fact]
    public void Differences_ExitCode1_AndWritesHtml()
    {
        var out1 = Path.Combine(Path.GetTempPath(), $"ipc-{Guid.NewGuid():N}.html");
        try
        {
            int code = Run(out var text, "--a", Samples.Path("device-a.json"), "--b", Samples.Path("device-b.json"), "--out", out1, "--only-diff");

            Assert.Equal(CompareCli.ExitDifferent, code);
            Assert.Contains("36 equal · 8 different · 2 only in A · 2 only in B · 1 conflict", text);
            Assert.Contains("<h1>Intune Policy Compare</h1>", File.ReadAllText(out1));
        }
        finally
        {
            File.Delete(out1);
        }
    }

    [Fact]
    public void Equal_ExitCode0()
    {
        var b = Path.Combine(Path.GetTempPath(), $"ipc-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(b, BaselineWriter.ToJson(ReportDocument.Load(Samples.Path("device-c.json")), "C", IgnoreList.LoadDefault()));
            Assert.Equal(CompareCli.ExitEqual, Run(out _, "--a", Samples.Path("device-c.json"), "--b", b));   // device C has no failed settings
        }
        finally
        {
            File.Delete(b);
        }
    }

    [Fact]
    public void Folder_MatrixExitCode1()
    {
        Assert.Equal(CompareCli.ExitDifferent, Run(out var text, "--folder", Path.GetDirectoryName(Samples.Path("device-a.json"))));
        Assert.Contains("3 devices", text);
    }

    [Theory]
    [InlineData("--a", "missing.json", "--b", "missing2.json")]
    [InlineData("--bogus")]
    [InlineData("--a")]
    public void Errors_ExitCode2(params string[] args) => Assert.Equal(CompareCli.ExitError, Run(out _, args));
}
