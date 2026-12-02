using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StickyPro
{
    public class SlotSpec
    {
        public string Kind = "", Target = "", Title = "";
        public int Weight = 100;
    }

    public class WorkspaceLayoutSpec
    {
        public string Id = "", Name = "", ProjectId = "*", GridMode = "3col";
        public List<SlotSpec> Slots = new List<SlotSpec>();
        public bool ShowActionBar = true, ShowSyncPill = true;
        public long Updated;
    }

    public class CustomActionDef
    {
        public string Id = "", Label = "", Scope = "global", Kind = "prompt", Target = "", ArgsJson = "", Hotkey = "";
        public int Order;
    }

    public class CustomPageDef
    {
        public string Slug = "", Title = "", Group = "Tools", Kind = "layout", LayoutId = "", CanvasSlug = "", ProjectId = "";
        public long Created, Updated;
    }

    public class LayoutHistoryEntry
    {
        public string Id = "", Summary = "";
        public long Time;
        public string StateJson = "";
    }

    static class UiReshape
    {
        const string LayoutFile = @"layouts\layouts.json", ActionFile = @"layouts\actions.json", PageFile = @"layouts\pages.json", HistoryFile = @"layouts\history.json";
        const int MaxHistory = 20;
        static readonly object io = new object();
        static readonly Regex slug = new Regex(@"\A[a-z0-9][a-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant);
        static readonly Regex color = new Regex(@"\A#[a-fA-F0-9]{6}\z", RegexOptions.CultureInvariant);
        public static readonly string[] SlotKinds = { "workbench", "diff", "agents", "assistant", "tasks", "notes", "documents", "browser", "explorer", "terminal", "canvas", "kpi" };
        public static readonly string[] GridModes = { "3col", "2col", "2x2", "focus", "rows" };
        public static readonly string[] ActionKinds = { "prompt", "tool", "mcp", "command", "open_page", "layout", "url" };
        public static readonly string[] Designs = { "flow", "serq", "soft", "atelier", "nordic", "nexus", "classic" };

        public sealed class State
        {
            public List<WorkspaceLayoutSpec> Layouts = new List<WorkspaceLayoutSpec>();
            public List<CustomActionDef> Actions = new List<CustomActionDef>();
            public List<CustomPageDef> Pages = new List<CustomPageDef>();
            public Dictionary<string, string> Selected = new Dictionary<string, string>();
            public Dictionary<string, string> Appearance = new Dictionary<string, string>();
        }

        sealed class Saved
        {
            public State Current = new State();
            public List<LayoutHistoryEntry> Undo = new List<LayoutHistoryEntry>();
            public List<LayoutHistoryEntry> Redo = new List<LayoutHistoryEntry>();
        }

        static volatile Saved saved = new Saved();
        static string loadedDir;
        public static event Action Changed;
        public static bool CanUndo { get { return saved.Undo.Count > 0; } }
        public static bool CanRedo { get { return saved.Redo.Count > 0; } }
        public static bool ValidSlug(string id) { return slug.IsMatch(id ?? ""); }
        public static bool ValidAccent(string value) { return color.IsMatch(value ?? ""); }
        public static T Copy<T>(T value) { return Store.Js().Deserialize<T>(Store.Js().Serialize(value)); }
        public static object Canonical(object value) { return SortJson(Store.Js().DeserializeObject(Store.Js().Serialize(value))); }
        public static State Snapshot() { return Copy(saved.Current); }
        public static List<CustomPageDef> Pages() { return Copy(saved.Current.Pages); }
        public static CustomPageDef Page(string slugValue) { return Copy(saved.Current.Pages.FirstOrDefault(p => p.Slug == slugValue)); }
        public static List<CustomActionDef> Actions(string project)
        {
            return Copy(saved.Current.Actions.Where(a => a.Scope == "global" || a.Scope == "project:" + project).OrderBy(a => a.Order).ThenBy(a => a.Label).ToList());
        }

        public static Task LoadAsync()
        {
            return Task.Run(() => { bool changed; lock (io) changed = EnsureLoaded(); if (changed) Raise(); });
        }

        static bool EnsureLoaded()
        {
            if (loadedDir == Store.Dir) return false;
            string folder = Path.Combine(Store.Dir, "layouts");
            Directory.CreateDirectory(folder);
            var stored = Store.Read<Saved>(HistoryFile);
            if (stored == null)
            {
                var state = new State
                {
                    Layouts = Store.Read<List<WorkspaceLayoutSpec>>(LayoutFile) ?? new List<WorkspaceLayoutSpec>(),
                    Actions = Store.Read<List<CustomActionDef>>(ActionFile) ?? new List<CustomActionDef>(),
                    Pages = Store.Read<List<CustomPageDef>>(PageFile) ?? new List<CustomPageDef>(),
                    Appearance = ReadAppearance()
                };
                ValidateState(state);
                stored = new Saved { Current = state };
                Write(HistoryFile, stored);
            }
            ValidateState(stored.Current);
            if (stored.Undo == null) stored.Undo = new List<LayoutHistoryEntry>();
            if (stored.Redo == null) stored.Redo = new List<LayoutHistoryEntry>();
            Trim(stored.Undo);
            Trim(stored.Redo);
            RepairMirrors(stored.Current);
            saved = stored;
            loadedDir = Store.Dir;
            return true;
        }

        static void RepairMirrors(State state)
        {
            SaveMirror(LayoutFile, state.Layouts);
            SaveMirror(ActionFile, state.Actions);
            SaveMirror(PageFile, state.Pages);
        }

        static void SaveMirror<T>(string path, List<T> value)
        {
            string expected = StableJson(value);
            string file = Path.Combine(Store.Dir, path);
            if (File.Exists(file) && File.ReadAllText(file) == expected) return;
            Store.WriteText(path, expected);
        }

        static string StableJson(object value) { return Store.Js().Serialize(Canonical(value)); }

        static object SortJson(object value)
        {
            var map = value as Dictionary<string, object>;
            if (map != null)
            {
                var sorted = new SortedDictionary<string, object>(StringComparer.Ordinal);
                foreach (var entry in map) sorted.Add(entry.Key, SortJson(entry.Value));
                return sorted;
            }
            var list = value as System.Collections.IList;
            return list == null ? value : list.Cast<object>().Select(SortJson).ToArray();
        }

        static void Write(string path, object value) { Store.WriteText(path, StableJson(value)); }

        static void Persist(Saved next)
        {
            try
            {
                RepairMirrors(next.Current);
                Write(HistoryFile, next);
            }
            catch
            {
                try { RepairMirrors(saved.Current); }
                catch (Exception ex) { App.Log("Repair layout files: " + ex.Message); }
                throw;
            }
            saved = next;
        }

        static void Raise() { var notify = Changed; if (notify != null) notify(); }

        public static Task<State> Change(string name, Action<State> edit)
        {
            return Task.Run(() =>
            {
                State state;
                lock (io)
                {
                    EnsureLoaded();
                    var next = Copy(saved);
                    edit(next.Current);
                    ValidateState(next.Current);
                    string previous = StableJson(saved.Current);
                    if (previous == StableJson(next.Current)) return Copy(saved.Current);
                    next.Undo.Add(History(name, previous));
                    Trim(next.Undo);
                    next.Redo.Clear();
                    Persist(next);
                    state = Copy(next.Current);
                }
                Raise();
                return state;
            });
        }

        public static Task<State> Travel(bool redo)
        {
            return Task.Run(() =>
            {
                State state;
                lock (io)
                {
                    EnsureLoaded();
                    var next = Copy(saved);
                    var from = redo ? next.Redo : next.Undo;
                    if (from.Count == 0) throw new InvalidOperationException(redo ? "There is no layout change to redo." : "There is no layout change to undo.");
                    var to = redo ? next.Undo : next.Redo;
                    var entry = from[from.Count - 1];
                    from.RemoveAt(from.Count - 1);
                    to.Add(History(entry.Summary, StableJson(saved.Current)));
                    Trim(to);
                    next.Current = Store.Js().Deserialize<State>(entry.StateJson);
                    ValidateState(next.Current);
                    Persist(next);
                    state = Copy(next.Current);
                }
                Raise();
                return state;
            });
        }

        static LayoutHistoryEntry History(string description, string state)
        {
            return new LayoutHistoryEntry { Id = Store.NewId(), Summary = description, Time = DateTime.UtcNow.Ticks, StateJson = state };
        }

        static void Trim(List<LayoutHistoryEntry> history)
        {
            if (history.Count > MaxHistory) history.RemoveRange(0, history.Count - MaxHistory);
        }

        public static WorkspaceLayoutSpec[] Presets()
        {
            return new[]
            {
                Preset("code-default", "Code", "3col", "workbench", "diff", "agents"),
                Preset("factory-reports", "Factory reports", "2x2", "kpi", "documents", "tasks", "canvas"),
                Preset("strategy-meetings", "Strategy meetings", "2col", "notes", "tasks", "assistant"),
                Preset("focus-2col", "Focus", "focus", "workbench", "agents")
            };
        }

        static WorkspaceLayoutSpec Preset(string id, string name, string grid, params string[] slots)
        {
            return new WorkspaceLayoutSpec { Id = id, Name = name, GridMode = grid, Slots = slots.Select(kind => new SlotSpec { Kind = kind }).ToList() };
        }

        static WorkspaceLayoutSpec FindLayout(State state, string id)
        {
            return state.Layouts.FirstOrDefault(l => l.Id == id) ?? Presets().FirstOrDefault(l => l.Id == id);
        }

        public static WorkspaceLayoutSpec Layout(string id) { return Copy(FindLayout(saved.Current, id)); }

        public static WorkspaceLayoutSpec LayoutFor(ProjectProfile project)
        {
            var state = saved.Current;
            string key = project == null ? "*" : project.Id;
            string id;
            if (state.Selected.TryGetValue(key, out id)) return Copy(FindLayout(state, id));
            if (project != null && !string.IsNullOrWhiteSpace(project.LayoutId)) return Copy(FindLayout(state, project.LayoutId));
            if (state.Selected.TryGetValue("*", out id)) return Copy(FindLayout(state, id));
            return null;
        }

        public static void SaveLayout(State state, WorkspaceLayoutSpec layout, bool select, string project)
        {
            if (layout == null) throw new ArgumentException("A layout is required.");
            var copy = Copy(layout);
            if (string.IsNullOrEmpty(copy.Id)) copy.Id = "layout-" + Store.NewId().Substring(0, 8);
            copy.Updated = DateTime.UtcNow.Ticks;
            ValidateLayout(copy);
            state.Layouts.RemoveAll(x => x.Id == copy.Id);
            state.Layouts.Add(copy);
            if (select) state.Selected[ProjectKey(project)] = copy.Id;
        }

        public static void Select(State state, string id, string project)
        {
            if (FindLayout(state, id) == null) throw new ArgumentException("Unknown layout: " + id);
            state.Selected[ProjectKey(project)] = id;
        }

        static string ProjectKey(string project) { return string.IsNullOrWhiteSpace(project) ? "*" : project; }

        public static void AddSlot(State state, string project, string layoutId, SlotSpec slot)
        {
            string key = ProjectKey(project), selected;
            state.Selected.TryGetValue(key, out selected);
            var layout = Copy(FindLayout(state, string.IsNullOrEmpty(layoutId) ? selected : layoutId));
            if (layout == null) throw new ArgumentException("Select a layout before adding a slot.");
            if (Presets().Any(p => p.Id == layout.Id) && !state.Layouts.Any(p => p.Id == layout.Id))
            {
                layout.Id = "layout-" + Store.NewId().Substring(0, 8);
                layout.ProjectId = key;
            }
            layout.Slots.Add(slot);
            SaveLayout(state, layout, true, project);
        }

        public static void SaveAction(State state, CustomActionDef item)
        {
            if (item == null) throw new ArgumentException("An action is required.");
            var action = Copy(item);
            if (string.IsNullOrEmpty(action.Id)) action.Id = "action-" + Store.NewId().Substring(0, 8);
            ValidateAction(action);
            state.Actions.RemoveAll(x => x.Id == action.Id);
            state.Actions.Add(action);
        }

        public static void SavePage(State state, CustomPageDef item)
        {
            if (item == null) throw new ArgumentException("A page is required.");
            var page = Copy(item);
            var old = state.Pages.FirstOrDefault(p => p.Slug == page.Slug);
            page.Updated = DateTime.UtcNow.Ticks;
            page.Created = old == null ? page.Updated : old.Created;
            ValidatePage(state, page);
            state.Pages.RemoveAll(p => p.Slug == page.Slug);
            state.Pages.Add(page);
        }

        public static void ValidateState(State state)
        {
            if (state == null || state.Layouts == null || state.Actions == null || state.Pages == null || state.Selected == null || state.Appearance == null)
                throw new ArgumentException("Layout state is incomplete.");
            foreach (var item in state.Layouts) ValidateLayout(item);
            foreach (var item in state.Actions) ValidateAction(item);
            foreach (var item in state.Pages) ValidatePage(state, item);
            if (state.Layouts.Select(x => x.Id).Distinct().Count() != state.Layouts.Count || state.Actions.Select(x => x.Id).Distinct().Count() != state.Actions.Count ||
                state.Pages.Select(x => x.Slug).Distinct().Count() != state.Pages.Count) throw new ArgumentException("Workspace IDs must be unique.");
            foreach (var pair in state.Selected)
                if ((pair.Key != "*" && !ValidSlug(pair.Key)) || FindLayout(state, pair.Value) == null) throw new ArgumentException("Invalid layout selection.");
            foreach (var pair in state.Appearance) ValidateAppearance(pair.Key, pair.Value);
        }

        public static void ValidateLayout(WorkspaceLayoutSpec layout)
        {
            if (layout == null || !ValidSlug(layout.Id) || string.IsNullOrWhiteSpace(layout.Name)) throw new ArgumentException("A layout needs a valid ID and name.");
            if (!GridModes.Contains(layout.GridMode)) throw new ArgumentException("Unknown layout grid mode.");
            if (layout.ProjectId != "*" && !ValidSlug(layout.ProjectId)) throw new ArgumentException("Invalid layout project ID.");
            if (layout.Slots == null || layout.Slots.Count < 1 || layout.Slots.Count > 4) throw new ArgumentException("A layout must have one to four slots.");
            foreach (var slot in layout.Slots)
            {
                if (slot == null || !SlotKinds.Contains(slot.Kind)) throw new ArgumentException("Unknown slot kind.");
                slot.Weight = Math.Max(20, Math.Min(500, slot.Weight));
                slot.Title = slot.Title ?? "";
                slot.Target = slot.Target ?? "";
            }
        }

        public static void ValidateAction(CustomActionDef action)
        {
            if (action == null || !ValidSlug(action.Id) || string.IsNullOrWhiteSpace(action.Label) || string.IsNullOrWhiteSpace(action.Target))
                throw new ArgumentException("An action needs an ID, label and target.");
            if (!ActionKinds.Contains(action.Kind)) throw new ArgumentException("Unknown action kind.");
            if (action.Scope != "global" && (action.Scope == null || !action.Scope.StartsWith("project:", StringComparison.Ordinal) || !ValidSlug(action.Scope.Substring(8))))
                throw new ArgumentException("Invalid custom action scope.");
            ParseArgs(action.ArgsJson);
        }

        static void ValidatePage(State state, CustomPageDef page)
        {
            if (page == null || !ValidSlug(page.Slug) || string.IsNullOrWhiteSpace(page.Title)) throw new ArgumentException("A page needs a valid slug and title.");
            if (!new[] { "General", "Tools", "System" }.Contains(page.Group)) throw new ArgumentException("Unknown page group.");
            if (!string.IsNullOrEmpty(page.ProjectId) && !ValidSlug(page.ProjectId)) throw new ArgumentException("Invalid page project ID.");
            if (page.Kind == "layout" && FindLayout(state, page.LayoutId) != null) return;
            if (page.Kind == "canvas" && ValidSlug(page.CanvasSlug)) return;
            throw new ArgumentException("Select a known layout or a valid canvas slug.");
        }

        public static void SetAppearance(State state, string key, string value)
        {
            ValidateAppearance(key, value);
            state.Appearance[key] = value;
        }

        static void ValidateAppearance(string key, string value)
        {
            bool boolean;
            int size;
            switch (key)
            {
                case "Design": if (Designs.Contains(value)) return; break;
                case "Dark": if (bool.TryParse(value, out boolean)) return; break;
                case "AccentColor": if (value == "" || ValidAccent(value)) return; break;
                case "CornerRadius": if (int.TryParse(value, out size) && size >= -1 && size <= 24) return; break;
                case "HeadingFont": case "MonoFont": if (value != null) return; break;
            }
            throw new ArgumentException("Invalid visual setting: " + key);
        }

        public static Dictionary<string, string> ReadAppearance()
        {
            var s = Store.Settings;
            return new Dictionary<string, string>
            {
                { "Design", Ui.NormalizeDesign(s.Design) }, { "Dark", s.Dark.ToString() }, { "AccentColor", s.AccentColor ?? "" },
                { "CornerRadius", s.CornerRadius.ToString(CultureInfo.InvariantCulture) }, { "HeadingFont", s.HeadingFont ?? "" }, { "MonoFont", s.MonoFont ?? "" }
            };
        }

        public static bool ApplyAppearance()
        {
            var s = Store.Settings;
            var applied = saved.Current.Appearance;
            var current = ReadAppearance();
            if (applied.All(pair => current.ContainsKey(pair.Key) && current[pair.Key] == pair.Value)) return false;
            foreach (var pair in applied)
            {
                switch (pair.Key)
                {
                    case "Design": s.Design = pair.Value; s.Theme = Ui.DefaultThemeFor(pair.Value); break;
                    case "Dark": s.Dark = bool.Parse(pair.Value); break;
                    case "AccentColor": s.AccentColor = pair.Value; break;
                    case "CornerRadius": s.CornerRadius = int.Parse(pair.Value, CultureInfo.InvariantCulture); break;
                    case "HeadingFont": s.HeadingFont = pair.Value; break;
                    case "MonoFont": s.MonoFont = pair.Value; break;
                }
            }
            Store.MarkSettings();
            Ui.Dark = s.Dark;
            Ui.ThemeIndex = s.Theme;
            Ui.SetDesignFlags(s.Design);
            Ui.ApplyLook();
            return true;
        }

        internal static Dictionary<string, object> ParseArgs(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, object>();
            var args = Store.Js().DeserializeObject(json) as Dictionary<string, object>;
            if (args == null) throw new ArgumentException("Action arguments must be a JSON object.");
            return args;
        }

        public static object RunAction(CustomActionDef action, ProjectProfile project)
        {
            ValidateAction(action);
            if (action.Scope != "global" && (project == null || action.Scope != "project:" + project.Id))
                throw new InvalidOperationException("Switch to the action's project first.");
            var args = ParseArgs(action.ArgsJson);
            switch (action.Kind)
            {
                case "mcp": return Store.Js().DeserializeObject(ApiTools.Run(action.Target, args));
                case "tool": return AgentMemory.RunDynamicTool(action.Target, args);
                case "layout":
                    return Change("Apply " + action.Label, s => Select(s, action.Target, project == null ? "" : project.Id)).GetAwaiter().GetResult();
                case "command":
                    if (project == null || string.IsNullOrEmpty(project.Folder) || !Directory.Exists(project.Folder)) throw new IOException("Set an available project folder first.");
                    var info = new ProcessStartInfo("powershell.exe", Term.ShellArgs("powershell", action.Target)) { UseShellExecute = true, WorkingDirectory = project.Folder };
                    using (var process = Process.Start(info)) return new { started = process != null };
                default:
                    var app = App.I;
                    if (app == null || app.Sync == null || app.MainView == null) throw new InvalidOperationException("Open the All in One window first.");
                    var main = app.MainView;
                    Action show = () =>
                    {
                        if (action.Kind == "open_page") main.ShowPage(action.Target);
                        if (action.Kind == "url") main.OpenInBrowser(action.Target);
                        if (action.Kind == "prompt") main.SendProjectPrompt(action.Target);
                    };
                    if (app.Sync.InvokeRequired) app.Sync.Invoke(show); else show();
                    return new { opened = action.Target };
            }
        }
    }

    sealed class WorkspaceGrid : TableLayoutPanel
    {
        public WorkspaceGrid(WorkspaceLayoutSpec spec, Func<SlotSpec, Control> create)
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            GrowStyle = TableLayoutPanelGrowStyle.FixedSize;
            ColumnCount = spec.GridMode == "rows" ? 1 : spec.GridMode == "3col" ? 3 : 2;
            ColumnCount = Math.Min(ColumnCount, spec.Slots.Count);
            RowCount = (spec.Slots.Count + ColumnCount - 1) / ColumnCount;
            for (int row = 0; row < RowCount; row++) RowStyles.Add(new RowStyle(SizeType.Percent, 100f / RowCount));
            for (int col = 0; col < ColumnCount; col++)
            {
                float weight = spec.Slots[col].Weight;
                if (spec.GridMode == "focus" && col == 0) weight *= 2;
                ColumnStyles.Add(new ColumnStyle(SizeType.Percent, weight));
            }
            for (int index = 0; index < spec.Slots.Count; index++)
            {
                var slot = spec.Slots[index];
                var section = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(4)), Margin = new Padding(Ui.S(3)), BackColor = Ui.Card };
                var label = new Label { Dock = DockStyle.Top, Height = Ui.S(26), AutoEllipsis = true, Text = slot.Title.Length > 0 ? slot.Title : char.ToUpperInvariant(slot.Kind[0]) + slot.Kind.Substring(1), Font = Ui.Bold };
                var control = create(slot);
                control.Dock = DockStyle.Fill;
                section.Controls.Add(control);
                section.Controls.Add(label);
                Controls.Add(section, index % ColumnCount, index / ColumnCount);
            }
        }
    }
}
