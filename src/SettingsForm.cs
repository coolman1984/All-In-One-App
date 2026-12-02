using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace StickyPro
{
    class SettingsForm : Form
    {
        readonly ComboBox theme, fontName, copyMode, colorTheme, uiFont, design;
        readonly NumericUpDown fontSize, maxClips, uiSize;
        readonly CheckBox snippets, startup, autoSave, autoCopy, activity, dockVisible, keepAwake;
        readonly TextBox snipFolder, appTitle, userName;
        readonly string initialSnipDisplay;
        readonly ComboBox headFont, monoFont, corner;
        readonly NumericUpDown headScale, monoSize;
        readonly CheckBox shadows;
        readonly CheckBox ovOn, ovDock, ovBar, ovMagnify, ovAutoHide, ovAnim, ovTaskbar, hidePopups;
        readonly ComboBox ovCorner;
        readonly NumericUpDown ovSize;
        static readonly string[] ovCorners = { "off", "topleft", "topright", "bottomleft", "bottomright" };
        static readonly string[] designKeys = { "flow", "atelier", "nordic", "serq", "nexus", "classic", "soft" };
        readonly Button accentBtn;
        readonly Control accentSwatch;
        string accentHex = Store.Settings.AccentColor;
        static readonly int[] cornerValues = { -1, 0, 4, 8, 12, 16 };
        readonly NumericUpDown fps;
        readonly Dictionary<string, HotkeyBox> boxes = new Dictionary<string, HotkeyBox>();

        public SettingsForm(bool inspectStartup = true)
        {
            AutoScaleMode = AutoScaleMode.None;
            Text = "Settings - " + App.Name;
            Icon = App.AppIcon;
            Font = Ui.Base;
            BackColor = Ui.Card;
            ForeColor = Ui.Text;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = false; MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            var work = Screen.FromPoint(Cursor.Position).WorkingArea.Size;
            MaximumSize = work;
            MinimumSize = new Size(Math.Min(work.Width, Ui.S(430)), Math.Min(work.Height, Ui.S(360)));
            var frame = SizeFromClientSize(Size.Empty);
            ClientSize = new Size(Math.Min(work.Width - frame.Width, Ui.S(640)), Math.Min(work.Height - frame.Height, Ui.S(720)));
            Ui.DarkTitle(this);

            var t = new TableLayoutPanel();
            t.SuspendLayout();
            t.Dock = DockStyle.Fill;
            t.Padding = new Padding(Ui.S(18), Ui.S(12), Ui.S(18), Ui.S(8));
            t.ColumnCount = 2;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            t.AutoScroll = true;

            Section(t, "Look");
            Row(t, "Workspace", Ui.Btn("Customize workspace…", delegate { CustomStudio.Open(this, App.I == null ? null : App.I.MainView); }));
            Row(t, "Workspace sync", Ui.Btn("Sync settings…", delegate { ShowProjectSync(); }));
            theme = new ComboBox(); theme.DropDownStyle = ComboBoxStyle.DropDownList; theme.Items.AddRange(new object[] { "Light", "Dark" });
            theme.SelectedIndex = Store.Settings.Dark ? 1 : 0;
            Row(t, "Color mode", theme);
            design = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            design.Items.AddRange(new object[] { "Flow", "Atelier", "Nordic", "SerQ", "Nexus", "Classic", "Soft" });
            int di = Array.IndexOf(designKeys, Store.Settings.Design);
            design.SelectedIndex = di >= 0 ? di : 0;
            Row(t, "Design", design);
            colorTheme = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Ui.S(22) };
            colorTheme.Items.AddRange(Ui.ThemeNames);
            colorTheme.SelectedIndex = Math.Max(0, Math.Min(Ui.ThemeNames.Length - 1, Store.Settings.Theme));
            colorTheme.DrawItem += (s, e) =>
            {
                if (e.Index < 0 || e.Index >= Ui.ThemeNames.Length) return;
                bool sel = (e.State & DrawItemState.Selected) != 0;
                using (var b = new SolidBrush(sel ? Ui.SelBg : Ui.Field)) e.Graphics.FillRectangle(b, e.Bounds);
                var r = new Rectangle(e.Bounds.X + Ui.S(4), e.Bounds.Y + Ui.S(3), Ui.S(26), e.Bounds.Height - Ui.S(6));
                using (var b = new SolidBrush(Ui.ThemeColor(e.Index))) e.Graphics.FillRectangle(b, r);
                int left = r.Right + Ui.S(8);
                TextRenderer.DrawText(e.Graphics, Ui.ThemeNames[e.Index], colorTheme.Font,
                    new Rectangle(left, e.Bounds.Y, Math.Max(0, e.Bounds.Right - left), e.Bounds.Height), Ui.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                if ((e.State & DrawItemState.Focus) != 0) e.DrawFocusRectangle();
            };
            colorTheme.SelectedIndexChanged += delegate { ShowAccent(); };
            Row(t, "Color theme", colorTheme);
            uiFont = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            uiFont.BeginUpdate();
            uiFont.Items.Add("(default: Segoe UI)");
            foreach (var n in new[] { "Segoe UI", "Segoe UI Variable Text", "Calibri", "Arial", "Tahoma", "Verdana", "Bahnschrift", "Consolas", "Cascadia Code", "Microsoft Sans Serif" })
                if (Ui.Installed(n)) uiFont.Items.Add(n);
            uiFont.EndUpdate();
            int ui = uiFont.Items.IndexOf(Store.Settings.UiFont); uiFont.SelectedIndex = ui > 0 ? ui : 0;
            Row(t, "App font", uiFont);
            uiSize = new NumericUpDown { Minimum = 8, Maximum = 16, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)Math.Max(8f, Math.Min(16f, Store.Settings.UiFontSize)) };
            Row(t, "App font size", uiSize);
            uiSize.AccessibleDescription = "The main window reopens after you save a font change.";
            headFont = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            headFont.BeginUpdate();
            headFont.Items.Add("(same as the app font)");
            foreach (var n in new[] { "Segoe UI", "Segoe UI Semibold", "Segoe UI Variable Display", "Bahnschrift", "Calibri", "Cambria", "Georgia", "Arial", "Verdana", "Trebuchet MS", "Cascadia Code" })
                if (Ui.Installed(n)) headFont.Items.Add(n);
            headFont.EndUpdate();
            int hf = headFont.Items.IndexOf(Store.Settings.HeadingFont); headFont.SelectedIndex = hf > 0 ? hf : 0;
            Row(t, "Heading font", headFont);
            headScale = new NumericUpDown { Minimum = 85, Maximum = 140, Increment = 5, Value = (decimal)Math.Round(Math.Max(0.85f, Math.Min(1.4f, Store.Settings.HeadingScale)) * 100) };
            Row(t, "Heading size (%)", headScale);
            monoFont = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            monoFont.BeginUpdate();
            monoFont.Items.Add("(default: Cascadia Mono / Consolas)");
            foreach (var n in new[] { "Cascadia Mono", "Cascadia Code", "Consolas", "Lucida Console", "Courier New", "JetBrains Mono", "Fira Code", "Source Code Pro" })
                if (Ui.Installed(n)) monoFont.Items.Add(n);
            monoFont.EndUpdate();
            int mf = monoFont.Items.IndexOf(Store.Settings.MonoFont); monoFont.SelectedIndex = mf > 0 ? mf : 0;
            Row(t, "Code font", monoFont);
            monoSize = new NumericUpDown { Minimum = 7, Maximum = 20, DecimalPlaces = 1, Increment = 0.5m, Value = (decimal)Math.Max(7f, Math.Min(20f, Store.Settings.MonoFontSize)) };
            Row(t, "Code font size", monoSize);
            var accentBar = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            accentBtn = Ui.Btn("", delegate
            {
                using (var cd = new ColorDialog { FullOpen = true, Color = AccentNow() })
                    if (cd.ShowDialog(this) == DialogResult.OK) { accentHex = ColorTranslator.ToHtml(Color.FromArgb(cd.Color.R, cd.Color.G, cd.Color.B)); ShowAccent(); }
            });
            accentSwatch = new Control { Size = Ui.S(30, 30), Margin = new Padding(0, Ui.S(2), Ui.S(6), 0) };
            accentSwatch.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Ui.Card)) e.Graphics.FillRectangle(b, accentSwatch.ClientRectangle);
                using (var path = Ui.Round(new Rectangle(1, 1, accentSwatch.Width - 3, accentSwatch.Height - 3), Ui.S(6)))
                using (var b = new SolidBrush(AccentNow())) e.Graphics.FillPath(b, path);
            };
            accentBar.Controls.Add(accentSwatch);
            accentBar.Controls.Add(accentBtn);
            accentBar.Controls.Add(Ui.Btn("Reset", delegate { accentHex = ""; ShowAccent(); }));
            ShowAccent();
            Row(t, "Accent color", accentBar);
            corner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            corner.Items.AddRange(new object[] { "Design default", "Square", "Small", "Medium", "Large", "Extra round" });
            corner.SelectedIndex = Math.Max(0, Array.IndexOf(cornerValues, Store.Settings.CornerRadius));
            Row(t, "Corners", corner);
            shadows = new CheckBox { Text = "Show shadows in Flow and SerQ", AutoSize = true, Checked = Store.Settings.Shadows };
            Row(t, "Shadows", shadows);
            dockVisible = new CheckBox { Text = "Show the quick launch bar on the right", AutoSize = true, Checked = Store.Settings.DockVisible };
            Row(t, "Quick launch", dockVisible);
            keepAwake = new CheckBox { Text = "Keep the PC and display awake", AutoSize = true, Checked = Awake.On };
            Row(t, "Awake", keepAwake);
            fontName = new ComboBox(); fontName.DropDownStyle = ComboBoxStyle.DropDownList;
            fontName.BeginUpdate();
            fontName.Items.AddRange(Ui.InstalledFontFamilies());
            fontName.EndUpdate();
            int fi = fontName.Items.IndexOf(Store.Settings.NoteFontName);
            fontName.SelectedIndex = fi >= 0 ? fi : Math.Max(0, fontName.Items.IndexOf("Segoe UI"));
            Row(t, "Font for notes and prompts", fontName);
            fontSize = new NumericUpDown(); fontSize.Minimum = 7; fontSize.Maximum = 36; fontSize.DecimalPlaces = 1; fontSize.Increment = 0.5m;
            fontSize.Value = (decimal)Math.Max(7f, Math.Min(36f, Store.Settings.NoteFontSize));
            Row(t, "Font size", fontSize);

            Section(t, "Names and sidebar");
            appTitle = new FluentTextBox { Text = Store.Settings.AppTitle };
            Row(t, "App name (title bar, sidebar; empty = " + App.Name + ")", appTitle);
            userName = new FluentTextBox { Text = Store.Settings.UserName };
            Row(t, "Your name (agent chats and exports; empty = You)", userName);
            var navBar = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            navBar.Controls.Add(Ui.Btn("Customize sidebar...", delegate
            {
                var mf2 = Application.OpenForms.OfType<MainForm>().FirstOrDefault(f => !f.IsDisposed);
                if (mf2 == null) { MessageBox.Show(this, "Open the main window first.", App.Name); return; }
                using (var d = new SidebarDialog(mf2)) if (d.ShowDialog(this) == DialogResult.OK) { Store.MarkSettings(); mf2.BuildNav(); }
            }));
            Row(t, "Rename, reorder, hide or pin pages", navBar);

            Section(t, "Desktop overlay");
            ovOn = new CheckBox { Text = "On (dock, menu bar, all windows)", AutoSize = true, Checked = Overlay.On };
            Row(t, "Overlay", ovOn);
            var ovParts = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            ovDock = new CheckBox { Text = "Dock", AutoSize = true, Checked = Store.Settings.OverlayDock };
            ovBar = new CheckBox { Text = "Menu bar at the top", AutoSize = true, Checked = Store.Settings.OverlayMenuBar };
            ovMagnify = new CheckBox { Text = "Magnify icons", AutoSize = true, Checked = Store.Settings.OverlayMagnify };
            ovAutoHide = new CheckBox { Text = "Auto-hide the dock", AutoSize = true, Checked = Store.Settings.OverlayAutoHide };
            ovTaskbar = new CheckBox { Text = "Hide the Windows taskbar", AutoSize = true, Checked = Store.Settings.OverlayHideTaskbar };
            ovParts.Controls.AddRange(new Control[] { ovDock, ovBar, ovTaskbar, ovMagnify, ovAutoHide });
            Row(t, "Parts", ovParts);
            ovSize = new NumericUpDown { Minimum = 20, Maximum = 96, Increment = 4, Value = Math.Max(20, Math.Min(96, Store.Settings.OverlayDockSize)) };
            Row(t, "Dock icon size (px)", ovSize);
            ovCorner = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            ovCorner.Items.AddRange(new object[] { "Off", "Top left", "Top right", "Bottom left", "Bottom right" });
            ovCorner.SelectedIndex = Store.Settings.OverlayHotCorner ? Math.Max(0, Array.IndexOf(ovCorners, Store.Settings.OverlayCorner)) : 0;
            Row(t, "Hot corner: show all windows", ovCorner);
            ovAnim = new CheckBox { Text = "Animations (magnify, slide, window overview)", AutoSize = true, Checked = Store.Settings.Animations };
            Row(t, "Motion", ovAnim);

            Section(t, "Behaviour");
            hidePopups = new CheckBox { Text = "Hide \"Security Warning\" pop-ups", AutoSize = true, Checked = Store.Settings.HideSecurityPopups };
            Row(t, "Pop-ups", hidePopups);
            maxClips = new NumericUpDown(); maxClips.Minimum = 50; maxClips.Maximum = 20000; maxClips.Increment = 100;
            maxClips.Value = Math.Max(50, Math.Min(20000, Store.Settings.MaxClips));
            Row(t, "Clipboard history size (items)", maxClips);
            snippets = new CheckBox(); snippets.Text = "Expand snippet codes while I type"; snippets.AutoSize = true; snippets.Checked = Store.Settings.Snippets;
            Row(t, "Snippets", snippets);
            startup = new CheckBox(); startup.Text = "Start with Windows"; startup.AutoSize = true; startup.Checked = inspectStartup && App.IsStartup();
            Row(t, "Startup", startup);

            Section(t, "Snip, record and file activity");
            initialSnipDisplay = Shot.SnipFolder;
            snipFolder = new FluentTextBox { Text = initialSnipDisplay };
            Row(t, "Save snips to folder", snipFolder);
            autoSave = new CheckBox { Text = "Save every snip automatically", AutoSize = true, Checked = Store.Settings.SnipAutoSave };
            Row(t, "Auto-save", autoSave);
            autoCopy = new CheckBox { Text = "Copy every snip to the clipboard", AutoSize = true, Checked = Store.Settings.SnipAutoCopy };
            Row(t, "Auto-copy", autoCopy);
            copyMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            copyMode.Items.AddRange(new object[] { "Image", "File path", "Both" });
            copyMode.SelectedIndex = Shot.CopyMode(Store.Settings.SnipCopyMode) == "path" ? 1 : Shot.CopyMode(Store.Settings.SnipCopyMode) == "both" ? 2 : 0;
            Row(t, "After a snip, copy", copyMode);
            fps = new NumericUpDown { Minimum = 5, Maximum = 60, Value = Math.Max(5, Math.Min(60, Store.Settings.RecordFps)) };
            Row(t, "Recording frames per second", fps);
            activity = new CheckBox { Text = "Log the files I open and close", AutoSize = true, Checked = Store.Settings.ActivityOn };
            Row(t, "File activity", activity);

            Section(t, "Your data");
            var dataBar = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            dataBar.Controls.Add(Ui.Btn("Back up all data...", delegate { Backup.Export(this); }));
            dataBar.Controls.Add(Ui.Btn("Restore a backup...", delegate { if (Backup.Import(this)) DialogResult = DialogResult.Cancel; }));
            dataBar.Controls.Add(Ui.Btn("Snapshots...", delegate { ShowSnapshots(); }));
            Row(t, "Notes, prompts, clips, cards, settings", dataBar);
            var whereBar = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            var where = new Label { AutoSize = true, MaximumSize = new Size(Ui.S(280), 0), ForeColor = Ui.Muted, Text = Store.Dir, Margin = new Padding(0, Ui.S(6), Ui.S(8), Ui.S(4)) };
            whereBar.Controls.Add(where); whereBar.SetFlowBreak(where, true);
            whereBar.Controls.Add(Ui.Btn("Open", delegate { try { System.Diagnostics.Process.Start("explorer.exe", "\"" + Store.Dir + "\""); } catch { } }));
            whereBar.Controls.Add(Ui.Btn("Move data folder...", delegate { MoveData(where); }));
            Row(t, "Data folder", whereBar);

            Section(t, "AI agents (MCP)");
            string exe = Application.ExecutablePath;
            var mcpBar = new FlowLayoutPanel { AutoSize = true, WrapContents = true };
            mcpBar.Controls.Add(Ui.Btn("Copy Claude Code command", delegate { App.I.CopyText("claude mcp add --scope user all-in-one -- \"" + exe + "\" --mcp"); App.I.Status("Copied. Run it in a terminal."); }));
            mcpBar.Controls.Add(Ui.Btn("Copy Codex command", delegate { App.I.CopyText("codex mcp add all-in-one -- \"" + exe + "\" --mcp"); App.I.Status("Copied. Run it in a terminal."); }));
            mcpBar.Controls.Add(Ui.Btn("Copy JSON config", delegate
            {
                App.I.CopyText("{\n  \"mcpServers\": {\n    \"all-in-one\": {\n      \"command\": \"" + exe.Replace("\\", "\\\\") + "\",\n      \"args\": [\"--mcp\"]\n    }\n  }\n}");
                App.I.Status("Copied. Paste it into the agent's MCP settings (Cline, Antigravity, Cursor...).");
            }));
            Row(t, "Let any AI agent read and organize your notes, tasks, prompts, clips and folders, and ask the coding agents", mcpBar);

            Section(t, "Shortcuts");
            var shortcutHelp = new Label { Text = "Press a key combination in a box. Backspace clears it.", AutoSize = true };
            t.Controls.Add(shortcutHelp);
            t.SetColumnSpan(shortcutHelp, 2);
            foreach (var a in Hotkeys.Actions)
            {
                var hb = new HotkeyBox();
                hb.Text = Hotkeys.Get(a[0]);
                boxes[a[0]] = hb;
                Row(t, a[1], hb);
            }

            var bar = LayoutKit.Actions(DockStyle.Bottom);
            var ok = Ui.Btn("Save", delegate { Save(); }, true);
            var cancel = Ui.Btn("Cancel", null); cancel.DialogResult = DialogResult.Cancel;
            var reset = Ui.Btn("Default shortcuts", delegate { foreach (var a in Hotkeys.Actions) boxes[a[0]].Text = a[2]; });
            bar.Controls.Add(ok); bar.Controls.Add(cancel); bar.Controls.Add(reset);
            var sections = t.Controls.OfType<Label>().Where(label => t.GetColumnSpan(label) == 2 && label.Font == Ui.Bold).ToArray();
            var sectionPicker = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Ui.S(220), AccessibleName = "Settings section" };
            sectionPicker.Items.AddRange(sections.Select(label => (object)label.Text).ToArray());
            sectionPicker.SelectedIndex = 0;
            sectionPicker.SelectionChangeCommitted += delegate
            {
                if (sectionPicker.SelectedIndex < 0) return;
                int y = sections[sectionPicker.SelectedIndex].Top - t.AutoScrollPosition.Y - t.Padding.Top;
                t.AutoScrollPosition = new Point(0, Math.Max(0, y));
            };
            var sectionBar = LayoutKit.Actions(DockStyle.Top,
                new Label { Text = "Jump to section", AutoSize = true, Margin = new Padding(0, Ui.S(6), Ui.S(10), 0) }, sectionPicker);
            Controls.Add(t);
            Controls.Add(sectionBar);
            Controls.Add(bar);
            CancelButton = cancel;
            int layoutWidth = -1;
            Action fitRows = delegate
            {
                int width = t.ClientSize.Width;
                if (width == layoutWidth) return;
                layoutWidth = width;
                int innerWidth = Math.Max(1, width - t.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
                int labelWidth = innerWidth * 42 / 100;
                t.SuspendLayout();
                try
                {
                    foreach (Control child in t.Controls)
                    {
                        if (child is Label)
                            child.MaximumSize = new Size(Math.Max(1, (t.GetColumnSpan(child) > 1 ? innerWidth : labelWidth) - child.Margin.Horizontal), 0);
                        else if (child is CheckBox || child is FlowLayoutPanel)
                            child.MaximumSize = new Size(Math.Max(1, innerWidth - labelWidth - child.Margin.Horizontal), 0);
                    }
                }
                finally { t.ResumeLayout(true); }
            };
            Ui.Theme(this);
            t.ClientSizeChanged += delegate { fitRows(); };
            fitRows();
            t.ResumeLayout(true);
        }

        Color AccentNow()
        {
            if (!string.IsNullOrEmpty(accentHex)) try { return ColorTranslator.FromHtml(accentHex); } catch { }
            return Ui.ThemeColor(colorTheme != null ? colorTheme.SelectedIndex : Store.Settings.Theme);
        }

        void ShowAccent()
        {
            if (accentSwatch != null) accentSwatch.Invalidate();
            accentBtn.Text = string.IsNullOrEmpty(accentHex) ? "Theme color" : accentHex.ToUpperInvariant();
        }

        void ShowSnapshots()
        {
            var items = Store.ListSnapshots();
            using (var dlg = Ui.Dialog("Automatic Snapshots (Daily & Shrink Guard)", 540, 380))
            {
                var info = new Label { Dock = DockStyle.Top, Height = Ui.S(36), Padding = new Padding(Ui.S(12), Ui.S(8), Ui.S(12), 0), ForeColor = Ui.Muted,
                    Text = "All in One keeps up to 10 daily snapshots and saves pre-shrink safety copies automatically." };
                var list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle, IntegralHeight = false };
                foreach (var p in items)
                {
                    bool isDir = System.IO.Directory.Exists(p);
                    list.Items.Add((isDir ? "[Daily]  " : "[Shrink] ") + System.IO.Path.GetFileName(p));
                }
                if (items.Count == 0) list.Items.Add("(No snapshots yet — created automatically on your first save each day.)");
                else list.SelectedIndex = 0;
                var host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(12), Ui.S(4), Ui.S(12), Ui.S(8)) };
                host.Controls.Add(list);

                var bar = LayoutKit.Actions(DockStyle.Bottom);
                var open = Ui.Btn("Open folder", delegate
                {
                    try { System.IO.Directory.CreateDirectory(Store.SnapshotsDir); System.Diagnostics.Process.Start("explorer.exe", "\"" + Store.SnapshotsDir + "\""); } catch { }
                });
                var restore = Ui.Btn("Restore selected daily...", delegate
                {
                    int idx = list.SelectedIndex;
                    if (idx < 0 || idx >= items.Count || !System.IO.Directory.Exists(items[idx]))
                    { MessageBox.Show(dlg, "Select a [Daily] snapshot folder to restore (or open folder to copy an individual [Shrink] JSON file).", App.Name); return; }
                    try
                    {
                        Backup.Validate(items[idx]);
                        if (MessageBox.Show(dlg, "Restore daily snapshot \"" + System.IO.Path.GetFileName(items[idx]) + "\" and restart?", App.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                        Backup.Stage(items[idx], Store.Dir);
                        dlg.DialogResult = DialogResult.OK;
                        DialogResult = DialogResult.Cancel;
                        App.I.RestartNow();
                    }
                    catch (Exception ex) { MessageBox.Show(dlg, "Restore failed: " + ex.Message, App.Name); }
                }, true);
                restore.Enabled = items.Any(p => System.IO.Directory.Exists(p));
                var close = Ui.Btn("Close", null); close.DialogResult = DialogResult.Cancel;
                bar.Controls.AddRange(new Control[] { restore, open, close });
                dlg.CancelButton = close;
                dlg.Controls.Add(host); dlg.Controls.Add(info); dlg.Controls.Add(bar);
                Ui.Theme(dlg);
                dlg.ShowDialog(this);
            }
        }

        void MoveData(Label where)
        {
            using (var d = new FolderBrowserDialog { Description = "Choose an empty folder. Your data will be copied there after restart.", ShowNewFolderButton = true })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string err = Store.MoveDataTo(d.SelectedPath);
                if (err != null) { MessageBox.Show(this, "Could not move the data folder: " + err, App.Name, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                where.Text = d.SelectedPath + "  (after restart)";
                if (MessageBox.Show(this, "Your latest data will be copied to:\n" + d.SelectedPath + "\n\nThe original folder is kept. Restart now?", App.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                    App.I.RestartNow();
            }
        }

        static void Section(TableLayoutPanel t, string text)
        {
            var l = new Label(); l.Text = text; l.Font = Ui.Bold; l.AutoSize = true; l.Margin = new Padding(0, Ui.S(14), 0, Ui.S(6));
            t.Controls.Add(l);
            t.SetColumnSpan(l, 2);
        }

        void ShowProjectSync()
        {
            using (var dialog = CreateProjectSyncSettings()) dialog.ShowDialog(this);
        }

        internal static Form CreateProjectSyncSettings()
        {
            var dialog = new Form { Text = "Workspace sync", StartPosition = FormStartPosition.CenterParent,
                ClientSize = Ui.S(520, 192), ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false,
                BackColor = Ui.Bg, ForeColor = Ui.Text, Font = Ui.Base,
                FormBorderStyle = FormBorderStyle.FixedDialog, AutoScaleMode = AutoScaleMode.None };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(Ui.S(16)) };
            var enable = new CheckBox { Text = "Sync workspace profiles", AutoSize = true, Checked = Store.Settings.SyncEnabled };
            var hint = new Label { Text = "Leave the folder blank to use your joined Team share.", AutoSize = true };
            var folder = new TextBox { Dock = DockStyle.Fill, AccessibleName = "Shared sync folder", Text = Store.Settings.SyncFolder };
            var status = new Label { Text = ProjectSync.StatusText, AutoSize = true };
            var buttons = MainForm.Bar();
            var sync = Ui.Btn("Sync now", delegate { ProjectSync.SyncNow(); });
            var save = Ui.Btn("Save", delegate
            {
                Store.Settings.SyncEnabled = enable.Checked;
                Store.Settings.SyncFolder = folder.Text.Trim();
                Store.MarkSettings();
                ProjectSync.Configure();
                dialog.DialogResult = DialogResult.OK;
            }, true);
            var close = Ui.Btn("Close", null);
            close.DialogResult = DialogResult.Cancel;
            buttons.Controls.AddRange(new Control[] { save, sync, close });
            Action refresh = () =>
            {
                status.Text = ProjectSync.StatusText;
                sync.Enabled = Store.Settings.SyncEnabled && ProjectSync.Status != "syncing" &&
                    enable.Checked && folder.Text.Trim() == (Store.Settings.SyncFolder ?? "");
            };
            Action changed = () =>
            {
                if (!dialog.IsHandleCreated || dialog.IsDisposed) return;
                try { dialog.BeginInvoke(new Action(() => { if (!dialog.IsDisposed) refresh(); })); }
                catch (InvalidOperationException) { }
            };
            folder.TextChanged += delegate { refresh(); };
            enable.CheckedChanged += delegate { refresh(); };
            body.Controls.Add(enable);
            body.Controls.Add(hint);
            body.Controls.Add(folder);
            body.Controls.Add(status);
            body.Controls.Add(buttons);
            dialog.Controls.Add(body);
            dialog.AcceptButton = save;
            dialog.CancelButton = close;
            refresh();
            Ui.Theme(dialog);
            Ui.DarkTitle(dialog);
            ProjectSync.StatusChanged += changed;
            dialog.Disposed += delegate { ProjectSync.StatusChanged -= changed; };
            return dialog;
        }

        static void Row(TableLayoutPanel t, string label, Control c)
        {
            var l = new Label(); l.Text = label; l.AutoSize = true; l.Margin = new Padding(0, Ui.S(6), Ui.S(8), Ui.S(4));
            c.AccessibleName = label;
            var number = c as NumericUpDown;
            if (number != null) number.BorderStyle = BorderStyle.FixedSingle;
            c.Margin = new Padding(0, Ui.S(2), 0, Ui.S(4));
            c.Dock = DockStyle.Fill;
            t.Controls.Add(l);
            t.Controls.Add(c);
        }

        void Save()
        {
            // Check shortcuts: valid and not duplicated.
            var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in Hotkeys.Actions)
            {
                string k = boxes[a[0]].Text.Trim();
                if (k.Length == 0) continue;
                uint mods; Keys key;
                if (!Hotkeys.Parse(k, out mods, out key))
                {
                    MessageBox.Show(this, "\"" + k + "\" for \"" + a[1] + "\" is not a valid shortcut. Use Ctrl, Alt, Shift or Win plus a key.", App.Name);
                    return;
                }
                string other;
                string identity = mods + ":" + (int)key;
                if (seen.TryGetValue(identity, out other))
                {
                    MessageBox.Show(this, k + " is used twice: \"" + other + "\" and \"" + a[1] + "\".", App.Name);
                    return;
                }
                seen[identity] = a[1];
            }
            var s = Store.Settings;
            string oldDesign = s.Design;
            int oldTheme = s.Theme;
            s.Dark = theme.SelectedIndex == 1;
            s.Design = design.SelectedIndex >= 0 && design.SelectedIndex < designKeys.Length ? designKeys[design.SelectedIndex] : "flow";
            s.Theme = colorTheme.SelectedIndex != oldTheme ? colorTheme.SelectedIndex : s.Design != oldDesign ? Ui.DefaultThemeFor(s.Design) : colorTheme.SelectedIndex;
            s.UiFont = uiFont.SelectedIndex > 0 ? (string)uiFont.SelectedItem : "";
            s.UiFontSize = (float)uiSize.Value;
            s.HeadingFont = headFont.SelectedIndex > 0 ? (string)headFont.SelectedItem : "";
            s.HeadingScale = (float)headScale.Value / 100f;
            s.MonoFont = monoFont.SelectedIndex > 0 ? (string)monoFont.SelectedItem : "";
            s.MonoFontSize = (float)monoSize.Value;
            s.AccentColor = accentHex ?? "";
            s.CornerRadius = cornerValues[Math.Max(0, corner.SelectedIndex)];
            s.Shadows = shadows.Checked;
            s.AppTitle = appTitle.Text.Trim();
            s.UserName = userName.Text.Trim();
            s.DockVisible = dockVisible.Checked;
            if (keepAwake.Checked != Awake.On) Awake.Set(keepAwake.Checked);
            s.HideSecurityPopups = hidePopups.Checked; PopupHider.Apply();
            s.OverlayDock = ovDock.Checked; s.OverlayMenuBar = ovBar.Checked; s.OverlayHideTaskbar = ovTaskbar.Checked; s.OverlayMagnify = ovMagnify.Checked; s.OverlayAutoHide = ovAutoHide.Checked;
            s.OverlayDockSize = (int)ovSize.Value; s.Animations = ovAnim.Checked;
            s.OverlayHotCorner = ovCorner.SelectedIndex > 0;
            if (ovCorner.SelectedIndex > 0) s.OverlayCorner = ovCorners[ovCorner.SelectedIndex];
            if (ovOn.Checked != Overlay.On) Overlay.Set(ovOn.Checked); else Overlay.ApplySettings();
            s.NoteFontName = fontName.SelectedItem as string ?? "Segoe UI";
            s.NoteFontSize = (float)fontSize.Value;
            s.MaxClips = (int)maxClips.Value;
            s.Snippets = snippets.Checked;
            s.Hotkeys = Hotkeys.Actions.ToDictionary(a => a[0], a => boxes[a[0]].Text.Trim());
            if (startup.Checked != App.IsStartup()) App.SetStartup(startup.Checked);
            string nextSnip = snipFolder.Text.Trim();
            if (!string.IsNullOrEmpty(Store.Settings.SnipFolder) || !string.Equals(nextSnip, initialSnipDisplay, StringComparison.OrdinalIgnoreCase))
                s.SnipFolder = nextSnip;
            s.SnipAutoSave = autoSave.Checked;
            s.SnipAutoCopy = autoCopy.Checked;
            s.SnipCopyMode = copyMode.SelectedIndex == 1 ? "path" : copyMode.SelectedIndex == 2 ? "both" : "image";
            s.RecordFps = (int)fps.Value;
            if (s.ActivityOn != activity.Checked)
            {
                s.ActivityOn = activity.Checked;
                if (s.ActivityOn) ActivityMonitor.Start(); else ActivityMonitor.Stop();
            }
            DialogResult = DialogResult.OK;
        }
    }

    // Text box that records a key combination like "Ctrl+Alt+V".
    class HotkeyBox : FluentTextBox
    {
        public HotkeyBox()
        {
            ReadOnly = true;
            Cursor = Cursors.Hand;
            ShortcutsEnabled = false;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            if (key == Keys.Escape) return base.ProcessCmdKey(ref msg, keyData);
            if (key == Keys.Back || key == Keys.Delete) { Text = ""; return true; }
            if (key == Keys.ControlKey || key == Keys.ShiftKey || key == Keys.Menu || key == Keys.LWin || key == Keys.RWin) return true;
            bool ctrl = (keyData & Keys.Control) != 0, alt = (keyData & Keys.Alt) != 0, shift = (keyData & Keys.Shift) != 0;
            bool win = Native.Down(0x5B) || Native.Down(0x5C);
            if (!ctrl && !alt && !win && !(key >= Keys.F1 && key <= Keys.F24)) return true; // need a modifier
            Text = Hotkeys.Format(ctrl, alt, shift, win, key);
            return true;
        }
    }
}
