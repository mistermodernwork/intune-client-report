using System.Diagnostics;
using System.Reflection;
using System.Text;
using IntuneTools.Shared;

namespace IntuneClientReport;

/// <summary>Collector options, from the GUI or from the command line.</summary>
public sealed class CollectOptions
{
    public string OutputPath { get; set; } = DefaultOutputPath;
    public int Days { get; set; } = 7;
    public bool ResolveWithGraph { get; set; }
    /// <summary>Graph sign-in with a device code on another device: no credentials typed on this device, no client secret.</summary>
    public bool UseDeviceCode { get; set; }
    public bool IncludeMdmDiag { get; set; }
    public bool Redact { get; set; }
    public bool ShowWindow { get; set; }

    public static string DefaultOutputPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IntuneClientReport");
}

public sealed record CollectResult(int ExitCode, string JsonPath, string HtmlPath)
{
    public bool Succeeded => JsonPath != null && File.Exists(JsonPath);
}

/// <summary>
/// Runs the embedded collector script (Get-IntuneClientReport.ps1) with the embedded settings catalog.
/// Used by the GUI ("Run report") and by headless mode (IntuneClientReport.exe --collect).
/// </summary>
public static class CollectorRunner
{
    public static async Task<CollectResult> RunAsync(CollectOptions o, Action<string> log)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"IntuneClientReport_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        try
        {
            string ps1 = Path.Combine(tmp, "Get-IntuneClientReport.ps1");
            string cat = Path.Combine(tmp, "settings-catalog.json");
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Report.ps1")
                           ?? throw new InvalidOperationException("Embedded collector script missing."))
            using (var f = File.Create(ps1)) s.CopyTo(f);
            using (var s = SettingCatalog.OpenEmbeddedStream())
            using (var f = File.Create(cat)) s?.CopyTo(f);
            string codes = Path.Combine(tmp, "mdm-error-codes.json");
            using (var s = ErrorCodes.OpenEmbeddedStream())
            using (var f = File.Create(codes)) s?.CopyTo(f);

            var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\" -OutputPath \"{o.OutputPath.TrimEnd('\\')}\" -Days {o.Days} -CatalogPath \"{cat}\" -ErrorCodesPath \"{codes}\" -NoOpen";
            if (o.ResolveWithGraph) args += " -ResolveWithGraph";
            if (o.UseDeviceCode) args += " -UseDeviceCode";
            if (o.IncludeMdmDiag) args += " -IncludeMdmDiag";

            var psi = new ProcessStartInfo("powershell.exe", args)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = !o.ShowWindow,
                StandardOutputEncoding = Encoding.UTF8,
            };
            string jsonPath = null, htmlPath = null;
            using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.StartsWith("JSONPATH=", StringComparison.Ordinal)) jsonPath = e.Data[9..];
                else if (e.Data.StartsWith("HTMLPATH=", StringComparison.Ordinal)) htmlPath = e.Data[9..];
                log(e.Data);
            };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) log("ERR: " + e.Data); };
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            await p.WaitForExitAsync();

            if (o.Redact && jsonPath != null && File.Exists(jsonPath))
            {
                // Keep only the redacted JSON: the HTML and the original JSON contain the identities.
                var redacted = ReportRedactor.DefaultTarget(jsonPath);
                var redactor = new ReportRedactor();
                redactor.RedactFile(jsonPath, redacted);
                File.Delete(jsonPath);
                if (htmlPath != null && File.Exists(htmlPath)) File.Delete(htmlPath);
                log($"Redacted: {redacted} ({redactor.ReplacedValues} values replaced; original JSON and HTML removed)");
                jsonPath = redacted;
                htmlPath = null;
            }

            return new CollectResult(p.ExitCode, jsonPath, htmlPath);
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// IntuneClientReport.exe --collect: runs the collector without a window, for Intune remediations,
/// platform scripts, scheduled tasks or ConfigMgr. Writes a log next to the report.
/// Exit codes: 0 = report written, 1 = collector ran but wrote no report, 2 = usage error, 3 = unexpected error.
/// </summary>
public static class Headless
{
    public const string Usage = """
        IntuneClientReport.exe --collect [--out <folder>] [--days <1-60>] [--graph | --devicecode] [--mdmdiag] [--redact]

          --out <folder>   output folder (default: %ProgramData%\IntuneClientReport)
          --days <n>       event log days (default: 7)
          --graph          resolve Intune policy names and Autopilot registration via Graph
                           (interactive sign-in, not for SYSTEM; no app registration or client secret)
          --devicecode     like --graph, but sign in on another device with the code shown here
          --mdmdiag        include MDMDiagReport
          --redact         keep only a redacted JSON (user, device and tenant identities replaced)

        Exit codes: 0 = report written, 1 = no report, 2 = usage error, 3 = unexpected error.
        The paths of the result are written to IntuneClientReport-last.txt in the output folder.
        """;

    public static bool IsHeadless(string[] args) =>
        args.Any(a => a.Equals("--collect", StringComparison.OrdinalIgnoreCase));

    public static int Run(string[] args)
    {
        CollectOptions o;
        try { o = Parse(args); }
        catch (ArgumentException ex)
        {
            TryWrite(Path.Combine(CollectOptions.DefaultOutputPath, "IntuneClientReport-last.txt"), $"ERROR={ex.Message}\r\n{Usage}");
            return 2;
        }

        // If --out is unusable, the log falls back to the default folder so the failure is still recorded.
        var logPath = Path.Combine(CollectOptions.DefaultOutputPath, "IntuneClientReport-collect.log");
        var lines = new List<string> { $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} IntuneClientReport {typeof(Headless).Assembly.GetName().Version} --collect" };
        try
        {
            Directory.CreateDirectory(o.OutputPath);
            logPath = Path.Combine(o.OutputPath, "IntuneClientReport-collect.log");
            var r =CollectorRunner.RunAsync(o, l => { lock (lines) lines.Add(l); }).GetAwaiter().GetResult();
            lines.Add($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} collector exit code {r.ExitCode}");
            TryWrite(Path.Combine(o.OutputPath, "IntuneClientReport-last.txt"),
                $"JSONPATH={r.JsonPath}\r\nHTMLPATH={r.HtmlPath}\r\nEXITCODE={(r.Succeeded ? 0 : 1)}\r\n");
            return r.Succeeded ? 0 : 1;
        }
        catch (Exception ex)
        {
            lines.Add("ERROR: " + ex);
            return 3;
        }
        finally
        {
            lock (lines) TryWrite(logPath, string.Join("\r\n", lines) + "\r\n");
        }
    }

    public static CollectOptions Parse(string[] args)
    {
        var o = new CollectOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
            switch (args[i].ToLowerInvariant())
            {
                case "--collect": break;
                case "--out": o.OutputPath = Next(); break;
                case "--days":
                    if (!int.TryParse(Next(), out var d) || d < 1 || d > 60) throw new ArgumentException("--days must be 1–60.");
                    o.Days = d;
                    break;
                case "--graph": o.ResolveWithGraph = true; o.ShowWindow = true; break;
                case "--devicecode": o.ResolveWithGraph = true; o.UseDeviceCode = true; o.ShowWindow = true; break;
                case "--mdmdiag": o.IncludeMdmDiag = true; break;
                case "--redact": o.Redact = true; break;
                default: throw new ArgumentException($"Unknown option {args[i]}.");
            }
        }

        return o;
    }

    private static void TryWrite(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
