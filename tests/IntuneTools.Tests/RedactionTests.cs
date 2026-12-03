using IntuneTools.Shared;
using Xunit;

namespace IntuneTools.Tests;

public class RedactionTests
{
    // Fictitious identities in a realistic shape (none of them belongs to a real device, user or tenant).
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1105";
    private const string AadUser = "7d1f3c2a-5b4e-4f6a-9c8d-2e1f0a9b8c7d";

    private static string Report(string computer, string upn) => $$"""
        {
          "Hardware": { "ComputerName": "{{computer}}", "SerialNumber": "5CG1234XYZ", "Model": "Demo Laptop 14", "BitLocker": "On / FullyEncrypted / XtsAes256" },
          "EntraJoin": { "DeviceId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "TenantName": "Fabrikam", "AzureAdPrt": "YES" },
          "Enrollments": [ { "EnrollmentId": "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d", "ProviderID": "MS DM Server", "UPN": "{{upn}}", "EnrollmentType": 6 } ],
          "AppliedPolicies": [
            { "Scope": "Device", "Area": "Camera", "Setting": "AllowCamera", "Value": "0", "Sources": "MS DM Server", "User": "" },
            { "Scope": "User", "Area": "Experience", "Setting": "AllowWindowsSpotlight", "Value": "0", "Sources": "MS DM Server", "User": "{{Sid}}" }
          ],
          "Errors": [ { "Id": 404, "Message": "Sync failed for {{upn}} on {{computer}} (C:\\Users\\jane.doe\\AppData\\Local\\Temp, SID {{Sid}})." } ],
          "Win32Apps": [
            { "User": "{{AadUser}}", "AppId": "aaaaaaaa-0000-0000-0000-000000000001", "ErrorCode": 0, "Result": "Installed" },
            { "User": "00000000-0000-0000-0000-000000000000", "AppId": "aaaaaaaa-0000-0000-0000-000000000002", "ErrorCode": 0, "Result": "Installed" }
          ]
        }
        """;

    private static readonly string[] Secrets =
    {
        "LAPTOP-ACME42", "5CG1234XYZ", "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "Fabrikam", "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d",
        "jane.doe", "fabrikam.com", Sid, AadUser,
    };

    [Fact]
    public void Redact_RemovesEveryIdentity_KeepsSettings()
    {
        var output = new ReportRedactor().Redact(Report("LAPTOP-ACME42", "jane.doe@fabrikam.com"));

        foreach (var secret in Secrets)
            Assert.DoesNotContain(secret, output, StringComparison.OrdinalIgnoreCase);

        Assert.Contains("\"ComputerName\": \"DEVICE-01\"", output);
        Assert.Contains("\"SerialNumber\": \"SERIAL-01\"", output);
        Assert.Contains("\"TenantName\": \"TENANT-01\"", output);
        Assert.Contains("user01@example.invalid", output);
        Assert.Contains("S-1-5-21-0-0-0-1001", output);
        Assert.Contains(@"C:\\Users\\user01\\AppData", output);   // profile path, JSON-escaped

        // Settings, values, app ids and the system context stay intact.
        var doc = ReportDocument.Parse(output);
        Assert.Equal("DEVICE-01", doc.DeviceName);
        var cam = doc[Sections.AppliedPolicies].Rows.Single(r => r["Setting"] == "AllowCamera");
        Assert.Equal("0", cam["Value"]);
        Assert.Contains("aaaaaaaa-0000-0000-0000-000000000001", output);
        Assert.Contains("00000000-0000-0000-0000-000000000000", output);
        Assert.Contains("XtsAes256", output);
        Assert.Contains("\"EnrollmentType\": 6", output);
    }

    [Theory]
    [InlineData(@"Log at C:\Users\jane.doe\AppData\Local\Temp\x.log", @"C:\Users\user01\AppData")]
    [InlineData("Log at C:/Users/jane.doe/AppData/x.log", "C:/Users/user01/AppData")]
    [InlineData(@"Profile \\fs01\home$\Users\jane.doe\Documents", @"\Users\user01\Documents")]
    public void Scrub_ReplacesProfileFolder_WithSingleSeparators(string text, string expected)
    {
        var s = new ReportRedactor().Scrub(text);
        Assert.DoesNotContain("jane.doe", s);
        Assert.Contains(expected, s);
    }

    [Fact]
    public void Scrub_KeepsSharedProfileFolders()
    {
        var s = new ReportRedactor().Scrub(@"C:\Users\Public\Desktop and C:\Users\Default\NTUSER.DAT");
        Assert.Equal(@"C:\Users\Public\Desktop and C:\Users\Default\NTUSER.DAT", s);
    }

    [Fact]
    public void Redact_SidOnlyInFreeText_IsReplaced()
    {
        // No identity property carries these SIDs: only the free-text pattern can catch them.
        const string json = """
            { "Errors": [ { "Message": "Policy for S-1-5-21-4444444444-5555555555-6666666666-2201 and Entra user S-1-12-1-1234567890-1234567890-1234567890-1234567890 failed" } ] }
            """;
        var output = new ReportRedactor().Redact(json);
        Assert.DoesNotContain("4444444444", output);
        Assert.DoesNotContain("1234567890", output);
        Assert.Contains("S-1-5-21-0-0-0-1001", output);
        Assert.Contains("S-1-5-21-0-0-0-1002", output);
    }

    [Fact]
    public void Redact_SameInstance_IsConsistentAcrossFiles()
    {
        var r = new ReportRedactor();
        var a = ReportDocument.Parse(r.Redact(Report("LAPTOP-ACME42", "jane.doe@fabrikam.com")));
        var b = ReportDocument.Parse(r.Redact(Report("LAPTOP-ACME43", "jane.doe@fabrikam.com")));

        Assert.Equal("DEVICE-01", a.DeviceName);
        Assert.Equal("DEVICE-02", b.DeviceName);
        string Upn(ReportDocument d) => d[Sections.Enrollments].Rows[0]["UPN"];
        Assert.Equal(Upn(a), Upn(b));   // same user → same placeholder, so the matrix still lines up
    }

    [Fact]
    public void Redact_IsIdempotent()
    {
        var once = new ReportRedactor().Redact(Report("LAPTOP-ACME42", "jane.doe@fabrikam.com"));
        var twice = new ReportRedactor().Redact(once);
        Assert.Equal(once, twice);
    }

    [Fact]
    public void RedactedSamples_CompareLikeTheOriginals()
    {
        var catalog = SettingCatalog.LoadEmbedded();
        var ignore = IgnoreList.LoadDefault();
        var original = DiffEngine.Compare(
            ReportDocument.Load(Samples.Path("device-a.json")), ReportDocument.Load(Samples.Path("device-b.json")), catalog, ignore);

        var r = new ReportRedactor();
        var redacted = DiffEngine.Compare(
            ReportDocument.Parse(r.Redact(File.ReadAllText(Samples.Path("device-a.json")))),
            ReportDocument.Parse(r.Redact(File.ReadAllText(Samples.Path("device-b.json")))), catalog, ignore);

        Assert.Equal(original.Summary, redacted.Summary);
        Assert.Equal(("DEVICE-01", "DEVICE-02"), (redacted.NameA, redacted.NameB));
    }

    [Fact]
    public void Cli_RedactFolder_WritesNumberedCopies_LeavesSourcesAlone()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ict-redact-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "LAPTOP-ACME42.json"), Report("LAPTOP-ACME42", "jane.doe@fabrikam.com"));
            File.WriteAllText(Path.Combine(dir, "LAPTOP-ACME43.json"), Report("LAPTOP-ACME43", "john.roe@fabrikam.com"));
            var before = File.ReadAllText(Path.Combine(dir, "LAPTOP-ACME42.json"));

            using var o = new StringWriter();
            using var e = new StringWriter();
            int code = CompareCli.Run(new[] { "--redact", dir }, o, e);

            Assert.Equal(CompareCli.ExitEqual, code);
            var outDir = Path.Combine(dir, "redacted");
            var files = Directory.GetFiles(outDir).Select(Path.GetFileName).OrderBy(f => f).ToArray();
            Assert.Equal(new[] { "report-001.redacted.json", "report-002.redacted.json" }, files);
            foreach (var f in Directory.GetFiles(outDir))
            {
                var text = File.ReadAllText(f);
                foreach (var secret in Secrets.Append("john.roe").Append("LAPTOP-ACME43"))
                    Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
            }

            Assert.Equal(before, File.ReadAllText(Path.Combine(dir, "LAPTOP-ACME42.json")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Cli_RedactSameFile_IsRejected()
    {
        var f = Samples.Path("device-a.json");
        using var o = new StringWriter();
        using var e = new StringWriter();
        Assert.Equal(CompareCli.ExitError, CompareCli.Run(new[] { "--redact", f, "--out", f }, o, e));
    }
}
