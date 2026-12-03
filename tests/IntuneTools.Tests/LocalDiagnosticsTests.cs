using IntuneTools.Shared;
using Xunit;

namespace IntuneTools.Tests;

public class ErrorCodeTests
{
    private static readonly ErrorCodes Codes = ErrorCodes.LoadEmbedded();

    [Theory]
    [InlineData("0x87D101F4")]
    [InlineData("87D101F4")]
    [InlineData("-2016345612")]
    [InlineData("2016345612")]   // the portal sometimes drops the sign
    public void IntuneSyncmlCode_IsSyncml500(string input)
    {
        var e = Codes.Explain(input);
        Assert.Equal(0x87D101F4u, e.Code);
        Assert.Equal(500, e.SyncMLStatus);
        Assert.StartsWith("SyncML 500: Command failed", e.Reason);
        Assert.NotEmpty(e.Hint);
    }

    [Fact]
    public void BareSyncmlStatus_IsExplained()
    {
        var e = Codes.Explain("500");
        Assert.Equal(500, e.SyncMLStatus);
        Assert.Contains("Command failed", e.Meaning);
        Assert.Equal("SyncML 500", e.ToString()[..10]);
    }

    [Theory]
    [InlineData("0x86000002", "target node not found")]
    [InlineData("0x87D1FDEE", "lost in conflict resolution")]
    [InlineData("-2016345060", "not detected after the installation")]   // 0x87D1041C
    [InlineData("0x82B00006", "Policy CSP (PolicyManager) error")]       // code family
    [InlineData("0x86000019", "OMA-DM / SyncML processing error")]       // code family
    public void DocumentedCodesAndFamilies(string input, string expected) =>
        Assert.Contains(expected, Codes.Explain(input).Reason);

    [Fact]
    public void Win32Code_FallsBackToWindowsMessage()
    {
        var e = Codes.Explain("0x80070005");
        Assert.Equal("windows", e.Kind);
        Assert.False(string.IsNullOrWhiteSpace(e.Meaning));
    }

    [Theory]
    [InlineData("camera")]
    [InlineData("")]
    [InlineData("0xZZ")]
    public void NotACode_ReturnsNull(string input) => Assert.Null(Codes.Explain(input));

    [Fact]
    public void Cli_Explain()
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        Assert.Equal(CompareCli.ExitEqual, CompareCli.Run(new[] { "--explain", "-2016345612" }, o, e));
        Assert.Contains("0x87D101F4", o.ToString());
        Assert.Contains("SyncML 500", o.ToString());
        Assert.Equal(CompareCli.ExitError, CompareCli.Run(new[] { "--explain", "camera" }, o, e));
    }
}

public class PolicyMapTests
{
    private static PolicyMap Map() => PolicyMap.LoadFolder(Samples.Path("policies"));

    private static ReportDocument Annotated(string file)
    {
        var doc = ReportDocument.Load(Samples.Path(file));
        Map().Annotate(doc);
        return doc;
    }

    [Fact]
    public void LoadsSettingsCatalogCustomAndComplianceExports()
    {
        var map = Map();
        Assert.Empty(map.Warnings);
        Assert.Equal(4, map.Files.Count);
        Assert.Equal(4, map.PolicyCount);
        Assert.Single(map.CompliancePolicies);
        var cam = map.For("device_vendor_msft_policy_config_camera_allowcamera");
        Assert.Equal(new[] { "WIN - Camera Pilot:1", "WIN - Device Restrictions:0" }, cam.Select(s => $"{s.Policy}:{s.Value}").OrderBy(x => x));
        var custom = map.For(PolicyMap.NormalizeUri("./Device/Vendor/MSFT/Policy/Config/Update/DeferFeatureUpdatesPeriodInDays")).Single();
        Assert.Equal(("WIN - Update Ring (custom)", "30"), (custom.Policy, custom.Value));
    }

    [Theory]
    [InlineData("./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera", "device_vendor_msft_policy_config_camera_allowcamera")]
    [InlineData("./User/Vendor/MSFT/Policy/Config/Experience/AllowWindowsSpotlight", "user_vendor_msft_policy_config_experience_allowwindowsspotlight")]
    [InlineData("./Vendor/MSFT/BitLocker/RequireDeviceEncryption", "device_vendor_msft_bitlocker_requiredeviceencryption")]
    public void NormalizeUri_MatchesSettingDefinitionIds(string uri, string id) => Assert.Equal(id, PolicyMap.NormalizeUri(uri));

    [Fact]
    public void AppliedSettings_GetPolicyNameExpectedValueAndConflictReason()
    {
        var doc = Annotated("device-a.json");
        var rows = doc[Sections.AppliedPolicies].Rows;

        var cam = rows.Single(r => r["Setting"] == "AllowCamera");
        Assert.Equal(RowState.Conflict, cam["State"]);
        Assert.Equal("WIN - Camera Pilot=1; WIN - Device Restrictions=0", cam["Expected"]);   // file name order
        Assert.Equal("WIN - Device Restrictions; WIN - Camera Pilot", cam["PolicyName"]);    // report name first
        Assert.Equal("WIN - Camera Pilot sets 1, WIN - Device Restrictions sets 0; device has 0", cam["ConflictReason"]);

        var feature = rows.Single(r => r["Setting"] == "DeferFeatureUpdatesPeriodInDays");
        Assert.Equal("WIN - Update Ring Broad; WIN - Update Ring (custom)", feature["PolicyName"]);   // Graph name in the sample + export
        Assert.Equal("30", feature["Expected"]);

        var conflict = doc[Sections.Conflicts].Rows.Single(r => r["Type"] == "Policies set different values");
        Assert.Equal("Camera/AllowCamera", $"{conflict["Area"]}/{conflict["Setting"]}");
    }

    [Fact]
    public void PolicySection_CountsAppliedDifferentErrorsMissingConflicts()
    {
        string Line(ReportRow r) => $"{r["Settings"]}/{r["Applied"]}/{r["Different"]}/{r["Errors"]}/{r["Missing"]}/{r["Conflicts"]}";
        var a = Annotated("device-a.json")[Sections.PolicyMap].Rows.ToDictionary(r => r["Policy"]);
        // settings/applied/different/errors/missing/conflicts
        Assert.Equal("4/2/0/1/1/1", Line(a["WIN - Device Restrictions"]));  // AllowCortana error, AllowWindowsTips missing
        Assert.Equal("1/0/1/0/0/1", Line(a["WIN - Camera Pilot"]));         // wants 1, device has 0
        Assert.Equal("2/1/0/0/1/0", Line(a["WIN - Update Ring (custom)"])); // OMA-URI typo never applies
        Assert.Equal("8/8/0/0/0/0", Line(a["WIN - Compliance"]));

        var b = Annotated("device-b.json")[Sections.PolicyMap].Rows.ToDictionary(r => r["Policy"]);
        Assert.Equal("2/1/0/1/0/0", Line(b["WIN - Update Ring (custom)"])); // typo → 0x86000002 on PC-DEMO02
        Assert.Equal("8/7/0/1/0/0", Line(b["WIN - Compliance"]));           // BitLocker off
    }

    [Fact]
    public void Errors_GetPolicyName_Compliance_IsEvaluated()
    {
        var doc = Annotated("device-b.json");
        var err = doc[Sections.Errors].Rows.Single();
        Assert.Equal("WIN - Update Ring (custom)", err["PolicyName"]);
        Assert.Contains("target node not found", err["Reason"]);

        var bl = doc[Sections.Compliance].Rows.Single(r => r["Check"] == "bitLockerEnabled");
        Assert.Equal((RowState.Error, "WIN - Compliance", "bitLockerEnabled=True"), (bl["State"], bl["PolicyName"], bl["Required"]));
        var os = doc[Sections.Compliance].Rows.Single(r => r["Check"] == "osVersion");
        Assert.Equal(RowState.Ok, os["State"]);
        Assert.Equal("", doc[Sections.Compliance].Rows.Single(r => r["Check"] == "storageRequireEncryption")["State"]);   // not required
    }

    [Fact]
    public void Search_FindsByPolicyName_AndErrorReason()
    {
        var doc = Annotated("device-b.json");
        var index = new SettingSearchIndex(doc, SettingCatalog.LoadEmbedded());
        var hits = index.Search("DeferQualityUpdatePeriodInDays", new SearchOptions { IncludeNotConfigured = false });
        var err = hits.Single(h => h.SectionKey == Sections.Errors);
        Assert.Equal(("Update/DeferQualityUpdatePeriodInDays", RowState.Error, "WIN - Update Ring (custom)"), (err.Setting, err.State, err.PolicyName));

        // Not required by any export but not met: a warning, not OK
        var plain = new SettingSearchIndex(ReportDocument.Load(Samples.Path("device-b.json")), SettingCatalog.LoadEmbedded());
        Assert.Equal(RowState.Warning, plain.Search("bitLockerEnabled", new SearchOptions { IncludeNotConfigured = false }).Single().State);

        var byPolicy = index.Search("WIN - Compliance", new SearchOptions { IncludeNotConfigured = false });
        Assert.Contains(byPolicy, h => h.SectionKey == Sections.PolicyMap && h.State == RowState.Error);
    }

    [Fact]
    public void WithoutExports_ReportIsUnchanged()
    {
        var doc = ReportDocument.Load(Samples.Path("device-a.json"));
        Assert.Equal(0, new PolicyMap().Annotate(doc));
        Assert.Null(doc[Sections.PolicyMap]);
    }

    [Fact]
    public void Cli_Compare_UsesPolicyExports()
    {
        using var o = new StringWriter();
        using var e = new StringWriter();
        int code = CompareCli.Run(new[] { "--search", "AllowCamera", "--json", Samples.Path("device-a.json"), "--policies", Samples.Path("policies") }, o, e);
        Assert.Equal(CompareCli.ExitEqual, code);
        Assert.Contains("WIN - Device Restrictions; WIN - Camera Pilot", o.ToString());
        Assert.Contains("Conflict", o.ToString());
    }
}
