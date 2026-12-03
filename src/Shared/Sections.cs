namespace IntuneTools.Shared;

/// <summary>A top-level section of a report JSON.</summary>
/// <param name="Key">Property name in the JSON.</param>
/// <param name="Title">Display title (tab, search category).</param>
/// <param name="IsArray">True when the section is a list of rows; false for a single object (property/value).</param>
public sealed record SectionInfo(string Key, string Title, bool IsArray);

/// <summary>Known report sections in display order. tools/Find-IntuneSetting.ps1 keeps the same list.</summary>
public static class Sections
{
    public const string Issues = "Issues";
    public const string Conflicts = "Conflicts";
    public const string AppliedPolicies = "AppliedPolicies";
    /// <summary>Computed locally from Intune policy exports (policies folder); not written by the collector.</summary>
    public const string PolicyMap = "PolicyMap";
    public const string GraphPolicyStates = "GraphPolicyStates";
    public const string Errors = "Errors";
    /// <summary>Errors from the Intune Management Extension logs, with a readable reason.</summary>
    public const string ImeErrors = "ImeErrors";
    /// <summary>Important Windows event log errors (Autopilot, OOBE, provisioning, crashes, disk, services, updates, BitLocker, LAPS).</summary>
    public const string EventErrors = "EventErrors";
    /// <summary>Windows Autopilot / device preparation and Enrollment Status Page checks.</summary>
    public const string Autopilot = "Autopilot";
    public const string Compliance = "Compliance";
    public const string Win32Apps = "Win32Apps";
    public const string Scripts = "Scripts";
    public const string EntraJoin = "EntraJoin";
    public const string Enrollments = "Enrollments";
    public const string CoManagement = "CoManagement";
    public const string Hardware = "Hardware";

    public static readonly IReadOnlyList<SectionInfo> All = new[]
    {
        new SectionInfo(Issues, "Issues", true),
        new SectionInfo(Conflicts, "Conflicts", true),
        new SectionInfo(AppliedPolicies, "Applied Policies", true),
        new SectionInfo(PolicyMap, "Policies (local)", true),
        new SectionInfo(GraphPolicyStates, "Intune Policies (Graph)", true),
        new SectionInfo(Errors, "Errors", true),
        new SectionInfo(ImeErrors, "IME log errors", true),
        new SectionInfo(EventErrors, "Event log errors", true),
        new SectionInfo(Compliance, "Compliance", true),
        new SectionInfo(Win32Apps, "Win32 Apps", true),
        new SectionInfo(Scripts, "Scripts", true),
        new SectionInfo(Autopilot, "Autopilot / ESP", true),
        new SectionInfo(EntraJoin, "Entra ID", false),
        new SectionInfo(Enrollments, "Enrollments", true),
        new SectionInfo(CoManagement, "Co-Management", false),
        new SectionInfo(Hardware, "Hardware", false),
    };

    public static SectionInfo Find(string key) =>
        All.FirstOrDefault(s => string.Equals(s.Key, key, StringComparison.OrdinalIgnoreCase));
}
