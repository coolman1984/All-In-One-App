using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StickyPro
{
    public sealed class ProjectLook
    {
        public string Design = "flow", AccentColor = "", MonoFont = "", Density = "standard";
        public bool Dark;
        public float MonoFontSize = 10;
    }

    sealed class WorkspaceProfileBundle
    {
        public int SchemaVersion = 1;
        public ProjectProfile Project;
        public UiReshape.State Workspace;
        public List<string> HiddenChips = new List<string>();
    }

    sealed class WorkspaceTabs : TabControl
    {
        public WorkspaceTabs()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Padding = new Point(Ui.S(12), Ui.S(5));
        }

        public override Color BackColor { get { return Ui.Bg; } set { Invalidate(); } }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;
            e.Graphics.Clear(Ui.Bg);
            for (int index = 0; index < TabCount; index++)
            {
                var bounds = GetTabRect(index);
                if (bounds.Width <= 0 || bounds.Height <= 0) continue;
                using (var fill = new SolidBrush(index == SelectedIndex ? Ui.SelBg : Ui.Card)) e.Graphics.FillRectangle(fill, bounds);
                TextRenderer.DrawText(e.Graphics, TabPages[index].Text, Font, bounds, Ui.Text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }
    }

    sealed class CustomStudio : Form
    {
        static readonly string[] densities = { "compact", "standard", "comfortable" };
        const string BundleFilter = "All in One profile (*.aio-profile.json)|*.aio-profile.json";
        readonly MainForm main;
        readonly TabControl tabs;
        readonly Label status;
        readonly ListBox slotCards, customActions;
        readonly ComboBox presets, grid, newKind, design, density;
        readonly TextBox layoutName, accent;
        readonly TrackBar weight;
        readonly Label weightValue;
        readonly CheckBox overrideLook, dark;
        readonly NumericUpDown codeSize;
        readonly CheckedListBox chips;
        ProjectProfile project;
        WorkspaceLayoutSpec layout;
        bool filling, working;
        Point dragPoint;
        SlotSpec dragged;

        public CustomStudio(MainForm main)
        {
            this.main = main;
            project = ProjectStore.Active;
            Text = "Customize workspace";
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = Ui.S(730, 520);
            MinimumSize = Ui.S(610, 470);
            ShowInTaskbar = false;
            Padding = new Padding(Ui.S(12));
            BackColor = Ui.Bg;
            ForeColor = Ui.Text;
            Ui.DarkTitle(this);
            tabs = new WorkspaceTabs { Dock = DockStyle.Fill, AccessibleName = "Workspace customization" };
            status = new Label { Dock = DockStyle.Bottom, Height = Ui.S(28), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            Controls.Add(tabs);
            Controls.Add(status);

            var layoutPage = Tab("Layout");
            presets = Combo("Layout presets", 140);
            grid = Combo("Grid mode", 100);
            grid.Items.AddRange(UiReshape.GridModes);
            layoutName = Ui.Search("Preset name");
            layoutName.Width = Ui.S(165);
            layoutName.AccessibleName = "Preset name";
            var selectors = MainForm.Bar();
            selectors.Controls.AddRange(new Control[] { Caption("Preset"), presets, Caption("Grid"), grid, layoutName });

            slotCards = new ListBox { Dock = DockStyle.Fill, AllowDrop = true, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = Ui.S(39), AccessibleName = "Layout slots" };
            slotCards.DrawItem += PaintSlot;
            slotCards.SelectedIndexChanged += delegate { ShowWeight(); };
            slotCards.MouseDown += (s, e) => { dragPoint = e.Location; int index = slotCards.IndexFromPoint(e.Location); dragged = index < 0 ? null : layout.Slots[index]; };
            slotCards.MouseMove += (s, e) =>
            {
                if (dragged == null || e.Button != MouseButtons.Left || Math.Abs(e.Y - dragPoint.Y) < Ui.S(5)) return;
                var item = dragged;
                dragged = null;
                slotCards.DoDragDrop(item, DragDropEffects.Move);
            };
            slotCards.DragOver += (s, e) => { e.Effect = e.Data.GetDataPresent(typeof(SlotSpec)) ? DragDropEffects.Move : DragDropEffects.None; };
            slotCards.DragDrop += (s, e) =>
            {
                var slot = e.Data.GetData(typeof(SlotSpec)) as SlotSpec;
                int from = layout.Slots.IndexOf(slot);
                if (from < 0) return;
                int to = slotCards.IndexFromPoint(slotCards.PointToClient(new Point(e.X, e.Y)));
                MoveSlot(from, to < 0 ? layout.Slots.Count - 1 : to);
            };
            var slotRow = MainForm.Bar();
            newKind = Combo("New slot type", 132);
            newKind.Items.AddRange(UiReshape.SlotKinds);
            newKind.SelectedIndex = 0;
            slotRow.Controls.AddRange(new Control[] { newKind, Ui.Btn("Add slot", delegate
            {
                if (layout.Slots.Count == 4) { Report("A layout has up to four slots."); return; }
                layout.Slots.Add(new SlotSpec { Kind = (string)newKind.SelectedItem });
                ShowSlots(layout.Slots.Count - 1);
            }), Ui.Btn("Remove", delegate
            {
                int index = slotCards.SelectedIndex;
                if (index < 0) return;
                layout.Slots.RemoveAt(index);
                ShowSlots(Math.Min(index, layout.Slots.Count - 1));
            }), Ui.Btn("Up", delegate { MoveSlot(slotCards.SelectedIndex, slotCards.SelectedIndex - 1); }),
                Ui.Btn("Down", delegate { MoveSlot(slotCards.SelectedIndex, slotCards.SelectedIndex + 1); }) });
            var weightRow = MainForm.Bar();
            weight = new TrackBar { Minimum = 20, Maximum = 500, TickFrequency = 60, Width = Ui.S(230), AccessibleName = "Slot weight" };
            weightValue = Caption("");
            weight.ValueChanged += delegate
            {
                if (filling || slotCards.SelectedIndex < 0) return;
                layout.Slots[slotCards.SelectedIndex].Weight = weight.Value;
                weightValue.Text = weight.Value.ToString();
                slotCards.Invalidate();
            };
            weightRow.Controls.AddRange(new Control[] { Caption("Weight"), weight, weightValue });
            var saveRow = MainForm.Bar();
            saveRow.Controls.AddRange(new Control[] { Ui.Btn("Save preset", delegate { SaveLayout(false); }), Ui.Btn("Apply layout", delegate { SaveLayout(true); }, true) });
            slotRow.Dock = weightRow.Dock = saveRow.Dock = DockStyle.Bottom;
            layoutPage.Controls.Add(slotCards);
            layoutPage.Controls.Add(slotRow);
            layoutPage.Controls.Add(weightRow);
            layoutPage.Controls.Add(saveRow);
            layoutPage.Controls.Add(selectors);
            presets.SelectedIndexChanged += delegate { if (!filling && presets.SelectedItem is PresetItem) SetLayout(((PresetItem)presets.SelectedItem).Value); };

            var lookPage = Tab("Project look");
            var lookRows = Fields();
            overrideLook = new CheckBox { Text = "Use a project-specific look", AutoSize = true, Margin = new Padding(0, Ui.S(8), 0, Ui.S(8)) };
            design = Combo("Design", 180);
            design.Items.AddRange(UiReshape.Designs);
            dark = new CheckBox { Text = "Dark mode", AutoSize = true };
            accent = Ui.Search("#RRGGBB or theme color");
            accent.Width = Ui.S(180);
            accent.AccessibleName = "Accent hex";
            codeSize = new NumericUpDown { Minimum = 7, Maximum = 20, Increment = 0.5m, DecimalPlaces = 1, Width = Ui.S(110), AccessibleName = "Code font size" };
            density = Combo("Workspace density", 180);
            density.Items.AddRange(densities);
            Field(lookRows, "Project", Caption(project == null ? "Select a project in Project Hub" : project.Name));
            Field(lookRows, "Appearance", overrideLook);
            Field(lookRows, "Design", design);
            Field(lookRows, "Mode", dark);
            Field(lookRows, "Accent", accent);
            Field(lookRows, "Code size", codeSize);
            Field(lookRows, "Density", density);
            Field(lookRows, "", Ui.Btn("Save look", delegate { SaveLook(); }, true));
            lookPage.Controls.Add(lookRows);
            var projectLook = ReadLook(project);
            var effective = projectLook ?? GlobalLook();
            overrideLook.Checked = projectLook != null;
            overrideLook.Enabled = project != null;
            design.SelectedItem = effective.Design;
            dark.Checked = effective.Dark;
            accent.Text = effective.AccentColor;
            codeSize.Value = (decimal)effective.MonoFontSize;
            density.SelectedItem = effective.Density;

            var actionPage = Tab("Actions & top bar");
            customActions = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, AccessibleName = "Workspace actions" };
            customActions.DoubleClick += delegate { EditAction(false); };
            var actionRow = MainForm.Bar();
            actionRow.Dock = DockStyle.Bottom;
            actionRow.Controls.AddRange(new Control[] { Ui.Btn("Add", delegate { EditAction(true); }), Ui.Btn("Edit", delegate { EditAction(false); }),
                Ui.Btn("Delete", delegate { RemoveAction(); }), Ui.Btn("Up", delegate { OrderAction(-1); }), Ui.Btn("Down", delegate { OrderAction(1); }) });
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 59));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 41));
            var buttonPane = new Panel { Dock = DockStyle.Fill, Padding = new Padding(0, 0, Ui.S(12), 0) };
            buttonPane.Controls.Add(customActions);
            buttonPane.Controls.Add(actionRow);
            var chipPane = new Panel { Dock = DockStyle.Fill };
            var chipTitle = Caption("Visible top-bar chips");
            chipTitle.Dock = DockStyle.Top;
            chips = new CheckedListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, CheckOnClick = true, IntegralHeight = false, AccessibleName = "Top-bar chips" };
            chips.ItemCheck += ChangeChip;
            chipPane.Controls.Add(chips);
            chipPane.Controls.Add(chipTitle);
            body.Controls.Add(buttonPane, 0, 0);
            body.Controls.Add(chipPane, 1, 0);
            actionPage.Controls.Add(body);

            var profiles = Tab("Profiles");
            var profileButtons = MainForm.Bar();
            profileButtons.Controls.AddRange(new Control[] { Ui.Btn("Export profile…", delegate { TransferProfile(false); }), Ui.Btn("Import profile…", delegate { TransferProfile(true); }, true) });
            profiles.Controls.Add(profileButtons);
            RefreshPresets(UiReshape.LayoutFor(project));
            RefreshActions(null);
            FillChips();
            Ui.Theme(this);
        }

        public static void Open(Form owner, MainForm main)
        {
            using (var studio = new CustomStudio(main)) studio.ShowDialog(owner);
        }

        TabPage Tab(string label)
        {
            var page = new TabPage(label) { Padding = new Padding(Ui.S(9)), BackColor = Ui.Bg };
            tabs.TabPages.Add(page);
            return page;
        }

        static ComboBox Combo(string accessible, int width)
        {
            return new ComboBox { AccessibleName = accessible, Width = Ui.S(width), DropDownStyle = ComboBoxStyle.DropDownList, Margin = new Padding(0, Ui.S(6), Ui.S(5), Ui.S(3)) };
        }

        static Label Caption(string label) { return new Label { Text = label, AutoSize = true, Margin = new Padding(0, Ui.S(9), Ui.S(8), Ui.S(4)), ForeColor = Ui.Text }; }

        static TableLayoutPanel Fields()
        {
            var table = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(126)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return table;
        }

        static void Field(TableLayoutPanel table, string title, Control control)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(Caption(title), 0, row);
            table.Controls.Add(control, 1, row);
        }

        sealed class PresetItem { public WorkspaceLayoutSpec Value; public override string ToString() { return Value.Name; } }
        sealed class ActionItem { public CustomActionDef Value; public override string ToString() { return Value.Label + " · " + Value.Kind; } }

        void RefreshPresets(WorkspaceLayoutSpec selected)
        {
            filling = true;
            try
            {
                presets.Items.Clear();
                var items = UiReshape.Snapshot().Layouts.Concat(UiReshape.Presets()).Where(p => p.ProjectId == "*" || (project != null && p.ProjectId == project.Id))
                    .GroupBy(p => p.Id).Select(g => new PresetItem { Value = g.First() }).ToList();
                presets.Items.AddRange(items.ToArray());
                presets.SelectedItem = items.FirstOrDefault(p => selected != null && p.Value.Id == selected.Id) ?? items.FirstOrDefault();
            }
            finally { filling = false; }
            var item = presets.SelectedItem as PresetItem;
            SetLayout(selected ?? (item == null ? UiReshape.Presets()[0] : item.Value));
        }

        void SetLayout(WorkspaceLayoutSpec value)
        {
            layout = UiReshape.Copy(value);
            layoutName.Text = layout.Name;
            grid.SelectedItem = layout.GridMode;
            ShowSlots(0);
        }

        void ShowSlots(int selection)
        {
            slotCards.BeginUpdate();
            try
            {
                slotCards.Items.Clear();
                slotCards.Items.AddRange(layout.Slots.ToArray());
                if (selection >= 0 && selection < layout.Slots.Count) slotCards.SelectedIndex = selection;
            }
            finally { slotCards.EndUpdate(); }
            ShowWeight();
        }

        void PaintSlot(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= layout.Slots.Count || e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return;
            var item = layout.Slots[e.Index];
            var box = Rectangle.Inflate(e.Bounds, -Ui.S(3), -Ui.S(2));
            if (box.Width <= 0 || box.Height <= 0) return;
            using (var fill = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Ui.SelBg : Ui.Card)) e.Graphics.FillRectangle(fill, box);
            var text = Rectangle.Inflate(box, -Ui.S(10), 0);
            if (text.Width > 0) TextRenderer.DrawText(e.Graphics, (item.Title.Length == 0 ? item.Kind : item.Title) + "    ·    " + item.Weight,
                Ui.Bold, text, Ui.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        void ShowWeight()
        {
            int index = slotCards.SelectedIndex;
            weight.Enabled = index >= 0;
            if (index < 0) { weightValue.Text = ""; return; }
            bool previous = filling;
            filling = true;
            weight.Value = layout.Slots[index].Weight;
            weightValue.Text = weight.Value.ToString();
            filling = previous;
        }

        void MoveSlot(int from, int to)
        {
            if (from < 0 || to < 0 || from >= layout.Slots.Count || to >= layout.Slots.Count || from == to) return;
            var item = layout.Slots[from];
            layout.Slots.RemoveAt(from);
            layout.Slots.Insert(to, item);
            ShowSlots(to);
        }

        async void SaveLayout(bool apply)
        {
            if (working || (main != null && !main.CanApplyReshape())) return;
            var draft = UiReshape.Copy(layout);
            draft.Name = layoutName.Text.Trim();
            draft.GridMode = (string)grid.SelectedItem;
            string prefix = Regex.Replace(draft.Name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
            if (UiReshape.Presets().Any(p => p.Id == draft.Id) || draft.Name != layout.Name)
                draft.Id = "layout-" + (prefix.Length > 24 ? prefix.Substring(0, 24) : prefix) + "-" + Store.NewId().Substring(0, 6);
            draft.ProjectId = project == null ? "*" : project.Id;
            working = true;
            try
            {
                await UiReshape.Change(apply ? "Apply layout preset" : "Save layout preset", s => UiReshape.SaveLayout(s, draft, apply, draft.ProjectId));
                if (!IsDisposed) { RefreshPresets(UiReshape.Layout(draft.Id)); Report(apply ? "Layout applied." : "Preset saved."); }
            }
            catch (Exception ex) { if (!IsDisposed) Report(ex.Message); }
            finally { working = false; }
        }

        async void SaveLook()
        {
            if (working || project == null) return;
            var look = overrideLook.Checked ? new ProjectLook { Design = (string)design.SelectedItem, Dark = dark.Checked, AccentColor = accent.Text.Trim(),
                MonoFontSize = (float)codeSize.Value, Density = (string)density.SelectedItem, MonoFont = GlobalLook().MonoFont } : null;
            working = true;
            try
            {
                project = await SaveProjectLook(project.Id, look);
                if (!IsDisposed)
                {
                    BackColor = Ui.Bg; ForeColor = Ui.Text;
                    foreach (TabPage page in tabs.TabPages) page.BackColor = Ui.Bg;
                    Ui.DarkTitle(this); Ui.Theme(this); tabs.Invalidate(); Report("Project look saved.");
                }
            }
            catch (Exception ex) { if (!IsDisposed) Report(ex.Message); }
            finally { working = false; }
        }

        public static ProjectLook GlobalLook()
        {
            var s = Store.Settings;
            return new ProjectLook { Design = Ui.NormalizeDesign(s.Design), Dark = s.Dark, AccentColor = s.AccentColor ?? "", MonoFont = s.MonoFont ?? "", MonoFontSize = s.MonoFontSize };
        }

        public static ProjectLook ReadLook(ProjectProfile profile)
        {
            if (profile == null || string.IsNullOrWhiteSpace(profile.ThemeOverrideJson)) return null;
            try { var look = Store.Js().Deserialize<ProjectLook>(profile.ThemeOverrideJson); ValidateLook(look); return look; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        public static void ValidateLook(ProjectLook look)
        {
            if (look == null || !UiReshape.Designs.Contains(look.Design) || !densities.Contains(look.Density) ||
                (look.AccentColor != "" && !UiReshape.ValidAccent(look.AccentColor)) || float.IsNaN(look.MonoFontSize) || look.MonoFontSize < 7 || look.MonoFontSize > 20)
                throw new ArgumentException("Use a known design and density, a code size from 7 to 20, and an accent in #RRGGBB format.");
        }

        public static Task<ProjectProfile> SaveProjectLook(string id, ProjectLook look)
        {
            if (look != null) ValidateLook(look);
            string json = look == null ? "" : Store.Js().Serialize(look);
            return ProjectStore.UpdateAsync(id, p => p.ThemeOverrideJson = json);
        }

        void RefreshActions(string id)
        {
            var items = UiReshape.Actions(project == null ? "" : project.Id).Select(a => new ActionItem { Value = a }).ToArray();
            customActions.Items.Clear();
            customActions.Items.AddRange(items);
            customActions.SelectedItem = items.FirstOrDefault(a => a.Value.Id == id);
        }

        void EditAction(bool create)
        {
            if (working) return;
            var item = customActions.SelectedItem as ActionItem;
            if (!create && item == null) return;
            var action = create ? new CustomActionDef { Id = "action-" + Store.NewId().Substring(0, 8), Order = customActions.Items.Count } : UiReshape.Copy(item.Value);
            using (var dialog = new Form { Text = create ? "Add workspace action" : "Edit workspace action", ClientSize = Ui.S(500, 310),
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.FixedDialog, Padding = new Padding(Ui.S(12)) })
            {
                var fields = Fields();
                var title = Ui.Search("Button label"); title.Text = action.Label; title.Width = Ui.S(292);
                var target = Ui.Search("Tool, prompt, command, layout or URL"); target.Text = action.Target; target.Width = Ui.S(292);
                var args = Ui.Search("Optional JSON arguments"); args.Text = action.ArgsJson; args.Width = Ui.S(292);
                var kind = Combo("Action kind", 180); kind.Items.AddRange(UiReshape.ActionKinds); kind.SelectedItem = action.Kind;
                var scoped = new CheckBox { Text = "Only this project", AutoSize = true, Enabled = project != null, Checked = action.Scope != "global" };
                var message = Caption(""); message.MaximumSize = Ui.S(290, 0);
                Field(fields, "Label", title); Field(fields, "Kind", kind); Field(fields, "Target", target);
                Field(fields, "Arguments", args); Field(fields, "Scope", scoped); Field(fields, "", message);
                var ok = Ui.Btn("Save action", delegate
                {
                    action.Label = title.Text.Trim(); action.Target = target.Text; action.ArgsJson = args.Text;
                    action.Kind = (string)kind.SelectedItem; action.Scope = scoped.Checked && project != null ? "project:" + project.Id : "global";
                    try { UiReshape.ValidateAction(action); dialog.DialogResult = DialogResult.OK; }
                    catch (Exception ex) { message.Text = ex.Message; }
                }, true);
                Field(fields, "", ok);
                dialog.AcceptButton = ok;
                dialog.Controls.Add(fields);
                Ui.Theme(dialog);
                if (dialog.ShowDialog(this) == DialogResult.OK) UpdateActions("Save custom action", s => UiReshape.SaveAction(s, action), action.Id);
            }
        }

        void RemoveAction()
        {
            var item = customActions.SelectedItem as ActionItem;
            if (item != null) UpdateActions("Delete custom action", s => s.Actions.RemoveAll(a => a.Id == item.Value.Id), null);
        }

        void OrderAction(int delta)
        {
            int from = customActions.SelectedIndex, to = from + delta;
            if (from < 0 || to < 0 || to >= customActions.Items.Count) return;
            var ids = customActions.Items.Cast<ActionItem>().Select(a => a.Value.Id).ToList();
            string id = ids[from];
            ids.RemoveAt(from); ids.Insert(to, id);
            UpdateActions("Reorder custom actions", s => { for (int i = 0; i < ids.Count; i++) { var action = s.Actions.FirstOrDefault(a => a.Id == ids[i]); if (action != null) action.Order = i; } }, id);
        }

        async void UpdateActions(string name, Action<UiReshape.State> edit, string id)
        {
            if (working) return;
            working = true;
            try { await UiReshape.Change(name, edit); if (!IsDisposed) { RefreshActions(id); Report("Actions saved."); } }
            catch (Exception ex) { if (!IsDisposed) Report(ex.Message); }
            finally { working = false; }
        }

        sealed class ChipItem { public string Key, Text; public override string ToString() { return Text; } }

        void FillChips()
        {
            filling = true;
            try
            {
                chips.Items.Clear();
                var hidden = Store.Settings.TopBarHiddenChips ?? new List<string>();
                foreach (var pair in TopBar.ChipOptions) chips.Items.Add(new ChipItem { Key = pair[0], Text = pair[1] }, !hidden.Contains(pair[0]));
            }
            finally { filling = false; }
        }

        void ChangeChip(object sender, ItemCheckEventArgs e)
        {
            if (filling) return;
            var chip = (ChipItem)chips.Items[e.Index];
            var hidden = (Store.Settings.TopBarHiddenChips ?? new List<string>()).ToList();
            hidden.RemoveAll(s => s == chip.Key);
            if (e.NewValue == CheckState.Unchecked) hidden.Add(chip.Key);
            SetHiddenChips(hidden);
            if (main != null) main.RefreshWorkspaceLook();
        }

        internal static void SetHiddenChips(IEnumerable<string> hidden)
        {
            Store.Settings.TopBarHiddenChips = hidden.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Store.MarkSettings();
        }

        async void TransferProfile(bool import)
        {
            if (working || (import && main != null && !main.CanApplyReshape())) return;
            using (FileDialog dialog = import ? (FileDialog)new OpenFileDialog() : new SaveFileDialog())
            {
                dialog.Filter = BundleFilter;
                dialog.DefaultExt = "aio-profile.json";
                dialog.FileName = project == null ? "workspace.aio-profile.json" : project.Id + ".aio-profile.json";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                working = true;
                try
                {
                    if (import)
                    {
                        var bundle = await ImportProfile(dialog.FileName);
                        if (IsDisposed) return;
                        SetHiddenChips(bundle.HiddenChips);
                        if (main != null)
                        {
                            if (bundle.Project != null) main.SwitchProject(bundle.Project.Id);
                            main.RefreshWorkspaceLook();
                        }
                        project = ProjectStore.Active;
                        RefreshPresets(UiReshape.LayoutFor(project)); RefreshActions(null); FillChips();
                    }
                    else await ExportProfile(dialog.FileName, project);
                    if (!IsDisposed) Report(import ? "Profile imported." : "Profile exported.");
                }
                catch (Exception ex) { if (!IsDisposed) Report(ex.Message); }
                finally { working = false; }
            }
        }

        public static Task ExportProfile(string path, ProjectProfile project)
        {
            var hidden = (Store.Settings.TopBarHiddenChips ?? new List<string>()).ToList();
            var profile = ProjectStore.Copy(project);
            return Task.Run(() =>
            {
                var state = UiReshape.Snapshot();
                string id = profile == null ? "" : profile.Id;
                state.Layouts.RemoveAll(l => l.ProjectId != "*" && l.ProjectId != id);
                state.Actions.RemoveAll(a => a.Scope != "global" && a.Scope != "project:" + id);
                var layouts = new HashSet<string>(state.Layouts.Concat(UiReshape.Presets()).Select(l => l.Id));
                state.Pages.RemoveAll(p => (!string.IsNullOrEmpty(p.ProjectId) && p.ProjectId != id) || (p.Kind == "layout" && !layouts.Contains(p.LayoutId)));
                state.Selected = state.Selected.Where(p => (p.Key == "*" || p.Key == id) && layouts.Contains(p.Value)).ToDictionary(p => p.Key, p => p.Value);
                state.Appearance = UiReshape.ReadAppearance();
                var bundle = new WorkspaceProfileBundle { Project = profile, Workspace = state, HiddenChips = hidden };
                ValidateBundle(bundle);
                AtomicProfileWrite(path, Store.Js().Serialize(UiReshape.Canonical(bundle)));
            });
        }

        public static async Task<WorkspaceProfileBundle> ImportProfile(string path)
        {
            var bundle = await Task.Run(() =>
            {
                if (new FileInfo(path).Length > 4000000) throw new InvalidDataException("The profile file is too large.");
                var loaded = Store.Js().Deserialize<WorkspaceProfileBundle>(File.ReadAllText(path, Encoding.UTF8));
                ValidateBundle(loaded);
                return loaded;
            }).ConfigureAwait(false);
            if (bundle.Project != null) await ProjectStore.SaveAsync(bundle.Project).ConfigureAwait(false);
            await UiReshape.Change("Import workspace profile", state => MergeProfile(state, bundle.Workspace)).ConfigureAwait(false);
            return bundle;
        }

        static void MergeProfile(UiReshape.State target, UiReshape.State imported)
        {
            foreach (var layout in imported.Layouts) { target.Layouts.RemoveAll(l => l.Id == layout.Id); target.Layouts.Add(layout); }
            foreach (var action in imported.Actions) { target.Actions.RemoveAll(a => a.Id == action.Id); target.Actions.Add(action); }
            foreach (var page in imported.Pages) { target.Pages.RemoveAll(p => p.Slug == page.Slug); target.Pages.Add(page); }
            foreach (var pair in imported.Selected) target.Selected[pair.Key] = pair.Value;
            foreach (var pair in imported.Appearance) target.Appearance[pair.Key] = pair.Value;
        }

        static void ValidateBundle(WorkspaceProfileBundle bundle)
        {
            if (bundle == null || bundle.SchemaVersion != 1 || bundle.HiddenChips == null) throw new InvalidDataException("Unknown workspace profile format.");
            UiReshape.ValidateState(bundle.Workspace);
            if (bundle.Project != null)
            {
                ProjectStore.Normalize(bundle.Project);
                if (!string.IsNullOrWhiteSpace(bundle.Project.ThemeOverrideJson)) ValidateLook(Store.Js().Deserialize<ProjectLook>(bundle.Project.ThemeOverrideJson));
            }
            if (bundle.HiddenChips.Any(key => !TopBar.ChipOptions.Any(option => option[0] == key))) throw new InvalidDataException("Unknown top-bar chip in profile.");
        }

        internal static void AtomicProfileWrite(string path, string content)
        {
            string temporary = path + "." + Store.NewId() + ".tmp";
            try
            {
                File.WriteAllText(temporary, content, new UTF8Encoding(false));
                for (int attempt = 0; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path)) File.Replace(temporary, path, path + ".bak", true);
                        else File.Move(temporary, path);
                        break;
                    }
                    catch (IOException) { if (attempt == 4) throw; System.Threading.Thread.Sleep(100 * (attempt + 1)); }
                    catch (UnauthorizedAccessException) { if (attempt == 4) throw; System.Threading.Thread.Sleep(100 * (attempt + 1)); }
                }
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        void Report(string text) { status.Text = text; }
    }
}
