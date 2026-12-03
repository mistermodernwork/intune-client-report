using System.Text.Json;
using System.Text.RegularExpressions;

namespace IntuneTools.Shared;

/// <summary>A setting definition from the Intune Settings Catalog (data/settings-catalog.json).</summary>
public sealed class CatalogSetting
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public string BaseUri { get; init; } = "";
    public string OffsetUri { get; init; } = "";
    public IReadOnlyList<string> Keywords { get; init; } = Array.Empty<string>();

    /// <summary>"Device" or "User" for Policy CSP settings, otherwise empty.</summary>
    public string Scope { get; internal set; } = "";

    /// <summary>Policy CSP area (e.g. Camera), otherwise empty.</summary>
    public string Area { get; internal set; } = "";

    /// <summary>Policy CSP setting (e.g. AllowCamera), otherwise empty.</summary>
    public string Setting { get; internal set; } = "";

    public string CspPath => BaseUri + OffsetUri;

    /// <summary>"Area/Setting" for Policy CSP settings, otherwise the catalog name.</summary>
    public string ShortPath => Area.Length > 0 ? $"{Area}/{Setting}" : Name;
}

/// <summary>
/// Offline settings catalog for friendly names. Maps PolicyManager Area/Setting to the
/// catalog entry via baseUri + offsetUri; falls back to a unique setting name.
/// </summary>
public sealed class SettingCatalog
{
    private static readonly Regex PolicyCsp = new(
        @"^\./(Device|User)/Vendor/MSFT/Policy/Config/([^/]+)/([^/]+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static SettingCatalog embedded;
    private readonly Dictionary<string, CatalogSetting> byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<CatalogSetting>> byName = new(StringComparer.OrdinalIgnoreCase);

    private SettingCatalog(List<CatalogSetting> settings, string source)
    {
        Settings = settings;
        Source = source;
        foreach (var s in settings)
        {
            var m = PolicyCsp.Match(s.CspPath);
            if (m.Success)
            {
                s.Scope = char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value[1..].ToLowerInvariant();
                s.Area = m.Groups[2].Value;
                s.Setting = m.Groups[3].Value;
                byPath.TryAdd(Key(s.Scope, s.Area, s.Setting), s);
            }

            if (s.Name.Length > 0)
            {
                if (!byName.TryGetValue(s.Name, out var list)) byName[s.Name] = list = new List<CatalogSetting>();
                list.Add(s);
            }
        }
    }

    public static SettingCatalog Empty { get; } = new(new List<CatalogSetting>(), "empty");

    public IReadOnlyList<CatalogSetting> Settings { get; }

    public string Source { get; }

    /// <summary>The catalog embedded in the assembly (data/settings-catalog.json at build time).</summary>
    public static SettingCatalog LoadEmbedded()
    {
        if (embedded != null) return embedded;
        using var s = typeof(SettingCatalog).Assembly.GetManifestResourceStream("settings-catalog.json");
        if (s == null) return embedded = Empty;
        using var r = new StreamReader(s);
        return embedded = Parse(r.ReadToEnd());
    }

    /// <summary>Raw embedded catalog JSON (null when not embedded), e.g. to hand it to the collector script.</summary>
    public static Stream OpenEmbeddedStream() =>
        typeof(SettingCatalog).Assembly.GetManifestResourceStream("settings-catalog.json");

    public static SettingCatalog Load(string path) => Parse(File.ReadAllText(path));

    public static SettingCatalog Parse(string json)
    {
        using var doc = JsonDocument.Parse(json.TrimStart('﻿'));
        var root = doc.RootElement;
        var source = root.TryGetProperty("source", out var src) ? src.GetString() : "";
        var items = root.ValueKind == JsonValueKind.Array ? root
            : root.TryGetProperty("settings", out var st) ? st : default;
        var list = new List<CatalogSetting>();
        if (items.ValueKind == JsonValueKind.Array)
        {
            foreach (var e in items.EnumerateArray())
            {
                list.Add(new CatalogSetting
                {
                    Id = Str(e, "id"),
                    Name = Str(e, "name"),
                    DisplayName = Str(e, "displayName"),
                    Description = Str(e, "description"),
                    BaseUri = Str(e, "baseUri"),
                    OffsetUri = Str(e, "offsetUri"),
                    Keywords = e.TryGetProperty("keywords", out var k) && k.ValueKind == JsonValueKind.Array
                        ? k.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToArray()
                        : Array.Empty<string>(),
                });
            }
        }

        return new SettingCatalog(list, source);
    }

    /// <summary>Normalized key Scope/Area/Setting, case-insensitive.</summary>
    public static string Key(string scope, string area, string setting) =>
        $"{(string.IsNullOrEmpty(scope) ? "Device" : scope)}/{area}/{setting}".ToLowerInvariant();

    /// <summary>Catalog entry for a PolicyManager setting, or null.</summary>
    public CatalogSetting Find(string scope, string area, string setting)
    {
        if (byPath.TryGetValue(Key(scope, area, setting), out var hit)) return hit;
        return setting != null && byName.TryGetValue(setting, out var list) && list.Count == 1 ? list[0] : null;
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
}
