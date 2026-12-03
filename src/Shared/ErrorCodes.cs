using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace IntuneTools.Shared;

/// <summary>What a result code means and what to do next.</summary>
public sealed class ErrorExplanation
{
    public uint Code { get; init; }
    public string Hex => $"0x{Code:X8}";
    public int Decimal => unchecked((int)Code);
    /// <summary>SyncML status (e.g. 500) when the code is a SyncML status or Intune's 0x87D10000 + status.</summary>
    public int? SyncMLStatus { get; init; }
    public string Meaning { get; init; } = "";
    public string Hint { get; init; } = "";
    /// <summary>table (documented code), syncml, facility (code family), windows (system message), unknown.</summary>
    public string Kind { get; init; } = "unknown";

    /// <summary>One line for grids and logs.</summary>
    public string Reason => SyncMLStatus is int s && Kind != "table" ? $"SyncML {s}: {Meaning}" : Meaning;

    public override string ToString()
    {
        var head = SyncMLStatus is int s && Code < 1000 ? $"SyncML {s}" : $"{Hex} ({Decimal})";
        return Hint.Length > 0 ? $"{head}: {Reason}\nNext step: {Hint}" : $"{head}: {Reason}";
    }
}

/// <summary>
/// Result codes from the MDM event log and the Intune portal (data/mdm-error-codes.json, embedded):
/// documented codes, SyncML status codes (also as Intune's 0x87D10000 + status, e.g. 0x87D101F4 =
/// -2016345612 = Syncml(500)), code families (0x8600xxxx OMA-DM, 0x82B0xxxx Policy CSP, …) and as a
/// last resort the Windows message for the code.
/// Accepts 0x87D101F4, 87D101F4, -2016345612, 2016345612 (the portal sometimes drops the sign) and 500.
/// </summary>
public sealed class ErrorCodes
{
    private sealed record Info(string Meaning, string Hint);
    private sealed record Range(uint Base, uint First, uint Last);
    private sealed record Facility(uint Mask, uint Value, string Meaning, string Hint);

    private readonly Dictionary<uint, Info> codes = new();
    private readonly Dictionary<int, Info> syncml = new();
    private readonly List<Range> ranges = new();
    private readonly List<Facility> facilities = new();

    private static ErrorCodes embedded;

    public static ErrorCodes LoadEmbedded()
    {
        if (embedded != null) return embedded;
        using var s = OpenEmbeddedStream() ?? throw new InvalidOperationException("mdm-error-codes.json not embedded.");
        using var r = new StreamReader(s);
        return embedded = Parse(r.ReadToEnd());
    }

    public static Stream OpenEmbeddedStream() =>
        typeof(ErrorCodes).Assembly.GetManifestResourceStream("mdm-error-codes.json");

    public static ErrorCodes Parse(string json)
    {
        var e = new ErrorCodes();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("codes", out var cs))
            foreach (var p in cs.EnumerateObject())
                if (TryParseHex(p.Name, out var c)) e.codes[c] = ReadInfo(p.Value);
        if (root.TryGetProperty("syncml", out var sm))
            foreach (var p in sm.EnumerateObject())
                if (int.TryParse(p.Name, out var n)) e.syncml[n] = ReadInfo(p.Value);
        if (root.TryGetProperty("syncmlRanges", out var rs))
            foreach (var r in rs.EnumerateArray())
                if (TryParseHex(Str(r, "base"), out var b) && TryParseHex(Str(r, "first"), out var f) && TryParseHex(Str(r, "last"), out var l))
                    e.ranges.Add(new Range(b, f, l));
        if (root.TryGetProperty("facilities", out var fs))
            foreach (var f in fs.EnumerateArray())
                if (TryParseHex(Str(f, "mask"), out var m) && TryParseHex(Str(f, "value"), out var v))
                    e.facilities.Add(new Facility(m, v, Str(f, "meaning"), Str(f, "hint")));
        return e;
    }

    /// <summary>Explains a code typed by a user or read from a log; null if the text is not a code.</summary>
    public ErrorExplanation Explain(string input)
    {
        if (!TryParseCode(input, out var code, out var isSyncml)) return null;
        return isSyncml ? ExplainSyncml((int)code) : Explain(code);
    }

    public ErrorExplanation Explain(uint code)
    {
        if (codes.TryGetValue(code, out var info))
            return new ErrorExplanation { Code = code, Meaning = info.Meaning, Hint = info.Hint, Kind = "table", SyncMLStatus = SyncmlOf(code) };

        var status = SyncmlOf(code);
        if (status is int st)
        {
            var s = ExplainSyncml(st);
            return new ErrorExplanation { Code = code, SyncMLStatus = st, Meaning = s.Meaning, Hint = s.Hint, Kind = "syncml" };
        }

        var win = WindowsMessage(code);
        var fac = facilities.FirstOrDefault(f => (code & f.Mask) == f.Value);
        if (fac != null)
            return new ErrorExplanation
            {
                Code = code, Kind = "facility",
                Meaning = win != null ? $"{fac.Meaning} {win}" : fac.Meaning,
                Hint = fac.Hint,
            };
        if (win != null) return new ErrorExplanation { Code = code, Meaning = win, Kind = "windows" };
        return new ErrorExplanation { Code = code, Meaning = "Unknown code.", Kind = "unknown" };
    }

    public ErrorExplanation ExplainSyncml(int status) =>
        syncml.TryGetValue(status, out var i)
            ? new ErrorExplanation { Code = (uint)status, SyncMLStatus = status, Meaning = i.Meaning, Hint = i.Hint, Kind = "syncml" }
            : new ErrorExplanation { Code = (uint)status, SyncMLStatus = status, Meaning = "SyncML status not in the table.", Kind = "unknown" };

    private int? SyncmlOf(uint code)
    {
        foreach (var r in ranges)
            if (code >= r.First && code <= r.Last) return (int)(code - r.Base);
        return null;
    }

    /// <summary>
    /// Parses 0x…, 8 hex digits, a signed or unsigned decimal HRESULT, or a SyncML status (100–599).
    /// </summary>
    public static bool TryParseCode(string input, out uint code, out bool isSyncml)
    {
        code = 0; isSyncml = false;
        if (string.IsNullOrWhiteSpace(input)) return false;
        var s = input.Trim().Trim('(', ')', '.', ',', ';');
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return TryParseHex(s, out code);
        if (s.Length == 8 && s.Any(char.IsLetter) && uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)) return true;
        if (!long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return false;
        if (n >= 100 && n <= 599) { code = (uint)n; isSyncml = true; return true; }
        if (n >= 0 && n <= 0xFFFF) { code = (uint)n; return true; }   // plain Win32 error code
        if (n < 0 && n >= int.MinValue) { code = unchecked((uint)(int)n); return true; }
        // The portal sometimes shows a negative HRESULT without its sign (e.g. 2016281112 for 0x87D1FDE8).
        if (n >= 1_000_000_000 && n <= int.MaxValue) { code = unchecked((uint)(int)-n); return true; }
        if (n > int.MaxValue && n <= uint.MaxValue) { code = (uint)n; return true; }
        return false;
    }

    private static string WindowsMessage(uint code)
    {
        try
        {
            // HRESULT_FROM_WIN32: the Win32 code is in the low word.
            int lookup = (code & 0xFFFF0000) == 0x80070000 ? (int)(code & 0xFFFF) : unchecked((int)code);
            var msg = new Win32Exception(lookup).Message;
            if (string.IsNullOrWhiteSpace(msg) || msg.StartsWith("Unknown error", StringComparison.OrdinalIgnoreCase)) return null;
            return msg.Trim().TrimEnd('.') + ".";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return null; }
    }

    private static bool TryParseHex(string s, out uint v)
    {
        v = 0;
        if (string.IsNullOrEmpty(s)) return false;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v);
    }

    private static Info ReadInfo(JsonElement e) => new(Str(e, "meaning"), Str(e, "hint"));

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
}
