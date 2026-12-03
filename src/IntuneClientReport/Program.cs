using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Text;
using IntuneTools.Shared;

namespace IntuneClientReport;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // IntuneClientReport.exe [--json <report.json>] [--search <term>]: open an existing report
        // instead of collecting, optionally with a search term.
        string json = null, search = null;
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--json", StringComparison.OrdinalIgnoreCase)) json = args[i + 1];
            if (args[i].Equals("--search", StringComparison.OrdinalIgnoreCase)) search = args[i + 1];
        }

        Application.Run(new MainForm(json, search));
    }
}

public class MainForm : Form
{
    private const string SearchKey = "__search";
    private const string ResultIndexColumn = "__result";

    private readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9) };
    private readonly Button btnRun = new() { Text = "▶ Run report", AutoSize = true, MinimumSize = new Size(90, 30) };
    private readonly Button btnOpen = new() { Text = "Open JSON…", AutoSize = true, MinimumSize = new Size(90, 30) };
    private readonly Button btnHtml = new() { Text = "Open HTML", AutoSize = true, MinimumSize = new Size(90, 30), Enabled = false };
    private readonly Button btnFolder = new() { Text = "Open folder", AutoSize = true, MinimumSize = new Size(90, 30) };
    private readonly Button btnExport = new() { Text = "Export tab CSV", AutoSize = true, MinimumSize = new Size(90, 30), Enabled = false };
    private readonly CheckBox chkGraph = new() { Text = "Resolve policy names via Graph", AutoSize = true };
    private readonly CheckBox chkDiag = new() { Text = "Include MDMDiagReport", AutoSize = true };
    private readonly NumericUpDown numDays = new() { Minimum = 1, Maximum = 60, Value = 7, Width = 50 };
    private readonly TextBox txtFilter = new() { Width = 200, PlaceholderText = "Filter current tab…" };
    private readonly TextBox txtSearch = new() { Width = 520, Font = new Font("Segoe UI", 12), PlaceholderText = "🔎 Search setting (name, display name, CSP path, value)" };
    private readonly CheckBox chkExact = new() { Text = "Exact match", AutoSize = true };
    private readonly CheckBox chkValues = new() { Text = "Search in values", AutoSize = true };
    private readonly Label lblSearch = new() { AutoSize = true, ForeColor = Color.DimGray };
    private readonly Label lblStatus = new() { AutoSize = true, ForeColor = Color.DimGray, Text = "Ready." };
    private readonly System.Windows.Forms.Timer debounce = new() { Interval = 250 };
    private readonly string outDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IntuneClientReport");
    private readonly SettingCatalog catalog = SettingCatalog.LoadEmbedded();

    private string htmlPath;
    private ReportDocument report;
    private SettingSearchIndex index;
    private DataGridView searchGrid;
    private List<SearchResult> searchResults = new();

    public MainForm(string jsonToOpen = null, string searchTerm = null)
    {
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"Intune Client Report – {Environment.MachineName}";
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        Width = Math.Min(1800, area.Width * 9 / 10); Height = Math.Min(1000, area.Height * 9 / 10); StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), WrapContents = false };
        top.Controls.AddRange(new Control[]
        {
            btnRun, btnOpen, btnHtml, btnFolder, btnExport,
            new Label { Text = "Event days:", AutoSize = true, Padding = new Padding(10, 8, 0, 0) }, numDays,
            Pad(chkGraph), Pad(chkDiag), Pad(txtFilter),
        });
        var searchBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 4), WrapContents = false, BackColor = Color.FromArgb(240, 246, 252) };
        searchBar.Controls.AddRange(new Control[] { txtSearch, Pad(chkExact), Pad(chkValues), Pad(lblSearch) });

        var bottom = new StatusStrip();
        bottom.Items.Add(new ToolStripControlHost(lblStatus));

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 560 };
        split.Panel1.Controls.Add(tabs);
        split.Panel2.Controls.Add(log);

        Controls.Add(split); Controls.Add(searchBar); Controls.Add(top); Controls.Add(bottom);

        btnRun.Click += async (_, _) => await RunAsync();
        btnOpen.Click += (_, _) => OpenJson();
        btnHtml.Click += (_, _) => { if (htmlPath != null) Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true }); };
        btnFolder.Click += (_, _) => { Directory.CreateDirectory(outDir); Process.Start("explorer.exe", outDir); };
        btnExport.Click += (_, _) => ExportCsv();
        txtFilter.TextChanged += (_, _) => ApplyFilter();
        tabs.SelectedIndexChanged += (_, _) => ApplyFilter();
        txtSearch.TextChanged += (_, _) => { debounce.Stop(); debounce.Start(); };
        txtSearch.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) txtSearch.Clear(); };
        chkExact.CheckedChanged += (_, _) => RunSearch();
        chkValues.CheckedChanged += (_, _) => RunSearch();
        debounce.Tick += (_, _) => { debounce.Stop(); RunSearch(); };

        if (!string.IsNullOrEmpty(jsonToOpen))
        {
            Shown += (_, _) =>
            {
                LoadReport(jsonToOpen);
                if (!string.IsNullOrEmpty(searchTerm)) txtSearch.Text = searchTerm;
            };
        }
    }

    private static Control Pad(Control c)
    {
        c.Margin = new Padding(12, 7, 0, 0);
        return c;
    }

    private async Task RunAsync()
    {
        btnRun.Enabled = false; log.Clear();
        lblStatus.Text = "Collecting… (30–90 s)";
        string tmp = Path.Combine(Path.GetTempPath(), $"IntuneClientReport_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmp);
        string ps1 = Path.Combine(tmp, "Get-IntuneClientReport.ps1");
        string cat = Path.Combine(tmp, "settings-catalog.json");
        try
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Report.ps1"))
            using (var f = File.Create(ps1)) s.CopyTo(f);
            using (var s = SettingCatalog.OpenEmbeddedStream())
            using (var f = File.Create(cat)) s?.CopyTo(f);

            var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\" -OutputPath \"{outDir}\" -Days {numDays.Value} -CatalogPath \"{cat}\" -NoOpen";
            if (chkGraph.Checked) args += " -ResolveWithGraph";
            if (chkDiag.Checked) args += " -IncludeMdmDiag";

            var psi = new ProcessStartInfo("powershell.exe", args)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = !chkGraph.Checked, // Graph sign-in may need interaction
                StandardOutputEncoding = Encoding.UTF8,
            };
            string jsonPath = null;
            using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data == null) return;
                if (e.Data.StartsWith("JSONPATH=")) jsonPath = e.Data[9..];
                else if (e.Data.StartsWith("HTMLPATH=")) htmlPath = e.Data[9..];
                AppendLog(e.Data);
            };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) AppendLog("ERR: " + e.Data); };
            p.Start(); p.BeginOutputReadLine(); p.BeginErrorReadLine();
            await p.WaitForExitAsync();

            if (jsonPath != null && File.Exists(jsonPath))
            {
                LoadReport(jsonPath);
                btnHtml.Enabled = htmlPath != null;
            }
            else lblStatus.Text = "Report failed – see log.";
        }
        catch (Exception ex) { AppendLog(ex.ToString()); lblStatus.Text = "Error."; }
        finally
        {
            try { Directory.Delete(tmp, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            btnRun.Enabled = true;
        }
    }

    private void OpenJson()
    {
        using var dlg = new OpenFileDialog { Filter = "Report JSON|*.json|All files|*.*", InitialDirectory = Directory.Exists(outDir) ? outDir : "" };
        if (dlg.ShowDialog(this) == DialogResult.OK) LoadReport(dlg.FileName);
    }

    private void AppendLog(string line)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendLog(line)); return; }
        log.AppendText(line + Environment.NewLine);
    }

    private void LoadReport(string path)
    {
        try
        {
            report = ReportDocument.Load(path);
        }
        catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "Cannot open report", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        index = new SettingSearchIndex(report, catalog);
        tabs.TabPages.Clear();

        searchGrid = NewGrid();
        searchGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        searchGrid.CellDoubleClick += (_, e) => JumpTo(e.RowIndex);
        searchGrid.DataBindingComplete += (_, _) => ColorizeSearch();
        var searchPage = new TabPage("🔎 Search results") { Tag = SearchKey };
        searchPage.Controls.Add(searchGrid);
        tabs.TabPages.Add(searchPage);

        foreach (var section in report.Sections)
        {
            var grid = NewGrid();
            grid.DataSource = new BindingSource { DataSource = ToTable(section) };
            grid.DataBindingComplete += (_, _) => Colorize(grid, section.Key);
            string title = section.Key == Sections.Issues ? "⚠ " + section.Title : section.Title;
            var page = new TabPage(section.IsObject ? title : $"{title} ({section.Rows.Count})") { Tag = section.Key };
            page.Controls.Add(grid);
            tabs.TabPages.Add(page);
        }

        tabs.SelectedIndex = tabs.TabPages.Count > 1 ? 1 : 0;
        btnExport.Enabled = true;
        Text = $"Intune Client Report – {report.DeviceName}";
        lblStatus.Text = $"{report.DeviceName} · {index.Count} rows · {path} · catalog: {catalog.Settings.Count} settings";
        RunSearch();
    }

    private static DataGridView NewGrid() => new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
        SelectionMode = DataGridViewSelectionMode.FullRowSelect, RowHeadersVisible = false,
        BackgroundColor = Color.White,
    };

    private static DataTable ToTable(ReportSection section)
    {
        var t = new DataTable();
        foreach (var c in section.Columns) t.Columns.Add(c);
        foreach (var r in section.Rows) t.Rows.Add(section.Columns.Select(c => (object)r[c]).ToArray());
        return t;
    }

    private void RunSearch()
    {
        if (index == null || searchGrid == null) return;
        var term = txtSearch.Text.Trim();
        var sw = Stopwatch.StartNew();
        searchResults = index.Search(term, new SearchOptions { Exact = chkExact.Checked, InValues = chkValues.Checked }).ToList();
        sw.Stop();

        var t = new DataTable();
        foreach (var c in new[] { "Tab", "DisplayName", "Setting", "Value", "Source", "PolicyName", "State" }) t.Columns.Add(c);
        t.Columns.Add(ResultIndexColumn, typeof(int));
        for (int i = 0; i < searchResults.Count; i++)
        {
            var r = searchResults[i];
            string state = r.State == RowState.NotConfigured ? "exists, not configured" : r.State;
            t.Rows.Add(r.Category, r.DisplayName, r.Setting, r.Value, r.Source, r.PolicyName, state, i);
        }

        searchGrid.DataSource = t;
        searchGrid.Columns[ResultIndexColumn].Visible = false;
        var page = tabs.TabPages.Cast<TabPage>().FirstOrDefault(p => (string)p.Tag == SearchKey);
        if (page != null) page.Text = term.Length == 0 ? "🔎 Search results" : $"🔎 Search results ({searchResults.Count})";
        lblSearch.Text = term.Length == 0 ? "" : $"{searchResults.Count} hit(s) in {sw.Elapsed.TotalMilliseconds:0} ms – double-click jumps to the row";
        if (term.Length > 0 && page != null) tabs.SelectedTab = page;
    }

    private void ColorizeSearch()
    {
        foreach (DataGridViewRow row in searchGrid.Rows)
        {
            var hit = ResultAt(row.Index);
            if (hit == null) continue;
            switch (hit.State)
            {
                case RowState.NotConfigured: row.DefaultCellStyle.ForeColor = Color.Gray; break;
                case RowState.Error: row.DefaultCellStyle.BackColor = Color.MistyRose; break;
                case RowState.Conflict:
                case RowState.Warning: row.DefaultCellStyle.BackColor = Color.LemonChiffon; break;
            }
        }
    }

    private SearchResult ResultAt(int gridRow)
    {
        if (gridRow < 0 || gridRow >= searchGrid.Rows.Count) return null;
        return searchGrid.Rows[gridRow].Cells[ResultIndexColumn].Value is int i && i < searchResults.Count ? searchResults[i] : null;
    }

    private void JumpTo(int gridRow)
    {
        var hit = ResultAt(gridRow);
        if (hit == null || hit.RowIndex < 0) return; // catalog hint: no row on this device
        var page = tabs.TabPages.Cast<TabPage>().FirstOrDefault(p => (string)p.Tag == hit.SectionKey);
        var grid = page?.Controls.OfType<DataGridView>().FirstOrDefault();
        if (grid?.DataSource is not BindingSource bs || bs.DataSource is not DataTable table) return;

        txtFilter.Clear();
        bs.Filter = null;
        tabs.SelectedTab = page;
        var target = table.Rows[hit.RowIndex];
        foreach (DataGridViewRow row in grid.Rows)
        {
            if (row.DataBoundItem is DataRowView v && v.Row == target)
            {
                grid.ClearSelection();
                row.Selected = true;
                grid.CurrentCell = row.Cells[0];
                grid.FirstDisplayedScrollingRowIndex = row.Index;
                break;
            }
        }
    }

    private static void Colorize(DataGridView g, string key)
    {
        foreach (DataGridViewRow row in g.Rows)
        {
            string Cell(string c) => g.Columns.Contains(c) ? row.Cells[c].Value?.ToString() ?? "" : "";
            Color? c = null;
            if (key == Sections.Issues) c = Cell("Severity") switch { "High" => Color.MistyRose, "Medium" => Color.LemonChiffon, _ => null };
            else if (key == Sections.Conflicts) c = Color.LemonChiffon;
            else if (key == Sections.AppliedPolicies) c = Cell("State") switch { "Conflict" => Color.LemonChiffon, "Error" => Color.MistyRose, _ => null };
            else if (key == Sections.Errors && Cell("Level") is "Error" or "Critical") c = Color.MistyRose;
            else if (key == Sections.Win32Apps && Cell("Result") == "Error") c = Color.MistyRose;
            else if (key == Sections.Scripts && Cell("Result") is "Failed" or "Error") c = Color.MistyRose;
            else if (key == Sections.GraphPolicyStates && Cell("State") is "error" or "conflict") c = Color.MistyRose;
            if (c.HasValue) row.DefaultCellStyle.BackColor = c.Value;
        }
    }

    private DataTable CurrentTable(out BindingSource bs)
    {
        var grid = tabs.SelectedTab?.Controls.OfType<DataGridView>().FirstOrDefault();
        bs = grid?.DataSource as BindingSource;
        return bs?.DataSource as DataTable ?? grid?.DataSource as DataTable;
    }

    private void ApplyFilter()
    {
        var t = CurrentTable(out var bs);
        if (t == null || bs == null) return;
        var q = txtFilter.Text.Replace("'", "''").Replace("[", "[[]").Replace("*", "[*]").Replace("%", "[%]");
        bs.Filter = string.IsNullOrWhiteSpace(q) ? null :
            string.Join(" OR ", t.Columns.Cast<DataColumn>().Select(c => $"[{c.ColumnName}] LIKE '%{q}%'"));
    }

    private void ExportCsv()
    {
        var t = CurrentTable(out var bs);
        if (t == null) return;
        using var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{report?.DeviceName ?? Environment.MachineName}_{tabs.SelectedTab.Tag}.csv" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";", t.Columns.Cast<DataColumn>().Select(c => Q(c.ColumnName))));
        IEnumerable<DataRow> rows = bs != null ? bs.Cast<DataRowView>().Select(v => v.Row) : t.Rows.Cast<DataRow>();
        foreach (var r in rows) sb.AppendLine(string.Join(";", r.ItemArray.Select(v => Q(v?.ToString()))));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));

        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    }
}
