namespace IntuneTools.Shared;

/// <summary>
/// Command line of IntunePolicyCompare.exe. Exit codes: 0 = equal, 1 = differences, 2 = usage or input error.
/// </summary>
public static class CompareCli
{
    public const int ExitEqual = 0;
    public const int ExitDifferent = 1;
    public const int ExitError = 2;

    public const string Usage = """
        Intune Policy Compare – compare Intune Client Report JSON files.

        A vs B (device vs device, device vs baseline, before vs after):
          IntunePolicyCompare.exe --a a.json --b b.json [--out diff.html|diff.csv|diff.md] [--only-diff]
        N devices (matrix of all *.json in a folder):
          IntunePolicyCompare.exe --folder \\server\reports [--out matrix.html] [--only-diff]
        Save a report as baseline (device identities and timestamps removed):
          IntunePolicyCompare.exe --save-baseline report.json --out baseline.json [--name "Golden device"]
        Search a report (same search as the GUI):
          IntunePolicyCompare.exe --search camera --json report.json [--exact] [--in-values]
        Redacted copy for vendors, tickets or issues (user, device, tenant identities replaced):
          IntunePolicyCompare.exe --redact report.json [--out report.redacted.json]
          IntunePolicyCompare.exe --redact \\server\reports [--out <folder>]   (default: <folder>\redacted)

        Explain a result code (MDM event log, Intune portal, SyncML status):
          IntunePolicyCompare.exe --explain 0x87D101F4    (also -2016345612, 2016345612, 500)

        Options:
          --ignore <file>    ignore list (default: compare-ignore.json next to the EXE, else built-in)
          --catalog <file>   settings catalog for display names (default: built-in)
          --policies <dir>   Intune policy exports for policy names and conflicts (default: policies\ next to the EXE)
          --format <html|csv|md>   output format (default: from the --out extension)

        Exit codes: 0 = equal, 1 = differences found, 2 = error.
        """;

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        try
        {
            var o = Options.Parse(args);
            if (o.Help)
            {
                stdout.WriteLine(Usage);
                return ExitEqual;
            }

            if (o.Explain != null)
            {
                var ex = ErrorCodes.LoadEmbedded().Explain(o.Explain) ?? throw new ArgumentException($"Not an error code: {o.Explain}");
                stdout.WriteLine(ex.ToString());
                return ExitEqual;
            }

            var policyMap = PolicyMap.LoadFolder(o.Policies ?? PolicyMap.DefaultFolder());
            foreach (var w in policyMap.Warnings) stderr.WriteLine("Policy exports: " + w);
            ReportDocument Load(string path)
            {
                var d = ReportDocument.Load(path);
                policyMap.Annotate(d);
                return d;
            }

            var catalog = o.Catalog != null ? SettingCatalog.Load(o.Catalog) : SettingCatalog.LoadEmbedded();
            var ignore = LoadIgnore(o.Ignore);

            if (o.Redact != null) return RunRedact(o, stdout);

            if (o.SaveBaseline != null)
            {
                if (o.Out == null) throw new ArgumentException("--save-baseline needs --out <baseline.json>.");
                var doc = ReportDocument.Load(o.SaveBaseline);   // baseline: without local annotations
                BaselineWriter.Save(doc, o.Out, o.Name ?? $"Baseline from {doc.DeviceName}", ignore);
                stdout.WriteLine($"Baseline written: {o.Out}");
                return ExitEqual;
            }

            if (o.Search != null)
            {
                if (o.Json == null) throw new ArgumentException("--search needs --json <report.json>.");
                var doc = Load(o.Json);
                var hits = new SettingSearchIndex(doc, catalog).Search(o.Search, new SearchOptions { Exact = o.Exact, InValues = o.InValues });
                stdout.WriteLine("Category\tDisplayName\tSetting\tValue\tSource\tPolicyName\tState");
                foreach (var h in hits)
                    stdout.WriteLine($"{h.Category}\t{h.DisplayName}\t{h.Setting}\t{h.Value}\t{h.Source}\t{h.PolicyName}\t{h.State}");
                return ExitEqual;
            }

            if (o.Folder != null)
            {
                var files = Directory.GetFiles(o.Folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                var docs = new List<ReportDocument>();
                foreach (var f in files)
                {
                    try { docs.Add(Load(f)); }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException) { stderr.WriteLine($"Skipped {f}: {ex.Message}"); }
                }

                if (docs.Count < 2) throw new ArgumentException($"Need at least 2 report JSON files in {o.Folder}, found {docs.Count}.");
                var m = DiffEngine.Matrix(docs, catalog, ignore);
                stdout.WriteLine($"{m.Devices.Count} devices · {m.Rows.Count} values · {m.DifferingRows} differ");
                if (o.Out != null) WriteOut(o, Exporters.Render(m, o.FormatFor(o.Out), o.OnlyDiff), stdout);
                else stdout.Write(Exporters.ToMarkdown(m, onlyDiff: true));
                return m.DifferingRows > 0 ? ExitDifferent : ExitEqual;
            }

            if (o.A == null || o.B == null) throw new ArgumentException("Give --a and --b, --folder, --save-baseline, --search, --redact or --explain. See --help.");
            var r = DiffEngine.Compare(Load(o.A), Load(o.B), catalog, ignore);
            stdout.WriteLine($"A: {r.NameA}  B: {r.NameB}");
            stdout.WriteLine(r.Summary);
            if (o.Out != null) WriteOut(o, Exporters.Render(r, o.FormatFor(o.Out), o.OnlyDiff), stdout);
            else if (r.HasDifferences) stdout.Write(Exporters.ToMarkdown(r, onlyDiff: true));
            return r.HasDifferences ? ExitDifferent : ExitEqual;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                                       or System.Text.Json.JsonException or InvalidDataException)
        {
            stderr.WriteLine("Error: " + ex.Message);
            return ExitError;
        }
    }

    /// <summary>compare-ignore.json from --ignore, next to the EXE, or the built-in default.</summary>
    public static IgnoreList LoadIgnore(string path = null)
    {
        if (path != null) return IgnoreList.Load(path);
        var local = Path.Combine(AppContext.BaseDirectory, "compare-ignore.json");
        return File.Exists(local) ? IgnoreList.Load(local) : IgnoreList.LoadDefault();
    }

    private static int RunRedact(Options o, TextWriter stdout)
    {
        var redactor = new ReportRedactor();
        if (Directory.Exists(o.Redact))
        {
            var target = o.Out ?? Path.Combine(o.Redact, "redacted");
            Directory.CreateDirectory(target);
            var files = Directory.GetFiles(o.Redact, "*.json")
                .Where(f => !f.EndsWith(".redacted.json", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0) throw new ArgumentException($"No *.json files in {o.Redact}.");
            // One redactor for the whole folder: the same user or tenant gets the same placeholder in every file,
            // file names are numbered so they don't reveal device names either.
            for (int i = 0; i < files.Count; i++)
                redactor.RedactFile(files[i], Path.Combine(target, $"report-{i + 1:000}.redacted.json"));
            stdout.WriteLine($"Redacted {files.Count} file(s) into {target} ({redactor.ReplacedValues} distinct values replaced).");
            return ExitEqual;
        }

        if (!File.Exists(o.Redact)) throw new ArgumentException($"Not found: {o.Redact}");
        var output = o.Out ?? ReportRedactor.DefaultTarget(o.Redact);
        if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(o.Redact), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("--out must differ from the source file.");
        redactor.RedactFile(o.Redact, output);
        stdout.WriteLine($"Redacted copy written: {output} ({redactor.ReplacedValues} distinct values replaced). Review it before sharing.");
        return ExitEqual;
    }

    private static void WriteOut(Options o, string content, TextWriter stdout)
    {
        Exporters.Write(o.Out, content);
        stdout.WriteLine($"Written: {o.Out}");
    }

    private sealed class Options
    {
        public string A, B, Folder, Out, Ignore, Catalog, Format, SaveBaseline, Name, Search, Json, Redact, Explain, Policies;
        public bool OnlyDiff, Exact, InValues, Help;

        public ExportFormat FormatFor(string path) => Format?.ToLowerInvariant() switch
        {
            "html" => ExportFormat.Html,
            "csv" => ExportFormat.Csv,
            "md" or "markdown" => ExportFormat.Markdown,
            null => Exporters.FormatFromPath(path),
            _ => throw new ArgumentException($"Unknown --format {Format} (html, csv, md)."),
        };

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
                switch (a)
                {
                    case "--a": o.A = Next(); break;
                    case "--b": o.B = Next(); break;
                    case "--folder": o.Folder = Next(); break;
                    case "--out": o.Out = Next(); break;
                    case "--ignore": o.Ignore = Next(); break;
                    case "--catalog": o.Catalog = Next(); break;
                    case "--format": o.Format = Next(); break;
                    case "--save-baseline": o.SaveBaseline = Next(); break;
                    case "--name": o.Name = Next(); break;
                    case "--search": o.Search = Next(); break;
                    case "--json": o.Json = Next(); break;
                    case "--redact": o.Redact = Next(); break;
                    case "--explain": o.Explain = Next(); break;
                    case "--policies": o.Policies = Next(); break;
                    case "--only-diff": o.OnlyDiff = true; break;
                    case "--exact": o.Exact = true; break;
                    case "--in-values": o.InValues = true; break;
                    case "--help" or "-h" or "/?" or "-?": o.Help = true; break;
                    default: throw new ArgumentException($"Unknown option {args[i]}. See --help.");
                }
            }

            return o;
        }
    }
}
