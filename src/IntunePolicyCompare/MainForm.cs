using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using IntuneTools.Shared;

namespace IntunePolicyCompare;

public sealed class MainForm : Form
{
    private static readonly Color Green = Color.FromArgb(234, 246, 236);
    private static readonly Color Red = Color.FromArgb(253, 231, 233);
    private static readonly Color Yellow = Color.FromArgb(255, 248, 197);
    private static readonly Color Orange = Color.FromArgb(255, 226, 204);

    private readonly SettingCatalog catalog = SettingCatalog.LoadEmbedded();
    private readonly IgnoreList ignore = CompareCli.LoadIgnore();

    private readonly Label lblA = NewPathLabel();
    private readonly Label lblB = NewPathLabel();
    private readonly Label lblN = NewPathLabel();
    private readonly Button btnSaveBaseline = NewButton("Save A as baseline…");
    private readonly Button btnLive = NewButton("This device (live, admin)");
    private readonly FlowLayoutPanel cards = new() { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 8, 8, 0), WrapContents = true };
    private readonly TextBox txtSearch = new() { Width = 360, Font = new Font("Segoe UI", 11), PlaceholderText = "🔎 Search setting (name, display name, CSP path, value)" };
    private readonly CheckBox chkExact = new() { Text = "Exact match", AutoSize = true };
    private readonly CheckBox chkOnlyDiff = new() { Text = "Differences only", AutoSize = true, Checked = true };
    private readonly DataGridView grid = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        RowHeadersVisible = false, BackgroundColor = Color.White,
    };
    private readonly Label lblStatus = new() { AutoSize = true, ForeColor = Color.DimGray, Text = "Load two reports (A and B) or a folder with several reports." };
    private readonly System.Windows.Forms.Timer debounce = new() { Interval = 250 };

    private ReportDocument docA, docB;
    private DiffResult diff;
    private MatrixResult matrix;
    private readonly Dictionary<DiffStatus, Label> cardValues = new();

    public MainForm(string[] paths)
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Intune Policy Compare";
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        Width = Math.Min(1800, area.Width * 9 / 10); Height = Math.Min(1000, area.Height * 9 / 10); StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);
        AllowDrop = true;

        var left = new FlowLayoutPanel { Dock = DockStyle.Left, Width = 330, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(8), AutoScroll = true, BackColor = Color.FromArgb(246, 248, 250) };
        left.Controls.Add(Group("A – reference", lblA, NewButton("Load A…", (_, _) => Pick(true)), btnSaveBaseline));
        left.Controls.Add(Group("B – compare with", lblB, NewButton("Load B…", (_, _) => Pick(false)), btnLive));
        left.Controls.Add(Group("N devices (matrix)", lblN, NewButton("Load folder…", (_, _) => PickFolder())));
        left.Controls.Add(new Label { Text = "Drag & drop: one or two report JSON files, or a folder. Three or more files switch to the matrix.", UseMnemonic = false, AutoSize = true, MaximumSize = new Size(300, 0), ForeColor = Color.DimGray, Margin = new Padding(3, 8, 3, 3) });

        AddCard(DiffStatus.Equal, "equal", Color.FromArgb(26, 127, 55));
        AddCard(DiffStatus.Different, "different", Color.FromArgb(207, 34, 46));
        AddCard(DiffStatus.OnlyInA, "only in A", Color.FromArgb(154, 103, 0));
        AddCard(DiffStatus.OnlyInB, "only in B", Color.FromArgb(154, 103, 0));
        AddCard(DiffStatus.Conflict, "conflict", Color.FromArgb(188, 76, 0));

        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 6), WrapContents = false };
        toolbar.Controls.AddRange(new Control[]
        {
            txtSearch, Pad(chkExact), Pad(chkOnlyDiff),
            NewButton("Export HTML…", (_, _) => Export(ExportFormat.Html)),
            NewButton("Export CSV…", (_, _) => Export(ExportFormat.Csv)),
            NewButton("Export Markdown…", (_, _) => Export(ExportFormat.Markdown)),
        });

        var right = new Panel { Dock = DockStyle.Fill };
        right.Controls.Add(grid);
        right.Controls.Add(toolbar);
        right.Controls.Add(cards);

        var status = new StatusStrip();
        status.Items.Add(new ToolStripControlHost(lblStatus));

        Controls.Add(right);
        Controls.Add(left);
        Controls.Add(status);

        btnSaveBaseline.Enabled = false;
        btnSaveBaseline.Click += (_, _) => SaveBaseline();
        btnLive.Click += async (_, _) => await CompareWithThisDeviceAsync();
        txtSearch.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        txtSearch.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) txtSearch.Clear(); };
        debounce.Tick += (_, _) => { debounce.Stop(); RefreshGrid(); };
        chkExact.CheckedChanged += (_, _) => RefreshGrid();
        chkOnlyDiff.CheckedChanged += (_, _) => RefreshGrid();
        grid.DataBindingComplete += (_, _) => Colorize();
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] dropped) Open(dropped); };

        if (paths is { Length: > 0 }) Shown += (_, _) => Open(paths);
    }

    private static Control Pad(Control c)
    {
        c.Margin = new Padding(12, 6, 0, 0);
        return c;
    }

    private static Label NewPathLabel() => new() { AutoSize = true, MaximumSize = new Size(285, 0), UseMnemonic = false, ForeColor = Color.DimGray, Text = "(not loaded)" };

    private static Button NewButton(string text, EventHandler click = null)
    {
        var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(110, 28), Margin = new Padding(3, 4, 3, 0) };
        if (click != null) b.Click += click;
        return b;
    }

    private static GroupBox Group(string title, params Control[] controls)
    {
        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true };
        flow.Controls.AddRange(controls);
        var g = new GroupBox { Text = title, Width = 305, UseCompatibleTextRendering = false, AutoSize = true, Padding = new Padding(6), Margin = new Padding(0, 0, 0, 8) };
        g.Controls.Add(flow);
        return g;
    }

    private void AddCard(DiffStatus status, string caption, Color color)
    {
        var value = new Label { Text = "–", AutoSize = true, Font = new Font("Segoe UI", 18, FontStyle.Bold), ForeColor = color };
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, BackColor = Color.White, Padding = new Padding(10, 6, 16, 6), Margin = new Padding(0, 0, 10, 0), BorderStyle = BorderStyle.FixedSingle };
        panel.Controls.Add(value);
        panel.Controls.Add(new Label { Text = caption, AutoSize = true, ForeColor = Color.DimGray });
        cards.Controls.Add(panel);
        cardValues[status] = value;
    }

    private void Open(string[] paths)
    {
        if (paths.Length == 1 && Directory.Exists(paths[0])) { LoadFolder(paths[0]); return; }
        var files = paths.Where(File.Exists).ToArray();
        if (files.Length > 2) { LoadMatrix(files, $"{files.Length} files"); return; }
        if (files.Length == 2) { LoadSide(true, files[0]); LoadSide(false, files[1]); return; }
        if (files.Length == 1) LoadSide(docA == null, files[0]);
    }

    private void Pick(bool isA)
    {
        using var dlg = new OpenFileDialog { Filter = "Report or baseline JSON|*.json|All files|*.*" };
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadSide(isA, dlg.FileName);
    }

    private void PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Folder with report JSON files (N-device matrix)" };
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadFolder(dlg.SelectedPath);
    }

    // Policy names and conflicts without a sign-in: Intune policy exports in a policies folder next to the EXE.
    private readonly PolicyMap policyMap = PolicyMap.LoadFolder(PolicyMap.DefaultFolder());

    private ReportDocument TryLoad(string path)
    {
        try
        {
            var doc = ReportDocument.Load(path);
            policyMap.Annotate(doc);
            return doc;
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, $"{path}\n\n{ex.Message}", "Cannot read report", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
    }

    private void LoadSide(bool isA, string path)
    {
        var doc = TryLoad(path);
        if (doc == null) return;
        matrix = null;
        lblN.Text = "(not loaded)";
        if (isA) docA = doc; else docB = doc;
        (isA ? lblA : lblB).Text = $"{doc.DeviceName}{(doc.IsBaseline ? " (baseline)" : "")}\n{Path.GetFileName(path)}";
        btnSaveBaseline.Enabled = docA != null;
        Recompare();
    }

    private void LoadFolder(string folder)
    {
        var files = Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();
        LoadMatrix(files, folder);
    }

    private void LoadMatrix(string[] files, string label)
    {
        var docs = files.Select(TryLoad).Where(d => d != null).ToList();
        if (docs.Count < 2)
        {
            MessageBox.Show(this, "The matrix needs at least two report JSON files.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        matrix = DiffEngine.Matrix(docs, catalog, ignore);
        diff = null;
        lblN.Text = $"{docs.Count} devices\n{label}";
        lblStatus.Text = $"{matrix.Devices.Count} devices · {matrix.Rows.Count} values · {matrix.DifferingRows} differ";
        foreach (var v in cardValues.Values) v.Text = "–";
        cardValues[DiffStatus.Equal].Text = (matrix.Rows.Count - matrix.DifferingRows).ToString();
        cardValues[DiffStatus.Different].Text = matrix.DifferingRows.ToString();
        RefreshGrid();
    }

    private void Recompare()
    {
        if (docA == null || docB == null)
        {
            lblStatus.Text = docA == null ? "Load A." : "Load B.";
            return;
        }

        diff = DiffEngine.Compare(docA, docB, catalog, ignore);
        foreach (var (s, label) in cardValues) label.Text = diff.Count(s).ToString();
        lblStatus.Text = $"A: {diff.NameA} · B: {diff.NameB} · {diff.Summary} · ignored: {ignore.Names.Count} names";
        RefreshGrid();
    }

    private bool Matches(string term, params string[] fields) =>
        term.Length == 0 || SearchMatcher.Matches(term, chkExact.Checked, fields.Concat(fields.Where(f => f != null && f.Contains('/')).Select(f => f[(f.LastIndexOf('/') + 1)..])));

    private void RefreshGrid()
    {
        var term = txtSearch.Text.Trim();
        var t = new DataTable();
        if (diff != null)
        {
            foreach (var c in new[] { "Category", "DisplayName", "Setting", $"Value A", $"Value B", "Source A", "Source B", "Status" }) t.Columns.Add(c);
            t.Columns.Add("__status", typeof(int));
            foreach (var i in diff.Items)
            {
                if (chkOnlyDiff.Checked && i.Status == DiffStatus.Equal) continue;
                if (!Matches(term, i.DisplayName, i.Setting, i.DisplayName.Replace(" ", ""), i.ValueA, i.ValueB, i.Category)) continue;
                t.Rows.Add(i.Category, i.DisplayName, i.Setting, i.ValueA ?? "—", i.ValueB ?? "—", i.SourceA, i.SourceB, i.StatusText, (int)i.Status);
            }
        }
        else if (matrix != null)
        {
            foreach (var c in new[] { "Category", "DisplayName", "Setting" }.Concat(matrix.Devices).Append("Status")) t.Columns.Add(c);
            t.Columns.Add("__status", typeof(int));
            foreach (var r in matrix.Rows)
            {
                if (chkOnlyDiff.Checked && !r.Differs) continue;
                if (!Matches(term, new[] { r.DisplayName, r.Setting, r.DisplayName.Replace(" ", ""), r.Category }.Concat(r.Values).ToArray())) continue;
                var cells = new List<object> { r.Category, r.DisplayName, r.Setting };
                cells.AddRange(r.Values.Select((_, i) => Exporters.MatrixCell(r, i)));
                cells.Add(r.Differs ? "Different" : "Equal");
                cells.Add(r.Differs ? (int)DiffStatus.Different : (int)DiffStatus.Equal);
                t.Rows.Add(cells.ToArray());
            }
        }

        grid.DataSource = t;
        if (grid.Columns.Contains("__status")) grid.Columns["__status"].Visible = false;
        foreach (DataGridViewColumn c in grid.Columns)
            c.FillWeight = c.Name switch { "Setting" => 170, "DisplayName" => 130, "Category" => 80, "Status" => 80, _ => 90 };
        Text = diff != null ? $"Intune Policy Compare – {diff.NameA} vs {diff.NameB}"
            : matrix != null ? $"Intune Policy Compare – {matrix.Devices.Count} devices" : "Intune Policy Compare";
    }

    private void Colorize()
    {
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.Cells["__status"].Value is not int s) continue;
            row.DefaultCellStyle.BackColor = (DiffStatus)s switch
            {
                DiffStatus.Equal => Green,
                DiffStatus.Different => Red,
                DiffStatus.OnlyInA or DiffStatus.OnlyInB => Yellow,
                _ => Orange,
            };
        }
    }

    private void Export(ExportFormat format)
    {
        if (diff == null && matrix == null) return;
        var (ext, filter) = format switch
        {
            ExportFormat.Csv => (".csv", "CSV|*.csv"),
            ExportFormat.Markdown => (".md", "Markdown|*.md"),
            _ => (".html", "HTML|*.html"),
        };
        var name = diff != null ? $"compare_{diff.NameA}_vs_{diff.NameB}" : $"compare_{matrix.Devices.Count}_devices";
        using var dlg = new SaveFileDialog { Filter = filter, FileName = string.Concat(name.Split(Path.GetInvalidFileNameChars())) + ext };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        var content = diff != null ? Exporters.Render(diff, format, chkOnlyDiff.Checked) : Exporters.Render(matrix, format, chkOnlyDiff.Checked);
        Exporters.Write(dlg.FileName, content);
        if (format == ExportFormat.Html) Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
        lblStatus.Text = $"Exported: {dlg.FileName}";
    }

    private void SaveBaseline()
    {
        if (docA == null) return;
        using var dlg = new SaveFileDialog { Filter = "Baseline JSON|*.json", FileName = $"baseline_{docA.DeviceName}.json" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        BaselineWriter.Save(docA, dlg.FileName, $"Baseline from {docA.DeviceName}", ignore);
        lblStatus.Text = $"Baseline saved: {dlg.FileName}";
    }

    /// <summary>Live mode: runs the embedded collector elevated on this device and loads the result as B.</summary>
    private async Task CompareWithThisDeviceAsync()
    {
        if (MessageBox.Show(this, "This runs the Intune Client Report collector on this device (administrator rights, 30–90 s) and loads the result as B.",
                Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;

        string work = Path.Combine(Path.GetTempPath(), "IntunePolicyCompare", Guid.NewGuid().ToString("N"));
        string outDir = Path.Combine(work, "out");
        Directory.CreateDirectory(outDir);
        string ps1 = Path.Combine(work, "Get-IntuneClientReport.ps1");
        string cat = Path.Combine(work, "settings-catalog.json");
        using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Report.ps1"))
        using (var f = File.Create(ps1)) s.CopyTo(f);
        using (var s = SettingCatalog.OpenEmbeddedStream())
        using (var f = File.Create(cat)) s?.CopyTo(f);
        string codes = Path.Combine(work, "mdm-error-codes.json");
        using (var s = ErrorCodes.OpenEmbeddedStream())
        using (var f = File.Create(codes)) s?.CopyTo(f);

        btnLive.Enabled = false;
        lblStatus.Text = "Collecting on this device…";
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\" -OutputPath \"{outDir}\" -CatalogPath \"{cat}\" -ErrorCodesPath \"{codes}\" -NoOpen")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            await p.WaitForExitAsync();
            var json = Directory.GetFiles(outDir, "*.json").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (json == null) { lblStatus.Text = "The collector produced no report."; return; }
            LoadSide(false, json);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            lblStatus.Text = "Cancelled (administrator rights are needed for live mode).";
        }
        finally
        {
            btnLive.Enabled = true;
        }
    }
}
