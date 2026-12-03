using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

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
    /// <summary>exitcode (installer/script exit code), table (documented code), syncml, facility (code family), windows (system message), unknown.</summary>
    public string Kind { get; init; } = "unknown";

    /// <summary>One line for grids and logs.</summary>
    public string Reason => SyncMLStatus is int s && Kind != "table" ? $"SyncML {s}: {Meaning}" : Meaning;

    public override string ToString()
    {
        var head = SyncMLStatus is int s && Code < 1000 ? $"SyncML {s}"
            : Kind == "exitcode" || (Kind == "unknown" && Code <= 0xFFFF) ? $"Exit code {Code}"
            : $"{Hex} ({Decimal})";
        return Hint.Length > 0 ? $"{head}: {Reason}\nNext step: {Hint}" : $"{head}: {Reason}";
    }
}

/// <summary>Reason for one line of an Intune Management Extension log.</summary>
/// <param name="Code">Result code found in the line (hex HRESULT or decimal exit code), empty if none.</param>
/// <param name="Source">code, pattern (known message), exception or text (the message itself).</param>
public sealed record ImeLogExplanation(string Code, string Reason, string Hint, string Source, bool IsSuccess);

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
    private sealed record LogPattern(Regex Pattern, string Meaning, string Hint);

    private readonly Dictionary<uint, Info> codes = new();
    private readonly Dictionary<int, Info> syncml = new();
    private readonly List<Range> ranges = new();
    private readonly List<Facility> facilities = new();
    private readonly Dictionary<uint, Info> exitCodes = new();
    private readonly List<LogPattern> logPatterns = new();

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
        if (root.TryGetProperty("exitCodes", out var xs))
            foreach (var p in xs.EnumerateObject())
                if (uint.TryParse(p.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var n)) e.exitCodes[n] = ReadInfo(p.Value);
        if (root.TryGetProperty("imeLogPatterns", out var ps))
            foreach (var p in ps.EnumerateArray())
                if (Str(p, "pattern").Length > 0)
                    e.logPatterns.Add(new LogPattern(new Regex(Str(p, "pattern"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), Str(p, "meaning"), Str(p, "hint")));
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
        // 0-65535: an installer or script exit code (1603, 3010, …) before the Windows message
        if (code <= 0xFFFF && exitCodes.TryGetValue(code, out var exit))
            return new ErrorExplanation { Code = code, Meaning = exit.Meaning, Hint = exit.Hint, Kind = "exitcode" };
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
        return new ErrorExplanation
        {
            Code = code, Kind = "unknown",
            Meaning = code <= 0xFFFF ? $"Exit code {code} (defined by the installer or script)." : "Unknown code.",
        };
    }

    private static readonly Regex HexInText = new(@"0x([0-9A-Fa-f]{8})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex CodeInText = new(@"(?i)(lpExitCode|exit ?code|return ?code|error ?code|result ?code|hresult)\s*(?:is|=|:)?\s*\(?(-?\d{1,11})\b", RegexOptions.CultureInvariant);
    private static readonly Regex ExceptionInText = new(@"([A-Za-z_][\w\.]*Exception)(?::\s*([^\r\n]{1,200}))?", RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new(@"^\s*\[([^\]]+)\]", RegexOptions.CultureInvariant);
    private static readonly Regex Tags = new(@"^\s*(\[[^\]]*\]\s*)+", RegexOptions.CultureInvariant);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.CultureInvariant);

    /// <summary>
    /// A readable reason for one Intune Management Extension log line: the result code in the text
    /// (hex HRESULT or exit code), a known message pattern, a .NET exception, else the area and the
    /// message itself. Mirrors Get-ImeErrorReason in the collector.
    /// </summary>
    public ImeLogExplanation ExplainImeMessage(string message)
    {
        message ??= "";
        uint? code = null; string codeText = "";
        var hex = HexInText.Match(message);
        if (hex.Success) { code = uint.Parse(hex.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture); codeText = $"0x{code:X8}"; }
        else
        {
            var m = CodeInText.Match(message);
            if (m.Success && long.TryParse(m.Groups[2].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n))
            {
                if (n >= 0 && n <= 0xFFFF) { code = (uint)n; codeText = n.ToString(CultureInfo.InvariantCulture); }
                else if (n >= int.MinValue && n <= uint.MaxValue) { code = unchecked((uint)(n & 0xFFFFFFFF)); codeText = $"0x{code:X8}"; }
            }
        }

        var why = code is uint c ? Explain(c) : null;
        var pat = logPatterns.FirstOrDefault(p => p.Pattern.IsMatch(message));
        var ex = ExceptionInText.Match(message);
        string exType = ex.Success ? ex.Groups[1].Value.Split('.')[^1] : "", exText = ex.Success ? ex.Groups[2].Value.Trim() : "";
        string source = why != null ? "code" : pat != null ? "pattern" : ex.Success ? "exception" : "text";

        string reason, hint;
        if (why != null && why.Kind is "exitcode" or "table" or "syncml")
        {
            reason = why.Reason;
            hint = why.Hint.Length > 0 ? why.Hint : pat?.Hint ?? "";
        }
        else if (pat != null)
        {
            reason = why != null ? $"{pat.Meaning} ({codeText}: {why.Reason})" : pat.Meaning;
            hint = pat.Hint.Length > 0 ? pat.Hint : why?.Hint ?? "";
        }
        else if (why != null) { reason = why.Reason; hint = why.Hint; }
        else if (ex.Success) { reason = exText.Length > 0 ? $"{exText} ({exType})" : exType; hint = ""; }
        else
        {
            var tag = Tag.Match(message) is { Success: true } t ? t.Groups[1].Value : "";
            string area = Regex.IsMatch(tag, "Win32App", RegexOptions.IgnoreCase) ? "Win32 app"
                : Regex.IsMatch(tag, "PowerShell|AgentExecutor", RegexOptions.IgnoreCase) ? "PowerShell script"
                : Regex.IsMatch(tag, "^HS|Health", RegexOptions.IgnoreCase) ? "Remediation script"
                : "Intune Management Extension";
            var shortText = Spaces.Replace(Tags.Replace(message, ""), " ").Trim();
            if (shortText.Length > 200) shortText = shortText[..200] + "…";
            reason = $"{area} error: {shortText}"; hint = "";
        }

        bool success = why?.Kind == "exitcode" && code is 0 or 1707 or 3010 or 1641;
        return new ImeLogExplanation(codeText, reason, hint, source, success);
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
