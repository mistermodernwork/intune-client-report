using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IntuneTools.Shared;

/// <summary>One row of a section; cell values are already normalized to text.</summary>
public sealed class ReportRow
{
    private readonly Dictionary<string, string> cells;

    public ReportRow(IDictionary<string, string> cells) =>
        this.cells = new Dictionary<string, string>(cells, StringComparer.OrdinalIgnoreCase);

    /// <summary>Cell text, or an empty string when the column is missing.</summary>
    public string this[string column] => cells.TryGetValue(column, out var v) ? v ?? "" : "";

    public bool Has(string column) => cells.ContainsKey(column);

    /// <summary>Sets a cell (used when a report is enriched locally, e.g. with the policy map).</summary>
    public void Set(string column, string value) => cells[column] = value ?? "";

    public IReadOnlyDictionary<string, string> Cells => cells;
}

/// <summary>A report section as a table. Object sections become Property/Value rows.</summary>
public sealed class ReportSection
{
    public ReportSection(SectionInfo info, bool isObject)
    {
        Info = info;
        IsObject = isObject;
    }

    public SectionInfo Info { get; }
    public string Key => Info.Key;
    public string Title => Info.Title;
    public bool IsObject { get; }
    public List<string> Columns { get; } = new();
    public List<ReportRow> Rows { get; } = new();

    /// <summary>Adds the column if it is missing (keeps the order of existing columns).</summary>
    public void EnsureColumn(string column, string after = null)
    {
        if (Columns.Contains(column, StringComparer.OrdinalIgnoreCase)) return;
        int i = after == null ? -1 : Columns.FindIndex(c => string.Equals(c, after, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) Columns.Insert(i + 1, column); else Columns.Add(column);
    }

    public ReportRow AddRow(IDictionary<string, string> cells)
    {
        foreach (var c in cells.Keys) EnsureColumn(c);
        var row = new ReportRow(cells);
        Rows.Add(row);
        return row;
    }
}

/// <summary>A report JSON written by Get-IntuneClientReport.ps1 (or a baseline saved by Intune Policy Compare).</summary>
public sealed class ReportDocument
{
    private static readonly Regex MsDate = new(@"^/Date\((-?\d+)([+-]\d{4})?\)/$", RegexOptions.Compiled);
    private readonly List<ReportSection> sections = new();

    public string SourcePath { get; private set; }

    /// <summary>Hardware.ComputerName, the baseline name, or the file name.</summary>
    public string DeviceName { get; private set; }

    public bool IsBaseline { get; private set; }

    public IReadOnlyList<ReportSection> Sections => sections;

    public ReportSection this[string key] =>
        sections.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));

    public int TotalRows => sections.Sum(s => s.Rows.Count);

    /// <summary>The section, created empty (in the order of <see cref="Shared.Sections.All"/>) if the report has none.</summary>
    public ReportSection GetOrAddSection(string key)
    {
        var existing = this[key];
        if (existing != null) return existing;
        var info = Shared.Sections.Find(key) ?? throw new ArgumentException($"Unknown section {key}.");
        var section = new ReportSection(info, isObject: false);
        int order = Shared.Sections.All.ToList().IndexOf(info);
        int at = sections.FindIndex(s => Shared.Sections.All.ToList().IndexOf(s.Info) > order);
        if (at < 0) sections.Add(section); else sections.Insert(at, section);
        return section;
    }

    public static ReportDocument Load(string path) => Parse(File.ReadAllText(path), path);

    public static ReportDocument Parse(string json, string sourcePath = null)
    {
        var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'), options);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Report JSON must be an object.");

        var report = new ReportDocument { SourcePath = sourcePath };
        foreach (var info in Shared.Sections.All)
        {
            if (!TryGetProperty(root, info.Key, out var el) || el.ValueKind == JsonValueKind.Null) continue;
            report.sections.Add(ToSection(info, el));
        }

        if (TryGetProperty(root, "Baseline", out var bl) && bl.ValueKind == JsonValueKind.Object)
        {
            report.IsBaseline = true;
            if (TryGetProperty(bl, "Name", out var n)) report.DeviceName = Text(n);
        }

        if (string.IsNullOrEmpty(report.DeviceName))
        {
            var name = report[Shared.Sections.Hardware]?.Rows.FirstOrDefault(r => r["Property"] == "ComputerName")?["Value"];
            report.DeviceName = !string.IsNullOrEmpty(name) ? name
                : sourcePath != null ? Path.GetFileNameWithoutExtension(sourcePath) : "Report";
        }

        return report;
    }

    private static bool TryGetProperty(JsonElement el, string name, out JsonElement value)
    {
        foreach (var p in el.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = p.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static ReportSection ToSection(SectionInfo info, JsonElement el)
    {
        if (!info.IsArray && el.ValueKind == JsonValueKind.Object)
        {
            var obj = new ReportSection(info, isObject: true);
            obj.Columns.Add("Property");
            obj.Columns.Add("Value");
            foreach (var p in el.EnumerateObject())
                obj.Rows.Add(new ReportRow(new Dictionary<string, string> { ["Property"] = p.Name, ["Value"] = Text(p.Value) }));
            return obj;
        }

        // Windows PowerShell writes a one-element list as a plain object: wrap it again.
        var section = new ReportSection(info, isObject: false);
        var items = el.ValueKind == JsonValueKind.Array ? el.EnumerateArray().ToList() : new List<JsonElement> { el };
        foreach (var item in items.Where(i => i.ValueKind == JsonValueKind.Object))
            foreach (var p in item.EnumerateObject())
                if (!section.Columns.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) section.Columns.Add(p.Name);
        if (section.Columns.Count == 0) section.Columns.Add("Value");

        foreach (var item in items)
        {
            var cells = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (item.ValueKind == JsonValueKind.Object)
                foreach (var p in item.EnumerateObject()) cells[p.Name] = Text(p.Value);
            else
                cells[section.Columns[0]] = Text(item);
            section.Rows.Add(new ReportRow(cells));
        }

        return section;
    }

    /// <summary>
    /// JSON value as text. Dates in the old Windows PowerShell form (\/Date(ms)\/) become
    /// "yyyy-MM-dd HH:mm:ss" (UTC); arrays are joined with ", ".
    /// </summary>
    public static string Text(JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.String:
                var s = v.GetString() ?? "";
                var m = MsDate.Match(s);
                if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
                    return DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                return s;
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return "";
            case JsonValueKind.True:
                return "True";
            case JsonValueKind.False:
                return "False";
            case JsonValueKind.Number:
                return v.GetRawText();
            case JsonValueKind.Array:
                return string.Join(", ", v.EnumerateArray().Select(Text));
            case JsonValueKind.Object:
                foreach (var p in v.EnumerateObject())
                    if (p.Name == "DateTime") return Text(p.Value);
                return v.GetRawText();
            default:
                return v.GetRawText();
        }
    }
}
