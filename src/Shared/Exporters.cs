using System.Net;
using System.Text;

namespace IntuneTools.Shared;

public enum ExportFormat
{
    Html,
    Csv,
    Markdown,
}

/// <summary>HTML diff report, CSV and Markdown (tickets, blog posts) for A↔B results and N-device matrices.</summary>
public static class Exporters
{
    private const string Css = """
        <style>
        body{font-family:Segoe UI,Arial,sans-serif;margin:24px;color:#1f2328;background:#fafafa}
        h1{color:#0078d4;margin-bottom:4px}.muted{color:#666;font-size:12px}
        .cards{display:flex;gap:12px;margin:16px 0}.card{background:#fff;border:1px solid #ddd;border-radius:6px;padding:10px 16px;min-width:110px}
        .card b{display:block;font-size:24px}.eq b{color:#1a7f37}.df b{color:#cf222e}.oa b,.ob b{color:#9a6700}.cf b{color:#bc4c00}
        table{border-collapse:collapse;font-size:12px;width:100%;background:#fff}
        th{background:#0078d4;color:#fff;text-align:left;padding:6px}td{border-bottom:1px solid #ddd;padding:5px;vertical-align:top}
        tr.eq td{background:#eaf6ec}tr.df td{background:#fde7e9}tr.oa td,tr.ob td{background:#fff8c5}tr.cf td{background:#ffe2cc}
        </style>
        """;

    public static ExportFormat FormatFromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".csv" => ExportFormat.Csv,
        ".md" or ".markdown" => ExportFormat.Markdown,
        _ => ExportFormat.Html,
    };

    public static string Render(DiffResult r, ExportFormat format, bool onlyDiff) => format switch
    {
        ExportFormat.Csv => ToCsv(r, onlyDiff),
        ExportFormat.Markdown => ToMarkdown(r, onlyDiff),
        _ => ToHtml(r, onlyDiff),
    };

    public static string Render(MatrixResult m, ExportFormat format, bool onlyDiff) => format switch
    {
        ExportFormat.Csv => ToCsv(m, onlyDiff),
        ExportFormat.Markdown => ToMarkdown(m, onlyDiff),
        _ => ToHtml(m, onlyDiff),
    };

    public static void Write(string path, string content) =>
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: FormatFromPath(path) == ExportFormat.Csv));

    public static string CssClass(DiffStatus s) => s switch
    {
        DiffStatus.Equal => "eq",
        DiffStatus.Different => "df",
        DiffStatus.OnlyInA => "oa",
        DiffStatus.OnlyInB => "ob",
        _ => "cf",
    };

    private static IEnumerable<DiffItem> Filter(DiffResult r, bool onlyDiff) => r.Items.Where(i => !onlyDiff || i.Status != DiffStatus.Equal);

    public static string ToHtml(DiffResult r, bool onlyDiff)
    {
        var sb = new StringBuilder();
        sb.Append($"<!DOCTYPE html><html><head><meta charset='utf-8'><title>Intune Policy Compare – {H(r.NameA)} vs {H(r.NameB)}</title>{Css}</head><body>");
        sb.Append($"<h1>Intune Policy Compare</h1><p class='muted'>A: <b>{H(r.NameA)}</b> · B: <b>{H(r.NameB)}</b> · generated {DateTime.Now:yyyy-MM-dd HH:mm}{(onlyDiff ? " · differences only" : "")}</p>");
        sb.Append("<div class='cards'>");
        Card(sb, "eq", r.Count(DiffStatus.Equal), "equal");
        Card(sb, "df", r.Count(DiffStatus.Different), "different");
        Card(sb, "oa", r.Count(DiffStatus.OnlyInA), "only in A");
        Card(sb, "ob", r.Count(DiffStatus.OnlyInB), "only in B");
        Card(sb, "cf", r.Count(DiffStatus.Conflict), "conflict");
        sb.Append("</div><table><tr><th>Category</th><th>DisplayName</th><th>Setting</th>");
        sb.Append($"<th>Value A</th><th>Value B</th><th>Source A</th><th>Source B</th><th>Status</th></tr>");
        foreach (var i in Filter(r, onlyDiff))
        {
            sb.Append($"<tr class='{CssClass(i.Status)}'><td>{H(i.Category)}</td><td>{H(i.DisplayName)}</td><td>{H(i.Setting)}</td>");
            sb.Append($"<td>{H(i.ValueA)}</td><td>{H(i.ValueB)}</td><td>{H(i.SourceA)}</td><td>{H(i.SourceB)}</td><td>{H(i.StatusText)}</td></tr>");
        }

        sb.Append("</table></body></html>");
        return sb.ToString();
    }

    public static string ToCsv(DiffResult r, bool onlyDiff)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Csv("Category", "DisplayName", "Setting", $"Value A ({r.NameA})", $"Value B ({r.NameB})", "Source A", "Source B", "Status"));
        foreach (var i in Filter(r, onlyDiff))
            sb.AppendLine(Csv(i.Category, i.DisplayName, i.Setting, i.ValueA, i.ValueB, i.SourceA, i.SourceB, i.StatusText));
        return sb.ToString();
    }

    public static string ToMarkdown(DiffResult r, bool onlyDiff)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## Intune Policy Compare: {M(r.NameA)} vs {M(r.NameB)}");
        sb.AppendLine();
        sb.AppendLine($"**{r.Summary}**");
        sb.AppendLine();
        sb.AppendLine("| Category | DisplayName | Setting | Value A | Value B | Source A | Source B | Status |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var i in Filter(r, onlyDiff))
            sb.AppendLine($"| {M(i.Category)} | {M(i.DisplayName)} | `{M(i.Setting)}` | {M(i.ValueA)} | {M(i.ValueB)} | {M(i.SourceA)} | {M(i.SourceB)} | {M(i.StatusText)} |");
        return sb.ToString();
    }

    public static string ToHtml(MatrixResult m, bool onlyDiff)
    {
        var sb = new StringBuilder();
        sb.Append($"<!DOCTYPE html><html><head><meta charset='utf-8'><title>Intune Policy Compare – {m.Devices.Count} devices</title>{Css}</head><body>");
        sb.Append($"<h1>Intune Policy Compare – {m.Devices.Count} devices</h1><p class='muted'>{m.Rows.Count} values · {m.DifferingRows} differ · generated {DateTime.Now:yyyy-MM-dd HH:mm}{(onlyDiff ? " · differences only" : "")}</p>");
        sb.Append("<table><tr><th>Category</th><th>DisplayName</th><th>Setting</th>");
        foreach (var d in m.Devices) sb.Append($"<th>{H(d)}</th>");
        sb.Append("<th>Status</th></tr>");
        foreach (var row in m.Rows.Where(x => !onlyDiff || x.Differs))
        {
            sb.Append($"<tr class='{(row.Differs ? "df" : "eq")}'><td>{H(row.Category)}</td><td>{H(row.DisplayName)}</td><td>{H(row.Setting)}</td>");
            for (int i = 0; i < row.Values.Length; i++) sb.Append($"<td>{H(MatrixCell(row, i))}</td>");
            sb.Append($"<td>{(row.Differs ? "Different" : "Equal")}</td></tr>");
        }

        sb.Append("</table></body></html>");
        return sb.ToString();
    }

    public static string ToCsv(MatrixResult m, bool onlyDiff)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Csv(new[] { "Category", "DisplayName", "Setting" }.Concat(m.Devices).Append("Status").ToArray()));
        foreach (var row in m.Rows.Where(x => !onlyDiff || x.Differs))
            sb.AppendLine(Csv(new[] { row.Category, row.DisplayName, row.Setting }
                .Concat(row.Values.Select((_, i) => MatrixCell(row, i))).Append(row.Differs ? "Different" : "Equal").ToArray()));
        return sb.ToString();
    }

    public static string ToMarkdown(MatrixResult m, bool onlyDiff)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"## Intune Policy Compare: {m.Devices.Count} devices");
        sb.AppendLine();
        sb.AppendLine($"**{m.Rows.Count} values · {m.DifferingRows} differ**");
        sb.AppendLine();
        sb.AppendLine("| Category | DisplayName | Setting | " + string.Join(" | ", m.Devices.Select(M)) + " | Status |");
        sb.AppendLine("|---|---|---|" + string.Concat(m.Devices.Select(_ => "---|")) + "---|");
        foreach (var row in m.Rows.Where(x => !onlyDiff || x.Differs))
            sb.AppendLine($"| {M(row.Category)} | {M(row.DisplayName)} | `{M(row.Setting)}` | " +
                          string.Join(" | ", row.Values.Select((_, i) => M(MatrixCell(row, i)))) + $" | {(row.Differs ? "Different" : "Equal")} |");
        return sb.ToString();
    }

    /// <summary>Cell text of the matrix: "—" when missing, "(conflict)" suffix when the device reports a conflict.</summary>
    public static string MatrixCell(MatrixRow row, int device) =>
        row.Values[device] == null ? "—" : row.Values[device] + (row.Conflicts[device] ? " (conflict)" : "");

    private static void Card(StringBuilder sb, string css, int n, string label) =>
        sb.Append($"<div class='card {css}'><b>{n}</b>{label}</div>");

    private static string H(string s) => WebUtility.HtmlEncode(s ?? "");

    private static string M(string s) => (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static string Csv(params string[] cells) =>
        string.Join(";", cells.Select(c => "\"" + (c ?? "").Replace("\"", "\"\"") + "\""));
}
