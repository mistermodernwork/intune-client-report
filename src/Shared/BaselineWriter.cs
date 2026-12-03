using System.Text;
using System.Text.Json;

namespace IntuneTools.Shared;

/// <summary>
/// "Save as baseline": writes the comparable sections of a report (golden device) as a baseline JSON.
/// Ignored names (device identities, timestamps) are left out, so the file can be shared.
/// A baseline loads like any report (ReportDocument) and can be used as A or B.
/// Errors are not kept: a baseline is the target state, so a failed setting on a device shows as a difference.
/// </summary>
public static class BaselineWriter
{
    private static readonly string[] Kept =
    {
        Sections.AppliedPolicies, Sections.Conflicts, Sections.Win32Apps, Sections.Scripts, Sections.Enrollments,
        Sections.GraphPolicyStates, Sections.Compliance, Sections.EntraJoin, Sections.CoManagement, Sections.Hardware,
    };

    public static string ToJson(ReportDocument doc, string name, IgnoreList ignore = null)
    {
        ignore ??= IgnoreList.None;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteStartObject("Baseline");
            w.WriteString("Name", string.IsNullOrWhiteSpace(name) ? "Baseline" : name);
            w.WriteString("Created", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            w.WriteString("Note", "Saved with Intune Policy Compare. Device identities and timestamps removed (compare-ignore.json).");
            w.WriteEndObject();

            foreach (var key in Kept)
            {
                var section = doc[key];
                if (section == null) continue;
                if (section.IsObject)
                {
                    w.WriteStartObject(section.Key);
                    foreach (var r in section.Rows.Where(r => !ignore.IsIgnored(r["Property"])))
                        w.WriteString(r["Property"], r["Value"]);
                    w.WriteEndObject();
                }
                else
                {
                    w.WriteStartArray(section.Key);
                    foreach (var r in section.Rows)
                    {
                        w.WriteStartObject();
                        foreach (var c in section.Columns.Where(c => r.Has(c) && !ignore.IsIgnored(c)))
                            w.WriteString(c, r[c]);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                }
            }

            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static void Save(ReportDocument doc, string path, string name, IgnoreList ignore = null) =>
        File.WriteAllText(path, ToJson(doc, name, ignore), new UTF8Encoding(false));
}
