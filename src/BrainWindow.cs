using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace StickyPro
{
    // Assistant Brain Manager: inspect and manage Memory & Goals, SQLite Vault (docs + SQL),
    // Skills & Dynamic Tools (with Run/Test), and Workflow Recordings (step-by-step preview + Build).
    sealed class BrainWindow : Form
    {
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
        readonly Button tabMemory, tabVault, tabTools, tabRecs;
        readonly Panel host, paneMemory, paneVault, paneTools, paneRecs;
        readonly Label status = new Label { Dock = DockStyle.Bottom, Height = Ui.S(26), TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, Padding = new Padding(Ui.S(12), 0, Ui.S(12), 0) };

        // Memory tab
        readonly ListBox memList = new ListBox { BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false };
        readonly TextBox memEdit = new TextBox { Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, AcceptsTab = true };
        readonly Label memInfo = new Label { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        string activeMemKey = "";

        // Vault tab
        readonly TextBox vaultQuery = new TextBox();
        readonly FastList vaultList = new FastList { MultiSelect = false, FillIndex = 0 };
        readonly TextBox sqlBox = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Text = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name;" };
        readonly TextBox sqlOut = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false };

        // Skills & Tools tab
        readonly ListBox toolList = new ListBox { BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false };
        readonly TextBox toolBody = new TextBox { Multiline = true, ScrollBars = ScrollBars.Both, WordWrap = false, AcceptsTab = true };
        readonly TextBox toolArgs = new TextBox { Text = "{}" };
        readonly TextBox toolOut = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        readonly Button btnRunTool, btnSaveSkill, btnDelItem;
        readonly List<ToolEntry> toolEntries = new List<ToolEntry>();

        // Recordings tab
        readonly FastList recList = new FastList { MultiSelect = false, FillIndex = 0 };
        readonly TextBox recPreview = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        readonly Button btnBuildRec, btnOpenRecDir;

        sealed class ToolEntry
        {
            public bool IsTool;
            public string Key, Title, Detail, Kind;
            public DynamicToolDef Tool;
            public override string ToString() { return (IsTool ? "[Tool] " : "[Skill] ") + Key + (string.IsNullOrEmpty(Title) || Title == Key ? "" : "  —  " + Title); }
        }

        readonly Font monoFont;

        public BrainWindow(string initialTab = "memory", string selectItem = null)
        {
            AutoScaleMode = AutoScaleMode.None;
            string mf = Store.Settings != null && !string.IsNullOrEmpty(Store.Settings.MonoFont) && Ui.Installed(Store.Settings.MonoFont)
                ? Store.Settings.MonoFont : (Ui.Installed("Cascadia Mono") ? "Cascadia Mono" : "Consolas");
            float msz = Store.Settings != null && Store.Settings.MonoFontSize >= 7f && Store.Settings.MonoFontSize <= 20f ? Store.Settings.MonoFontSize : 9.5f;
            monoFont = new Font(mf, msz);
            Text = "Assistant Brain — Memory, Vault, Tools & Recordings";
            Icon = App.AppIcon;
            Font = Ui.Base;
            BackColor = Ui.Bg;
            ForeColor = Ui.Text;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            var work = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            ClientSize = new Size(Math.Min(work.Width - Ui.S(40), Ui.S(920)), Math.Min(work.Height - Ui.S(40), Ui.S(640)));
            MinimumSize = Ui.S(640, 440);
            Ui.DarkTitle(this);

            var navBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(Ui.S(10), Ui.S(10), Ui.S(10), Ui.S(6)) };
            tabMemory = TabBtn("Memory & Goals", delegate { SwitchTab("memory"); });
            tabVault = TabBtn("Vault (SQL)", delegate { SwitchTab("vault"); });
            tabTools = TabBtn("Skills & Tools", delegate { SwitchTab("tools"); });
            tabRecs = TabBtn("Recordings", delegate { SwitchTab("recordings"); });
            navBar.Controls.AddRange(new Control[] { tabMemory, tabVault, tabTools, tabRecs });

            host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(12), Ui.S(4), Ui.S(12), Ui.S(6)) };
            paneMemory = BuildMemoryPane();
            paneVault = BuildVaultPane();
            paneTools = BuildToolsPane(out btnRunTool, out btnSaveSkill, out btnDelItem);
            paneRecs = BuildRecordingsPane(out btnBuildRec, out btnOpenRecDir);
            host.Controls.AddRange(new Control[] { paneMemory, paneVault, paneTools, paneRecs });

            status.ForeColor = Ui.Muted;
            status.Font = Ui.Small;
            status.Text = "Ready.";

            Controls.Add(host);
            Controls.Add(navBar);
            Controls.Add(status);
            Ui.Theme(this);

            memEdit.Font = monoFont;
            sqlBox.Font = monoFont;
            sqlOut.Font = monoFont;
            toolBody.Font = monoFont;
            toolArgs.Font = monoFont;
            toolOut.Font = monoFont;
            recPreview.Font = monoFont;

            string tab = (initialTab ?? "memory").Trim().ToLowerInvariant();
            SwitchTab(tab);
            if (!string.IsNullOrEmpty(selectItem)) SelectInitial(tab, selectItem);
        }

        public static void Open(IWin32Window owner, string initialTab = "memory", string selectItem = null)
        {
            using (var w = new BrainWindow(initialTab, selectItem))
                if (owner == null) w.ShowDialog(); else w.ShowDialog(owner);
        }

        Button TabBtn(string text, EventHandler click)
        {
            var b = Ui.Btn(text, click);
            ((FluentButton)b).Glyph = null;
            b.Margin = new Padding(0, 0, Ui.S(6), Ui.S(4));
            return b;
        }

        void SwitchTab(string tab)
        {
            if (tab != "vault" && tab != "tools" && tab != "recordings") tab = "memory";
            paneMemory.Visible = tab == "memory";
            paneVault.Visible = tab == "vault";
            paneTools.Visible = tab == "tools";
            paneRecs.Visible = tab == "recordings";
            StyleTab(tabMemory, tab == "memory");
            StyleTab(tabVault, tab == "vault");
            StyleTab(tabTools, tab == "tools");
            StyleTab(tabRecs, tab == "recordings");
            if (tab == "memory") LoadMemoryList();
            else if (tab == "vault") LoadVaultDocs("");
            else if (tab == "tools") LoadToolsAndSkills();
            else if (tab == "recordings") LoadRecordings();
        }

        static void StyleTab(Button b, bool active)
        {
            var fb = b as FluentButton;
            if (fb != null) fb.Primary = active;
            b.BackColor = active ? Ui.AccentFill : Ui.SelBg;
            b.ForeColor = active ? Color.White : Ui.Text;
            b.Invalidate();
        }

        void SelectInitial(string tab, string item)
        {
            if (tab == "memory")
            {
                for (int i = 0; i < memList.Items.Count; i++)
                    if (string.Equals(Convert.ToString(memList.Items[i]), item, StringComparison.OrdinalIgnoreCase))
                    { memList.SelectedIndex = i; break; }
            }
            else if (tab == "tools")
            {
                for (int i = 0; i < toolEntries.Count; i++)
                    if (string.Equals(toolEntries[i].Key, item, StringComparison.OrdinalIgnoreCase))
                    { toolList.SelectedIndex = i; break; }
            }
            else if (tab == "recordings")
            {
                foreach (ListViewItem lvi in recList.Items)
                    if (string.Equals(Convert.ToString(lvi.Tag), item, StringComparison.OrdinalIgnoreCase))
                    { lvi.Selected = true; break; }
            }
        }

        // ---------- Tab 1: Memory & Goals ----------
        Panel BuildMemoryPane()
        {
            var root = new Panel { Dock = DockStyle.Fill };
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = Ui.S(6) };
            split.Panel1MinSize = Ui.S(150);
            split.SplitterDistance = Ui.S(200);

            memList.Dock = DockStyle.Fill;
            memList.SelectedIndexChanged += delegate { LoadSelectedMemory(); };
            split.Panel1.Controls.Add(memList);

            var right = new Panel { Dock = DockStyle.Fill };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, Ui.S(6)) };
            bar.Controls.Add(Ui.Btn("Save", delegate { SaveSelectedMemory(); }, true));
            bar.Controls.Add(Ui.Btn("Reload", delegate { LoadSelectedMemory(); }));
            bar.Controls.Add(Ui.Btn("Open folder", delegate
            {
                try { AgentMemory.EnsureSeeded(); Process.Start("explorer.exe", "\"" + AgentMemory.MemoryDir + "\""); } catch { }
            }));
            memInfo.Dock = DockStyle.Bottom;
            memInfo.Height = Ui.S(22);
            memInfo.ForeColor = Ui.Muted;
            memInfo.Font = Ui.Small;
            memEdit.Dock = DockStyle.Fill;
            right.Controls.Add(memEdit);
            right.Controls.Add(memInfo);
            right.Controls.Add(bar);
            split.Panel2.Controls.Add(right);
            root.Controls.Add(split);
            return root;
        }

        string MemoryFilePath(string key)
        {
            AgentMemory.EnsureSeeded();
            if (key == "daily (today)")
            {
                Directory.CreateDirectory(AgentMemory.DailyDir);
                return Path.Combine(AgentMemory.DailyDir, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".md");
            }
            return Path.Combine(AgentMemory.MemoryDir, key);
        }

        void LoadMemoryList()
        {
            AgentMemory.EnsureSeeded();
            string keep = memList.SelectedItem as string;
            memList.BeginUpdate();
            memList.Items.Clear();
            foreach (var f in new[] { "MEMORY.md", "GOALS.md", "USER.md", "HEARTBEAT.md", "SOUL.md", "TOOLS.md", "daily (today)" })
                memList.Items.Add(f);
            memList.EndUpdate();
            int idx = keep != null ? memList.Items.IndexOf(keep) : 0;
            memList.SelectedIndex = idx >= 0 ? idx : 0;
        }

        void LoadSelectedMemory()
        {
            string key = memList.SelectedItem as string;
            if (string.IsNullOrEmpty(key)) return;
            activeMemKey = key;
            string path = MemoryFilePath(key);
            try
            {
                string txt = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
                memEdit.Text = txt.Replace("\r\n", "\n").Replace("\n", "\r\n");
                memInfo.Text = path + "  (" + txt.Length + " chars)";
            }
            catch (Exception ex) { memEdit.Text = ""; memInfo.Text = "Error: " + ex.Message; }
        }

        void SaveSelectedMemory()
        {
            if (string.IsNullOrEmpty(activeMemKey)) return;
            string path = MemoryFilePath(activeMemKey);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string norm = (memEdit.Text ?? "").Replace("\r\n", "\n");
                File.WriteAllText(path, norm, new UTF8Encoding(false));
                AgentMemory.ResetSnapshot(null);
                memInfo.Text = path + "  (saved · " + norm.Length + " chars)";
                status.Text = "Saved " + activeMemKey + " and refreshed Assistant snapshot.";
            }
            catch (Exception ex) { status.Text = "Save failed: " + ex.Message; }
        }

        // ---------- Tab 2: Vault (SQLite) ----------
        Panel BuildVaultPane()
        {
            var root = new Panel { Dock = DockStyle.Fill };
            var top = new Panel { Dock = DockStyle.Top, Height = Ui.S(34), Padding = new Padding(0, 0, 0, Ui.S(6)) };
            vaultQuery.Dock = DockStyle.Fill;
            vaultQuery.AccessibleName = "Search Vault documents";
            vaultQuery.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; LoadVaultDocs(vaultQuery.Text); } };
            var btnSearch = Ui.Btn("Search", delegate { LoadVaultDocs(vaultQuery.Text); }); btnSearch.Dock = DockStyle.Right;
            var btnIndex = Ui.Btn("Index file...", delegate { IndexVaultFile(); }, true); btnIndex.Dock = DockStyle.Right;
            top.Controls.Add(vaultQuery);
            top.Controls.Add(btnSearch);
            top.Controls.Add(btnIndex);

            vaultList.Columns.Add("File", Ui.S(260));
            vaultList.Columns.Add("Kind", Ui.S(70));
            vaultList.Columns.Add("Sheets", Ui.S(60));
            vaultList.Columns.Add("Rows", Ui.S(70));
            vaultList.Columns.Add("SQL tables", Ui.S(260));
            vaultList.Dock = DockStyle.Fill;
            vaultList.SelectedIndexChanged += delegate { OnVaultDocSelected(); };
            vaultList.DoubleClick += delegate { OpenSelectedVaultDoc(); };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = Ui.S(6) };
            split.SplitterDistance = Ui.S(220);
            split.Panel1.Controls.Add(vaultList);

            var sqlPane = new Panel { Dock = DockStyle.Fill };
            var sqlTop = new Panel { Dock = DockStyle.Top, Height = Ui.S(62), Padding = new Padding(0, Ui.S(4), 0, Ui.S(4)) };
            sqlBox.Dock = DockStyle.Fill;
            var runSql = Ui.Btn("Run SQL", delegate { RunVaultSql(); }, true);
            runSql.Dock = DockStyle.Right;
            sqlTop.Controls.Add(sqlBox);
            sqlTop.Controls.Add(runSql);
            sqlOut.Dock = DockStyle.Fill;
            sqlPane.Controls.Add(sqlOut);
            sqlPane.Controls.Add(sqlTop);
            split.Panel2.Controls.Add(sqlPane);

            root.Controls.Add(split);
            root.Controls.Add(top);
            return root;
        }

        void LoadVaultDocs(string query)
        {
            vaultList.BeginUpdate();
            try
            {
                vaultList.Items.Clear();
                if (!File.Exists(SqliteVault.DbPath))
                {
                    status.Text = "Vault database has no indexed files yet. Open an Excel/PDF in Documents or click Index file.";
                    return;
                }
                var docs = SqliteVault.ListDocs(query ?? "", 100);
                foreach (var d in docs)
                {
                    string name = DictStr(d, "file_name");
                    string kind = DictStr(d, "kind");
                    string sheets = DictStr(d, "sheet_count");
                    string rows = DictStr(d, "row_count");
                    var tables = d.ContainsKey("tables") ? d["tables"] as IEnumerable : null;
                    var tnames = new List<string>();
                    if (tables != null)
                        foreach (var t in tables)
                        {
                            var td = t as Dictionary<string, object>;
                            if (td != null) tnames.Add(DictStr(td, "sql_table"));
                        }
                    var item = new ListViewItem(new[] { name, kind, sheets, rows, string.Join(", ", tnames) }) { Tag = d };
                    vaultList.Items.Add(item);
                }
                status.Text = "Vault: " + docs.Count + " indexed document(s). Double-click a file to open in Documents.";
            }
            catch (Exception ex) { status.Text = "Vault error: " + ex.Message; }
            finally { vaultList.EndUpdate(); }
        }

        void OnVaultDocSelected()
        {
            if (vaultList.SelectedItems.Count == 0) return;
            var d = vaultList.SelectedItems[0].Tag as Dictionary<string, object>;
            if (d == null) return;
            string tcol = vaultList.SelectedItems[0].SubItems.Count > 4 ? vaultList.SelectedItems[0].SubItems[4].Text : "";
            string first = tcol.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).FirstOrDefault();
            if (!string.IsNullOrEmpty(first))
                sqlBox.Text = "SELECT * FROM \"" + first + "\" LIMIT 50;";
        }

        void OpenSelectedVaultDoc()
        {
            if (vaultList.SelectedItems.Count == 0) return;
            var d = vaultList.SelectedItems[0].Tag as Dictionary<string, object>;
            string path = DictStr(d, "path");
            if (!string.IsNullOrEmpty(path) && File.Exists(path) && App.I != null)
            {
                App.I.OpenDocument(path);
                Close();
            }
        }

        async void IndexVaultFile()
        {
            using (var ofd = new OpenFileDialog
            {
                Title = "Index Office, CSV or PDF file into Vault",
                Filter = "Supported files|*.xlsx;*.xls;*.xlsm;*.xlsb;*.csv;*.docx;*.doc;*.pptx;*.ppt;*.pdf|All files|*.*"
            })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                string path = ofd.FileName;
                status.Text = "Indexing " + Path.GetFileName(path) + "...";
                try
                {
                    var res = await Task.Run(() => SqliteVault.ExtractAndStore(path, true));
                    if (!IsDisposed)
                    {
                        LoadVaultDocs(vaultQuery.Text);
                        status.Text = "Indexed " + Path.GetFileName(path) + " (" + DictStr(res, "row_count") + " rows).";
                    }
                }
                catch (Exception ex) { if (!IsDisposed) status.Text = "Index failed: " + ex.Message; }
            }
        }

        async void RunVaultSql()
        {
            string sql = (sqlBox.Text ?? "").Trim();
            if (sql.Length == 0) return;
            status.Text = "Running SQL...";
            try
            {
                var res = await Task.Run(() => SqliteVault.QuerySql(sql, 200));
                if (IsDisposed) return;
                var cols = res.ContainsKey("columns") ? res["columns"] as List<string> : null;
                var rows = res.ContainsKey("rows") ? res["rows"] as List<List<object>> : null;
                var sb = new StringBuilder();
                if (cols != null && cols.Count > 0) sb.AppendLine(string.Join(" | ", cols));
                if (rows != null)
                {
                    foreach (var r in rows)
                        sb.AppendLine(string.Join(" | ", r.Select(c => c == null ? "" : Convert.ToString(c, CultureInfo.InvariantCulture))));
                    status.Text = "SQL returned " + rows.Count + " row(s).";
                }
                else
                {
                    sb.AppendLine(Js.Serialize(res));
                    status.Text = "SQL executed.";
                }
                sqlOut.Text = sb.ToString();
            }
            catch (Exception ex)
            {
                if (!IsDisposed) { sqlOut.Text = "Error: " + ex.Message; status.Text = "SQL error."; }
            }
        }

        // ---------- Tab 3: Skills & Dynamic Tools ----------
        Panel BuildToolsPane(out Button runBtn, out Button saveBtn, out Button delBtn)
        {
            var root = new Panel { Dock = DockStyle.Fill };
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterWidth = Ui.S(6) };
            split.Panel1MinSize = Ui.S(180);
            split.SplitterDistance = Ui.S(250);

            toolList.Dock = DockStyle.Fill;
            toolList.SelectedIndexChanged += delegate { OnToolSelected(); };
            split.Panel1.Controls.Add(toolList);

            var right = new Panel { Dock = DockStyle.Fill };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, Ui.S(6)) };
            runBtn = Ui.Btn("Run tool", delegate { RunSelectedTool(); }, true);
            saveBtn = Ui.Btn("Save skill", delegate { SaveSelectedSkill(); }, true);
            delBtn = Ui.Btn("Delete", delegate { DeleteSelectedToolOrSkill(); });
            bar.Controls.AddRange(new Control[] { runBtn, saveBtn, delBtn, Ui.Btn("Refresh", delegate { LoadToolsAndSkills(); }) });

            var argsBar = new Panel { Dock = DockStyle.Top, Height = Ui.S(28), Padding = new Padding(0, 0, 0, Ui.S(4)) };
            var argsLbl = new Label { Text = "JSON args:", Dock = DockStyle.Left, Width = Ui.S(78), TextAlign = ContentAlignment.MiddleLeft };
            toolArgs.Dock = DockStyle.Fill;
            argsBar.Controls.Add(toolArgs);
            argsBar.Controls.Add(argsLbl);

            toolBody.Dock = DockStyle.Fill;
            toolOut.Dock = DockStyle.Bottom;
            toolOut.Height = Ui.S(120);

            right.Controls.Add(toolBody);
            right.Controls.Add(toolOut);
            right.Controls.Add(argsBar);
            right.Controls.Add(bar);
            split.Panel2.Controls.Add(right);
            root.Controls.Add(split);
            return root;
        }

        void LoadToolsAndSkills()
        {
            toolEntries.Clear();
            foreach (var t in AgentMemory.ToolList())
                toolEntries.Add(new ToolEntry { IsTool = true, Key = t.name, Title = t.title, Detail = t.description, Kind = t.kind, Tool = t });
            foreach (var s in AgentMemory.ListSkills())
                toolEntries.Add(new ToolEntry { IsTool = false, Key = DictStr(s, "slug"), Title = DictStr(s, "description") });

            toolList.BeginUpdate();
            toolList.Items.Clear();
            foreach (var e in toolEntries) toolList.Items.Add(e);
            toolList.EndUpdate();
            if (toolEntries.Count > 0) toolList.SelectedIndex = 0;
            else
            {
                toolBody.Text = "No dynamic tools or saved skills yet.\r\nRecord a workflow or ask the Assistant to build one with tool_create / skill_manage.";
                btnRunTool.Enabled = btnSaveSkill.Enabled = btnDelItem.Enabled = false;
            }
            status.Text = "Loaded " + toolEntries.Count(x => x.IsTool) + " tool(s) and " + toolEntries.Count(x => !x.IsTool) + " skill(s).";
        }

        void OnToolSelected()
        {
            int idx = toolList.SelectedIndex;
            if (idx < 0 || idx >= toolEntries.Count) { btnRunTool.Enabled = btnSaveSkill.Enabled = btnDelItem.Enabled = false; return; }
            var e = toolEntries[idx];
            btnDelItem.Enabled = true;
            btnRunTool.Enabled = e.IsTool;
            btnSaveSkill.Enabled = !e.IsTool;
            toolOut.Text = "";
            if (e.IsTool && e.Tool != null)
            {
                toolBody.ReadOnly = true;
                toolBody.Text = "Tool: " + e.Tool.name + " (" + e.Tool.kind + ")\r\n" +
                    (string.IsNullOrEmpty(e.Tool.description) ? "" : e.Tool.description + "\r\n") +
                    "----------------------------------------\r\n" +
                    (e.Tool.script ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            }
            else
            {
                toolBody.ReadOnly = false;
                try
                {
                    var res = AgentMemory.SkillManage("read", e.Key);
                    toolBody.Text = DictStr(res, "content").Replace("\r\n", "\n").Replace("\n", "\r\n");
                }
                catch (Exception ex) { toolBody.Text = "Error: " + ex.Message; }
            }
        }

        async void RunSelectedTool()
        {
            int idx = toolList.SelectedIndex;
            if (idx < 0 || idx >= toolEntries.Count || !toolEntries[idx].IsTool) return;
            var entry = toolEntries[idx];
            Dictionary<string, object> args;
            try
            {
                string raw = (toolArgs.Text ?? "").Trim();
                args = raw.Length == 0 ? new Dictionary<string, object>() : Js.Deserialize<Dictionary<string, object>>(raw);
                if (args == null) args = new Dictionary<string, object>();
            }
            catch (Exception ex) { toolOut.Text = "Invalid JSON args: " + ex.Message; return; }

            status.Text = "Running tool " + entry.Key + "...";
            try
            {
                var res = await Task.Run(() => AgentMemory.RunDynamicTool(entry.Key, args));
                if (!IsDisposed) { toolOut.Text = Js.Serialize(res); status.Text = "Tool " + entry.Key + " finished."; }
            }
            catch (Exception ex) { if (!IsDisposed) { toolOut.Text = "Error: " + ex.Message; status.Text = "Tool failed."; } }
        }

        void SaveSelectedSkill()
        {
            int idx = toolList.SelectedIndex;
            if (idx < 0 || idx >= toolEntries.Count || toolEntries[idx].IsTool) return;
            var entry = toolEntries[idx];
            try
            {
                AgentMemory.SkillManage("save", entry.Key, (toolBody.Text ?? "").Replace("\r\n", "\n"));
                status.Text = "Saved skill " + entry.Key + ".";
            }
            catch (Exception ex) { status.Text = "Skill save failed: " + ex.Message; }
        }

        void DeleteSelectedToolOrSkill()
        {
            int idx = toolList.SelectedIndex;
            if (idx < 0 || idx >= toolEntries.Count) return;
            var entry = toolEntries[idx];
            if (MessageBox.Show(this, "Delete " + (entry.IsTool ? "tool" : "skill") + " \"" + entry.Key + "\"?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try
            {
                if (entry.IsTool) AgentMemory.ToolDelete(entry.Key);
                else AgentMemory.SkillManage("delete", entry.Key);
                LoadToolsAndSkills();
                status.Text = "Deleted " + entry.Key + ".";
            }
            catch (Exception ex) { status.Text = "Delete failed: " + ex.Message; }
        }

        // ---------- Tab 4: Recordings & Step-by-Step Preview ----------
        Panel BuildRecordingsPane(out Button buildBtn, out Button openBtn)
        {
            var root = new Panel { Dock = DockStyle.Fill };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, Ui.S(6)) };
            buildBtn = Ui.Btn("Build with Assistant", delegate { BuildSelectedRecording(); }, true);
            openBtn = Ui.Btn("Open folder", delegate { OpenSelectedRecordingFolder(); });
            bar.Controls.AddRange(new Control[] { buildBtn, openBtn, Ui.Btn("Refresh", delegate { LoadRecordings(); }) });

            recList.Columns.Add("Title", Ui.S(250));
            recList.Columns.Add("Steps", Ui.S(60));
            recList.Columns.Add("Status", Ui.S(90));
            recList.Columns.Add("ID", Ui.S(180));
            recList.Dock = DockStyle.Fill;
            recList.SelectedIndexChanged += delegate { OnRecordingSelected(); };

            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = Ui.S(6) };
            split.SplitterDistance = Ui.S(200);
            split.Panel1.Controls.Add(recList);
            recPreview.Dock = DockStyle.Fill;
            split.Panel2.Controls.Add(recPreview);

            root.Controls.Add(split);
            root.Controls.Add(bar);
            return root;
        }

        void LoadRecordings()
        {
            recList.BeginUpdate();
            try
            {
                recList.Items.Clear();
                var res = WorkflowRecorder.List(30);
                var list = res.ContainsKey("recordings") ? res["recordings"] as IEnumerable : null;
                int count = 0;
                if (list != null)
                {
                    foreach (var obj in list)
                    {
                        var d = obj as Dictionary<string, object>;
                        if (d == null) continue;
                        string id = DictStr(d, "id");
                        var row = new ListViewItem(new[] { DictStr(d, "title"), DictStr(d, "stepCount"), DictStr(d, "status"), id }) { Tag = id };
                        recList.Items.Add(row);
                        count++;
                    }
                }
                if (recList.Items.Count > 0) recList.Items[0].Selected = true;
                else
                {
                    recPreview.Text = "No workflow recordings yet. Press Record in the Assistant panel to show a workflow once.";
                    btnBuildRec.Enabled = btnOpenRecDir.Enabled = false;
                }
                status.Text = "Recordings: " + count + " found.";
            }
            catch (Exception ex) { status.Text = "Recordings error: " + ex.Message; }
            finally { recList.EndUpdate(); }
        }

        void OnRecordingSelected()
        {
            if (recList.SelectedItems.Count == 0) { btnBuildRec.Enabled = btnOpenRecDir.Enabled = false; return; }
            string id = Convert.ToString(recList.SelectedItems[0].Tag);
            btnBuildRec.Enabled = btnOpenRecDir.Enabled = !string.IsNullOrEmpty(id);
            try
            {
                var detail = WorkflowRecorder.Get(id);
                var sb = new StringBuilder();
                sb.AppendLine("Recording: " + DictStr(detail, "title") + "  [" + id + "]");
                sb.AppendLine("Status: " + DictStr(detail, "status") + "   ·   Steps: " + DictStr(detail, "stepCount"));
                sb.AppendLine("------------------------------------------------------------");
                var events = detail.ContainsKey("events") ? detail["events"] as IEnumerable : null;
                int n = 0;
                if (events != null)
                {
                    foreach (var evObj in events)
                    {
                        var ev = evObj as Dictionary<string, object>;
                        if (ev == null) continue;
                        n++;
                        string kind = DictStr(ev, "kind");
                        string proc = DictStr(ev, "process");
                        string win = DictStr(ev, "windowTitle");
                        string detailTxt = DictStr(ev, "detail");
                        string keys = DictStr(ev, "keys");
                        string line = n + ". [" + kind + "]";
                        if (!string.IsNullOrEmpty(proc)) line += " " + proc;
                        if (!string.IsNullOrEmpty(win)) line += " — " + Ui.OneLine(win, 50);
                        if (!string.IsNullOrEmpty(keys)) line += " · keys: " + keys;
                        if (!string.IsNullOrEmpty(detailTxt)) line += " · " + Ui.OneLine(detailTxt, 90);
                        sb.AppendLine(line);
                    }
                }
                string summary = DictStr(detail, "summary");
                if (!string.IsNullOrEmpty(summary))
                {
                    sb.AppendLine();
                    sb.AppendLine("--- Blueprint (summary.md) ---");
                    sb.AppendLine(summary.Replace("\r\n", "\n").Replace("\n", "\r\n"));
                }
                recPreview.Text = sb.ToString();
            }
            catch (Exception ex) { recPreview.Text = "Could not load recording: " + ex.Message; }
        }

        void BuildSelectedRecording()
        {
            if (recList.SelectedItems.Count == 0) return;
            string id = Convert.ToString(recList.SelectedItems[0].Tag);
            var main = Application.OpenForms.OfType<MainForm>().FirstOrDefault(f => !f.IsDisposed);
            if (main != null && !string.IsNullOrEmpty(id))
            {
                main.BuildRecordingInAssistant(id);
                Close();
            }
        }

        void OpenSelectedRecordingFolder()
        {
            if (recList.SelectedItems.Count == 0) return;
            string id = Convert.ToString(recList.SelectedItems[0].Tag);
            string dir = Path.Combine(WorkflowRecorder.RecordingsDir, id);
            if (Directory.Exists(dir)) try { Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
        }

        static string DictStr(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && monoFont != null) monoFont.Dispose();
            base.Dispose(disposing);
        }
    }
}
