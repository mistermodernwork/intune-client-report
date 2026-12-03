using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace IntuneTools.Shared;

/// <summary>
/// Replaces personal and tenant identifiers in a report JSON with stable placeholders, so a report can be
/// shared with a vendor, in a ticket or in a GitHub issue.
/// <list type="bullet">
/// <item>Identity properties (computer name, serial, device/enrollment id, UPN, user SID, tenant) get a
/// placeholder per kind: DEVICE-01, SERIAL-01, 00000000-0000-0000-0000-000000000001, user01@example.invalid,
/// S-1-5-21-0-0-0-1001, TENANT-01.</item>
/// <item>Every original value found that way is also replaced inside all other strings (error messages,
/// paths), as are e-mail addresses, user SIDs and user profile paths anywhere in the document.</item>
/// </list>
/// One instance keeps its mapping across files: redact a whole folder with the same instance and the same
/// user or tenant gets the same placeholder in every file, so comparisons and the matrix still work.
/// The mapping is never written out.
/// </summary>
public sealed class ReportRedactor
{
    private enum Kind { Device, Serial, Guid, Upn, Sid, Tenant, Profile }

    /// <summary>Property names whose value is an identity, and the placeholder kind.</summary>
    private static readonly Dictionary<string, Kind> IdentityProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ComputerName"] = Kind.Device,
        ["DeviceName"] = Kind.Device,
        ["SerialNumber"] = Kind.Serial,
        ["DeviceId"] = Kind.Guid,
        ["EnrollmentId"] = Kind.Guid,
        ["AzureAdDeviceId"] = Kind.Guid,
        ["TenantId"] = Kind.Guid,
        ["AadTenantId"] = Kind.Guid,
        ["CloudAssignedTenantId"] = Kind.Guid,
        ["CloudAssignedTenantDomain"] = Kind.Tenant,
        ["UPN"] = Kind.Upn,
        ["UserPrincipalName"] = Kind.Upn,
        ["UserEmail"] = Kind.Upn,
        ["User"] = Kind.Sid,
        ["UserSid"] = Kind.Sid,
        ["TenantName"] = Kind.Tenant,
    };

    private static readonly Regex EmailPattern = new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.Compiled);
    private static readonly Regex SidPattern = new(@"S-1-(5-21|12-1)(-\d+){3,}", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    // Profile folder after \Users\ or /Users/ (Public, Default, All Users and Default User are not personal).
    private static readonly Regex ProfilePattern = new(@"(?<=[\\/]Users[\\/])(?!(Public|Default|Default User|All Users)([\\/""]|$))[^\\/""\s]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex GuidPattern = new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", RegexOptions.Compiled);

    private readonly Dictionary<string, string> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Kind, int> _counters = new();

    /// <summary>Number of distinct original values replaced so far (across all files of this instance).</summary>
    public int ReplacedValues => _map.Count;

    public string Redact(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })
                   ?? throw new InvalidDataException("Empty JSON.");

        // Pass 1: identity properties, so their values are known before free text is scanned.
        Collect(root, null);
        // Pass 2: every string value.
        var result = Rewrite(root, null);
        return result?.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) ?? "null";
    }

    public void RedactFile(string source, string target)
    {
        var text = File.ReadAllText(source);
        File.WriteAllText(target, Redact(text), new UTF8Encoding(false));
    }

    /// <summary>The default target for a redacted copy: report.json → report.redacted.json.</summary>
    public static string DefaultTarget(string source) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source)) ?? ".", Path.GetFileNameWithoutExtension(source) + ".redacted.json");

    private void Collect(JsonNode node, string property)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var kv in o) Collect(kv.Value, kv.Key);
                break;
            case JsonArray a:
                foreach (var item in a) Collect(item, property);
                break;
            case JsonValue v when property != null && IdentityProperties.TryGetValue(property, out var kind):
                var s = ScalarText(v);
                if (!string.IsNullOrWhiteSpace(s)) Placeholder(s.Trim(), KindFor(kind, s.Trim()));
                break;
        }
    }

    private JsonNode Rewrite(JsonNode node, string property)
    {
        switch (node)
        {
            case JsonObject o:
                var obj = new JsonObject();
                foreach (var kv in o) obj[kv.Key] = Rewrite(kv.Value, kv.Key);
                return obj;
            case JsonArray a:
                var arr = new JsonArray();
                foreach (var item in a) arr.Add(Rewrite(item, property));
                return arr;
            case JsonValue v when v.TryGetValue<string>(out var s):
                if (property != null && IdentityProperties.TryGetValue(property, out var kind) && !string.IsNullOrWhiteSpace(s))
                    return JsonValue.Create(Placeholder(s.Trim(), KindFor(kind, s.Trim())));
                return JsonValue.Create(Scrub(s));
            case JsonValue v when property != null && IdentityProperties.ContainsKey(property) && !string.IsNullOrWhiteSpace(ScalarText(v)):
                // a number used as an identity (e.g. a serial)
                return JsonValue.Create(Placeholder(ScalarText(v).Trim(), KindFor(IdentityProperties[property], ScalarText(v).Trim())));
            default:
                return node?.DeepClone();
        }
    }

    /// <summary>Replaces known identities, e-mail addresses, user SIDs and profile names in free text.</summary>
    public string Scrub(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        var s = EmailPattern.Replace(text, m => Placeholder(m.Value, Kind.Upn));
        s = SidPattern.Replace(s, m => Placeholder(m.Value, Kind.Sid));
        s = ProfilePattern.Replace(s, m => Placeholder(m.Value, Kind.Profile));

        // Known identities (longest first, so "PC-01.contoso.com" wins over "PC-01"). Skip very short values:
        // replacing "1" or "PC" inside unrelated text would corrupt the report.
        foreach (var kv in _map.Where(kv => kv.Key.Length >= 4).OrderByDescending(kv => kv.Key.Length).ToList())
        {
            if (s.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) < 0) continue;
            s = Regex.Replace(s, Regex.Escape(kv.Key), kv.Value.Replace("$", "$$"), RegexOptions.IgnoreCase);
        }

        return s;
    }

    private static Kind KindFor(Kind declared, string value) =>
        declared == Kind.Sid && !SidPattern.IsMatch(value)
            ? (GuidPattern.IsMatch(value) ? Kind.Guid : EmailPattern.IsMatch(value) ? Kind.Upn : Kind.Profile)
        : declared == Kind.Guid && !GuidPattern.IsMatch(value) ? Kind.Serial
        : declared;

    private string Placeholder(string original, Kind kind)
    {
        if (_map.TryGetValue(original, out var existing)) return existing;
        if (IsPlaceholder(original)) return original;

        _counters.TryGetValue(kind, out var n);
        _counters[kind] = ++n;
        var p = kind switch
        {
            Kind.Device => $"DEVICE-{n:00}",
            Kind.Serial => $"SERIAL-{n:00}",
            Kind.Guid => $"00000000-0000-0000-0000-{n:000000000000}",
            Kind.Upn => $"user{n:00}@example.invalid",
            Kind.Sid => $"S-1-5-21-0-0-0-{1000 + n}",
            Kind.Tenant => $"TENANT-{n:00}",
            _ => $"user{n:00}",
        };
        _map[original] = p;
        return p;
    }

    /// <summary>Values that are already placeholders stay as they are, so redacting twice changes nothing.</summary>
    private static bool IsPlaceholder(string s) =>
        Regex.IsMatch(s, @"^(DEVICE-\d+|SERIAL-\d+|TENANT-\d+|user\d+(@example\.invalid)?|S-1-5-21-0-0-0-\d+|00000000-0000-0000-0000-\d{12})$", RegexOptions.IgnoreCase);

    private static string ScalarText(JsonValue v) =>
        v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.ToJsonString(),
            _ => null,
        };
}
