using IntuneTools.Shared;
using Xunit;

namespace IntuneTools.Tests;

public class ReportDocumentTests
{
    [Fact]
    public void Load_ReadsDeviceNameAndSections()
    {
        var doc = ReportDocument.Load(Samples.Path("device-a.json"));

        Assert.Equal("PC-DEMO01", doc.DeviceName);
        Assert.Equal(8, doc[Sections.AppliedPolicies].Rows.Count);
        Assert.True(doc[Sections.Hardware].IsObject);
        Assert.Equal("16", doc[Sections.Hardware].Rows.Single(r => r["Property"] == "RAM_GB")["Value"]);
    }

    [Fact]
    public void Load_WrapsSingleObjectListSection()
    {
        // Windows PowerShell writes a list with one entry as a plain object.
        var doc = ReportDocument.Load(Samples.Path("device-a.json"));

        var enrollments = doc[Sections.Enrollments];
        Assert.False(enrollments.IsObject);
        Assert.Single(enrollments.Rows);
        Assert.Equal("MS DM Server", enrollments.Rows[0]["ProviderID"]);
    }

    [Fact]
    public void Parse_NormalizesLegacyDatesBooleansAndNulls()
    {
        var doc = ReportDocument.Parse("""
            { "Hardware": { "LastBoot": "\/Date(1764576000000)\/", "TPMReady": true, "Missing": null } }
            """);

        var rows = doc[Sections.Hardware].Rows;
        Assert.Equal("2025-12-01 08:00:00", rows.Single(r => r["Property"] == "LastBoot")["Value"]);
        Assert.Equal("True", rows.Single(r => r["Property"] == "TPMReady")["Value"]);
        Assert.Equal("", rows.Single(r => r["Property"] == "Missing")["Value"]);
    }
}

internal static class Samples
{
    public static string Path(string file) => System.IO.Path.Combine(AppContext.BaseDirectory, "samples", file);
}
