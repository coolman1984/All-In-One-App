using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StickyPro
{
    sealed class ProjectPage : Panel
    {
        static readonly string[] Kinds = { "code", "factory", "strategy", "general" };
        static readonly string[] KindLabels = { "Code", "Factory Reports", "Strategy", "Focus" };
        static readonly HashSet<string> SkippedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".git", "node_modules", "bin", "obj", "build-test", "dist" };
        readonly MainForm main;
        readonly string customSlug;
        readonly FlowLayoutPanel actionsBar;
        readonly Button undoLayout;
        readonly Dictionary<string, Control> localSlots = new Dictionary<string, Control>();
        readonly Dictionary<Control, Control> slotHomes = new Dictionary<Control, Control>();
        readonly List<AssistantPanel> slotAssistants = new List<AssistantPanel>();
        WorkspaceGrid workspaceGrid;
        WorkspaceLayoutSpec renderedLayout;
        string renderedProject;
        readonly ComboBox projects, kind;
        readonly Label heading, folder, empty, terminalStatus, fileStatus;
        readonly Panel scopeLine;
        readonly Button syncPill;
        readonly TabControl slots;
        readonly ListBox chats, tasks, notes, files;
        readonly Panel chatHost;
        readonly TabPage workbenchSlot, diffSlot;
        readonly TextBox command;
        readonly Button edit, newChat;
        ProjectProfile current;
        ChatPane chatPane;
        string fileScope;
        int fileGeneration;
        bool setting, started;

        public ProjectPage(MainForm main, string customSlug = null)
        {
            this.main = main;
            this.customSlug = customSlug;
            Dock = DockStyle.Fill;
            BackColor = Ui.Bg;
            Padding = new Padding(Ui.S(12));

            heading = LabelFor("Project Hub", Ui.Bold);
            heading.Dock = DockStyle.Top;
            heading.Height = Ui.S(27);
            var bar = MainForm.Bar();
            bar.Padding = new Padding(0, 0, 0, Ui.S(3));
            projects = Picker("Active project", 187);
            projects.SelectedIndexChanged += delegate
            {
                if (setting) return;
                var selected = projects.SelectedItem as ProjectProfile;
                if (selected != null && !main.SwitchProject(selected.Id)) RefreshHeader();
            };
            kind = Picker("Project preset", 140);
            kind.Items.AddRange(KindLabels);
            kind.SelectionChangeCommitted += delegate
            {
                if (current == null || setting || kind.SelectedIndex < 0) return;
                string next = Kinds[kind.SelectedIndex];
                SaveProject(ProjectStore.UpdateAsync(current.Id, p => p.Kind = next), false);
            };
            edit = Ui.Btn("Edit project", delegate { EditProject(current); });
            bar.Controls.Add(projects);
            bar.Controls.Add(Ui.Btn("+ New project", delegate { EditProject(null); }, true));
            bar.Controls.Add(kind);
            bar.Controls.Add(edit);
            bar.Controls.Add(Ui.Btn("Customize…", delegate { CustomStudio.Open(main, main); }));
            undoLayout = Ui.Btn("Undo layout", delegate { main.ApplyReshape(() => UiReshape.Travel(false)); });
            bar.Controls.Add(undoLayout);
            actionsBar = MainForm.Bar();
            actionsBar.AccessibleName = "Project actions";

            folder = LabelFor("", Ui.Small);
            folder.Dock = DockStyle.Fill;
            syncPill = Ui.Btn(ProjectSync.StatusText, delegate { ProjectSync.SyncNow(); });
            syncPill.Dock = DockStyle.Right;
            syncPill.Width = Ui.S(193);
            scopeLine = new Panel { Dock = DockStyle.Top, Height = Ui.S(29) };
            scopeLine.Controls.Add(folder);
            scopeLine.Controls.Add(syncPill);
            empty = LabelFor("Select a project or create one to bring its work together.", Ui.Base);
            empty.Dock = DockStyle.Fill;
            empty.TextAlign = ContentAlignment.MiddleCenter;

            slots = new WorkspaceTabs { Dock = DockStyle.Fill, Font = Ui.Base, AccessibleName = "Project panels" };
            var agents = NewSlot("Agents");
            chats = Items("Project chats", true);
            chats.SelectedIndexChanged += delegate { if (!setting) SelectChat(chats.SelectedItem as Row); };
            chatHost = new Panel { Dock = DockStyle.Fill };
            newChat = Ui.Btn("New chat", delegate { StartChat(); });
            var chatBar = MainForm.Bar();
            chatBar.Controls.Add(newChat);
            agents.Controls.Add(chatHost);
            agents.Controls.Add(chats);
            agents.Controls.Add(chatBar);
            var work = NewSlot("Tasks & Notes");
            var paired = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            paired.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            paired.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            tasks = Items("Project tasks", false);
            notes = Items("Project notes", false);
            var taskList = TitledList("Tasks", tasks);
            var noteList = TitledList("Notes", notes);
            paired.Controls.Add(taskList, 0, 0);
            paired.Controls.Add(noteList, 1, 0);
            work.Controls.Add(paired);
            var documents = NewSlot("Documents & Files");
            files = Items("Project documents and files", false);
            fileStatus = LabelFor("", Ui.Small);
            fileStatus.Dock = DockStyle.Top;
            fileStatus.Height = Ui.S(26);
            documents.Controls.Add(files);
            documents.Controls.Add(fileStatus);
            var terminal = NewSlot("Terminal");
            terminalStatus = LabelFor("", Ui.Base);
            terminalStatus.Dock = DockStyle.Top;
            terminalStatus.Height = Ui.S(32);
            command = Ui.Search("Command (optional)");
            command.AccessibleName = "Project terminal command";
            command.Dock = DockStyle.Top;
            command.TextChanged += delegate { if (!setting && current != null) ProjectStore.SetTerminalDraft(current.Id, command.Text); };
            command.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                RunTerminal();
            };
            var runBar = MainForm.Bar();
            runBar.Controls.Add(Ui.Btn("Open terminal", delegate { RunTerminal(); }, true));
            terminal.Controls.Add(terminalStatus);
            terminal.Controls.Add(runBar);
            terminal.Controls.Add(command);
            workbenchSlot = NewSlot("Workbench");
            diffSlot = NewSlot("Diff");
            bar.Controls.Add(Ui.Btn("Open workbench", delegate { main.ShowPage("workbench"); }));
            RememberSlot("agents", WrapSlot(agents));
            RememberSlot("tasks", taskList);
            RememberSlot("notes", noteList);
            RememberSlot("documents", WrapSlot(documents));
            RememberSlot("terminal", WrapSlot(terminal));
            slots.SelectedIndexChanged += delegate { if (!setting) ActivateSlot(); };

            Controls.Add(empty);
            Controls.Add(slots);
            Controls.Add(actionsBar);
            Controls.Add(scopeLine);
            Controls.Add(bar);
            Controls.Add(heading);
            ProjectStore.ProjectChanged += ProjectChanged;
            ProjectSync.LiveChanged += WorkspaceChanged;
            ProjectSync.StatusChanged += SyncStatusChanged;
            Store.ActivityChanged += InvalidateFiles;
            HandleCreated += delegate { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RefreshWorkspace(); })); };
            RefreshHeader();
        }

        static Control WrapSlot(Control home)
        {
            var view = new Panel { Dock = DockStyle.Fill };
            foreach (var child in home.Controls.Cast<Control>().ToArray()) view.Controls.Add(child);
            home.Controls.Add(view);
            return view;
        }

        void RememberSlot(string kind, Control control)
        {
            localSlots.Add(kind, control);
            slotHomes.Add(control, control.Parent);
        }

        sealed class Row
        {
            public string Title, Key;
            public object Value;
            public Action Open;
            public override string ToString() { return Title; }
        }

        static Label LabelFor(string text, Font font)
        {
            return new Label { Text = text, Font = font, AutoEllipsis = true, ForeColor = Ui.Text, UseMnemonic = false };
        }

        static ComboBox Picker(string name, int width)
        {
            return new ComboBox { Width = Ui.S(width), DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = name,
                Margin = new Padding(0, Ui.S(7), Ui.S(8), Ui.S(4)), Font = Ui.Base };
        }

        TabPage NewSlot(string name)
        {
            var slot = new TabPage(name) { BackColor = Ui.Bg, ForeColor = Ui.Text, Padding = new Padding(Ui.S(8)) };
            slots.TabPages.Add(slot);
            return slot;
        }

        static Panel TitledList(string title, ListBox list)
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var label = LabelFor(title, Ui.Bold);
            label.Height = Ui.S(27);
            label.Dock = DockStyle.Top;
            panel.Controls.Add(list);
            panel.Controls.Add(label);
            return panel;
        }

        static ListBox Items(string name, bool chatList)
        {
            var list = new ListBox { Dock = chatList ? DockStyle.Top : DockStyle.Fill, AccessibleName = name,
                IntegralHeight = false, Height = Ui.S(68), BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.None };
            Action open = delegate { var row = list.SelectedItem as Row; if (row != null && row.Open != null) row.Open(); };
            list.DoubleClick += delegate { open(); };
            list.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; open(); } };
            return list;
        }

        static void SetRows(ListBox box, IEnumerable<Row> rows, string selection = null)
        {
            var previous = box.SelectedItem as Row;
            if (selection == null && previous != null) selection = previous.Key;
            box.BeginUpdate();
            try
            {
                box.Items.Clear();
                foreach (var row in rows)
                {
                    int index = box.Items.Add(row);
                    if (row.Key == selection) box.SelectedIndex = index;
                }
            }
            finally { box.EndUpdate(); }
        }

        void ProjectChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => { if (!IsDisposed && Visible) RefreshHeader(); })); }
            catch (InvalidOperationException) { }
        }

        void WorkspaceChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || !Visible) return;
                    RefreshChats();
                    RefreshWork();
                    InvalidateFiles();
                }));
            }
            catch (InvalidOperationException) { }
        }

        void SyncStatusChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(new Action(() => { if (!IsDisposed) UpdateSyncPill(renderedLayout); })); }
            catch (InvalidOperationException) { }
        }

        void UpdateSyncPill(WorkspaceLayoutSpec layout)
        {
            bool show = Store.Settings.SyncEnabled && (layout == null || layout.ShowSyncPill);
            syncPill.Text = ProjectSync.StatusText;
            syncPill.AccessibleName = "Sync now. " + syncPill.Text;
            syncPill.Enabled = ProjectSync.Status != "syncing";
            syncPill.Visible = show;
            scopeLine.Visible = show || folder.Text.Length > 0;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!Visible || projects == null) return;
            if (!started)
            {
                started = true;
                AgentStore.LoadAll(() => ProjectStore.Observe(ProjectStore.DiscoverAsync()));
            }
            RefreshHeader();
        }

        void RefreshHeader()
        {
            var next = ProjectStore.Active;
            bool change = next == null ? current != null : current == null || next.Id != current.Id;
            bool scopeChange = change || (next != null && current != null &&
                (!string.Equals(next.Folder, current.Folder, StringComparison.OrdinalIgnoreCase) ||
                    !next.ExtraFolders.SequenceEqual(current.ExtraFolders, StringComparer.OrdinalIgnoreCase)));
            current = next;
            setting = true;
            try
            {
                projects.BeginUpdate();
                try
                {
                    projects.Items.Clear();
                    foreach (var item in ProjectStore.All())
                    {
                        int index = projects.Items.Add(item);
                        if (current != null && item.Id == current.Id) projects.SelectedIndex = index;
                    }
                }
                finally { projects.EndUpdate(); }
                kind.SelectedIndex = current == null ? -1 : Array.IndexOf(Kinds, current.Kind);
                edit.Enabled = kind.Enabled = slots.Visible = current != null;
                empty.Visible = current == null;
                folder.Text = current == null ? "" : current.Folder;
                if (change) command.Text = current == null ? "" : ProjectStore.TerminalDraft(current);
            }
            finally { setting = false; }
            if (scopeChange) { fileScope = null; Interlocked.Increment(ref fileGeneration); }
            if (change && chatPane != null) chatPane.Visible = false;
            RefreshWorkspace();
            ActivateSlot();
        }

        public void RefreshWorkspace()
        {
            if (IsDisposed) return;
            int spacing = Ui.WorkspaceDensity == "compact" ? 7 : Ui.WorkspaceDensity == "comfortable" ? 16 : 12;
            Padding = new Padding(Ui.S(spacing));
            BackColor = Ui.Bg;
            foreach (TabPage page in slots.TabPages) page.BackColor = Ui.Bg;
            var definition = customSlug == null ? null : UiReshape.Page(customSlug);
            var layout = definition == null ? UiReshape.LayoutFor(current) : UiReshape.Layout(definition.LayoutId);
            UpdateSyncPill(layout);
            heading.Text = definition == null ? "Project Hub" : definition.Title;
            undoLayout.Visible = UiReshape.CanUndo;
            var actions = layout != null && !layout.ShowActionBar ? new List<CustomActionDef>() : UiReshape.Actions(current == null ? "" : current.Id);
            if (actionsBar.Tag as string != Store.Js().Serialize(actions))
            {
                foreach (var old in actionsBar.Controls.Cast<Control>().ToArray()) old.Dispose();
                foreach (var action in actions)
                    actionsBar.Controls.Add(Ui.Btn(action.Label, delegate { RunCustomAction(action); }));
                actionsBar.Tag = Store.Js().Serialize(actions);
            }
            actionsBar.Visible = actions.Count > 0;
            if (!Visible || !IsHandleCreated) return;
            string project = current == null ? "" : current.Id;
            bool changed = project != renderedProject || (renderedLayout == null) != (layout == null) ||
                (layout != null && renderedLayout != null && (layout.Id != renderedLayout.Id || layout.Updated != renderedLayout.Updated ||
                    Store.Js().Serialize(UiReshape.Canonical(layout)) != Store.Js().Serialize(UiReshape.Canonical(renderedLayout))));
            if (!changed) { slots.Visible = workspaceGrid == null && current != null; empty.Visible = workspaceGrid == null && current == null; return; }
            ReleaseGrid();
            renderedLayout = layout;
            renderedProject = project;
            slots.Visible = layout == null && current != null;
            empty.Visible = layout == null && current == null;
            if (layout != null)
            {
                var used = new HashSet<string>();
                workspaceGrid = new WorkspaceGrid(layout, slot => SlotControl(slot, used));
                Controls.Add(workspaceGrid);
                workspaceGrid.SendToBack();
                Ui.Theme(workspaceGrid);
                ActivateSlot();
            }
        }

        void ReleaseGrid()
        {
            if (workspaceGrid == null) return;
            foreach (var entry in slotHomes)
            {
                if (!workspaceGrid.Contains(entry.Key)) continue;
                if (entry.Value.IsDisposed) continue;
                if (entry.Value is TableLayoutPanel)
                    ((TableLayoutPanel)entry.Value).Controls.Add(entry.Key, entry.Key == localSlots["tasks"] ? 0 : 1, 0);
                else entry.Value.Controls.Add(entry.Key);
            }
            workspaceGrid.Dispose();
            workspaceGrid = null;
            slotAssistants.Clear();
        }

        Control SlotControl(SlotSpec slot, HashSet<string> used)
        {
            Control view;
            if (localSlots.TryGetValue(slot.Kind, out view) && used.Add(slot.Kind)) return view;
            if ((slot.Kind == "workbench" || slot.Kind == "diff") && used.Add(slot.Kind))
            {
                var editor = main.ProjectWorkbench();
                view = slot.Kind == "workbench" ? (Control)editor : editor.DiffPanel;
                slotHomes[view] = main.WorkbenchHome();
                string target = slot.Target;
                WhenVisible(view, delegate
                {
                    if (slot.Kind == "diff") editor.DiffPanel.RefreshDiff(string.IsNullOrWhiteSpace(target) ? null : target);
                    else if (!string.IsNullOrWhiteSpace(target)) OpenEmbeddedFile(editor, target);
                });
                return view;
            }
            switch (slot.Kind)
            {
                case "assistant":
                    var assistantView = new AssistantPanel(main);
                    slotAssistants.Add(assistantView);
                    return assistantView;
                case "canvas": return CanvasView(UiReshape.ValidSlug(slot.Target) ? slot.Target : DashboardGen.LiveCanvasSlug);
                case "explorer":
                    var explorer = new ExplorerPage();
                    string folderPath = string.IsNullOrWhiteSpace(slot.Target) && current != null ? current.Folder : slot.Target;
                    WhenVisible(explorer, delegate { if (!string.IsNullOrWhiteSpace(folderPath)) explorer.OpenPath(folderPath); });
                    return explorer;
                case "browser":
                    var browser = new BrowserPage();
                    WhenVisible(browser, delegate { if (!string.IsNullOrWhiteSpace(slot.Target)) browser.Open(slot.Target); });
                    return browser;
                case "kpi":
                    var label = LabelFor("", Ui.Bold);
                    Action refresh = delegate { if (!label.IsDisposed) label.Text = Store.Tasks.Count(t => !t.Done && ProjectStore.IncludesTask(current, t)) + " open project tasks"; };
                    Store.TasksChanged += refresh;
                    label.Disposed += delegate { Store.TasksChanged -= refresh; };
                    refresh();
                    return label;
                default: return Ui.Btn("Open " + slot.Kind, delegate { main.ShowPage(slot.Kind == "terminal" ? "terminals" : slot.Kind); });
            }
        }

        public static Control CanvasView(string slug)
        {
            var view = new BrowserPage();
            string path = Path.Combine(DashboardGen.Dir, slug + ".html");
            WhenVisible(view, delegate { view.OpenOrReloadFile(path); });
            return view;
        }

        static void WhenVisible(Control control, Action open)
        {
            EventHandler start = null;
            start = delegate
            {
                if (!control.Visible || !control.IsHandleCreated) return;
                control.VisibleChanged -= start;
                control.HandleCreated -= start;
                control.BeginInvoke(new Action(() => { if (!control.IsDisposed && control.Visible) open(); }));
            };
            control.VisibleChanged += start;
            control.HandleCreated += start;
            start(control, EventArgs.Empty);
        }

        async void OpenEmbeddedFile(CodeWorkbench editor, string path)
        {
            try { await editor.OpenAsync(path, 0); }
            catch (Exception ex) { if (!IsDisposed) main.Status(ex.Message); }
        }

        async void RunCustomAction(CustomActionDef action)
        {
            if (action.Kind == "layout" && !main.CanApplyReshape()) return;
            var project = current;
            try { await Task.Run(() => UiReshape.RunAction(action, project)); }
            catch (Exception ex) { if (!IsDisposed) main.Status(ex.Message); }
        }

        public void RunWorkspaceAction(CustomActionDef action) { RunCustomAction(action); }

        void ActivateSlot()
        {
            if (!Visible || current == null) return;
            if (workspaceGrid != null)
            {
                RefreshChats();
                RefreshWork();
                if (InGrid("documents")) LoadFiles();
                if (InGrid("terminal")) terminalStatus.Text = current.Folder;
                return;
            }
            switch (slots.SelectedIndex)
            {
                case 0: RefreshChats(); break;
                case 1: RefreshWork(); break;
                case 2: LoadFiles(); break;
                case 3: terminalStatus.Text = current.Folder.Length == 0 ? "Set a project folder to open its terminal." : current.Folder; break;
                case 4: HostEditor(workbenchSlot, main.ProjectWorkbench()); break;
                case 5:
                    var diff = main.ProjectWorkbench().DiffPanel;
                    HostEditor(diffSlot, diff);
                    diff.RefreshDiff(null);
                    break;
            }
        }

        bool InGrid(string kind) { return workspaceGrid != null && renderedLayout.Slots.Any(slot => slot.Kind == kind); }

        static void HostEditor(Control host, Control editor)
        {
            if (editor.Parent == host) return;
            host.Controls.Add(editor);
            Ui.Theme(editor);
        }

        public bool SelectWorkbench()
        {
            if (workspaceGrid != null) return InGrid("workbench");
            slots.SelectedTab = workbenchSlot;
            return true;
        }

        public bool SendPrompt(string prompt)
        {
            if (current == null || current.Folder.Length == 0) return false;
            if (workspaceGrid != null && !InGrid("agents")) return false;
            slots.SelectedIndex = 0;
            if (chatPane == null || !chatPane.Visible) StartChat();
            if (chatPane == null || !chatPane.Visible) return false;
            if (chatPane.Busy || !string.IsNullOrWhiteSpace(chatPane.Chat.PendingInput)) chatPane.InsertText(prompt);
            else chatPane.SendText(prompt);
            chatPane.FocusInput();
            return true;
        }

        public void SendFile(string path, string diff)
        {
            if (current == null) { main.Status("Select a project before sending a file or diff."); return; }
            slots.SelectedIndex = 0;
            if (chatPane == null || !chatPane.Visible) StartChat();
            if (chatPane == null || !chatPane.Visible) return;
            string reference = string.IsNullOrEmpty(path) ? "[Project diff]" : "[Project file: " + path + "]";
            if (!string.IsNullOrEmpty(diff)) reference += "\n```diff\n" + diff + "\n```";
            chatPane.InsertText(reference);
            chatPane.FocusInput();
        }

        void RefreshWork()
        {
            if (IsDisposed || !Visible || (slots.SelectedIndex != 1 && !InGrid("tasks") && !InGrid("notes")) || current == null) return;
            SetRows(tasks, Store.Tasks.Where(t => ProjectStore.IncludesTask(current, t)).OrderBy(t => t.Done).ThenByDescending(t => t.Modified)
                .Select(t => new Row { Title = (t.Done ? "✓  " : "") + t.Title, Key = t.Id, Open = () => main.SelectTask(t) }));
            SetRows(notes, Store.Notes.Where(n => !n.Archived && ProjectStore.IncludesNote(current, n)).OrderByDescending(n => n.Modified)
                .Select(n => new Row { Title = Ui.OneLine(n.Text ?? "", 150), Key = n.Id, Open = () => { if (App.I != null) App.I.OpenNote(n); } }));
        }

        void RefreshChats()
        {
            if (IsDisposed || !Visible || (slots.SelectedIndex != 0 && !InGrid("agents")) || current == null || setting) return;
            var scoped = AgentStore.Chats.Where(c => ProjectStore.IncludesChat(current, c)).OrderByDescending(c => c.Updated).ToList();
            var selected = scoped.FirstOrDefault(c => chatPane != null && chatPane.Visible && chatPane.Chat == c)
                ?? scoped.FirstOrDefault(c => c.Id == current.LastChatId) ?? scoped.FirstOrDefault();
            setting = true;
            try
            {
                SetRows(chats, scoped.Select(c => new Row { Title = string.IsNullOrWhiteSpace(c.Title) ? "Chat in " + c.Folder : c.Title, Key = c.Id, Value = c }),
                    selected == null ? "" : selected.Id);
            }
            finally { setting = false; }
            newChat.Enabled = current.Folder.Length > 0;
            ShowChat(selected);
        }

        void SelectChat(Row row)
        {
            if (row == null || current == null) return;
            if (chatPane != null && chatPane.Busy) { main.Status("Wait for the current chat to finish before opening another."); RefreshChats(); return; }
            var chat = (AgentChat)row.Value;
            ShowChat(chat);
            ProjectStore.Observe(ProjectStore.UpdateAsync(current.Id, p => p.LastChatId = chat.Id));
        }

        void ShowChat(AgentChat chat)
        {
            if (chat == null) { if (chatPane != null) chatPane.Visible = false; return; }
            if (chatPane == null)
            {
                chatPane = new ChatPane(chat) { Dock = DockStyle.Fill, NewChatRequested = StartChat };
                chatHost.Controls.Add(chatPane);
                Ui.Theme(chatPane);
            }
            else if (chatPane.Chat != chat)
            {
                if (chatPane.Busy) return;
                chatPane.SetChat(chat);
            }
            chatPane.Visible = true;
        }

        public bool CanSwitch()
        {
            if ((chatPane == null || !chatPane.Busy) && !slotAssistants.Any(p => p.IsWorking)) return true;
            main.Status("Wait for the project chat to finish or stop it before switching.");
            return false;
        }

        void StartChat()
        {
            if (current == null || current.Folder.Length == 0 || !CanSwitch()) return;
            var chat = new AgentChat { Id = Store.NewId(), Folder = current.Folder, Created = DateTime.Now.Ticks, Updated = DateTime.Now.Ticks };
            var provider = AgentStore.Defs.FirstOrDefault();
            if (provider != null) chat.Agents.Add(provider.Id);
            AgentStore.Chats.Add(chat);
            ShowChat(chat);
            ProjectStore.Observe(ProjectStore.UpdateAsync(current.Id, p => p.LastChatId = chat.Id));
            RefreshChats();
            chatPane.FocusInput();
        }

        void InvalidateFiles()
        {
            fileScope = null;
            if (Visible && current != null && (slots.SelectedIndex == 2 || InGrid("documents"))) LoadFiles();
        }

        async void LoadFiles()
        {
            var profile = current;
            string scope = profile.Id + "|" + profile.Updated;
            if (fileScope == scope) return;
            fileScope = scope;
            int generation = Interlocked.Increment(ref fileGeneration);
            var activity = Store.Activity.Select(a => a.Path).ToArray();
            files.Items.Clear();
            fileStatus.Text = "Loading project files…";
            try
            {
                var paths = await Task.Run(() => ScanFiles(profile, activity.Concat(VaultPaths(profile)), () => generation != Volatile.Read(ref fileGeneration)));
                if (IsDisposed || generation != fileGeneration) return;
                SetRows(files, paths.Select(path => new Row { Key = path, Title = path, Open = () => OpenFile(path) }));
                fileStatus.Text = paths.Count == 0 ? "No files in this project yet." : paths.Count + " project files";
            }
            catch (Exception ex)
            {
                if (!IsDisposed && generation == fileGeneration) { fileScope = null; fileStatus.Text = ex.Message; }
            }
        }

        static IEnumerable<string> VaultPaths(ProjectProfile profile)
        {
            foreach (var root in new[] { profile.Folder }.Concat(profile.ExtraFolders).Where(path => !string.IsNullOrEmpty(path)))
                foreach (var doc in SqliteVault.ListDocs(root, 100)) yield return (string)doc["path"];
        }

        internal static List<string> ScanFiles(ProjectProfile profile, IEnumerable<string> knownPaths, Func<bool> cancelled)
        {
            var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<string>();
            Action<string> add = path => { if (result.Count < 250 && found.Add(path)) result.Add(path); };
            foreach (string pinned in profile.PinnedFiles) add(pinned);
            foreach (string known in knownPaths)
            {
                if (cancelled()) return result;
                if (ProjectStore.InProject(profile, known, true)) add(known);
            }
            var pending = new Queue<string>();
            foreach (string root in new[] { profile.Folder }.Concat(profile.ExtraFolders))
                if (!string.IsNullOrEmpty(root) && !DriveCache.IsSlowPath(root)) pending.Enqueue(root);
            int visited = 0;
            while (pending.Count > 0 && result.Count < 250 && visited++ < 300 && !cancelled())
            {
                string dir = pending.Dequeue();
                try
                {
                    foreach (string file in Directory.EnumerateFiles(dir).Take(250)) { if (cancelled()) return result; add(file); }
                    foreach (string child in Directory.EnumerateDirectories(dir).Take(300))
                    {
                        if (cancelled()) return result;
                        if (!SkippedFolders.Contains(Path.GetFileName(child)) && (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0)
                            pending.Enqueue(child);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return result;
        }

        void OpenFile(string path)
        {
            string ext = Path.GetExtension(path);
            if (string.Equals(ext, ".md", StringComparison.OrdinalIgnoreCase)) main.OpenMarkdownFile(path);
            else if (CodeWorkbench.IsCodeFile(path)) OpenCodeFile(path);
            else main.OpenDocument(path);
        }

        async void OpenCodeFile(string path)
        {
            try { await main.OpenWorkbenchFile(path, 0); }
            catch (Exception ex) { if (!IsDisposed) main.Status(ex.Message); }
        }

        async void RunTerminal()
        {
            var profile = current;
            if (profile == null || string.IsNullOrEmpty(profile.Folder)) return;
            string run = command.Text;
            try
            {
                await Task.Run(() =>
                {
                    if (!Directory.Exists(profile.Folder)) throw new IOException("The project folder is unavailable.");
                    var info = new ProcessStartInfo("powershell.exe", Term.ShellArgs("powershell", run)) { WorkingDirectory = profile.Folder, UseShellExecute = true };
                    using (var process = Process.Start(info)) { }
                });
            }
            catch (Exception ex) { if (!IsDisposed) main.Status(ex.Message); }
        }

        void EditProject(ProjectProfile profile)
        {
            var draft = profile ?? new ProjectProfile();
            using (var dialog = new Form { Text = profile == null ? "New project" : "Edit project", StartPosition = FormStartPosition.CenterParent,
                ClientSize = Ui.S(478, 310), FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false })
            {
                var fields = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(12)), ColumnCount = 2, RowCount = 7 };
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(106)));
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var name = Field(fields, "Name", draft.Name, 0);
                var root = Field(fields, "Folder", draft.Folder, 1);
                var extra = Field(fields, "Extra folders", string.Join(";", draft.ExtraFolders), 2);
                var tags = Field(fields, "Tags", string.Join(", ", draft.Tags), 3);
                var list = Field(fields, "Task list", draft.TaskList, 4);
                var select = Picker("Project type", 200);
                select.Items.AddRange(KindLabels);
                select.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, draft.Kind));
                fields.Controls.Add(LabelFor("Preset", Ui.Base), 0, 5);
                fields.Controls.Add(select, 1, 5);
                var confirm = Ui.Btn("Save project", delegate { if (!string.IsNullOrWhiteSpace(name.Text)) dialog.DialogResult = DialogResult.OK; }, true);
                fields.Controls.Add(confirm, 1, 6);
                dialog.AcceptButton = confirm;
                dialog.Controls.Add(fields);
                Ui.Theme(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                draft.Name = name.Text;
                draft.Folder = root.Text.Trim();
                draft.ExtraFolders = extra.Text.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                draft.Tags = Store.SplitTags(tags.Text).ToList();
                draft.TaskList = list.Text;
                draft.Kind = Kinds[select.SelectedIndex];
                SaveProject(ProjectStore.SaveAsync(draft), profile == null);
            }
        }

        static TextBox Field(TableLayoutPanel grid, string label, string text, int row)
        {
            var field = Ui.Search(label);
            field.AccessibleName = label;
            field.Dock = DockStyle.Fill;
            field.Text = text;
            grid.Controls.Add(LabelFor(label, Ui.Base), 0, row);
            grid.Controls.Add(field, 1, row);
            return field;
        }

        async void SaveProject(Task<ProjectProfile> pending, bool activate)
        {
            try
            {
                var profile = await pending;
                if (!IsDisposed && activate) main.SwitchProject(profile.Id);
            }
            catch (Exception ex) { if (!IsDisposed) { main.Status(ex.Message); RefreshHeader(); } }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Interlocked.Increment(ref fileGeneration);
                ProjectStore.ProjectChanged -= ProjectChanged;
                ProjectSync.LiveChanged -= WorkspaceChanged;
                ProjectSync.StatusChanged -= SyncStatusChanged;
                Store.ActivityChanged -= InvalidateFiles;
                ReleaseGrid();
            }
            base.Dispose(disposing);
        }
    }
}
