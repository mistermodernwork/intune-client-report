namespace IntuneTools.Shared;

/// <summary>Search options. Defaults: substring match on names, values not searched.</summary>
public sealed record SearchOptions
{
    /// <summary>Match a whole name (Area/Setting, setting, display name, CSP path, keyword) instead of a part.</summary>
    public bool Exact { get; init; }

    /// <summary>Also match the value and the source of a row.</summary>
    public bool InValues { get; init; }

    /// <summary>Add catalog settings that match but are not set on the device ("exists, not configured").</summary>
    public bool IncludeNotConfigured { get; init; } = true;

    public int MaxNotConfigured { get; init; } = 50;
}

/// <summary>Row states used by the search results.</summary>
public static class RowState
{
    public const string Ok = "OK";
    public const string Conflict = "Conflict";
    public const string Error = "Error";
    public const string Warning = "Warning";
    public const string NotConfigured = "NotConfigured";
}

/// <summary>One search hit. SectionKey/RowIndex point back to the row in its tab (-1 for catalog hints).</summary>
public sealed class SearchResult
{
    public string Category { get; init; } = "";
    public string SectionKey { get; init; } = "";
    public int RowIndex { get; init; } = -1;
    public string DisplayName { get; init; } = "";
    public string Setting { get; init; } = "";
    public string Value { get; init; } = "";
    public string Source { get; init; } = "";
    public string PolicyName { get; init; } = "";
    public string State { get; init; } = "";
    public string CspPath { get; init; } = "";
}

/// <summary>Case-insensitive matching shared by the setting search and the compare filter.</summary>
public static class SearchMatcher
{
    public static bool Matches(string term, bool exact, IEnumerable<string> fields)
    {
        foreach (var f in fields)
        {
            if (string.IsNullOrEmpty(f)) continue;
            if (exact ? string.Equals(f, term, StringComparison.OrdinalIgnoreCase)
                      : f.Contains(term, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}

/// <summary>
/// Global setting search over every section of a report. Rows are prepared once, so a search
/// over thousands of rows takes a few milliseconds. tools/Find-IntuneSetting.ps1 implements
/// the same rules for report JSON files without the GUI.
/// </summary>
public sealed class SettingSearchIndex
{
    private static readonly string[] NameColumns = { "Setting", "Check", "Policy", "PolicyName", "AppId", "PolicyId", "ProviderID", "Issue", "Message", "Type" };
    private static readonly string[] ValueColumns = { "Value", "Result", "State", "Code", "Level", "Severity", "Detail", "EnforcementState" };
    private static readonly string[] SourceColumns = { "Sources", "Source", "Provider", "Log" };

    private readonly List<Entry> entries = new();
    private readonly List<(CatalogSetting Setting, string[] Fields)> hints = new();

    public SettingSearchIndex(ReportDocument doc, SettingCatalog catalog)
    {
        catalog ??= SettingCatalog.Empty;
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in doc[Sections.Conflicts]?.Rows ?? new List<ReportRow>())
            if (r["Area"].Length > 0 && r["Setting"].Length > 0) conflicts.Add($"{r["Area"]}/{r["Setting"]}");

        var appliedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in doc.Sections)
        {
            for (int i = 0; i < section.Rows.Count; i++)
            {
                var e = BuildEntry(section, i, catalog, conflicts, out var cat);
                entries.Add(e);
                if (cat != null && section.Key == Sections.AppliedPolicies) appliedIds.Add(cat.Id);
            }
        }

        foreach (var c in catalog.Settings)
        {
            if (appliedIds.Contains(c.Id)) continue;
            var fields = new List<string> { c.DisplayName, c.Name, c.ShortPath, c.CspPath };
            fields.AddRange(c.Keywords);
            hints.Add((c, fields.ToArray()));
        }
    }

    /// <summary>Number of searchable rows.</summary>
    public int Count => entries.Count;

    public IReadOnlyList<SearchResult> Search(string term, SearchOptions options = null)
    {
        options ??= new SearchOptions();
        var results = new List<SearchResult>();
        term = term?.Trim();
        if (string.IsNullOrEmpty(term)) return results;

        foreach (var e in entries)
        {
            if (SearchMatcher.Matches(term, options.Exact, e.NameFields)
                || (options.InValues && SearchMatcher.Matches(term, options.Exact, e.ValueFields)))
                results.Add(e.Result);
        }

        if (options.IncludeNotConfigured)
        {
            int n = 0;
            foreach (var (c, fields) in hints)
            {
                if (n >= options.MaxNotConfigured) break;
                if (!SearchMatcher.Matches(term, options.Exact, fields)) continue;
                n++;
                results.Add(new SearchResult
                {
                    Category = "Settings Catalog",
                    DisplayName = c.DisplayName,
                    Setting = c.ShortPath,
                    State = RowState.NotConfigured,
                    CspPath = c.CspPath,
                });
            }
        }

        return results;
    }

    private static Entry BuildEntry(ReportSection section, int index, SettingCatalog catalog, HashSet<string> conflicts, out CatalogSetting cat)
    {
        var row = section.Rows[index];
        string area = row["Area"], set = row["Setting"];
        bool policyRow = area.Length > 0 && set.Length > 0;
        string setting, value;
        if (section.IsObject)
        {
            setting = row["Property"];
            value = row["Value"];
        }
        else
        {
            setting = policyRow ? $"{area}/{set}" : First(row, NameColumns);
            value = First(row, ValueColumns);
        }

        string scope = row["Scope"].Length > 0 ? row["Scope"] : "Device";
        cat = policyRow && (section.Key == Sections.AppliedPolicies || section.Key == Sections.Conflicts)
            ? catalog.Find(scope, area, set) : null;

        string displayName = FirstNonEmpty(row["FriendlyName"], row["DisplayName"], row["Name"], cat?.DisplayName);
        string cspPath = row["CspPath"].Length > 0 ? row["CspPath"]
            : section.Key == Sections.AppliedPolicies && policyRow ? $"./{scope}/Vendor/MSFT/Policy/Config/{area}/{set}" : "";
        string leaf = setting.Contains('/') ? setting[(setting.LastIndexOf('/') + 1)..] : setting;
        string source = First(row, SourceColumns);

        // Policy names (report, Graph or local policy exports) are searchable too: "WIN - Device Restrictions" lists its settings.
        var names = new List<string> { setting, leaf, displayName, displayName.Replace(" ", ""), cspPath };
        names.AddRange(row["PolicyName"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (cat != null) names.AddRange(cat.Keywords);

        return new Entry
        {
            NameFields = names.Where(s => s.Length > 0).ToArray(),
            ValueFields = new[] { value, source, row["Reason"] }.Where(s => s.Length > 0).ToArray(),   // "Search in values" also finds error reasons
            Result = new SearchResult
            {
                Category = section.Title,
                SectionKey = section.Key,
                RowIndex = index,
                DisplayName = displayName,
                Setting = setting,
                Value = value,
                Source = source,
                PolicyName = row["PolicyName"],
                State = StateOf(section.Key, row, policyRow ? $"{area}/{set}" : null, conflicts),
                CspPath = cspPath,
            },
        };
    }

    private static int CountCell(ReportRow row, string column) => int.TryParse(row[column], out var n) ? n : 0;

    /// <summary>State rules per section (OK / Conflict / Error / Warning).</summary>
    public static string StateOf(string sectionKey, ReportRow row, string areaSetting, ISet<string> conflicts)
    {
        switch (sectionKey)
        {
            case Sections.AppliedPolicies:
                if (row["State"].Length > 0) return row["State"];
                return areaSetting != null && conflicts.Contains(areaSetting) ? RowState.Conflict : RowState.Ok;
            case Sections.Conflicts:
                return RowState.Conflict;
            case Sections.Errors:
                return RowState.Error;
            case Sections.ImeErrors:
            case Sections.EventErrors:
                return row["Level"] == "Warning" ? RowState.Warning : RowState.Error;
            case Sections.Autopilot:
                return row["State"] switch { "Error" => RowState.Error, "Warning" => RowState.Warning, _ => RowState.Ok };
            case Sections.Compliance:
                return row["State"].Length > 0 ? row["State"] : row["Met"] == "False" ? RowState.Warning : RowState.Ok;   // not met, no policy export says it is required
            case Sections.PolicyMap:
                return CountCell(row, "Errors") > 0 ? RowState.Error
                    : CountCell(row, "Conflicts") > 0 ? RowState.Conflict
                    : CountCell(row, "Missing") > 0 || CountCell(row, "Different") > 0 ? RowState.Warning
                    : RowState.Ok;
            case Sections.GraphPolicyStates:
                return row["State"].ToLowerInvariant() switch { "error" => RowState.Error, "conflict" => RowState.Conflict, _ => RowState.Ok };
            case Sections.Win32Apps:
                return row["Result"] == "Error" ? RowState.Error : RowState.Ok;
            case Sections.Scripts:
                return row["Result"] is "Failed" or "Error" ? RowState.Error : RowState.Ok;
            case Sections.Issues:
                return row["Severity"] switch { "High" => RowState.Error, "Medium" => RowState.Warning, _ => RowState.Ok };
            default:
                return RowState.Ok;
        }
    }

    private static string First(ReportRow row, string[] columns)
    {
        foreach (var c in columns)
            if (row.Has(c)) return row[c];
        return "";
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";

    private sealed class Entry
    {
        public string[] NameFields { get; init; }
        public string[] ValueFields { get; init; }
        public SearchResult Result { get; init; }
    }
}
