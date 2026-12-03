using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace IntuneClientReport;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

public class MainForm : Form
{
    readonly TabControl tabs = new() { Dock = DockStyle.Fill };
    readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9) };
    readonly Button btnRun = new() { Text = "▶ Run report", Width = 130, Height = 32 };
    readonly Button btnHtml = new() { Text = "Open HTML", Width = 110, Height = 32, Enabled = false };
    readonly Button btnFolder = new() { Text = "Open folder", Width = 110, Height = 32 };
    readonly Button btnExport = new() { Text = "Export tab CSV", Width = 120, Height = 32, Enabled = false };
    readonly CheckBox chkGraph = new() { Text = "Resolve policy names via Graph", AutoSize = true };
    readonly CheckBox chkDiag = new() { Text = "Include MDMDiagReport", AutoSize = true };
    readonly NumericUpDown numDays = new() { Minimum = 1, Maximum = 60, Value = 7, Width = 50 };
    readonly TextBox txtFilter = new() { Width = 220, PlaceholderText = "Filter current tab…" };
    readonly Label lblStatus = new() { AutoSize = true, ForeColor = Color.DimGray, Text = "Ready." };
    readonly string outDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "IntuneClientReport");
    string htmlPath;

    // Tab order: key in JSON → tab title
    static readonly (string Key, string Title)[] Sections =
    {
        ("Issues", "⚠ Issues"), ("Conflicts", "Conflicts"), ("AppliedPolicies", "Applied Policies"),
        ("GraphPolicyStates", "Intune Policies (Graph)"), ("Errors", "Errors"), ("Win32Apps", "Win32 Apps"),
        ("Scripts", "Scripts"), ("EntraJoin", "Entra ID"), ("Enrollments", "Enrollments"),
        ("CoManagement", "Co-Management"), ("Hardware", "Hardware")
    };

    public MainForm()
    {
        Text = $"Intune Client Report – {Environment.MachineName}";
        Width = 1300; Height = 820; StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9);

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(8), WrapContents = false };
        top.Controls.AddRange(new Control[] {
            btnRun, btnHtml, btnFolder, btnExport,
            new Label { Text = "Event days:", AutoSize = true, Padding = new Padding(10, 8, 0, 0) }, numDays,
            Pad(chkGraph), Pad(chkDiag), Pad(txtFilter)
        });
        var bottom = new StatusStrip();
        bottom.Items.Add(new ToolStripControlHost(lblStatus));

        var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 560 };
        split.Panel1.Controls.Add(tabs);
        split.Panel2.Controls.Add(log);

        Controls.Add(split); Controls.Add(top); Controls.Add(bottom);

        btnRun.Click += async (_, _) => await RunAsync();
        btnHtml.Click += (_, _) => { if (htmlPath != null) Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true }); };
        btnFolder.Click += (_, _) => { Directory.CreateDirectory(outDir); Process.Start("explorer.exe", outDir); };
        btnExport.Click += (_, _) => ExportCsv();
        txtFilter.TextChanged += (_, _) => ApplyFilter();
        tabs.SelectedIndexChanged += (_, _) => ApplyFilter();
    }

    static Control Pad(Control c) { c.Margin = new Padding(12, 7, 0, 0); return c; }

    async Task RunAsync()
    {
        btnRun.Enabled = false; log.Clear(); tabs.TabPages.Clear();
        lblStatus.Text = "Collecting… (30–90 s)";
        string ps1 = Path.Combine(Path.GetTempPath(), $"IntuneClientReport_{Guid.NewGuid():N}.ps1");
        try
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Report.ps1"))
            using (var f = File.Create(ps1)) s.CopyTo(f);

            var args = $"-NoProfile -ExecutionPolicy Bypass -File \"{ps1}\" -OutputPath \"{outDir}\" -Days {numDays.Value} -NoOpen";
            if (chkGraph.Checked) args += " -ResolveWithGraph";
            if (chkDiag.Checked) args += " -IncludeMdmDiag";

            var psi = new ProcessStartInfo("powershell.exe", args)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                CreateNoWindow = !chkGraph.Checked, // Graph sign-in may need interaction
                StandardOutputEncoding = Encoding.UTF8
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
                LoadJson(jsonPath);
                btnHtml.Enabled = btnExport.Enabled = htmlPath != null;
                lblStatus.Text = $"Done · {jsonPath}";
            }
            else lblStatus.Text = "Report failed – see log.";
        }
        catch (Exception ex) { AppendLog(ex.ToString()); lblStatus.Text = "Error."; }
        finally { try { File.Delete(ps1); } catch { } btnRun.Enabled = true; }
    }

    void AppendLog(string line)
    {
        if (InvokeRequired) { BeginInvoke(() => AppendLog(line)); return; }
        log.AppendText(line + Environment.NewLine);
    }

    void LoadJson(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        foreach (var (key, title) in Sections)
        {
            if (!root.TryGetProperty(key, out var el) || el.ValueKind == JsonValueKind.Null) continue;
            var table = ToTable(el);
            int count = el.ValueKind == JsonValueKind.Array ? table.Rows.Count : -1;
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, RowHeadersVisible = false,
                BackgroundColor = Color.White, DataSource = new BindingSource { DataSource = table }
            };
            grid.DataBindingComplete += (_, _) => Colorize(grid, key);
            var page = new TabPage(count >= 0 ? $"{title} ({count})" : title) { Tag = key };
            page.Controls.Add(grid);
            tabs.TabPages.Add(page);
        }
    }

    // Arrays → rows; single object → Property/Value rows
    static System.Data.DataTable ToTable(JsonElement el)
    {
        var t = new System.Data.DataTable();
        if (el.ValueKind == JsonValueKind.Object)
        {
            t.Columns.Add("Property"); t.Columns.Add("Value");
            foreach (var p in el.EnumerateObject()) t.Rows.Add(p.Name, Str(p.Value));
            return t;
        }
        var items = el.ValueKind == JsonValueKind.Array ? el.EnumerateArray().ToList() : new List<JsonElement> { el };
        foreach (var i in items.Where(i => i.ValueKind == JsonValueKind.Object))
            foreach (var p in i.EnumerateObject())
                if (!t.Columns.Contains(p.Name)) t.Columns.Add(p.Name);
        if (t.Columns.Count == 0) t.Columns.Add("Value");
        foreach (var i in items)
        {
            var r = t.NewRow();
            if (i.ValueKind == JsonValueKind.Object) foreach (var p in i.EnumerateObject()) r[p.Name] = Str(p.Value);
            else r[0] = Str(i);
            t.Rows.Add(r);
        }
        return t;
    }

    static string Str(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Null => "",
        JsonValueKind.Object when v.TryGetProperty("DateTime", out var d) => d.GetString(),
        _ => v.GetRawText()
    };

    static void Colorize(DataGridView g, string key)
    {
        foreach (DataGridViewRow row in g.Rows)
        {
            string Cell(string c) => g.Columns.Contains(c) ? row.Cells[c].Value?.ToString() ?? "" : "";
            Color? c = null;
            if (key == "Issues") c = Cell("Severity") switch { "High" => Color.MistyRose, "Medium" => Color.LemonChiffon, _ => null };
            else if (key == "Conflicts") c = Color.LemonChiffon;
            else if (key == "Errors" && Cell("Level") is "Error" or "Critical") c = Color.MistyRose;
            else if (key == "Win32Apps" && Cell("Result") == "Error") c = Color.MistyRose;
            else if (key == "Scripts" && Cell("Result") is "Failed" or "Error") c = Color.MistyRose;
            else if (key == "GraphPolicyStates" && Cell("State") is "error" or "conflict") c = Color.MistyRose;
            if (c.HasValue) row.DefaultCellStyle.BackColor = c.Value;
        }
    }

    BindingSource CurrentSource() =>
        (tabs.SelectedTab?.Controls.OfType<DataGridView>().FirstOrDefault()?.DataSource) as BindingSource;

    void ApplyFilter()
    {
        var bs = CurrentSource();
        if (bs?.DataSource is not System.Data.DataTable t) return;
        var q = txtFilter.Text.Replace("'", "''").Replace("[", "[[]").Replace("*", "[*]").Replace("%", "[%]");
        bs.Filter = string.IsNullOrWhiteSpace(q) ? null :
            string.Join(" OR ", t.Columns.Cast<System.Data.DataColumn>().Select(c => $"[{c.ColumnName}] LIKE '%{q}%'"));
    }

    void ExportCsv()
    {
        var bs = CurrentSource();
        if (bs?.DataSource is not System.Data.DataTable t) return;
        using var dlg = new SaveFileDialog { Filter = "CSV|*.csv", FileName = $"{Environment.MachineName}_{tabs.SelectedTab.Tag}.csv" };
        if (dlg.ShowDialog() != DialogResult.OK) return;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(";", t.Columns.Cast<System.Data.DataColumn>().Select(c => Q(c.ColumnName))));
        foreach (System.Data.DataRowView r in bs) sb.AppendLine(string.Join(";", r.Row.ItemArray.Select(v => Q(v?.ToString()))));
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        static string Q(string s) => "\"" + (s ?? "").Replace("\"", "\"\"") + "\"";
    }
}
