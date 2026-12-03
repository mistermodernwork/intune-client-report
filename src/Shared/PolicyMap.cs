using System.Globalization;
using System.Text.Json;

namespace IntuneTools.Shared;

/// <summary>One setting configured by an Intune policy (from an exported policy JSON).</summary>
public sealed class PolicySetting
{
    public string Policy { get; init; } = "";
    public string PolicyType { get; init; } = "";
    /// <summary>Normalized CSP key, e.g. device_vendor_msft_policy_config_camera_allowcamera.</summary>
    public string Key { get; init; } = "";
    public string Value { get; init; } = "";
    public string File { get; init; } = "";
}

/// <summary>A Windows compliance policy (Graph windows10CompliancePolicy properties).</summary>
public sealed class CompliancePolicy
{
    public string Name { get; init; } = "";
    public string File { get; init; } = "";
    public Dictionary<string, string> Rules { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Intune policy names, expected values and conflicts without any sign-in on the device.
/// The input is a folder of policy JSON files exported by an admin:
/// <list type="bullet">
/// <item>Settings catalog: Intune admin center › Configuration › policy › … › <b>Export JSON</b>
/// (also Graph <c>configurationPolicies/{id}?$expand=settings</c>).</item>
/// <item>Custom profiles with OMA-URIs (Graph <c>windows10CustomConfiguration</c>, <c>omaSettings</c>).</item>
/// <item>Windows compliance policies (Graph <c>windows10CompliancePolicy</c>), checked against the Compliance section.</item>
/// </list>
/// A file may hold one policy, an array, or a Graph list (<c>{"value":[…]}</c>).
/// Matching uses the CSP path: a setting definition id like
/// <c>device_vendor_msft_policy_config_camera_allowcamera</c> equals the path
/// <c>./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera</c> in lower case with "_" for "/".
/// </summary>
public sealed class PolicyMap
{
    private readonly Dictionary<string, List<PolicySetting>> byKey = new(StringComparer.OrdinalIgnoreCase);

    public List<PolicySetting> Settings { get; } = new();
    public List<CompliancePolicy> CompliancePolicies { get; } = new();
    public List<string> Files { get; } = new();
    public List<string> Warnings { get; } = new();

    public int PolicyCount => Settings.Select(s => s.Policy).Distinct(StringComparer.OrdinalIgnoreCase).Count() + CompliancePolicies.Count;
    public bool IsEmpty => Settings.Count == 0 && CompliancePolicies.Count == 0;

    public string Summary => IsEmpty ? "no policy exports"
        : $"{PolicyCount} policies ({Settings.Count} settings, {CompliancePolicies.Count} compliance) from {Files.Count} file(s)";

    /// <summary>The folder "policies" next to the EXE, if it exists.</summary>
    public static string DefaultFolder()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "policies");
        return Directory.Exists(dir) ? dir : null;
    }

    public static PolicyMap LoadFolder(string folder)
    {
        var map = new PolicyMap();
        if (folder == null || !Directory.Exists(folder)) return map;
        foreach (var f in Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try { map.Add(File.ReadAllText(f), Path.GetFileName(f)); }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                map.Warnings.Add($"{Path.GetFileName(f)}: {ex.Message}");
            }
        }

        return map;
    }

    public static PolicyMap Parse(string json, string fileName = "policy.json")
    {
        var map = new PolicyMap();
        map.Add(json, fileName);
        return map;
    }

    public void Add(string json, string fileName)
    {
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'), new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        int before = Settings.Count + CompliancePolicies.Count;
        foreach (var policy in Policies(doc.RootElement)) AddPolicy(policy, fileName);
        if (Settings.Count + CompliancePolicies.Count > before) Files.Add(fileName);
        else Warnings.Add($"{fileName}: no settings catalog, custom OMA-URI or Windows compliance policy found.");
    }

    /// <summary>Policies configuring a CSP key (normalized).</summary>
    public IReadOnlyList<PolicySetting> For(string key) =>
        key != null && byKey.TryGetValue(key, out var l) ? l : Array.Empty<PolicySetting>();

    /// <summary>./Device/Vendor/MSFT/Policy/Config/Camera/AllowCamera → device_vendor_msft_policy_config_camera_allowcamera.</summary>
    public static string NormalizeUri(string uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return null;
        var s = uri.Trim().TrimStart('.').TrimStart('/').ToLowerInvariant();
        if (s.StartsWith("vendor/", StringComparison.Ordinal)) s = "device/" + s;
        return s.Replace('/', '_');
    }

    public static string KeyFor(string scope, string area, string setting) =>
        NormalizeUri($"./{(string.IsNullOrEmpty(scope) ? "Device" : scope)}/Vendor/MSFT/Policy/Config/{area}/{setting}");

    #region Parsing
    private static IEnumerable<JsonElement> Policies(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in root.EnumerateArray()) foreach (var p in Policies(e)) yield return p;
        }
        else if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array)
                foreach (var p in Policies(v)) yield return p;
            else
                yield return root;
        }
    }

    private void AddPolicy(JsonElement p, string file)
    {
        string name = FirstString(p, "name", "displayName");
        if (string.IsNullOrEmpty(name)) name = Path.GetFileNameWithoutExtension(file);
        string odataType = FirstString(p, "@odata.type");

        if (odataType.Contains("CompliancePolicy", StringComparison.OrdinalIgnoreCase)
            || (odataType.Length == 0 && (p.TryGetProperty("osMinimumVersion", out _) || p.TryGetProperty("bitLockerEnabled", out _))))
        {
            var cp = new CompliancePolicy { Name = name, File = file };
            foreach (var prop in p.EnumerateObject())
                if (ComplianceRules.IsKnown(prop.Name) && Scalar(prop.Value) is string v && v.Length > 0)
                    cp.Rules[prop.Name] = v;
            if (cp.Rules.Count > 0) CompliancePolicies.Add(cp);
            return;
        }

        if (p.TryGetProperty("omaSettings", out var oma) && oma.ValueKind == JsonValueKind.Array)
        {
            foreach (var o in oma.EnumerateArray())
                Add(new PolicySetting
                {
                    Policy = name, PolicyType = "Custom (OMA-URI)", File = file,
                    Key = NormalizeUri(FirstString(o, "omaUri")), Value = Scalar(o.TryGetProperty("value", out var ov) ? ov : default) ?? "",
                });
            return;
        }

        if (p.TryGetProperty("settings", out var settings))
            Walk(settings, name, file);
    }

    /// <summary>Every object with a settingDefinitionId is a setting instance; children are walked too.</summary>
    private void Walk(JsonElement e, string policy, string file)
    {
        if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in e.EnumerateArray()) Walk(x, policy, file);
            return;
        }

        if (e.ValueKind != JsonValueKind.Object) return;
        var id = FirstString(e, "settingDefinitionId");
        if (id.Length > 0)
            Add(new PolicySetting { Policy = policy, PolicyType = "Settings catalog", File = file, Key = id.ToLowerInvariant(), Value = InstanceValue(e, id) });

        foreach (var prop in e.EnumerateObject())
            if (prop.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) Walk(prop.Value, policy, file);
    }

    private static string InstanceValue(JsonElement instance, string id)
    {
        string Option(JsonElement v)
        {
            var s = FirstString(v, "value");
            // Choice options are "<definitionId>_<option>"; the option is usually the CSP value (0/1).
            return s.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase) ? s[(id.Length + 1)..] : s;
        }

        if (instance.TryGetProperty("choiceSettingValue", out var c) && c.ValueKind == JsonValueKind.Object) return Option(c);
        if (instance.TryGetProperty("simpleSettingValue", out var sv) && sv.ValueKind == JsonValueKind.Object)
            return Scalar(sv.TryGetProperty("value", out var x) ? x : default) ?? "";
        if (instance.TryGetProperty("choiceSettingCollectionValue", out var cc) && cc.ValueKind == JsonValueKind.Array)
            return string.Join(", ", cc.EnumerateArray().Select(Option));
        if (instance.TryGetProperty("simpleSettingCollectionValue", out var sc) && sc.ValueKind == JsonValueKind.Array)
            return string.Join(", ", sc.EnumerateArray().Select(v => Scalar(v.TryGetProperty("value", out var y) ? y : default) ?? ""));
        return "";
    }

    private void Add(PolicySetting s)
    {
        if (string.IsNullOrEmpty(s.Key)) return;
        Settings.Add(s);
        if (!byKey.TryGetValue(s.Key, out var l)) byKey[s.Key] = l = new List<PolicySetting>();
        l.Add(s);
    }

    private static string FirstString(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return "";
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
        return "";
    }

    private static string Scalar(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        _ => null,
    };
    #endregion

    #region Annotate a report
    /// <summary>
    /// Adds to the report: PolicyName / Expected / ConflictReason on applied settings and errors, a
    /// "Policies (local)" section (per policy: applied, different, errors, missing, conflicts), conflict rows
    /// for settings that several policies set to different values, and the compliance evaluation.
    /// Returns the number of report rows that got a policy name.
    /// </summary>
    public int Annotate(ReportDocument doc)
    {
        if (IsEmpty || doc == null) return 0;
        int named = 0;

        // Applied settings: key → row
        var applied = new Dictionary<string, ReportRow>(StringComparer.OrdinalIgnoreCase);
        var policies = doc[Sections.AppliedPolicies];
        if (policies != null)
        {
            policies.EnsureColumn("Expected", "Value");
            policies.EnsureColumn("PolicyName");
            foreach (var row in policies.Rows)
            {
                var key = row["CspPath"].Length > 0 ? NormalizeUri(row["CspPath"]) : KeyFor(row["Scope"], row["Area"], row["Setting"]);
                applied[key] = row;
                var hits = For(key);
                if (hits.Count == 0) continue;
                named++;
                row.Set("PolicyName", MergeNames(row["PolicyName"], hits));
                row.Set("Expected", Expected(hits));
                if (IsConflict(hits))
                {
                    policies.EnsureColumn("ConflictReason");
                    row.Set("State", RowState.Conflict);
                    row.Set("ConflictReason", ConflictText(hits, row["Value"]));
                }
            }
        }

        // Errors: by CSP URI
        var errorKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = doc[Sections.Errors];
        if (errors != null)
        {
            foreach (var row in errors.Rows)
            {
                var key = NormalizeUri(row["CspPath"].Length > 0 ? row["CspPath"] : row["CspUri"]);
                if (key == null) continue;
                errorKeys.Add(key);
                var hits = For(key);
                if (hits.Count == 0) continue;
                named++;
                errors.EnsureColumn("PolicyName", "Setting");
                row.Set("PolicyName", MergeNames(row["PolicyName"], hits));
            }
        }

        // Settings several policies set to different values (the Intune "conflict")
        var conflictKeys = byKey.Where(kv => IsConflict(kv.Value)).Select(kv => kv.Key).ToList();
        if (conflictKeys.Count > 0)
        {
            var conflicts = doc.GetOrAddSection(Sections.Conflicts);
            foreach (var key in conflictKeys)
            {
                applied.TryGetValue(key, out var row);
                conflicts.AddRow(new Dictionary<string, string>
                {
                    ["Type"] = "Policies set different values",
                    ["Scope"] = row?["Scope"] ?? (key.StartsWith("user_", StringComparison.Ordinal) ? "User" : "Device"),
                    ["Area"] = row?["Area"] ?? "",
                    ["Setting"] = row?["Setting"] ?? key,
                    ["Detail"] = ConflictText(byKey[key], row?["Value"]),
                });
            }
        }

        // Per policy
        var section = doc.GetOrAddSection(Sections.PolicyMap);
        foreach (var g in Settings.GroupBy(s => s.Policy, StringComparer.OrdinalIgnoreCase))
        {
            int total = 0, ok = 0, different = 0, failed = 0, missing = 0, conflict = 0;
            foreach (var s in g.GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).Select(x => x.First()))
            {
                total++;
                if (IsConflict(For(s.Key))) conflict++;
                if (errorKeys.Contains(s.Key)) failed++;
                else if (applied.TryGetValue(s.Key, out var row))
                {
                    if (SameValue(s.Value, row["Value"]) == false) different++; else ok++;
                }
                else if (s.Key.Contains("_policy_config_", StringComparison.Ordinal)) missing++;
                // other CSPs (BitLocker, Defender, …) are not in PolicyManager: neither applied nor missing
            }

            section.AddRow(new Dictionary<string, string>
            {
                ["Policy"] = g.Key,
                ["Type"] = g.First().PolicyType,
                ["Settings"] = total.ToString(CultureInfo.InvariantCulture),
                ["Applied"] = ok.ToString(CultureInfo.InvariantCulture),
                ["Different"] = different.ToString(CultureInfo.InvariantCulture),
                ["Errors"] = failed.ToString(CultureInfo.InvariantCulture),
                ["Missing"] = missing.ToString(CultureInfo.InvariantCulture),
                ["Conflicts"] = conflict.ToString(CultureInfo.InvariantCulture),
                ["File"] = g.First().File,
            });
        }

        foreach (var cp in CompliancePolicies)
            section.AddRow(ComplianceRules.Evaluate(doc, cp));

        return named;
    }

    /// <summary>Names already in the report (e.g. from Graph) first, then the policies from the exports.</summary>
    private static string MergeNames(string existing, IEnumerable<PolicySetting> hits) =>
        string.Join("; ", existing.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat(hits.Select(h => h.Policy)).Distinct(StringComparer.OrdinalIgnoreCase));

    private static string Expected(IReadOnlyList<PolicySetting> hits) =>
        hits.Select(h => h.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() <= 1
            ? hits[0].Value
            : string.Join("; ", hits.Select(h => $"{h.Policy}={h.Value}"));

    private static bool IsConflict(IReadOnlyList<PolicySetting> hits) =>
        hits.Select(h => h.Policy).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1
        && hits.Select(h => h.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;

    private static string ConflictText(IReadOnlyList<PolicySetting> hits, string deviceValue)
    {
        var parts = string.Join(", ", hits.Select(h => $"{h.Policy} sets {(h.Value.Length > 0 ? h.Value : "(configured)")}"));
        return string.IsNullOrEmpty(deviceValue) ? parts : $"{parts}; device has {deviceValue}";
    }

    /// <summary>true/false when both values are comparable (numbers or equal text), null when unknown (e.g. ADMX XML).</summary>
    public static bool? SameValue(string expected, string actual)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(actual)) return null;
        if (string.Equals(expected.Trim(), actual.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
        if (long.TryParse(expected, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a)
            && long.TryParse(actual, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b)) return a == b;
        if (bool.TryParse(expected, out var x) && long.TryParse(actual, out var y)) return x == (y != 0);
        return null;
    }
    #endregion
}

/// <summary>
/// Windows compliance rules that can be checked on the device. Names are the Graph windows10CompliancePolicy
/// properties; the collector writes one Compliance row per rule (Check = property name, Met = True/False).
/// </summary>
public static class ComplianceRules
{
    private static readonly HashSet<string> Booleans = new(StringComparer.OrdinalIgnoreCase)
    {
        "bitLockerEnabled", "secureBootEnabled", "codeIntegrityEnabled", "storageRequireEncryption", "tpmRequired",
        "activeFirewallRequired", "defenderEnabled", "rtpEnabled", "antivirusRequired", "antiSpywareRequired",
        "signatureOutOfDate", "passwordRequired",
    };

    private static readonly HashSet<string> Versions = new(StringComparer.OrdinalIgnoreCase) { "osMinimumVersion", "osMaximumVersion" };

    public static bool IsKnown(string property) => Booleans.Contains(property) || Versions.Contains(property);

    /// <summary>Checks one compliance policy against the report's Compliance rows and marks the rows.</summary>
    public static Dictionary<string, string> Evaluate(ReportDocument doc, CompliancePolicy policy)
    {
        var section = doc.GetOrAddSection(Sections.Compliance);
        section.EnsureColumn("PolicyName");
        section.EnsureColumn("Required");
        section.EnsureColumn("State");
        ReportRow Row(string check) => section.Rows.FirstOrDefault(r => string.Equals(r["Check"], check, StringComparison.OrdinalIgnoreCase));

        int total = 0, met = 0, failed = 0, unknown = 0;
        var osRow = Row("osVersion");
        foreach (var (rule, required) in policy.Rules)
        {
            bool? ok;
            ReportRow row;
            if (Booleans.Contains(rule))
            {
                if (!string.Equals(required, "True", StringComparison.OrdinalIgnoreCase)) continue;   // not required
                row = Row(rule);
                ok = row == null || row["Met"].Length == 0 ? null : string.Equals(row["Met"], "True", StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                row = osRow;
                ok = row == null || !Version.TryParse(row["Value"], out var have) || !Version.TryParse(required, out var need) ? null
                    : rule.Equals("osMinimumVersion", StringComparison.OrdinalIgnoreCase) ? have >= need : have <= need;
            }

            total++;
            if (ok == true) met++; else if (ok == false) failed++; else unknown++;
            if (row == null)
            {
                row = section.AddRow(new Dictionary<string, string> { ["Check"] = rule, ["Value"] = "", ["Met"] = "", ["Detail"] = "Not collected on this device." });
            }

            Append(row, "PolicyName", policy.Name);
            Append(row, "Required", $"{rule}={required}");
            var state = ok == false ? RowState.Error : ok == null ? RowState.Warning : RowState.Ok;
            if (Rank(state) > Rank(row["State"])) row.Set("State", state);
        }

        return new Dictionary<string, string>
        {
            ["Policy"] = policy.Name,
            ["Type"] = "Compliance",
            ["Settings"] = total.ToString(CultureInfo.InvariantCulture),
            ["Applied"] = met.ToString(CultureInfo.InvariantCulture),
            ["Different"] = "0",
            ["Errors"] = failed.ToString(CultureInfo.InvariantCulture),
            ["Missing"] = unknown.ToString(CultureInfo.InvariantCulture),
            ["Conflicts"] = "0",
            ["File"] = policy.File,
        };
    }

    private static int Rank(string state) => state switch { RowState.Error => 3, RowState.Warning => 2, RowState.Ok => 1, _ => 0 };

    private static void Append(ReportRow row, string column, string value)
    {
        var cur = row[column];
        if (cur.Split("; ").Contains(value, StringComparer.OrdinalIgnoreCase)) return;
        row.Set(column, cur.Length == 0 ? value : $"{cur}; {value}");
    }
}
