using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IntuneTools.Shared;

/// <summary>Names (property, setting, column) that the comparison skips. Wildcards * and ? are allowed.</summary>
public sealed class IgnoreList
{
    private readonly List<Regex> patterns;

    public IgnoreList(IEnumerable<string> names)
    {
        Names = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToList();
        patterns = Names
            .Select(n => new Regex("^" + Regex.Escape(n).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            .ToList();
    }

    public static IgnoreList None { get; } = new(Array.Empty<string>());

    public IReadOnlyList<string> Names { get; }

    /// <summary>The default list embedded from data/compare-ignore.json.</summary>
    public static IgnoreList LoadDefault()
    {
        using var s = typeof(IgnoreList).Assembly.GetManifestResourceStream("compare-ignore.json");
        if (s == null) return None;
        using var r = new StreamReader(s);
        return Parse(r.ReadToEnd());
    }

    public static IgnoreList Load(string path) => Parse(File.ReadAllText(path));

    public static IgnoreList Parse(string json)
    {
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'));
        var root = doc.RootElement;
        var arr = root.ValueKind == JsonValueKind.Array ? root : root.TryGetProperty("ignore", out var i) ? i : default;
        return new IgnoreList(arr.ValueKind == JsonValueKind.Array
            ? arr.EnumerateArray().Select(e => e.GetString() ?? "")
            : Array.Empty<string>());
    }

    public bool IsIgnored(string name) => !string.IsNullOrEmpty(name) && patterns.Any(p => p.IsMatch(name));
}

/// <summary>One comparable value of a report, keyed across devices.</summary>
public sealed class CompareItem
{
    public string Category { get; init; } = "";

    /// <summary>Normalized key: kind|scope|area|setting (lower case).</summary>
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Setting { get; init; } = "";
    public string Value { get; init; } = "";
    public string Source { get; init; } = "";
    public bool Conflict { get; init; }
}

public enum DiffStatus
{
    Equal,
    Different,
    OnlyInA,
    OnlyInB,
    Conflict,
}

public sealed class DiffItem
{
    public string Category { get; init; } = "";
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Setting { get; init; } = "";
    public string ValueA { get; init; }
    public string ValueB { get; init; }
    public string SourceA { get; init; }
    public string SourceB { get; init; }
    public bool ConflictA { get; init; }
    public bool ConflictB { get; init; }
    public DiffStatus Status { get; init; }

    public string StatusText => DiffEngine.StatusText(Status, ConflictA, ConflictB);
}

public sealed class DiffResult
{
    public string NameA { get; init; } = "A";
    public string NameB { get; init; } = "B";
    public List<DiffItem> Items { get; } = new();

    public int Count(DiffStatus s) => Items.Count(i => i.Status == s);

    public bool HasDifferences => Items.Any(i => i.Status != DiffStatus.Equal);

    public string Summary =>
        $"{Count(DiffStatus.Equal)} equal · {Count(DiffStatus.Different)} different · {Count(DiffStatus.OnlyInA)} only in A · " +
        $"{Count(DiffStatus.OnlyInB)} only in B · {Count(DiffStatus.Conflict)} conflict";
}

public sealed class MatrixRow
{
    public string Category { get; init; } = "";
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Setting { get; init; } = "";

    /// <summary>One value per device; null = not present on that device.</summary>
    public string[] Values { get; init; } = Array.Empty<string>();
    public bool[] Conflicts { get; init; } = Array.Empty<bool>();

    public bool Differs => Values.Any(v => v == null) || Values.Distinct(StringComparer.Ordinal).Count() > 1 || Conflicts.Any(c => c);
}

public sealed class MatrixResult
{
    public List<string> Devices { get; } = new();
    public List<MatrixRow> Rows { get; } = new();

    public int DifferingRows => Rows.Count(r => r.Differs);
}

/// <summary>
/// Compares reports: device vs device, device vs baseline, before vs after (A↔B) and N devices (matrix).
/// Policy key = Scope + Area + Setting (case-insensitive); apps, scripts, enrollments, Entra join,
/// co-management and hardware/security values are compared as well.
/// </summary>
public static class DiffEngine
{
    public static string StatusText(DiffStatus s, bool conflictA = false, bool conflictB = false) => s switch
    {
        DiffStatus.Equal => "Equal",
        DiffStatus.Different => "Different",
        DiffStatus.OnlyInA => "Only in A",
        DiffStatus.OnlyInB => "Only in B",
        DiffStatus.Conflict => conflictA && conflictB ? "Conflict in A+B" : conflictA ? "Conflict in A" : "Conflict in B",
        _ => s.ToString(),
    };

    /// <summary>All comparable values of a report, in report order, one per key.</summary>
    public static List<CompareItem> Extract(ReportDocument doc, SettingCatalog catalog = null, IgnoreList ignore = null)
    {
        catalog ??= SettingCatalog.Empty;
        ignore ??= IgnoreList.None;
        var items = new List<CompareItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(CompareItem i)
        {
            if (seen.Add(i.Key)) items.Add(i);
        }

        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Rows(doc, Sections.Conflicts))
            if (r["Area"].Length > 0 && r["Setting"].Length > 0)
                conflicts.Add($"{Scope(r)}|{r["Area"]}|{r["Setting"]}");

        foreach (var r in Rows(doc, Sections.AppliedPolicies))
        {
            string scope = Scope(r), area = r["Area"], set = r["Setting"];
            if (set.Length == 0 || ignore.IsIgnored(set)) continue;
            var cat = catalog.Find(scope, area, set);
            Add(new CompareItem
            {
                Category = $"Policy ({scope})",
                Key = $"policy|{scope}|{area}|{set}".ToLowerInvariant(),
                DisplayName = r["FriendlyName"].Length > 0 ? r["FriendlyName"] : cat?.DisplayName ?? "",
                Setting = $"{area}/{set}",
                Value = r["Value"],
                Source = r["Sources"],
                Conflict = r["State"] == RowState.Conflict || conflicts.Contains($"{scope}|{area}|{set}"),
            });
        }

        AddGrouped(doc, Sections.Win32Apps, "AppId", "Win32 App", "app", r => ResultWithCode(r), Add);
        AddGrouped(doc, Sections.Scripts, "PolicyId", "Script", "script", r => ResultWithCode(r), Add);
        AddGrouped(doc, Sections.Enrollments, "ProviderID", "Enrollment", "enrollment",
            r => $"State {r["EnrollmentState"]} / Type {r["EnrollmentType"]}", Add);
        AddGrouped(doc, Sections.GraphPolicyStates, "PolicyName", "Intune Policy (Graph)", "graph", r => r["State"], Add);

        // Settings that failed to apply (key: CSP path), compared by result code
        foreach (var r in Rows(doc, Sections.Errors))
        {
            if (r["CspPath"].Length == 0 || ignore.IsIgnored(r["Setting"])) continue;
            Add(new CompareItem
            {
                Category = "Failed setting",
                Key = $"error|{r["CspPath"]}".ToLowerInvariant(),
                DisplayName = r["FriendlyName"],
                Setting = r["Area"].Length > 0 ? $"{r["Area"]}/{r["Setting"]}" : r["CspPath"],
                Value = r["Result"].Length > 0 ? $"{r["Result"]} {r["Reason"]}".Trim() : r["Reason"],
                Source = r["Source"],
            });
        }

        // Compliance checks: whether the requirement is met (OS version by value)
        foreach (var r in Rows(doc, Sections.Compliance))
        {
            if (r["Check"].Length == 0 || ignore.IsIgnored(r["Check"])) continue;
            Add(new CompareItem
            {
                Category = "Compliance",
                Key = $"compliance|{r["Check"]}".ToLowerInvariant(),
                Setting = r["Check"],
                Value = r["Met"].Length > 0 ? r["Met"] : r["Value"],
                Source = r["Value"],
            });
        }

        foreach (var key in new[] { Sections.EntraJoin, Sections.CoManagement, Sections.Hardware })
        {
            var section = doc[key];
            if (section == null) continue;
            foreach (var r in section.Rows)
            {
                var prop = section.IsObject ? r["Property"] : "";
                if (prop.Length == 0 || ignore.IsIgnored(prop)) continue;
                Add(new CompareItem
                {
                    Category = section.Title,
                    Key = $"{key}|{prop}".ToLowerInvariant(),
                    Setting = prop,
                    Value = r["Value"],
                });
            }
        }

        return items;
    }

    public static DiffResult Compare(ReportDocument a, ReportDocument b, SettingCatalog catalog = null, IgnoreList ignore = null)
    {
        var ia = Extract(a, catalog, ignore);
        var ib = Extract(b, catalog, ignore).ToDictionary(i => i.Key, StringComparer.Ordinal);
        var result = new DiffResult { NameA = a.DeviceName, NameB = b.DeviceName };

        foreach (var x in ia)
        {
            if (!ib.Remove(x.Key, out var y))
            {
                result.Items.Add(Item(x, null, DiffStatus.OnlyInA));
                continue;
            }

            var status = x.Conflict || y.Conflict ? DiffStatus.Conflict
                : string.Equals(x.Value.Trim(), y.Value.Trim(), StringComparison.Ordinal) ? DiffStatus.Equal
                : DiffStatus.Different;
            result.Items.Add(Item(x, y, status));
        }

        // Keys only in B, in B's order
        foreach (var y in Extract(b, catalog, ignore).Where(i => ib.ContainsKey(i.Key)))
            result.Items.Add(Item(null, y, DiffStatus.OnlyInB));

        return result;
    }

    public static MatrixResult Matrix(IReadOnlyList<ReportDocument> docs, SettingCatalog catalog = null, IgnoreList ignore = null)
    {
        var result = new MatrixResult();
        var perDevice = docs.Select(d => Extract(d, catalog, ignore).ToDictionary(i => i.Key, StringComparer.Ordinal)).ToList();
        result.Devices.AddRange(UniqueNames(docs.Select(d => d.DeviceName)));

        var order = new List<CompareItem>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in docs.Select(d => Extract(d, catalog, ignore)))
            foreach (var i in d)
                if (keys.Add(i.Key)) order.Add(i);

        foreach (var i in order)
        {
            var display = perDevice.Select(p => p.TryGetValue(i.Key, out var v) ? v.DisplayName : null).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "";
            result.Rows.Add(new MatrixRow
            {
                Category = i.Category,
                Key = i.Key,
                DisplayName = display,
                Setting = i.Setting,
                Values = perDevice.Select(p => p.TryGetValue(i.Key, out var v) ? v.Value : null).ToArray(),
                Conflicts = perDevice.Select(p => p.TryGetValue(i.Key, out var v) && v.Conflict).ToArray(),
            });
        }

        return result;
    }

    private static DiffItem Item(CompareItem a, CompareItem b, DiffStatus status)
    {
        var any = a ?? b;
        return new DiffItem
        {
            Category = any.Category,
            Key = any.Key,
            DisplayName = !string.IsNullOrEmpty(a?.DisplayName) ? a.DisplayName : b?.DisplayName ?? "",
            Setting = any.Setting,
            ValueA = a?.Value,
            ValueB = b?.Value,
            SourceA = a?.Source,
            SourceB = b?.Source,
            ConflictA = a?.Conflict ?? false,
            ConflictB = b?.Conflict ?? false,
            Status = status,
        };
    }

    private static void AddGrouped(ReportDocument doc, string section, string keyColumn, string category, string kind,
        Func<ReportRow, string> value, Action<CompareItem> add)
    {
        var info = doc[section];
        if (info == null) return;
        foreach (var g in info.Rows.Where(r => r[keyColumn].Length > 0).GroupBy(r => r[keyColumn], StringComparer.OrdinalIgnoreCase))
        {
            var first = g.First();
            add(new CompareItem
            {
                Category = category,
                Key = $"{kind}|{g.Key}".ToLowerInvariant(),
                DisplayName = first["DisplayName"].Length > 0 ? first["DisplayName"] : first["AppName"],
                Setting = g.Key,
                Value = string.Join("; ", g.Select(value).Distinct(StringComparer.Ordinal)),
            });
        }
    }

    private static string ResultWithCode(ReportRow r)
    {
        var code = r["ErrorCode"];
        if (code.Length == 0 || code == "0") return r["Result"];
        return long.TryParse(code, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? $"{r["Result"]} (0x{unchecked((uint)n):X8})"
            : $"{r["Result"]} ({code})";
    }

    private static string Scope(ReportRow r) => r["Scope"].Length > 0 ? r["Scope"] : "Device";

    private static IEnumerable<ReportRow> Rows(ReportDocument doc, string key) => doc[key]?.Rows ?? Enumerable.Empty<ReportRow>();

    private static IEnumerable<string> UniqueNames(IEnumerable<string> names)
    {
        var used = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var n in names)
        {
            used[n] = used.TryGetValue(n, out var c) ? c + 1 : 1;
            yield return used[n] == 1 ? n : $"{n} ({used[n]})";
        }
    }
}
