using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace StickyPro
{

    // ---------------------------------------------------------------------------------------------------
    // One chat pane: header (title, agents, folder, mode, actions), transcript, input.
    // ---------------------------------------------------------------------------------------------------
    // The message box: Ctrl+V, Shift+Insert and the right-click Paste all send WM_PASTE. Pasting picks up a copied
    // image (screenshot) or copied files as attachments; text pastes as usual.
    class PasteBox : TextBox
    {
        public Func<bool> Pasting;
        protected override void WndProc(ref Message m)
        {
            const int WM_PASTE = 0x0302;
            if (m.Msg == WM_PASTE && Pasting != null && Pasting()) return;
            base.WndProc(ref m);
        }
    }

    partial class ChatPane : Panel
    {
        public AgentChat Chat { get; private set; }
        // Files for the next message (copied into data\agents\attachments\<chat>), messages typed while an agent works,
        // and the context reading of each chat, agent and account (kept while the app runs).
        readonly List<string> attachments = new List<string>();
        readonly List<KeyValuePair<string, List<string>>> queued = new List<KeyValuePair<string, List<string>>>();
        List<string> nextFiles;
        FlowLayoutPanel attachBar;
        Label usageLine;
        static readonly Dictionary<string, AgentUsage> contexts = new Dictionary<string, AgentUsage>();
        public event Action<ChatPane> Activated, Changed;
        readonly ChatView view;
        readonly Panel findBar;
        readonly TextBox findText;
        readonly Label findCount;
        readonly TextBox input;
        readonly Button send;
        readonly PaneHeader header;
        readonly CommandList cmdList = new CommandList();
        readonly Panel bottom;
        readonly TargetStrip strip;
        static Font inputFont; static float inputFor;
        static Font InputFont() { if (inputFont == null || inputFor != ChatView.Zoom) { inputFor = ChatView.Zoom; inputFont = new Font(Ui.Base.FontFamily, Ui.Base.Size * ChatView.Zoom); } return inputFont; }
        void OnZoom() { if (!IsDisposed) input.Font = InputFont(); }
        int InputH { get { int h = Store.Settings.AgentInputHeight; return h > 0 ? Ui.S(h) : Ui.S(140); } }
        readonly Queue<string> queue = new Queue<string>();
        AgentRun run;
        string runAgent;
        bool active;
        readonly System.Windows.Forms.Timer checkpoint = new System.Windows.Forms.Timer { Interval = 1500 };
        readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer { Interval = 400 };

        public bool Busy { get { return runAgent != null || councilBusy; } }
        bool stopRequested;
        readonly HashSet<string> retried = new HashSet<string>();   // one automatic retry per agent per message
        readonly HashSet<string> fallbackTried = new HashSet<string>();              // one account/model fallback per agent per message
        string fallbackAccountOverride, fallbackModelOverride;
        readonly List<AgentRun> councilRuns = new List<AgentRun>();
        bool councilBusy;
        public bool IsActive { get { return active; } set { if (active != value) { active = value; Invalidate(); header.Invalidate(); } } }

        public ChatPane(AgentChat chat)
        {
            Padding = new Padding(Ui.S(1)); BackColor = Ui.Bg;
            view = new ChatView { Dock = DockStyle.Fill };
            view.Status += s => App.I.Status(s);
            view.MouseDown += delegate { Activate(); };
            header = new PaneHeader(this) { Dock = DockStyle.Top };
            bottom = new Panel { Dock = DockStyle.Bottom, Height = InputH, Padding = new Padding(Ui.S(10), 0, Ui.S(10), Ui.S(10)), BackColor = Ui.Bg };
            input = new PasteBox { Multiline = true, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Font = InputFont(), AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, BackColor = Ui.Card, ForeColor = Ui.Text, MaxLength = 0 };   // no length limit
            var inputCard = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(10), Ui.S(8), Ui.S(8), Ui.S(6)), BackColor = Ui.Bg };
            inputCard.Paint += (s, e) =>
            {
                var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = Ui.Round(new Rectangle(0, 0, inputCard.Width - 1, inputCard.Height - 1), Ui.S(10)))
                { using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, path); using (var p = new Pen(input.Focused ? Ui.Accent : Ui.Line)) g.DrawPath(p, path); }
            };
            inputCard.Resize += delegate { inputCard.Invalidate(); };
            inputCard.Controls.Add(input);
            ((PasteBox)input).Pasting = PasteAttachments;
            attachBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(30), WrapContents = false, AutoScroll = true, BackColor = Ui.Card, Visible = false, Margin = new Padding(0), Padding = new Padding(0, 0, 0, Ui.S(2)) };
            inputCard.Controls.Add(attachBar);
            foreach (Control target in new Control[] { input, view })
            {
                target.AllowDrop = true;
                target.DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
                target.DragDrop += (s, e) => { var dropped = e.Data.GetData(DataFormats.FileDrop) as string[]; if (dropped != null) AddFiles(dropped); };
            }
            input.GotFocus += delegate { inputCard.Invalidate(); input.Visible = true; };
            input.LostFocus += delegate { inputCard.Invalidate(); };
            // Placeholder (cue banners do not work on multi-line boxes): a label inside the box, hidden while there is text.
            var hintLabel = new Label { Text = "Message", AutoSize = false, Dock = DockStyle.Fill, ForeColor = Ui.Muted, BackColor = Ui.Card, Font = Ui.Base, Cursor = Cursors.IBeam, UseMnemonic = false };
            hintLabel.Click += delegate { input.Focus(); };
            input.Controls.Add(hintLabel);
            input.AccessibleName = "Chat message";
            input.AccessibleDescription = "Enter sends. Shift+Enter adds a line. Type / for commands or @ to choose an agent.";
            input.GotFocus += delegate { hintLabel.Visible = false; };
            input.LostFocus += delegate { hintLabel.Visible = input.TextLength == 0; };
            input.TextChanged += delegate {
                hintLabel.Visible = input.TextLength == 0 && !input.Focused;
                bool first = Chat != null && !Chat.HasContent;
                AgentStore.SetDraft(Chat, input.Text);
                if (first && Chat != null && Chat.HasContent) RaiseChanged();
                UpdateCmdList();
                UpdateSend();
            };
            input.KeyDown += OnInputKey;
            input.LostFocus += delegate { BeginInvoke(new Action(() => { if (!cmdList.Focused && !input.Focused) cmdList.Visible = false; })); };
            cmdList.MouseClick += delegate { AcceptCmd(); };
            Controls.Add(cmdList);
            input.GotFocus += delegate { Activate(); };
            // While an agent works: an empty box makes this Stop; with text it steers (Claude) or queues (the others).
            send = Ui.Btn("Send", delegate { if (Busy && input.Text.Trim().Length == 0 && attachments.Count == 0) Stop(); else SendInput(); if (input.CanFocus) input.Focus(); }, true);
            send.Dock = DockStyle.Fill; send.Margin = new Padding(0);
            var cmdBtn = Ui.Btn("/", delegate { OpenCommands(); });
            cmdBtn.AutoSize = false; cmdBtn.Dock = DockStyle.Right; cmdBtn.Width = Ui.S(40); cmdBtn.Margin = new Padding(0);
            new ToolTip().SetToolTip(cmdBtn, "Commands: help, favorites, your own commands");
            var create = Ui.Btn("Files", delegate { FileRequestMenu(); });
            create.AutoSize = false; create.Dock = DockStyle.Fill; create.Margin = new Padding(0);
            // Buttons stay at the bottom right however tall the box is: [Files][/] above [Send].
            var topRow = new Panel { Dock = DockStyle.Top, Height = Ui.S(Ui.ControlHeight), BackColor = Ui.Bg };
            topRow.Controls.Add(create); topRow.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Ui.S(6), BackColor = Ui.Bg }); topRow.Controls.Add(cmdBtn);
            var btnRow = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(Ui.ControlHeight * 2 + 6), BackColor = Ui.Bg };
            btnRow.Controls.Add(send); btnRow.Controls.Add(new Panel { Dock = DockStyle.Top, Height = Ui.S(6), BackColor = Ui.Bg }); btnRow.Controls.Add(topRow);
            var rightCol = new Panel { Dock = DockStyle.Right, Width = Ui.S(138), BackColor = Ui.Bg };
            rightCol.Controls.Add(btnRow);
            new ToolTip().SetToolTip(create, "Put a text file into your message, or ask the agent to make an Excel, Word, PowerPoint, PDF or other file.\nThe answer shows a Save card; click it to save the file.");
            bottom.Controls.Add(inputCard);
            bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Ui.S(8), BackColor = Ui.Bg });
            bottom.Controls.Add(rightCol);
            // Who answers this message, in what order; and the expand button.
            strip = new TargetStrip(this) { Dock = DockStyle.Top };
            bottom.Controls.Add(strip);
            // When the "Answer:" row wraps onto more lines, the box area grows so the text box keeps its room.
            strip.Resize += delegate { if (bottom.Height < MinInputH()) bottom.Height = MinInputH(); };
            // Drag the top edge to make the box taller or shorter.
            var grip = new Panel { Dock = DockStyle.Top, Height = Ui.S(7), Cursor = Cursors.SizeNS, BackColor = Ui.Bg };
            int dragY = 0, dragH = 0; bool dragging = false;
            grip.Paint += (s, e) => { using (var b = new SolidBrush(Ui.Line)) e.Graphics.FillRectangle(b, grip.Width / 2 - Ui.S(18), Ui.S(2), Ui.S(36), Ui.S(3)); };
            grip.MouseDown += (s, e) => { dragging = true; dragY = Cursor.Position.Y; dragH = bottom.Height; };
            grip.MouseMove += (s, e) => { if (dragging) SetInputHeight(dragH + dragY - Cursor.Position.Y, false); };
            grip.MouseUp += (s, e) => { if (dragging) { dragging = false; SetInputHeight(bottom.Height, true); } };
            new ToolTip().SetToolTip(grip, "Drag to make the message box taller or shorter");
            bottom.Controls.Add(grip);
            // Context used and the account's 5-hour / weekly limits, for each agent of this chat.
            usageLine = new Label { Dock = DockStyle.Bottom, Height = Ui.S(20), ForeColor = Ui.Muted, BackColor = Ui.Bg, Font = Ui.Small, AutoEllipsis = true, UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand, Text = "" };
            usageLine.Click += delegate { using (var d = new LimitsDialog()) d.ShowDialog(FindForm()); };
            new ToolTip().SetToolTip(usageLine, "Context = how full the agent's memory of this chat is (after its latest step).\n5h / week = the account's usage limits. Click for all accounts.");
            bottom.Controls.Add(usageLine);
            if (bottom.Height < MinInputH()) bottom.Height = MinInputH();
            usageLine.VisibleChanged += delegate { if (bottom.Height < MinInputH()) bottom.Height = MinInputH(); };
            findBar = new Panel { Dock = DockStyle.Top, Height = Ui.S(34), Padding = new Padding(Ui.S(5)), Visible = false };
            findText = Ui.Search("Find in this chat"); findText.Dock = DockStyle.Fill;
            findCount = new Label { Dock = DockStyle.Right, Width = Ui.S(68), TextAlign = ContentAlignment.MiddleCenter };
            findBar.Controls.Add(findText); findBar.Controls.Add(findCount);
            foreach (string action in new[] { "Previous", "Next", "Close" })
            {
                string name = action;
                var b = Ui.Btn(name, delegate { if (name == "Close") CloseFind(); else FindText(name == "Next" ? 1 : -1); });
                b.Dock = DockStyle.Right; b.AutoSize = false; b.Width = Ui.S(name == "Previous" ? 66 : 46);
                findBar.Controls.Add(b);
            }
            var refreshFind = Ui.Debounce(findText, 150, () => { if (findBar.Visible && lastFind != findText.Text) FindText(0); });
            findText.TextChanged += delegate { refreshFind(); };
            Controls.Add(view); Controls.Add(findBar); Controls.Add(bottom); Controls.Add(header);
            checkpoint.Tick += delegate { checkpoint.Stop(); AgentStore.Save(Chat); };
            tick.Tick += delegate { if (Busy) view.InvalidateWorking(); };   // only the "working" line, not the whole chat
            view.Collab += OnCollab;
            view.Branch += message =>
            {
                var page = FindPage();
                int index = Chat.Messages.IndexOf(message);
                if (page == null || index < 0) return;
                var branch = AgentStore.CopyThrough(Chat, index + 1);
                AgentStore.Chats.Add(branch); AgentStore.Save(branch); page.OpenChatPublic(branch);
            };
            SetChat(chat);
        }

        void FileRequestMenu()
        {
            var menu = Ui.Menu(); Ui.ThemeMenu(menu);
            var attach = menu.Items.Add("Attach images or files…", null, delegate { BeginInvoke(new Action(ChooseAttachments)); });
            attach.ToolTipText = "The agent gets the file paths and can open them. Claude Code and Codex see images. Same as Ctrl+V or drag and drop.";
            var pasteImage = menu.Items.Add("Paste image from clipboard", null, delegate { if (!PasteAttachments()) App.I.Status("The clipboard has no image or files."); });
            pasteImage.Enabled = Clipboard.ContainsImage() || Clipboard.ContainsFileDropList();
            menu.Items.Add("Put a text file into my message…", null, delegate { BeginInvoke(new Action(InsertFile)); }).ToolTipText = "Copies the file's text into the message box.";
            menu.Items.Add(new ToolStripSeparator());
            var head = new ToolStripMenuItem("Ask the agent to make a file:") { Enabled = false };
            menu.Items.Add(head);
            for (int i = 0; i < ChatFiles.Extensions.Length; i++)
            {
                string ext = ChatFiles.Extensions[i];
                var item = menu.Items.Add("     " + ChatFiles.Names[i] + "  (." + ext + ")", null, delegate {
                    input.AppendText((input.TextLength == 0 ? "" : "\r\n\r\n") + ChatFiles.Request(ext) + " "); input.SelectionStart = input.TextLength; input.Focus();
                });
                item.ToolTipText = "Adds a request to your message. Write what the file should contain, then send. The answer shows a Save card.";
            }
            menu.ShowItemToolTips = true;
            // Dispose later: the click handler may still be running when the menu closes.
            menu.Closed += delegate { BeginInvoke(new Action(menu.Dispose)); }; menu.Show(Cursor.Position);
        }

        async void InsertFile()
        {
            var target = Chat;
            if (target == null) return;
            string path;
            using (var choose = new OpenFileDialog { Filter = "Text, Markdown, code and data|*.txt;*.md;*.csv;*.json;*.xml;*.yaml;*.cs;*.py;*.js;*.html;*.css;*.sql|All files|*.*" })
            {
                if (choose.ShowDialog(FindForm()) != DialogResult.OK) return;
                path = choose.FileName;
            }
            try
            {
                string text = await System.Threading.Tasks.Task.Run(() => ChatFiles.ReadAttachment(path));
                if (IsDisposed) return;
                if (target == Chat) { input.AppendText((input.TextLength == 0 ? "" : "\r\n\r\n") + text); input.Focus(); }
                else if (AgentStore.Chats.Contains(target))
                    AgentStore.SetDraft(target, target.PendingInput + (target.PendingInput.Length == 0 ? "" : "\r\n\r\n") + text);
                else MessageBox.Show(FindForm(), "The original chat was closed. Reopen it to insert the file.", "Chat files");
            }
            catch (Exception ex) { if (!IsDisposed) MessageBox.Show(FindForm(), ex.Message, "Could not insert file"); }
        }

        // ---------- attachments (Ctrl+V, drag and drop, Files menu) ----------
        string AttachDir() { return Path.Combine(AgentStore.Dir, "attachments", Chat == null ? "chat" : Chat.Id); }

        // Called on WM_PASTE: true when the clipboard held an image or files (they become attachments).
        bool PasteAttachments()
        {
            try
            {
                if (Clipboard.ContainsFileDropList())
                {
                    var list = Clipboard.GetFileDropList();
                    var paths = new string[list.Count]; list.CopyTo(paths, 0);
                    AddFiles(paths); return paths.Length > 0;
                }
                if (Clipboard.ContainsImage() && !Clipboard.ContainsText())
                {
                    using (var image = Clipboard.GetImage())
                    {
                        if (image == null) return false;
                        string dir = AttachDir(); Directory.CreateDirectory(dir);
                        string file = Path.Combine(dir, "image-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
                        image.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                        AddFiles(new[] { file });
                    }
                    return true;
                }
            }
            catch (Exception ex) { App.I.Status("Could not paste: " + ex.Message); }
            return false;
        }
        void ChooseAttachments()
        {
            using (var choose = new OpenFileDialog { Multiselect = true, Title = "Attach images or files", Filter = "All files|*.*|Images|*.png;*.jpg;*.jpeg;*.gif;*.webp;*.bmp" })
                if (choose.ShowDialog(FindForm()) == DialogResult.OK) AddFiles(choose.FileNames);
        }
        void AddFiles(IEnumerable<string> paths)
        {
            foreach (string p in paths)
                if (!string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p)) && !attachments.Contains(p, StringComparer.OrdinalIgnoreCase)) attachments.Add(p);
            if (attachments.Count > 20) { attachments.RemoveRange(20, attachments.Count - 20); App.I.Status("At most 20 attachments per message."); }
            RefreshAttachBar();
            if (input.CanFocus) input.Focus();
        }
        void RefreshAttachBar()
        {
            attachBar.SuspendLayout();
            foreach (Control c in attachBar.Controls.Cast<Control>().ToList()) c.Dispose();
            foreach (string p in attachments)
            {
                string path = p;
                string name = Path.GetFileName(path.TrimEnd('\\', '/')); if (name.Length > 28) name = name.Substring(0, 25) + "...";
                var chip = new Label { AutoSize = true, Text = (AgentRun.IsImage(path) ? "Image · " : Directory.Exists(path) ? "Folder · " : "File · ") + name + "   ×",
                    ForeColor = Ui.Text, BackColor = Ui.Bg, Font = Ui.Small, Padding = new Padding(Ui.S(6), Ui.S(3), Ui.S(6), Ui.S(3)), Margin = new Padding(0, 0, Ui.S(6), 0), Cursor = Cursors.Hand, UseMnemonic = false };
                new ToolTip().SetToolTip(chip, path + "\nClick to remove.");
                chip.Click += delegate { attachments.Remove(path); RefreshAttachBar(); };
                attachBar.Controls.Add(chip);
            }
            attachBar.Visible = attachments.Count > 0;
            attachBar.ResumeLayout();
            UpdateSend();
        }
        // The text the agent reads about the attached files (every CLI can open a path; Claude and Codex also see images).
        static string AttachNote(List<string> files)
        {
            if (files == null || files.Count == 0) return "";
            var sb = new StringBuilder("\n\n[Attached files. Open them from these paths:]");
            foreach (string f in files) sb.Append("\n- ").Append(f);
            return sb.ToString();
        }

        // ---------- send button, steer and queue ----------
        void UpdateSend()
        {
            if (send == null) return;
            bool has = input.Text.Trim().Length > 0 || attachments.Count > 0;
            string text = !Busy ? "Send" : !has ? "Stop" : run != null && run.CanSteer && !councilBusy ? "Steer" : "Queue";
            if (queued.Count > 0 && !has && Busy) text = "Stop (" + queued.Count + " queued)";
            if (send.Text != text) send.Text = text;
        }
        // While an agent works: Claude Code takes the message now (it reads it after the current tool calls);
        // the others get it as the next message when this turn ends.
        void SteerOrQueue(string text)
        {
            var files = attachments.ToList();
            string full = text + AttachNote(files);
            var r = run;
            if (files.Count == 0 && r != null && !councilBusy && r.CanSteer && r.Steer(full))
            {
                Add("user", "", full);
                AgentStore.Save(Chat);
                App.I.Status("Sent to " + AgentStore.NameOf(runAgent) + " while it works. It reads it after its current step.");
            }
            else
            {
                queued.Add(new KeyValuePair<string, List<string>>(text, files));
                App.I.Status("Queued (" + queued.Count + "). It is sent when this turn ends. Press Stop to send it now.");
            }
            input.Clear(); attachments.Clear(); RefreshAttachBar();
        }
        void SendQueued()
        {
            if (queued.Count == 0 || Busy) return;
            var all = queued.ToList(); queued.Clear();
            string text = string.Join("\n\n", all.Select(q => q.Key).Where(t => t.Length > 0));
            var files = all.SelectMany(q => q.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            nextFiles = files;
            Send(text.Length > 0 ? text : "See the attached files.");
            nextFiles = null;
        }

        // ---------- context and limits line ----------
        static string UsageKey(string chat, string agent, string account) { return chat + "|" + agent + "|" + (account ?? ""); }
        void OnUsage(AgentUsage u)
        {
            if (Chat == null) return;
            AgentUsage old;
            lock (contexts)
            {
                string key = UsageKey(Chat.Id, u.Agent, u.Account);
                if (u.Window == 0 && contexts.TryGetValue(key, out old)) u.Window = old.Window;   // keep the last known window size
                contexts[key] = u;
            }
            UpdateUsage();
        }
        void UpdateUsage()
        {
            if (usageLine == null || usageLine.IsDisposed || Chat == null) return;
            var parts = new List<string>();
            foreach (string id in Chat.Agents.Where(a => !Chat.Off.Contains(a)).Take(4))
            {
                string account = AgentAccounts.Selected(Chat, id);
                var bits = new List<string>();
                AgentUsage u;
                lock (contexts) contexts.TryGetValue(UsageKey(Chat.Id, id, account), out u);
                if (u != null && u.Used > 0)
                    bits.Add(u.Window > 0 ? "context " + Math.Min(100, (int)Math.Round(u.Used * 100.0 / u.Window)) + "% (" + Tokens(u.Used) + "/" + Tokens(u.Window) + ")" : "context " + Tokens(u.Used));
                var l = AgentLimits.Find(id, account);
                if (l != null) bits.Add("5h " + AgentLimits.Pct(l.FiveHour) + " · week " + AgentLimits.Pct(l.Weekly));
                if (bits.Count > 0) parts.Add(AgentStore.NameOf(id) + (account.Length > 0 ? " (" + account + ")" : "") + ": " + string.Join(" · ", bits));
            }
            string text = string.Join("     ", parts);
            if (usageLine.Text != text) usageLine.Text = text;
            usageLine.Visible = text.Length > 0;
        }
        static string Tokens(long n) { return n >= 1000000 ? (n / 1000000.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "M" : n >= 1000 ? (n / 1000) + "k" : n.ToString(); }
        void OnLimitsUpdated() { Ui0(UpdateUsage); }

        void Activate() { var h = Activated; if (h != null) h(this); }

        // Message box height: drag the grip or use the expand button; remembered for all panes.
        void SetInputHeight(int h, bool save)
        {
            int min = MinInputH(), max = Math.Max(min, Height - header.Height - Ui.S(80));
            bottom.Height = Math.Max(min, Math.Min(max, h));
            if (save) { Store.Settings.AgentInputHeight = (int)Math.Round(bottom.Height / Ui.Scale); Store.MarkSettings(); }
        }
        public void ToggleExpand()
        {
            bool big = bottom.Height > Height / 2;
            SetInputHeight(big ? InputHDefault() : (int)(Height * 0.62), false);
            input.Focus();
        }
        int InputHDefault() { int h = Store.Settings.AgentInputHeight; return Math.Max(MinInputH(), h > 0 && Ui.S(h) < Height / 2 ? Ui.S(h) : Ui.S(140)); }
        // Grip + "Answer:" row + the box (fits [Files][/] over [Send]) + usage line + bottom padding.
        int MinInputH()
        {
            int h = Ui.S(7) + Ui.S(Ui.ControlHeight * 2 + 6) + Ui.S(10);
            if (strip != null) h += strip.Height;
            if (usageLine != null && usageLine.Visible) h += usageLine.Height;
            return h;
        }

        // The agents that answer the next message, in order: @name at the start picks only those; else the ones turned on.
        List<string> Responders(ref string text)
        {
            var c = Chat; var pick = new List<string>();
            var m = Regex.Match(text, "^(\\s*@([\\w.-]+)[,\\s]*)+");
            if (m.Success)
            {
                foreach (Capture cap in m.Groups[2].Captures)
                {
                    string n = cap.Value.ToLowerInvariant();
                    var id = c.Agents.FirstOrDefault(a => a.ToLowerInvariant() == n || AgentStore.NameOf(a).ToLowerInvariant().Replace(" ", "").StartsWith(n));
                    if (id != null && !pick.Contains(id)) pick.Add(id);
                }
                if (pick.Count > 0) { text = text.Substring(m.Length).Trim(); return pick; }
            }
            return c.Agents.Where(a => !c.Off.Contains(a)).ToList();
        }
        void RaiseChanged() { header.Invalidate(); if (strip != null) strip.Invalidate(); var h = Changed; if (h != null) h(this); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var path = Ui.Round(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(10)))
            using (var p = new Pen(active ? Ui.Accent : Ui.Line, active ? Ui.S(2) : 1)) g.DrawPath(p, path);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); InvalidateBorder(); }
        void InvalidateBorder() { int b = Ui.S(14); Invalidate(new Rectangle(0, 0, Width, b)); Invalidate(new Rectangle(0, Height - b, Width, b)); Invalidate(new Rectangle(0, 0, b, Height)); Invalidate(new Rectangle(Width - b, 0, b, Height)); }   // only the rounded border, not the whole pane

        public void SetChat(AgentChat chat)
        {
            DetachTurn();
            if (checkpoint.Enabled) { checkpoint.Stop(); AgentStore.Save(Chat); }
            ResetTeamDesk();
            findBar.Visible = false; findText.Clear(); findCount.Text = ""; lastFind = "";
            if (Chat != null) AgentStore.SetDraft(Chat, input.Text);
            Chat = chat;
            queued.Clear(); attachments.Clear(); if (attachBar != null) RefreshAttachBar();
            input.Text = chat == null ? "" : chat.PendingInput;
            input.SelectionStart = input.TextLength;
            view.SetChat(chat);
            UpdateUsage();
            header.Invalidate();
            RaiseChanged();
        }

        string lastFind = "";
        void FindText(int direction)
        {
            if (lastFind != findText.Text) direction = 0;
            lastFind = findText.Text;
            findCount.Text = view.FindMessage(lastFind, direction);
        }
        void OpenFind() { findBar.Visible = true; findText.Focus(); findText.SelectAll(); FindText(0); }
        void CloseFind() { findBar.Visible = false; view.FindMessage("", 0); input.Focus(); }
        protected override bool ProcessCmdKey(ref Message msg, Keys keys)
        {
            if (keys == (Keys.Control | Keys.F)) { OpenFind(); return true; }
            // Chat text size: Ctrl + / Ctrl - / Ctrl 0 (also Ctrl+mouse wheel over the chat).
            if (keys == (Keys.Control | Keys.Oemplus) || keys == (Keys.Control | Keys.Add)) { ChatView.SetZoom(ChatView.Zoom + 0.1f); return true; }
            if (keys == (Keys.Control | Keys.OemMinus) || keys == (Keys.Control | Keys.Subtract)) { ChatView.SetZoom(ChatView.Zoom - 0.1f); return true; }
            if (keys == (Keys.Control | Keys.D0) || keys == (Keys.Control | Keys.NumPad0)) { ChatView.SetZoom(1f); return true; }
            if (findBar.Visible)
            {
                if (keys == Keys.Escape) { CloseFind(); return true; }
                if (keys == Keys.F3 || (findText.Focused && keys == Keys.Enter)) { FindText(1); return true; }
                if (keys == (Keys.Shift | Keys.F3) || (findText.Focused && keys == (Keys.Shift | Keys.Enter))) { FindText(-1); return true; }
            }
            return base.ProcessCmdKey(ref msg, keys);
        }

        void OnInputKey(object s, KeyEventArgs e)
        {
            if (cmdList.Visible && cmdList.Items.Count > 0)
            {
                if (e.KeyCode == Keys.Down || e.KeyCode == Keys.Up) { e.SuppressKeyPress = true; cmdList.SelectedIndex = Math.Max(0, Math.Min(cmdList.Items.Count - 1, cmdList.SelectedIndex + (e.KeyCode == Keys.Down ? 1 : -1))); return; }
                if (e.KeyCode == Keys.Tab || (e.KeyCode == Keys.Enter && !e.Shift && !input.Text.Contains(" "))) { e.SuppressKeyPress = true; AcceptCmd(); return; }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; cmdList.Visible = false; return; }
            }
            if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; SendInput(); }
            else if (e.KeyCode == Keys.Escape && Busy) { e.SuppressKeyPress = true; if (queued.Count > 0) App.I.Status("Stopped. The queued messages were dropped."); queued.Clear(); Stop(); }   // the Stop button instead sends the queue
        }
        // ---------- "/" commands ----------
        void UpdateCmdList()
        {
            string t = input.Text;
            if (!t.StartsWith("/") || t.Contains(" ") || t.Contains("\n")) { cmdList.Visible = false; return; }
            string q = t.Substring(1).ToLowerInvariant();
            var all = AgentCommands.Catalog(Chat);
            var hits = all.Where(c => c.Name.Substring(1).ToLowerInvariant().StartsWith(q)).Concat(all.Where(c => !c.Name.Substring(1).ToLowerInvariant().StartsWith(q) && (c.Name + " " + c.Desc).ToLowerInvariant().Contains(q))).Take(40).ToList();
            if (hits.Count == 0) { cmdList.Visible = false; return; }
            cmdList.Fill(hits);
            int rows = Math.Min(8, hits.Count);
            int bottomH = input.Parent.Parent.Height;
            cmdList.Bounds = new Rectangle(Ui.S(10), Height - bottomH - rows * cmdList.ItemHeight - Ui.S(4), Width - Ui.S(20), rows * cmdList.ItemHeight + 2);
            cmdList.Visible = true; cmdList.BringToFront();
        }

        void AcceptCmd()
        {
            var c = cmdList.Current; cmdList.Visible = false;
            if (c == null) return;
            bool needsArgs = c.Usage.Contains("[") || c.Usage.Contains("|") || c.Kind != "app";
            if (!needsArgs) { input.Clear(); RunCommand(c.Name, ""); return; }
            input.Text = c.Name + " "; input.SelectionStart = input.TextLength; input.Focus();
        }

        void OpenCommands()
        {
            using (var b = new CommandBrowser(Chat))
                if (b.ShowDialog(FindForm()) == DialogResult.OK && b.Picked != null) { input.Text = b.Picked; input.SelectionStart = input.TextLength; }
            input.Focus();
        }

        // App commands run here; agent commands go only to their agent; file and saved commands are expanded first.
        bool RunCommand(string name, string args)
        {
            var c = AgentCommands.Catalog(Chat).FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (c == null) return false;
            var hdr = header; var at = new Point(Ui.S(10), hdr.Height);
            switch (c.Kind == "app" ? name.ToLowerInvariant() : "")
            {
                case "/help": OpenCommands(); return true;
                case "/model": SetModelOrEffort(true, args); return true;
                case "/effort": SetModelOrEffort(false, args); return true;
                case "/mode":
                    if (args == "ask" || args == "edit" || args == "auto") { Chat.Mode = args; RaiseChanged(); AgentStore.Save(Chat); App.I.Status("Mode: " + args); }
                    else PickMode(hdr, at);
                    return true;
                case "/agents": PickAgents(hdr, at); return true;
                case "/folder": PickFolder(hdr, at); return true;
                case "/new": { var p = FindPage(); if (p != null) p.NewChatIn(this); return true; }
                case "/fresh": Chat.Sessions.Clear(); Chat.Seen.Clear(); Add("info", "", "Agents start new sessions from the next message."); AgentStore.Save(Chat); return true;
                case "/rename": if (args.Length > 0) { Chat.Title = args; RaiseChanged(); AgentStore.Save(Chat); } return true;
                case "/fav": Chat.Fav = !Chat.Fav; RaiseChanged(); AgentStore.Save(Chat); return true;
                case "/copy": App.I.CopyText(AgentStore.Markdown(Chat)); App.I.Status("Chat copied."); return true;
                case "/export": { var p = FindPage(); if (p != null) p.Export(Chat); return true; }
                case "/stop": Stop(); return true;
            }
            if (c.Kind == "app") return false;
            string only = c.Agent.Length > 0 && Chat.Agents.Contains(c.Agent) ? c.Agent : null;
            string text = c.Kind == "native" ? (name + " " + args).Trim() : AgentCommands.Expand(c, args);
            if (text.Length == 0) { App.I.Status("The command " + name + " is empty."); return true; }
            Send(text, only);
            return true;
        }

        // /model and /effort: a name applies to the agents that offer it; no name opens the menu of the first agent.
        async void SetModelOrEffort(bool model, string value)
        {
            var targets = Chat.Agents.Select(AgentStore.Def).Where(d => d != null && (model ? AgentModels.HasModels(d) : AgentModels.HasEffort(d))).ToList();
            if (targets.Count == 0) { App.I.Status("No agent in this chat lets you choose the " + (model ? "model" : "effort") + " from here."); return; }
            if (value.Length == 0) { AgentMenu(targets[0].Id, header, new Point(Ui.S(10), header.Height)); return; }
            var cline = model ? targets.FirstOrDefault(d => d.Id == "cline") : null;
            if (cline != null && value != "default")
            {
                if (targets.Count == 1 || value.IndexOf(": ", StringComparison.Ordinal) >= 0)
                {
                    string selection = AgentModels.CanonicalClineModel(value);
                    if (selection == null) { App.I.Status("Use /model provider: model for Cline."); return; }
                    var chat = Chat;
                    string previous = AgentModels.ChatModel(chat, cline.Id);
                    App.I.Status("Checking the Cline model catalog...");
                    var models = await AgentModels.LoadClineModels(cline);
                    if (IsDisposed || Chat != chat || AgentModels.ChatModel(chat, cline.Id) != previous) return;
                    if (!models.Contains(selection, StringComparer.Ordinal))
                    {
                        App.I.Status(models.Length == 0 ? "The Cline model catalog is unavailable." : "Cline model unavailable: " + selection);
                        return;
                    }
                    chat.Models[cline.Id] = selection;
                    Changed2();
                    App.I.Status("Model: " + selection);
                    return;
                }
                targets.Remove(cline);
            }
            foreach (var d in targets)
            {
                var dict = model ? Chat.Models : Chat.Efforts;
                bool known = model ? true : d.Efforts.Contains(value);
                if (known) dict[d.Id] = value == "default" ? "" : value;
            }
            RaiseChanged(); AgentStore.Save(Chat);
            App.I.Status((model ? "Model: " : "Effort: ") + value);
        }

        // An agent's chip: model, effort, remove.
        public void AgentMenu(string id, Control anchor, Point at)
        {
            var d = AgentStore.Def(id); if (d == null) return;
            var m = Ui.Menu(); Ui.ThemeMenu(m);
            m.Items.Add(new ToolStripMenuItem(d.Name) { Enabled = false });
            AgentAccounts.AddMenu(m.Items, Chat, d, Busy || AgentStore.Busy.Contains(Chat.Id), Changed2, FindForm());
            string cur;
            if (id == "cline")
            {
                var chat = Chat;
                string selected = AgentModels.ChatModel(chat, id);
                m.Items.Add("Model:  " + (selected.Length > 0 ? selected : "default"), null, delegate
                {
                    string v = TeamModelPicker.Pick(FindForm(), d, selected);
                    if (v != null && Chat == chat) { chat.Models[id] = v; if (v.Length > 0) { var mine = AgentModels.Mine(d); mine.Remove(v); mine.Insert(0, v); if (mine.Count > 20) mine.RemoveRange(20, mine.Count - 20); Store.MarkSettings(); } Changed2(); }
                });
            }
            else if (AgentModels.HasModels(d))
            {
                Chat.Models.TryGetValue(id, out cur); cur = cur ?? "";
                var mm = new ToolStripMenuItem("Model:  " + (cur.Length > 0 ? cur : "default"));
                Action<string> setModel = v => { Chat.Models[id] = v; RaiseChanged(); AgentStore.Save(Chat); };
                string defM = AgentModels.DefaultModel(d);
                mm.DropDownItems.Add(new ToolStripMenuItem(defM.Length > 0 ? "App default: " + defM : "Default (the CLI's own setting)", null, delegate { setModel(""); }) { Checked = cur.Length == 0 });
                if (cur.Length > 0) mm.DropDownItems.Add("Make \"" + cur + "\" the app default for " + d.Name + " chats", null, delegate { Store.Settings.AgentDefaultModel[id] = cur; Store.MarkSettings(); setModel(""); });
                if (defM.Length > 0) mm.DropDownItems.Add("Clear the app default (use the CLI's own model)", null, delegate { Store.Settings.AgentDefaultModel.Remove(id); Store.MarkSettings(); RaiseChanged(); });
                mm.DropDownItems.Add(new ToolStripSeparator());
                var mine = AgentModels.Mine(d);
                foreach (var name in mine.Take(40)) { string v = name; mm.DropDownItems.Add(new ToolStripMenuItem("★  " + v, null, delegate { setModel(v); }) { Checked = cur == v }); }
                if (mine.Count > 0) mm.DropDownItems.Add(new ToolStripSeparator());
                var models = AgentModels.List(d, null).Where(x => !mine.Contains(x) && !AgentModels.IsDead(d, x)).ToList();
                foreach (var name in models.Take(60)) { string v = name; mm.DropDownItems.Add(new ToolStripMenuItem(v, null, delegate { setModel(v); }) { Checked = cur == v }); }
                if (cur.Length > 0 && !models.Contains(cur)) mm.DropDownItems.Add(new ToolStripMenuItem(cur, null, delegate { setModel(cur); }) { Checked = true });
                if (AgentModels.Loading(d)) mm.DropDownItems.Add(new ToolStripMenuItem("Loading the full list from " + d.Name + "...") { Enabled = false });
                mm.DropDownItems.Add(new ToolStripSeparator());
                mm.DropDownItems.Add("Type a model name...", null, delegate { var v = Ui.Ask("Model for " + d.Name, "Model", cur, FindForm()); if (v != null) { setModel(v.Trim()); AgentModels.Remember(d, v); } });
                mm.DropDownItems.Add("Your models (paste a list)...", null, delegate
                {
                    var v = AskLines.Show("Your models for " + d.Name, "One model per line. They are shown first (★) in this menu.", string.Join("\r\n", AgentModels.Mine(d)), FindForm());
                    if (v == null) return;
                    var l = AgentModels.Mine(d); l.Clear();
                    foreach (var line in v.Replace("\r", "").Split(new[] { '\n' }).Select(x => x.Trim()).Where(x => x.Length > 0)) if (!l.Contains(line)) l.Add(line);
                    Store.MarkSettings();
                });
                if (!string.IsNullOrEmpty(d.ModelsCmd)) mm.DropDownItems.Add("Reload the list from " + d.Name, null, delegate { AgentModels.Forget(d); AgentModels.List(d, () => App.I.Status(d.Name + ": model list loaded.")); });
                m.Items.Add(mm);
            }
            else m.Items.Add(new ToolStripMenuItem("Model: set in " + d.Name + "'s own settings") { Enabled = false });
            if (AgentModels.HasEffort(d))
            {
                Chat.Efforts.TryGetValue(id, out cur); cur = cur ?? "";
                var em = new ToolStripMenuItem("Effort:  " + (cur.Length > 0 ? cur : "default"));
                Action<string> setEffort = v => { Chat.Efforts[id] = v; RaiseChanged(); AgentStore.Save(Chat); };
                string defE = AgentModels.DefaultEffort(d);
                em.DropDownItems.Add(new ToolStripMenuItem(defE.Length > 0 ? "App default: " + defE : "Default", null, delegate { setEffort(""); }) { Checked = cur.Length == 0 });
                if (cur.Length > 0) em.DropDownItems.Add("Make \"" + cur + "\" the app default", null, delegate { Store.Settings.AgentDefaultEffort[id] = cur; Store.MarkSettings(); setEffort(""); });
                foreach (var lv in d.Efforts) { string v = lv; em.DropDownItems.Add(new ToolStripMenuItem(v, null, delegate { setEffort(v); }) { Checked = cur == v }); }
                m.Items.Add(em);
            }
            m.Items.Add(new ToolStripSeparator());
            int idx = Chat.Agents.IndexOf(id);
            m.Items.Add(new ToolStripMenuItem(Chat.Off.Contains(id) ? "Answers: off (click to turn on)" : "Answers: on (click to turn off)", null, delegate { ToggleOff(id); }));
            if (idx > 0) m.Items.Add("Answer earlier (move left)", null, delegate { MoveAgent(id, -1); });
            if (idx >= 0 && idx < Chat.Agents.Count - 1) m.Items.Add("Answer later (move right)", null, delegate { MoveAgent(id, 1); });
            if (Chat.Agents.Count > 1) m.Items.Add("Only " + d.Name + " answers", null, delegate { Chat.Off.Clear(); Chat.Off.AddRange(Chat.Agents.Where(a => a != id)); Changed2(); });
            if (Chat.Agents.Count > 1) m.Items.Add("Remove " + d.Name + " from this chat", null, delegate { if (!Busy) { Chat.Agents.Remove(id); Chat.Off.Remove(id); Changed2(); } });
            m.Items.Add("Add or remove agents...", null, delegate { PickAgents(anchor, at); });
            m.Show(anchor, at);
            // Start loading the live model list now, so it is there next time.
            if (id != "cline" && AgentModels.HasModels(d)) AgentModels.List(d, null);
        }

        public void ToggleOff(string id) { if (!Chat.Off.Remove(id)) Chat.Off.Add(id); Changed2(); }

        // The chosen model no longer exists: switch to the replacement the error names, else to the CLI's default.
        void ModelGone(string agentId, CouncilMember member, string text)
        {
            var d = AgentStore.Def(agentId); if (d == null) return;
            string cur;
            if (member != null) cur = member.Model; else Chat.Models.TryGetValue(agentId, out cur);
            if (string.IsNullOrEmpty(cur)) { Add("info", "", d.Name + ": its default model is not available. Click the " + d.Name + " chip > Model and pick another one (or add yours with \"Your models\")."); return; }
            string repl = AgentModels.Retire(d, cur, text);
            if (member != null) member.Model = repl; else Chat.Models[agentId] = repl;
            Add("info", "", d.Name + ": the model \"" + cur + "\" is no longer available. " + (repl.Length > 0
                ? "This chat now uses its replacement \"" + repl + "\" (also added to your models). Send your message again."
                : "This chat now uses " + d.Name + "'s default model. Pick another one in the " + d.Name + " chip if you like."));
            RaiseChanged(); AgentStore.Save(Chat);
        }
        public void MoveAgent(string id, int d)
        {
            int i = Chat.Agents.IndexOf(id), j = i + d;
            if (i < 0 || j < 0 || j >= Chat.Agents.Count || Busy) return;
            Chat.Agents.RemoveAt(i); Chat.Agents.Insert(j, id); Changed2();
        }
        public void ToggleSeparate() { Chat.Separate = !Chat.Separate; Changed2(); App.I.Status(Chat.Separate ? "Separate answers: each agent answers only your message." : "Shared answers: each agent also sees the answers before it."); }
        public void Changed2() { RaiseChanged(); strip.Invalidate(); view.Invalidate(); AgentStore.Save(Chat); }

        public void InsertText(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            string cur = input.Text;
            input.Text = cur.Length == 0 ? text : cur.TrimEnd() + "\r\n\r\n" + text;
            input.SelectionStart = input.TextLength;
            FocusInput();
        }
        void SendInput()
        {
            string text = input.Text.Trim();
            if (text.StartsWith("/") && !Busy)
            {
                int sp = text.IndexOfAny(new[] { ' ', '\n' });
                string name = sp < 0 ? text : text.Substring(0, sp), args = sp < 0 ? "" : text.Substring(sp + 1).Trim();
                if (RunCommand(name, args)) { input.Clear(); cmdList.Visible = false; return; }
            }
            if (Busy && (text.Length > 0 || attachments.Count > 0)) { SteerOrQueue(text); UpdateSend(); return; }
            if (text.Length == 0 && attachments.Count > 0) text = "See the attached files.";
            if (text.Length > 0 && OutgoingFilter != null) text = OutgoingFilter(text);
            if (text.Length == 0 || Busy || AgentStore.Busy.Contains(Chat.Id)) { if (Chat != null && AgentStore.Busy.Contains(Chat.Id)) App.I.Status("This chat is being answered through MCP. Wait for it to finish."); return; }
            int countBeforeSend = Chat.Messages.Count;
            nextFiles = attachments.ToList();
            Send(text);
            nextFiles = null;
            if (Chat.Messages.Skip(countBeforeSend).Any(m => m.Role == "user")) { input.Clear(); attachments.Clear(); RefreshAttachBar(); }
            strip.Invalidate();
        }

        // Adds your message and lets every agent of the chat answer in turn.
        public void Send(string text) { Send(text, null); }
        public void Send(string text, string onlyAgent)
        {
            if (Busy || string.IsNullOrWhiteSpace(text)) return;
            var c = Chat;
            if (AgentStore.Busy.Contains(c.Id)) { App.I.Status("This chat is being answered through MCP. Wait for it to finish."); return; }
            if (c.Council && onlyAgent == null) { SendCouncil(text); return; }
            if (c.Agents.Count == 0) c.Agents.Add(AgentStore.Defs[0].Id);
            var who = onlyAgent != null ? new List<string> { onlyAgent } : Responders(ref text);
            if (who.Count == 0) { App.I.Status("No agent is turned on to answer. Click an agent above the message box to turn it on."); return; }
            if (string.IsNullOrWhiteSpace(text)) return;
            ProjectFolderFromMessage(c, text);
            if (c.Folder.Length == 0 || !Directory.Exists(c.Folder))
            {
                var recent = MetaStore.Recent("folders", 1).FirstOrDefault();
                c.Folder = recent != null && Directory.Exists(recent.Id) ? recent.Id : Store.Settings.TermRecent.FirstOrDefault(Directory.Exists) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            if (c.Title.Length == 0) c.Title = ChatView.ShownText(text).Replace("\r", " ").Replace("\n", " ").Trim();
            if (c.Title.Length > 70) c.Title = c.Title.Substring(0, 70) + "...";
            if (!AgentStore.Chats.Contains(c)) AgentStore.Chats.Add(c);
            AddUser(text);
            AgentStore.Save(c);
            MetaStore.Touch("folders", c.Folder);
            queue.Clear();
            retried.Clear();
            fallbackTried.Clear(); fallbackAccountOverride = null; fallbackModelOverride = null;
            foreach (var a in who) queue.Enqueue(a);
            AgentStore.Busy.Add(c.Id);
            send.Text = "Stop";
            tick.Start();
            RunNext();
        }

        // Your message, with the attachments chosen for it (nextFiles) listed at the end so every agent can open them.
        void AddUser(string text)
        {
            var files = nextFiles != null && nextFiles.Count > 0 ? nextFiles.ToList() : null;
            Add("user", "", text + AttachNote(files));
            Chat.Messages[Chat.Messages.Count - 1].Files = files;
        }
        // The attachments of the newest user message (for --image / --add-dir).
        List<string> LatestFiles()
        {
            for (int i = Chat.Messages.Count - 1; i >= 0; i--)
                if (Chat.Messages[i].Role == "user") return Chat.Messages[i].Files == null ? new List<string>() : Chat.Messages[i].Files.Where(f => File.Exists(f) || Directory.Exists(f)).ToList();
            return new List<string>();
        }
        void Add(string role, string agent, string text, string label = "")
        {
            Chat.Messages.Add(new AgentMsg { Role = role, Agent = agent ?? "", Label = label, Text = text ?? "", Time = Store.Now() });
            Chat.Updated = Store.Now();
            if (role != "user" && !checkpoint.Enabled) checkpoint.Start();
            view.Relayout(role == "user");
        }

        // What an agent has not seen yet: your new message, plus what the other agents answered since its last turn.
        string BuildPrompt(string agentId) { return AgentStore.PromptFor(Chat, agentId); }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); AgentStore.ChatUpdated += OnChatUpdated; AgentLimits.Updated += OnLimitsUpdated; ChatView.ZoomChanged += OnZoom; UpdateUsage(); }
        protected override void OnHandleDestroyed(EventArgs e) { AgentStore.ChatUpdated -= OnChatUpdated; AgentLimits.Updated -= OnLimitsUpdated; ChatView.ZoomChanged -= OnZoom; base.OnHandleDestroyed(e); }
        // The chat was answered elsewhere (MCP agent_ask): show the new messages.
        void OnChatUpdated(AgentChat c) { if (c == Chat && run == null) { view.Relayout(true); RaiseChanged(); } }

        void RunNext()
        {
            if (queue.Count == 0) { Done(); return; }
            string id = queue.Dequeue();
            var def = AgentStore.Def(id);
            if (def == null) { Add("error", id, "Unknown agent \"" + id + "\" (not in agents.json)."); RunNext(); return; }
            string prompt = BuildPrompt(id);
            if (Chat.Web) prompt = AgentRun.WebNote + prompt;
            var r = new AgentRun();
            if (fallbackAccountOverride != null) { r.AccountOverride = fallbackAccountOverride; fallbackAccountOverride = null; }
            if (fallbackModelOverride != null) { r.ModelOverride = fallbackModelOverride; fallbackModelOverride = null; }
            r.Attach = LatestFiles();
            r.Usage += u => Ui0(() => { if (r == run) OnUsage(u); });
            runAgent = id; run = r;
            stopRequested = false;
            bool gotText = false, networkFailure = false;
            string lastErr = null;
            int stepSeq = 0;
            int turnIdx = Chat != null && Chat.Messages != null ? Chat.Messages.Count : 0;
            view.Working = def.Name + " is working"; view.WorkingSince = Store.Now(); view.LastTool = null; view.Relayout(false);
            r.Event += (kind, text) => Ui0(() =>
            {
                if (r != run) return;
                if (kind == "session") { Chat.Sessions[r.ActiveSessionKey] = text; return; }
                if (kind == "tool")
                {
                    if (text == "system message" || string.IsNullOrWhiteSpace(text)) return;
                    view.LastTool = text; Add("tool", id, text);
                    if (AssistantHarness.IsAssistant(Chat))
                    {
                        string cid = Chat.Id; int sIdx = ++stepSeq; string toolLine = text;
                        ThreadPool.QueueUserWorkItem(delegate { try { SqliteVault.RecordStep(cid, turnIdx, sIdx, "tool_call", id, toolLine, Store.Now()); } catch (Exception) { } });
                    }
                    return;
                }
                if (kind == "text") gotText = true;
                if (kind == "error") lastErr = text;
                Add(kind == "text" ? "agent" : kind, id, text);
                if (kind == "text" && Chat.Messages.Count > 0) Chat.Messages[Chat.Messages.Count - 1].Model = r.UsedLabel;
                if (kind == "error" && text != null && (text.Contains("routing discovery timed out") || text.Contains("account/read failed"))) networkFailure = true;
                if (AgentModels.IsModelGone(text)) ModelGone(id, null, text);
                else if (text != null && (text.Contains("headless mode cannot prompt") || text.Contains("--dangerously-skip-permissions")))
                    Add("info", "", AgentStore.NameOf(id) + " is not allowed to run commands in " + (Chat.Mode == "ask" ? "Ask" : "Edit") + " mode. To let it, click the mode chip in the header and choose Full auto (only in folders you trust).");
            });
            r.Exited += code => Ui0(() =>
            {
                if (r != run) return;
                if (gotText) Chat.Seen[r.ActiveSessionKey] = Chat.Messages.Count;
                string usedAccount = r.Account ?? "";
                string usedModel = r.ModelOverride;
                if (string.IsNullOrEmpty(usedModel) && Chat.Models != null) Chat.Models.TryGetValue(id, out usedModel);
                run = null; runAgent = null;
                AgentStore.Save(Chat);
                if (!stopRequested && !gotText && !string.IsNullOrEmpty(lastErr) && AgentFallback.IsRetryableError(lastErr) && !fallbackTried.Contains(id))
                {
                    string nextAcc, nextModel;
                    if (AgentFallback.PickAlternate(def, Chat, usedAccount, usedModel, out nextAcc, out nextModel))
                    {
                        fallbackTried.Add(id);
                        fallbackAccountOverride = nextAcc;
                        fallbackModelOverride = nextModel;
                        string targetDesc = nextAcc != null ? ("account \"" + (nextAcc.Length == 0 ? "CLI default" : nextAcc) + "\"") : ("model \"" + nextModel + "\"");
                        App.Log("Auto-fallback for " + def.Name + ": switching to " + targetDesc);
                        Add("info", "", def.Name + " hit a rate/transient limit. Automatically retrying once on " + targetDesc + "...");
                        var rest = queue.ToList(); queue.Clear(); queue.Enqueue(id); foreach (var q in rest) queue.Enqueue(q);
                        RunNext();
                        return;
                    }
                }
                if (!stopRequested && !gotText && networkFailure && retried.Add(id))
                {
                    Add("info", "", AgentStore.NameOf(id) + " could not reach its server in time. Trying once more...");
                    var rest = queue.ToList(); queue.Clear(); queue.Enqueue(id); foreach (var q in rest) queue.Enqueue(q);
                }
                RunNext();
            });
            string err;
            if (!r.Start(def, Chat, prompt, out err)) { run = null; runAgent = null; Add("error", id, err); RunNext(); return; }
            MetaStore.Touch("agents", id);
            RaiseChanged();
        }
        void Done()
        {
            if (Chat != null) AgentStore.Busy.Remove(Chat.Id);
            runAgent = null; run = null;
            view.Working = null; view.LastTool = null; view.Relayout(false);
            send.Text = "Send"; tick.Stop(); checkpoint.Stop();
            AgentStore.Save(Chat);
            ProjectSync.AgentTurnCompleted();
            RaiseChanged();
            UpdateUsage();
            // Messages typed while the agents worked go out now, as one message.
            if (queued.Count > 0) { BeginInvoke(new Action(() => { SendQueued(); UpdateSend(); })); return; }
            UpdateSend();
            var f = FindForm();
            if (f != null && !f.ContainsFocus) App.I.Balloon("Agents", (Chat.Title.Length > 0 ? Chat.Title : "Chat") + ": answered.");
        }
        // ---------- model council ----------
        // A new chat that names one project ("fix the HERDR launcher") starts in that project's folder.
        void ProjectFolderFromMessage(AgentChat c, string text)
        {
            if (!Projects.AutoFolder(c, text)) return;
            MetaStore.Touch("folders", c.Folder);
            if (App.I != null) App.I.Status("Project: " + Path.GetFileName(c.Folder) + " (" + c.Folder + ")");
            RaiseChanged(); view.Invalidate();
        }
        void EnsureChat(string text)
        {
            var c = Chat;
            ProjectFolderFromMessage(c, text);
            if (c.Folder.Length == 0 || !Directory.Exists(c.Folder))
            {
                var recent = MetaStore.Recent("folders", 1).FirstOrDefault();
                c.Folder = recent != null && Directory.Exists(recent.Id) ? recent.Id : Store.Settings.TermRecent.FirstOrDefault(Directory.Exists) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
            if (c.Title.Length == 0) c.Title = ChatView.ShownText(text).Replace("\r", " ").Replace("\n", " ").Trim();
            if (c.Title.Length > 70) c.Title = c.Title.Substring(0, 70) + "...";
            if (!AgentStore.Chats.Contains(c)) AgentStore.Chats.Add(c);
        }

        void SendCouncil(string text)
        {
            var c = Chat;
            var members = c.Members.Where(m => !m.Off && AgentStore.Def(m.Agent) != null).ToList();
            if (members.Count == 0) { App.I.Status("No council member is turned on. Click the council chip to set it up."); EditCouncil(); return; }
            if (c.LeaderTeam && members.Count < 2) { App.I.Status("Choose a leader and at least one worker."); EditCouncil(); return; }
            EnsureChat(text);
            AddUser(text);
            AgentStore.Save(c);
            MetaStore.Touch("folders", c.Folder);
            AgentStore.Busy.Add(c.Id); councilBusy = true;
            send.Text = "Stop"; tick.Start();
            if (c.LeaderTeam) StartLeaderTeam(members, text);
            else CouncilRound(members, text, new Dictionary<string, string>(), 0, Math.Max(0, Math.Min(4, c.Rounds)));
            RaiseChanged();
        }

        // Round 0: everyone answers alone (all at the same time). Rounds 1..n: each reads the others and improves. Then the verdict.
        void CouncilRound(List<CouncilMember> members, string q, Dictionary<string, string> last, int round, int total)
        {
            if (!councilBusy) return;
            if (round > total || (round > 0 && members.Count < 2)) { CouncilVerdict(members, q, last); return; }
            Add("info", "", round == 0 ? "Council · everyone answers on their own" : "Council · discussion round " + round + " of " + total);
            var snapshot = new Dictionary<string, string>(last);
            int pending = members.Count;
            view.Working = "Council: " + members.Count + " members thinking"; view.WorkingSince = Store.Now(); view.Relayout(false);
            foreach (var m in members)
            {
                var mm = m;
                string prompt = round == 0 ? Council.FirstRound(mm, Chat, q) : Council.Discussion(mm, Chat, q, snapshot, round);
                if (round == 0 && Chat.BranchPrefix > 0 && !Chat.Sessions.ContainsKey(AgentAccounts.Session("council:" + mm.Key, string.IsNullOrEmpty(mm.Account) ? AgentAccounts.Selected(Chat, mm.Agent) : mm.Account)))
                    prompt = AgentStore.History(Chat, mm.Agent, Chat.BranchPrefix) + prompt;
                if (Chat.Web) prompt = AgentRun.WebNote + prompt;
                StartMember(mm, prompt, (round == 0 ? "" : "Round " + round + " · ") + mm.Label, answer =>
                {
                    if (!string.IsNullOrWhiteSpace(answer)) last[mm.Key] = answer;
                    else if (last.ContainsKey(mm.Key)) Add("info", "", mm.Label + " did not finish this round. The earlier answer is retained.");
                    pending--;
                    view.Working = "Council · " + (members.Count - pending) + " of " + members.Count + " finished";
                    view.InvalidateWorking();
                    if (pending == 0)
                    {
                        var respondents = members.Where(member => last.ContainsKey(member.Key)).ToList();
                        if (respondents.Count < members.Count)
                            Add("info", "", "No answer from " + string.Join(", ", members.Except(respondents).Select(member => member.Label)) + ".");
                        if (respondents.Count < 2) CouncilVerdict(respondents, q, last);
                        else CouncilRound(respondents, q, last, round + 1, total);
                    }
                });
            }
        }

        void CouncilVerdict(List<CouncilMember> members, string q, Dictionary<string, string> last)
        {
            if (!councilBusy) return;
            if (members.Count < 2 || last.Count == 0)
            {
                Add("info", "", last.Count == 0 ? "Council finished without an answer." : "Only " + members[0].Label + " answered. See the individual response above.");
                CouncilDone(); return;
            }
            var chair = members.FirstOrDefault(m => m.Key == Chat.Chair) ?? members[0];
            Add("info", "", "Council · verdict by " + chair.Label);
            view.Working = "Writing the verdict"; view.WorkingSince = Store.Now(); view.Relayout(false);
            StartMember(chair, AgentStore.DocumentPrompt(Chat, Council.Verdict(Chat, q, last)), "Verdict · " + chair.Label, a =>
            {
                if (string.IsNullOrWhiteSpace(a)) Add("info", "", "The chair could not finish the verdict. The member answers are available above.");
                CouncilDone();
            });
        }

        void StartMember(CouncilMember m, string prompt, string label, Action<string> done, TeamWorker worker = null, string teamSession = null, bool hideReply = false)
        {
            var d = AgentStore.Def(m.Agent);
            var r = new AgentRun { ModelOverride = m.Model ?? "", EffortOverride = m.Effort ?? "", AccountOverride = string.IsNullOrEmpty(m.Account) ? null : m.Account, SessionKey = teamSession ?? ("council:" + m.Key + (label.StartsWith("Verdict") ? ":chair" : "")) };
            var answer = new StringBuilder();
            bool failed = false;
            r.Attach = LatestFiles();
            r.Usage += u => Ui0(() => { if (councilRuns.Contains(r)) OnUsage(u); });
            councilRuns.Add(r);
            if (worker != null) { worker.Run = r; worker.ClearLive(); r.PlainLine = worker.LiveLine; }
            r.Event += (kind, t) => Ui0(() =>
            {
                if (!councilRuns.Contains(r)) return;
                if (kind == "session") { Chat.Sessions[r.ActiveSessionKey] = t; return; }
                if (worker != null) worker.Append(kind, t);
                if (kind == "tool") { view.LastTool = m.Label + ": " + t; view.InvalidateWorking(); return; }   // many members: keep the transcript readable
                if (kind == "text") { answer.Append(t).Append('\n'); if (hideReply) return; }
                if (kind == "error") failed = true;
                if (AgentModels.IsModelGone(t)) ModelGone(m.Agent, m, t);
                Chat.Messages.Add(new AgentMsg { Role = kind == "text" ? "agent" : kind, Agent = m.Agent, Label = label, Text = t ?? "", Time = Store.Now(), Model = kind == "text" ? r.UsedLabel : "" });
                Chat.Updated = Store.Now();
                view.Relayout(false);
            });
            r.Exited += code => Ui0(() =>
            {
                if (!councilRuns.Remove(r)) return;
                AgentStore.Save(Chat);
                done(code == 0 && !failed ? answer.ToString().Trim() : null);
            });
            string err = "Unknown agent";
            string runPrompt = AssistantHarness.IsAssistant(Chat) ? AssistantHarness.WrapTeamPromptLean(Chat, prompt, worker != null) : prompt;
            if (d == null || !r.Start(d, Chat, runPrompt, out err)) { councilRuns.Remove(r); Add("error", m.Agent, m.Label + ": " + err); done(null); return; }
            MetaStore.Touch("agents", m.Agent);
        }

        void CouncilDone()
        {
            if (!councilBusy) return;
            councilBusy = false; councilRuns.Clear();
            Done();
        }

        public void SetAssistantMode(string mode)
        {
            if (Chat == null) return;
            if (Busy) { if (App.I != null) App.I.Status("Wait for the current turn to finish before changing mode."); return; }
            mode = (mode ?? "solo").Trim().ToLowerInvariant();
            if (mode == "solo")
            {
                Chat.Council = false;
                Chat.LeaderTeam = false;
            }
            else if (mode == "council" || mode == "leader")
            {
                if (Chat.Members == null) Chat.Members = new List<CouncilMember>();
                if (Chat.Members.Count == 0) Chat.Members.AddRange(Council.Starter());
                if (mode == "leader")
                {
                    var activeMembers = Chat.Members.Where(m => !m.Off && AgentStore.Def(m.Agent) != null).ToList();
                    if (activeMembers.Count == 1)
                        Chat.Members.Add(new CouncilMember { Agent = activeMembers[0].Agent, Role = "Engineer" });
                }
                Chat.Council = true;
                Chat.LeaderTeam = mode == "leader";
            }
            else return;
            header.Invalidate();
            if (strip != null) strip.Invalidate();
            view.Invalidate();
            AgentStore.Save(Chat);
            RaiseChanged();
        }

        public void EditCouncil() { ConfigureTeam(Chat.LeaderTeam); }
        public void ConfigureTeam(bool leader)
        {
            if (councilBusy) { App.I.Status("Council settings are available when this turn finishes."); return; }
            using (var dlg = new CouncilDialog(Chat, leader))
                if (dlg.ShowDialog(FindForm()) == DialogResult.OK) { RaiseChanged(); strip.Invalidate(); view.Invalidate(); AgentStore.Save(Chat); }
        }

        // ---------- collaboration from a message ----------
        void OnCollab(string kind, string text)
        {
            if (kind == "edit")
            {
                if (input.TextLength > 0) input.AppendText(Environment.NewLine + Environment.NewLine);
                int start = input.TextLength;
                input.AppendText(text); input.Select(start, input.TextLength - start); input.Focus();
            }
            else if (kind == "quote")
            {
                string q = string.Join("\n", text.Replace("\r", "").Split('\n').Take(40).Select(l => "> " + l));
                input.Text = q + "\n\n" + input.Text; input.SelectionStart = input.TextLength; input.Focus();
            }
            else if (kind == "ask")
            {
                var m = Ui.Menu(); Ui.ThemeMenu(m);
                foreach (var d in AgentStore.Defs)
                {
                    var dd = d;
                    m.Items.Add(dd.Name + (Chat.Agents.Contains(dd.Id) ? "" : "  (adds it to this chat)"), Ui.Swatch(AgentStore.ColorOf(dd.Id), Ui.S(12)), delegate
                    {
                        if (Busy) return;
                        if (!Chat.Agents.Contains(dd.Id)) { Chat.Agents.Add(dd.Id); Chat.Off.Add(dd.Id); }
                        Send("Please review this answer from the chat. Say what is right, what is wrong, and what you would do instead:\n\n" + text, dd.Id);
                    });
                }
                m.Show(Cursor.Position);
            }
            else if (kind == "panes") { var p = FindPage(); if (p != null) p.SendToOthers(this, "Here is an answer from another chat. Read it and tell me what you think, then continue with your own view:\n\n" + text); }
        }
        public bool IsEmpty { get { return Chat == null || !Chat.HasContent; } }

        public void Stop()
        {
            if (councilBusy)
            {
                CancelTeamTurn();
                councilBusy = false;
                foreach (var cr in councilRuns.ToList()) { var x = cr; ThreadPool.QueueUserWorkItem(delegate { try { x.Stop(); } catch { } }); }
                councilRuns.Clear();
                Done();
                return;
            }
            queue.Clear();
            stopRequested = true;
            var r = run;
            if (r != null) ThreadPool.QueueUserWorkItem(delegate { r.Stop(); });
            else Done();
        }
        void DetachTurn(bool waitForStop = false)
        {
            if (!Busy) return;
            var runs = councilRuns.ToList();
            if (run != null) runs.Add(run);
            run = null; runAgent = null;
            councilRuns.Clear();
            councilBusy = false;
            queue.Clear();
            tick.Stop();
            view.Working = null;
            view.LastTool = null;
            if (Chat != null) { AgentStore.Busy.Remove(Chat.Id); AgentStore.Save(Chat); }
            foreach (var agent in runs)
            {
                if (waitForStop) { try { agent.Stop(); } catch { } }
                else ThreadPool.QueueUserWorkItem(delegate { try { agent.Stop(); } catch { } });
            }
        }

        void Ui0(Action a) { try { if (!IsDisposed && IsHandleCreated) BeginInvoke(a); } catch { } }

        public void FocusInput() { input.Focus(); }
        // Hosts (the Markdown page) can add context to every message you send, and send text themselves.
        public Func<string, string> OutgoingFilter;
        public void SendText(string text) { if (Busy || string.IsNullOrWhiteSpace(text)) return; input.Text = text; SendInput(); }
        public string LastAnswer { get { var m = Chat == null ? null : Chat.Messages.LastOrDefault(x => x.Role == "agent"); return m == null ? "" : m.Text; } }
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DetachTurn(true);
                if (checkpoint.Enabled) AgentStore.Save(Chat);
                checkpoint.Dispose();
                ResetTeamDesk();
                tick.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------- header actions ----------
        public void PickAgents(Control anchor, Point at)
        {
            var m = Ui.Menu(); Ui.ThemeMenu(m);
            foreach (var d in AgentStore.Defs)
            {
                string id = d.Id; string f, pre; bool installed = AgentRun.Resolve(d.Exe, out f, out pre);
                var item = new ToolStripMenuItem(d.Name + (installed ? "" : "   (not installed)"), Ui.Swatch(AgentStore.ColorOf(id), Ui.S(12))) { Checked = Chat.Agents.Contains(id), CheckOnClick = false };
                item.Click += delegate
                {
                    if (Busy) return;
                    if (Chat.Agents.Contains(id)) { if (Chat.Agents.Count > 1) Chat.Agents.Remove(id); }
                    else Chat.Agents.Add(id);
                    view.Invalidate(); RaiseChanged(); AgentStore.Save(Chat);
                };
                m.Items.Add(item);
            }
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Click to add or remove an agent. Several answer in turn.").Enabled = false;
            m.Items.Add("Edit the agent list (agents.json)...", null, delegate { try { Directory.CreateDirectory(AgentStore.Dir); var unused = AgentStore.Defs; Process.Start("notepad.exe", Quote(AgentStore.DefsFile)); } catch { } });
            m.Items.Add("Reload the agent list", null, delegate { AgentStore.ReloadDefs(); RaiseChanged(); });
            m.Show(anchor, at);
        }
        static string Quote(string s) { return "\"" + s + "\""; }

        public void PickFolder(Control anchor, Point at)
        {
            var m = Ui.Menu(); Ui.ThemeMenu(m);
            Action<string> use = p => { Chat.Folder = p; MetaStore.Touch("folders", p); if (Chat.Messages.Count > 0) { Chat.Sessions.Clear(); Add("info", "", "Folder changed to " + p + ". Agents start new sessions there."); } RaiseChanged(); view.Invalidate(); };
            var favs = MetaStore.Favorites("folders");
            foreach (var f in favs.Take(15)) { string p = f.Id; m.Items.Add("★  " + MetaStore.DisplayName(f) + "   " + p, null, delegate { use(p); }); }
            var rec = MetaStore.Recent("folders", 12).Where(x => !x.Fav).ToList();
            if (favs.Count > 0 && rec.Count > 0) m.Items.Add(new ToolStripSeparator());
            foreach (var f in rec) { string p = f.Id; m.Items.Add(MetaStore.DisplayName(f) + "   " + p, null, delegate { use(p); }); }
            if (m.Items.Count > 0) m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Browse...", null, delegate
            {
                using (var d = new FolderBrowserDialog { SelectedPath = Directory.Exists(Chat.Folder) ? Chat.Folder : "" })
                    if (d.ShowDialog(FindForm()) == DialogResult.OK) use(d.SelectedPath);
            });
            if (Directory.Exists(Chat.Folder))
            {
                string cf = Chat.Folder;
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Open in Explorer page", null, delegate { App.I.OpenInExplorerPage(cf); });
                Term.AddMenu(m.Items, () => cf);
            }
            m.Show(anchor, at);
        }

        public void PickMode(Control anchor, Point at)
        {
            var m = Ui.Menu(); Ui.ThemeMenu(m);
            foreach (var o in new[] { new[] { "ask", "Ask / plan only: agents read and answer, no edits" }, new[] { "edit", "Edit: agents may change files in the folder" }, new[] { "auto", "Full auto: no permission checks (only in folders you trust)" } })
            {
                string k = o[0];
                m.Items.Add(new ToolStripMenuItem(o[1], null, delegate { Chat.Mode = k; RaiseChanged(); AgentStore.Save(Chat); }) { Checked = Chat.Mode == k });
            }
            m.Show(anchor, at);
        }

        // Outside the Agents page (the Assistant) the host says how to start a new chat here.
        public Action NewChatRequested;
        void NewHere(AgentsPage page) { if (page != null) page.NewChatIn(this); else if (NewChatRequested != null) NewChatRequested(); }
        public void ChatMenu(Control anchor, Point at, AgentsPage page)
        {
            var m = Ui.Menu(); Ui.ThemeMenu(m);
            m.Items.Add("New chat in this pane", null, delegate { NewHere(page); });
            m.Items.Add("Find in this chat  (Ctrl+F)", null, delegate { OpenFind(); });
            if (Chat.Council || Chat.Messages.Any(x => x.Label.StartsWith("Verdict · ", StringComparison.Ordinal)))
                m.Items.Add("Jump to latest verdict", null, delegate { view.JumpToVerdict(); });
            m.Items.Add("Rename chat...", null, delegate { var v = Ui.Ask("Chat name", "Name", Chat.Title, FindForm()); if (v != null) { Chat.Title = v.Trim(); RaiseChanged(); AgentStore.Save(Chat); } });
            m.Items.Add(Chat.Fav ? "Remove from favorites" : "Add to favorites", null, delegate { Chat.Fav = !Chat.Fav; RaiseChanged(); AgentStore.Save(Chat); });
            m.Items.Add("Copy chat as Markdown", null, delegate { App.I.CopyText(AgentStore.Markdown(Chat)); });
            if (page != null) m.Items.Add("Export chat...", null, delegate { page.Export(Chat); });
            m.Items.Add("Start fresh sessions (agents forget earlier turns)", null, delegate { Chat.Sessions.Clear(); Chat.Seen.Clear(); Add("info", "", "Agents start new sessions from the next message."); AgentStore.Save(Chat); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem(Chat.Council ? "Model council: on (click to turn off)" : "Model council: turn on", null, delegate { if (!Chat.Council && Chat.Members.Count == 0) EditCouncil(); else { Chat.Council = !Chat.Council; RaiseChanged(); AgentStore.Save(Chat); view.Invalidate(); } }) { Checked = Chat.Council });
            m.Items.Add("Team settings…", null, delegate { EditCouncil(); });
            if (Chat.LeaderTeam) m.Items.Add("Leader workspace…", null, delegate { OpenLeaderTeam(); });
            m.Items.Add(new ToolStripSeparator());
            var lastUser = Chat.Messages.LastOrDefault(x => x.Role == "user");
            var lastAnswer = Chat.Messages.LastOrDefault(x => x.Role == "agent");
            if (lastUser != null) m.Items.Add("Ask the last question again", null, delegate { if (!Busy) Send(lastUser.Text); });
            if (lastAnswer != null)
            {
                m.Items.Add("Copy the last answer", null, delegate { App.I.CopyText(lastAnswer.Text); App.I.Status("Answer copied."); });
                m.Items.Add("Send the last answer to the other panes", null, delegate { OnCollab("panes", lastAnswer.Text); });
                m.Items.Add("Ask another agent about the last answer...", null, delegate { OnCollab("ask", lastAnswer.Text); });
            }
            m.Items.Add(new ToolStripMenuItem("Web search (agents search the web and GitHub)", null, delegate { Chat.Web = !Chat.Web; Changed2(); }) { Checked = Chat.Web });
            m.Items.Add("Duplicate this chat (same setup, no messages)", null, delegate
            {
                var c = AgentStore.CopyThrough(Chat, 0);
                if (page != null) { var p = page.EmptyPaneOr(this); if (!p.Busy) p.SetChat(c); } else if (!Busy) SetChat(c);
            });
            if (Directory.Exists(Chat.Folder)) { string cf = Chat.Folder; m.Items.Add("Open a terminal in the folder", null, delegate { Term.Open(cf, ""); }); }
            m.Items.Add("Clear the messages (keep the setup)", null, delegate { if (Busy) return; if (MessageBox.Show(FindForm(), "Clear all messages of this chat?", "Agents", MessageBoxButtons.OKCancel) != DialogResult.OK) return; Chat.Messages.Clear(); Chat.BranchPrefix = 0; Chat.Seen.Clear(); Chat.Sessions.Clear(); view.SetChat(Chat); AgentStore.Save(Chat); RaiseChanged(); });
            m.Items.Add("Delete this chat...", null, delegate { if (Busy) return; if (MessageBox.Show(FindForm(), "Delete this chat for good?", "Agents", MessageBoxButtons.OKCancel) != DialogResult.OK) return; AgentStore.Delete(Chat); NewHere(page); });
            m.Show(anchor, at);
        }

        // Header: chat title, agent chips, folder, mode, menu.
        class PaneHeader : Control
        {
            readonly ChatPane pane;
            class Hot { public Rectangle R; public string Key; }
            readonly List<Hot> hots = new List<Hot>();
            string hot;
            readonly ToolTip tip = new ToolTip();
            public PaneHeader(ChatPane pane)
            {
                this.pane = pane; Height = Ui.S(70);
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }
            protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
            Rectangle Chip(Graphics g, ref int x, ref int y, string glyph, string text, Color dot, string key, int maxW)
            {
                int w = Math.Min(Math.Min(maxW, Width - Ui.S(20)), TextRenderer.MeasureText(text, Ui.Small).Width + Ui.S(glyph != null || !dot.IsEmpty ? 34 : 18));
                if (x > Ui.S(10) && x + w > Width - Ui.S(10)) { x = Ui.S(10); y += Ui.S(28); }   // wrap: chips flow onto the next row
                var r = new Rectangle(x, y, w, Ui.S(24));
                bool isHot = hot == key;
                if (isHot) using (var b = new SolidBrush(Ui.HoverBg)) g.FillRectangle(b, r);
                int tx = r.X + Ui.S(9);
                if (!dot.IsEmpty) { using (var b = new SolidBrush(Ui.Muted)) g.FillEllipse(b, r.X + Ui.S(9), r.Y + Ui.S(10), Ui.S(5), Ui.S(5)); tx = r.X + Ui.S(22); }
                else if (glyph != null) { TextRenderer.DrawText(g, glyph, Ui.Icon(9f), new Rectangle(r.X + Ui.S(6), r.Y, Ui.S(18), r.Height), Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter); tx = r.X + Ui.S(24); }
                TextRenderer.DrawText(g, text, Ui.Small, new Rectangle(tx, r.Y, r.Right - tx - Ui.S(6), r.Height), Ui.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                hots.Add(new Hot { R = r, Key = key });
                x = r.Right + Ui.S(6);
                return r;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; g.Clear(Ui.Bg); g.SmoothingMode = SmoothingMode.AntiAlias;
                hots.Clear();
                var c = pane.Chat; if (c == null) return;
                var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
                // row 1: title + menu
                var menuR = new Rectangle(Width - Ui.S(38), Ui.S(6), Ui.S(30), Ui.S(26));
                if (hot == "menu") using (var path = Ui.Round(menuR, Ui.S(6))) using (var b = new SolidBrush(Ui.HoverBg)) g.FillPath(b, path);
                TextRenderer.DrawText(g, "", Ui.Icon(11f), menuR, Ui.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hots.Add(new Hot { R = menuR, Key = "menu" });
                var newR = new Rectangle(menuR.X - Ui.S(32), menuR.Y, Ui.S(30), Ui.S(26));
                if (hot == "new") using (var path = Ui.Round(newR, Ui.S(6))) using (var b = new SolidBrush(Ui.HoverBg)) g.FillPath(b, path);
                TextRenderer.DrawText(g, "", Ui.Icon(11f), newR, Ui.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hots.Add(new Hot { R = newR, Key = "new" });
                string title = (c.Fav ? "★ " : "") + (c.Title.Length > 0 ? c.Title : "New chat");
                TextRenderer.DrawText(g, title, Ui.Bold, new Rectangle(Ui.S(12), Ui.S(6), newR.X - Ui.S(16), Ui.S(26)), pane.active ? Ui.Text : Ui.Muted, flags);
                // row 2: agents, folder, mode
                int x = Ui.S(10), y = Ui.S(38);
                int maxW = Math.Max(Ui.S(80), (Width - Ui.S(20)) / 3);
                if (c.Council) Chip(g, ref x, ref y, "\uE716", (c.LeaderTeam ? "Leader team · " + c.Members.Count(z => !z.Off) + " members" : "Model council · " + c.Members.Count(z => !z.Off) + " members · " + c.Rounds + (c.Rounds == 1 ? " round" : " rounds")) + (pane.councilBusy ? "  •" : ""), Color.Empty, "council", Ui.S(320));
                else foreach (var a in c.Agents) Chip(g, ref x, ref y, null, AgentStore.NameOf(a) + (AgentAccounts.Selected(c, a).Length > 0 ? " [" + AgentAccounts.Selected(c, a) + "]" : "") + AgentModels.Label(c, a) + (pane.runAgent == a ? "  •" : ""), AgentStore.ColorOf(a), "agent:" + a, Ui.S(260));
                if (!c.Council) Chip(g, ref x, ref y, "", c.Agents.Count == 0 ? "Agent" : "", Color.Empty, "agents", Ui.S(80));
                string folder = c.Folder.Length > 0 ? Path.GetFileName(c.Folder.TrimEnd('\\')) : "Folder";
                if (folder.Length == 0) folder = c.Folder;
                Chip(g, ref x, ref y, "", folder, Color.Empty, "folder", maxW);
                Chip(g, ref x, ref y, c.Mode == "ask" ? "" : c.Mode == "auto" ? "" : "", c.Mode == "ask" ? "Ask" : c.Mode == "auto" ? "Full auto" : "Edit", Color.Empty, "mode", Ui.S(120));
                using (var p = new Pen(Ui.Line)) g.DrawLine(p, Ui.S(8), Height - 1, Width - Ui.S(8), Height - 1);
                int need = y + Ui.S(32);
                if (need != Height) BeginInvoke(new Action(() => { if (!IsDisposed) Height = need; }));
            }
            string KeyAt(Point p) { var h = hots.LastOrDefault(x => x.R.Contains(p)); return h != null ? h.Key : null; }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                string k = KeyAt(e.Location);
                if (k != hot)
                {
                    hot = k; Invalidate(); Cursor = k != null ? Cursors.Hand : Cursors.Default;
                    tip.SetToolTip(this, k == "folder" ? pane.Chat.Folder : k != null && k.StartsWith("agent:") ? "Model, effort and more for this agent" : k == "agents" ? "Add or remove agents (several answer in turn)" : k == "mode" ? "What agents may do" : k == "new" ? "New chat in this pane" : k == "menu" ? "Chat options" : "");
                }
            }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hot != null) { hot = null; Invalidate(); } }
            protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pane.Activate(); }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                var h = hots.LastOrDefault(x => x.R.Contains(e.Location)); if (h == null) return;
                var at = new Point(h.R.X, h.R.Bottom + Ui.S(2));
                var page = pane.FindPage();
                if (h.Key.StartsWith("agent:")) { pane.AgentMenu(h.Key.Substring(6), this, at); return; }
                if (h.Key == "council") { pane.EditCouncil(); return; }
                switch (h.Key)
                {
                    case "agents": pane.PickAgents(this, at); break;
                    case "folder": pane.PickFolder(this, at); break;
                    case "mode": pane.PickMode(this, at); break;
                    case "new": pane.NewHere(page); break;
                    case "menu": pane.ChatMenu(this, at, page); break;
                }
            }
        }
        AgentsPage FindPage() { Control c = Parent; while (c != null && !(c is AgentsPage)) c = c.Parent; return c as AgentsPage; }

        // Above the message box: "Answer:" 1 Claude  2 Codex ... (click = on/off, right-click = order),
        // Shared / Separate answers, and the expand button.
        class TargetStrip : Control
        {
            readonly ChatPane pane;
            class Hot { public Rectangle R; public string Key; }
            readonly List<Hot> hots = new List<Hot>();
            string hot;
            readonly ToolTip tip = new ToolTip();
            public TargetStrip(ChatPane pane)
            {
                this.pane = pane; Height = Ui.S(32);
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }
            protected override void Dispose(bool disposing) { if (disposing) tip.Dispose(); base.Dispose(disposing); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics; g.Clear(Ui.Bg); g.SmoothingMode = SmoothingMode.AntiAlias; hots.Clear();
                var c = pane.Chat; if (c == null) return;
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                int y = Ui.S(4), h = Ui.S(24);
                var expR = new Rectangle(Width - Ui.S(30), y, Ui.S(28), h);
                if (hot == "expand") using (var p = Ui.Round(expR, Ui.S(6))) using (var b = new SolidBrush(Ui.HoverBg)) g.FillPath(b, p);
                TextRenderer.DrawText(g, "", Ui.Icon(9.5f), expR, Ui.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                hots.Add(new Hot { R = expR, Key = "expand" });
                int x = 0;
                TextRenderer.DrawText(g, "Answer:", Ui.Small, new Rectangle(x, y, Ui.S(52), h), Ui.Muted, flags);
                x += Ui.S(54);
                int n = 0, right = expR.X - Ui.S(8);
                string sepText = c.Separate ? "Separate answers" : "Shared answers";
                int sepW = TextRenderer.MeasureText(sepText, Ui.Small).Width + Ui.S(30);
                if (c.Council)
                {
                    foreach (var mb in c.Members)
                    {
                        string label = (mb.Off ? "" : "✓ ") + mb.Label;
                        int w = Math.Min(Ui.S(260), TextRenderer.MeasureText(label, Ui.Small).Width + Ui.S(28));
                        if (x > Ui.S(54) && x + w > right) { x = Ui.S(54); y += Ui.S(28); }
                        var r = new Rectangle(x, y, w, h);
                        DrawAnswerOption(g, r, !mb.Off, hot == "m:" + mb.Key);
                        TextRenderer.DrawText(g, label, Ui.Small, new Rectangle(r.X + Ui.S(10), r.Y, r.Width - Ui.S(14), r.Height), mb.Off ? Ui.Muted : Ui.Text, flags);
                        hots.Add(new Hot { R = r, Key = "m:" + mb.Key });
                        x = r.Right + Ui.S(6);
                    }
                    string rt = "Rounds: " + c.Rounds;
                    var rr = new Rectangle(x, y, TextRenderer.MeasureText(rt, Ui.Small).Width + Ui.S(20), h);
                    if (rr.Right > right) { x = Ui.S(54); y += Ui.S(28); rr.X = x; rr.Y = y; }
                    using (var p = Ui.Round(rr, Ui.S(4))) { using (var b = new SolidBrush(hot == "rounds" ? Ui.HoverBg : Ui.Card)) g.FillPath(b, p); using (var pen = new Pen(Ui.Line)) g.DrawPath(pen, p); }
                    TextRenderer.DrawText(g, rt, Ui.Small, rr, Ui.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    hots.Add(new Hot { R = rr, Key = "rounds" });
                    int needC = y + h + Ui.S(6);
                    if (needC != Height) BeginInvoke(new Action(() => { if (!IsDisposed) Height = needC; }));
                    return;
                }
                foreach (var a in c.Agents)
                {
                    bool on = !c.Off.Contains(a);
                    if (on) n++;
                    string label = (on ? n + "  " : "") + AgentStore.NameOf(a);
                    int w = Math.Min(Ui.S(170), TextRenderer.MeasureText(label, Ui.Small).Width + Ui.S(30));
                    if (x > Ui.S(54) && x + w > right) { x = Ui.S(54); y += Ui.S(28); }   // wrap
                    var r = new Rectangle(x, y, w, h);
                    DrawAnswerOption(g, r, on, hot == "a:" + a);
                    TextRenderer.DrawText(g, label, Ui.Small, new Rectangle(r.X + Ui.S(10), r.Y, r.Width - Ui.S(16), r.Height), on ? Ui.Text : Ui.Muted, flags);
                    hots.Add(new Hot { R = r, Key = "a:" + a });
                    x = r.Right + Ui.S(6);
                }
                if (c.Agents.Count > 1)
                {
                    if (x + Ui.S(4) + sepW > right) { x = Ui.S(50); y += Ui.S(28); }
                    var r = new Rectangle(x + Ui.S(4), y, sepW, h);
                    using (var p = Ui.Round(r, Ui.S(4))) { using (var b = new SolidBrush(hot == "sep" ? Ui.HoverBg : Ui.Card)) g.FillPath(b, p); using (var pen = new Pen(Ui.Line)) g.DrawPath(pen, p); }
                    TextRenderer.DrawText(g, c.Separate ? "" : "", Ui.Icon(8.5f), new Rectangle(r.X + Ui.S(6), r.Y, Ui.S(16), r.Height), Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    TextRenderer.DrawText(g, sepText, Ui.Small, new Rectangle(r.X + Ui.S(24), r.Y, r.Width - Ui.S(26), r.Height), Ui.Text, flags);
                    hots.Add(new Hot { R = r, Key = "sep" });
                    x = r.Right + Ui.S(6);
                }
                {
                    string wt = c.Web ? "Web search: on" : "Web search";
                    int ww = TextRenderer.MeasureText(wt, Ui.Small).Width + Ui.S(30);
                    if (x + Ui.S(8) + ww > right) { x = Ui.S(50); y += Ui.S(28); } else x += Ui.S(4);
                    var r = new Rectangle(x, y, ww, h);
                    using (var p = Ui.Round(r, Ui.S(4))) { using (var b = new SolidBrush(c.Web ? Color.FromArgb(Ui.Dark ? 70 : 40, Ui.Accent) : (hot == "web" ? Ui.HoverBg : Ui.Card))) g.FillPath(b, p); using (var pen = new Pen(c.Web ? Ui.Accent : Ui.Line)) g.DrawPath(pen, p); }
                    TextRenderer.DrawText(g, "", Ui.Icon(8.5f), new Rectangle(r.X + Ui.S(6), r.Y, Ui.S(16), r.Height), c.Web ? Ui.Accent : Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                    TextRenderer.DrawText(g, wt, Ui.Small, new Rectangle(r.X + Ui.S(24), r.Y, r.Width - Ui.S(26), r.Height), Ui.Text, flags);
                    hots.Add(new Hot { R = r, Key = "web" });
                }
                int need = y + h + Ui.S(6);
                if (need != Height) BeginInvoke(new Action(() => { if (!IsDisposed) Height = need; }));
            }
            static void DrawAnswerOption(Graphics g, Rectangle bounds, bool on, bool hot)
            {
                if (on || hot)
                    using (var background = new SolidBrush(hot ? Ui.HoverBg : Ui.SelBg)) g.FillRectangle(background, bounds);
                using (var line = new Pen(on ? Ui.Accent : Ui.Line))
                    g.DrawLine(line, bounds.Left, bounds.Bottom - 1, bounds.Right - 1, bounds.Bottom - 1);
            }

            string KeyAt(Point p) { var h = hots.LastOrDefault(x => x.R.Contains(p)); return h != null ? h.Key : null; }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                string k = KeyAt(e.Location);
                if (k == hot) return;
                hot = k; Invalidate(); Cursor = k != null ? Cursors.Hand : Cursors.Default;
                tip.SetToolTip(this, k == null ? "" : k == "expand" ? "Bigger / smaller message box" : k == "sep"
                    ? (pane.Chat.Separate ? "Separate: each agent answers only your message. Click for shared." : "Shared: each agent also sees the answers before it. Click for separate.")
                    : "Click: this agent answers or not.  Right-click: change the order.  Tip: start a message with @name to ask only that agent.");
            }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); if (hot != null) { hot = null; Invalidate(); } }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                string k = KeyAt(e.Location); if (k == null) return;
                if (k == "expand") { pane.ToggleExpand(); return; }
                if (k == "sep") { pane.ToggleSeparate(); return; }
                if (k == "web") { pane.Chat.Web = !pane.Chat.Web; pane.Changed2(); App.I.Status(pane.Chat.Web ? "Web search on: agents search the web and GitHub before answering." : "Web search off."); return; }
                if (k == "rounds") { pane.Chat.Rounds = (pane.Chat.Rounds + 1) % 4; pane.Changed2(); return; }
                if (k.StartsWith("m:")) { var mb = pane.Chat.Members.FirstOrDefault(z => z.Key == k.Substring(2)); if (mb != null) { if (e.Button == MouseButtons.Right) pane.EditCouncil(); else { mb.Off = !mb.Off; pane.Changed2(); } } return; }
                string id = k.Substring(2);
                if (e.Button == MouseButtons.Right)
                {
                    var r = hots.First(x => x.Key == k).R;
                    pane.AgentMenu(id, this, new Point(r.X, r.Bottom));
                }
                else pane.ToggleOff(id);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------
    // Chat history: favourites first, then newest; search by title, folder and text.
    // ---------------------------------------------------------------------------------------------------
    class ChatHistory : Panel
    {
        public event Action<AgentChat> Open;
        public Func<AgentChat, bool> IsOpen;
        readonly TextBox search;
        readonly ListBox list;
        readonly Label empty;
        List<AgentChat> shown = new List<AgentChat>();
        readonly ComboBox filter = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
        bool updatingFilter;
        const string FolderPrefix = "Folder  ·  ";
        readonly ContextMenuStrip menu;
        public AgentsPage Page;

        public ChatHistory()
        {
            BackColor = Ui.Card; Padding = new Padding(Ui.S(8), Ui.S(8), Ui.S(8), Ui.S(8));
            var title = new Label { Text = "Chats", Font = Ui.Big, Dock = DockStyle.Top, Height = Ui.S(32), ForeColor = Ui.Text };
            search = Ui.Search("Search chats"); search.Dock = DockStyle.Top;
            var searchLater = Ui.Debounce(search, 160, Fill);
            search.TextChanged += delegate { searchLater(); };
            filter.SelectedIndexChanged += delegate { if (!updatingFilter) Fill(); };
            list = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = Ui.S(50), IntegralHeight = false, BackColor = Ui.Card };
            list.DrawItem += DrawRow;
            empty = new Label { Dock = DockStyle.Top, Height = Ui.S(60), ForeColor = Ui.Muted, Font = Ui.Small, Text = "No conversations in this view.", Visible = false };
            list.MouseUp += OnUp;
            list.MouseMove += (s, e) => { int i = list.IndexFromPoint(e.Location); list.Cursor = i >= 0 ? Cursors.Hand : Cursors.Default; };
            menu = Ui.Menu(true); Ui.ThemeMenu(menu);
            Controls.Add(list);
            Controls.Add(empty);
            Controls.Add(new Panel { Dock = DockStyle.Top, Height = Ui.S(8), BackColor = Ui.Card });
            Controls.Add(search);
            Controls.Add(filter);
            Controls.Add(title);
            AgentStore.Changed += OnChanged;
        }
        bool refreshPending;
        void OnChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) { BeginInvoke((Action)OnChanged); return; }
            if (!Visible || refreshPending) return;
            refreshPending = true;
            BeginInvoke(new Action(() => { refreshPending = false; if (!IsDisposed && Visible) Fill(); }));
        }
        protected override void Dispose(bool disposing) { if (disposing) AgentStore.Changed -= OnChanged; base.Dispose(disposing); }
        protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Fill(); }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, Width - 1, 0, Width - 1, Height); }

        public void Fill()
        {
            if (list == null || search == null) return;
            string q = search.Text.Trim();
            string scope = filter.SelectedItem as string ?? "All chats";
            var options = new[] { "All chats", "Favorites", "Drafts", "Archived" }
                .Concat(AgentStore.Chats.Where(c => !AssistantHarness.IsAssistant(c)).Select(c => c.Collection).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Select(x => FolderPrefix + x)).ToArray();
            if (!filter.Items.Cast<string>().SequenceEqual(options))
            {
                updatingFilter = true;
                filter.BeginUpdate(); filter.Items.Clear(); filter.Items.AddRange(options);
                filter.SelectedIndex = Math.Max(0, Array.IndexOf(options, scope)); filter.EndUpdate();
                scope = (string)filter.SelectedItem; updatingFilter = false;
            }
            IEnumerable<AgentChat> src = AgentStore.Chats.Where(c => !AssistantHarness.IsAssistant(c) && c.HasContent && c.Archived == (scope == "Archived"));
            if (scope == "Favorites") src = src.Where(c => c.Fav);
            if (scope == "Drafts") src = src.Where(c => c.PendingInput.Length > 0);
            if (scope.StartsWith(FolderPrefix)) src = src.Where(c => string.Equals(c.Collection, scope.Substring(FolderPrefix.Length), StringComparison.OrdinalIgnoreCase));
            if (q.Length > 0) src = src.Where(c => c.PendingInput.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || c.Title.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || c.Folder.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || c.Messages.Any(m => m.Text.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0));
            shown = src.OrderByDescending(c => c.Fav).ThenByDescending(c => c.Updated).ToList();
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var c in shown) list.Items.Add(c.Id);
            list.EndUpdate();
            empty.Visible = shown.Count == 0;
            if (q.Length > 0) empty.Text = "No chat matches \"" + q + "\"."; else empty.Text = "No conversations in this view.";
        }

        void DrawRow(object s, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= shown.Count) return;
            var c = shown[e.Index]; var g = e.Graphics; var r = e.Bounds;
            bool open = IsOpen != null && IsOpen(c);
            using (var b = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Ui.SelBg : Ui.Card)) g.FillRectangle(b, r);
            if (open) using (var b = new SolidBrush(Ui.Accent)) g.FillRectangle(b, r.X, r.Y + Ui.S(8), Ui.S(3), r.Height - Ui.S(16));
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
            TextRenderer.DrawText(g, (c.Fav ? "★ " : "") + (c.Title.Length > 0 ? c.Title : c.PendingInput.Length > 0 ? "Draft · " + c.PendingInput.Replace("\r", " ").Replace("\n", " ") : "Chat"), Ui.Bold, new Rectangle(r.X + Ui.S(10), r.Y + Ui.S(5), r.Width - Ui.S(16), Ui.S(20)), Ui.Text, flags);
            int x = r.X + Ui.S(10);
            foreach (var a in c.Agents.Take(5)) { using (var b = new SolidBrush(AgentStore.ColorOf(a))) g.FillEllipse(b, x, r.Y + Ui.S(32), Ui.S(7), Ui.S(7)); x += Ui.S(10); }
            string when = Ui.Ago(c.Updated);
            TextRenderer.DrawText(g, when + "  ·  " + (string.IsNullOrEmpty(c.Collection) ? "" : c.Collection + "  ·  ") + Path.GetFileName(c.Folder.TrimEnd('\\')), Ui.Small, new Rectangle(x + Ui.S(4), r.Y + Ui.S(26), r.Right - x - Ui.S(10), Ui.S(18)), Ui.Muted, flags);
        }

        static void ChangeFolder(string oldName, string newName)
        {
            foreach (var c in AgentStore.Chats.Where(x => string.Equals(x.Collection, oldName, StringComparison.OrdinalIgnoreCase)).ToList())
            { c.Collection = newName; AgentStore.Save(c); }
        }

        void OnUp(object s, MouseEventArgs e)
        {
            int i = list.IndexFromPoint(e.Location);
            if (i < 0 || i >= shown.Count) return;
            var c = shown[i];
            if (e.Button == MouseButtons.Left) { var o = Open; if (o != null) o(c); return; }
            if (e.Button != MouseButtons.Right) return;
            list.SelectedIndex = i;
            menu.Items.Clear();
            menu.Items.Add("Open", null, delegate { var o = Open; if (o != null) o(c); });
            menu.Items.Add(c.Fav ? "Remove from favorites" : "Add to favorites", null, delegate { c.Fav = !c.Fav; AgentStore.Save(c); });
            var move = new ToolStripMenuItem("Move to folder");
            move.DropDownItems.Add("New folder…", null, delegate {
                var name = Ui.Ask("Chat folder", "Folder name", "", FindForm());
                if (!string.IsNullOrWhiteSpace(name)) { c.Collection = name.Trim(); AgentStore.Save(c); }
            });
            foreach (var name in AgentStore.Chats.Where(x => !AssistantHarness.IsAssistant(x)).Select(x => x.Collection).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
            {
                string folder = name;
                move.DropDownItems.Add(folder, null, delegate { c.Collection = folder; AgentStore.Save(c); });
            }
            if (!string.IsNullOrEmpty(c.Collection))
            {
                move.DropDownItems.Add("Remove chat from folder", null, delegate { c.Collection = ""; AgentStore.Save(c); });
                move.DropDownItems.Add("Rename this folder…", null, delegate {
                    var name = Ui.Ask("Rename chat folder", "Folder name", c.Collection, FindForm());
                    if (!string.IsNullOrWhiteSpace(name)) ChangeFolder(c.Collection, name.Trim());
                });
                move.DropDownItems.Add("Dissolve folder (keep chats)…", null, delegate {
                    if (MessageBox.Show(FindForm(), "Move all conversations out of " + c.Collection + "?", "Chat folders", MessageBoxButtons.OKCancel) == DialogResult.OK) ChangeFolder(c.Collection, "");
                });
            }
            menu.Items.Add(move);
            menu.Items.Add(c.Archived ? "Restore to chats" : "Archive chat", null, delegate { c.Archived = !c.Archived; AgentStore.Save(c); });
            menu.Items.Add("Rename...", null, delegate { var v = Ui.Ask("Chat name", "Name", c.Title, FindForm()); if (v != null) { c.Title = v.Trim(); AgentStore.Save(c); } });
            menu.Items.Add("Copy as Markdown", null, delegate { App.I.CopyText(AgentStore.Markdown(c)); });
            if (Page != null) menu.Items.Add("Export...", null, delegate { Page.Export(c); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Delete chat", null, delegate
            {
                if (IsOpen != null && IsOpen(c)) { MessageBox.Show(FindForm(), "This chat is open in a pane. Open another chat there first.", App.Name); return; }
                if (MessageBox.Show(FindForm(), "Delete the chat \"" + c.Title + "\"?", App.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes) AgentStore.Delete(c);
            });
            menu.Show(list, e.Location);
        }
    }

    static class LayoutPicker
    {
        public static readonly string[] Items = { "1", "2", "3", "4", "6", "2x2", "3x2" };
        public static int Count(string id) { return id == "2x2" ? 4 : id == "3x2" ? 6 : int.Parse(id); }
    }

    // ---------------------------------------------------------------------------------------------------
    // The page: layout picker, history on the left (wide windows), chat panes, "send to all" bar.
    // ---------------------------------------------------------------------------------------------------
    class AgentsPage : Panel
    {
        readonly List<ChatPane> panes = new List<ChatPane>();
        readonly TableLayoutPanel grid;
        readonly ChatHistory history;
        readonly Button layoutButton;
        readonly TextBox broadcast;
        readonly Label info;
        AgentLayout layout;
        ChatPane active;
        bool started;

        public AgentsPage()
        {
            Dock = DockStyle.Fill; Visible = false;
            grid = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(0), Padding = new Padding(0, Ui.S(4), 0, 0) };
            grid.MouseMove += GridMove; grid.MouseDown += GridDown; grid.MouseUp += GridUp; grid.MouseDoubleClick += GridDouble;
            saveTimer.Tick += delegate { saveTimer.Stop(); SaveLayoutNow(); };
            history = new ChatHistory { Dock = DockStyle.Left, Width = Ui.S(260), Page = this };
            history.Open += OpenChat;
            history.IsOpen = c => panes.Any(p => p.Chat == c);

            var bar = MainForm.Bar();
            bar.Controls.Add(MainForm.Heading("Agents"));
            bar.Controls.Add(Ui.Btn("New chat", delegate { NewChatIn(active ?? panes.FirstOrDefault()); }, true));
            layoutButton = Ui.Btn("Layout", delegate { ShowLayouts(); });
            bar.Controls.Add(layoutButton);
            bar.Controls.Add(Ui.Btn("Workspaces", delegate { WorkspaceMenu(); }));
            bar.Controls.Add(Ui.Btn("Chats", delegate { ToggleHistory(); }));
            Button more = null;
            more = Ui.Btn("More", delegate { ShowActions(more); });
            ((FluentButton)layoutButton).Glyph = "\uE70D";
            ((FluentButton)more).Glyph = "\uE70D";
            bar.Controls.Add(more);
            bar.Controls.Add(Ui.Btn("Stop all", delegate { foreach (var p in panes) if (p.Busy) p.Stop(); }));
            info = new Label { AutoSize = true, ForeColor = Ui.Muted, Font = Ui.Small, Margin = new Padding(Ui.S(6), Ui.S(9), 0, 0) };
            bar.Controls.Add(info);
            limitsLabel = new Label { AutoSize = true, Font = Ui.Small, Margin = new Padding(Ui.S(14), Ui.S(9), 0, 0), Cursor = Cursors.Hand, Text = "Limits: reading..." };
            limitsLabel.Click += delegate { using (var d = new LimitsDialog()) d.ShowDialog(FindForm()); };
            var tips = new ToolTip();
            Disposed += delegate { tips.Dispose(); };
            tips.SetToolTip(limitsLabel, "5-hour and weekly usage limits of the agent CLIs. Click for details.");
            tips.SetToolTip(layoutButton, "Choose a pane layout");
            bar.Controls.Add(limitsLabel);
            AgentLimits.Updated += ShowLimits;
            limitsTimer.Tick += delegate { if (Visible) AgentLimits.Refresh(false); };
            limitsTimer.Start();

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(46), Padding = new Padding(0, Ui.S(8), 0, Ui.S(4)) };
            broadcast = new FluentTextBox { Dock = DockStyle.Fill };
            broadcast.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Broadcast(); } };
            EventHandler cue = delegate { try { Native.SendMessage(broadcast.Handle, 0x1501, (IntPtr)1, "Message every pane"); } catch { } };
            if (broadcast.IsHandleCreated) cue(broadcast, EventArgs.Empty); else broadcast.HandleCreated += cue;
            var sendAll = Ui.Btn("Send to all panes", delegate { Broadcast(); });
            sendAll.Dock = DockStyle.Right; sendAll.Width = Ui.S(160);
            bottom.Controls.Add(broadcast);
            bottom.Controls.Add(new Panel { Dock = DockStyle.Right, Width = Ui.S(8) });
            bottom.Controls.Add(sendAll);

            Controls.Add(grid);
            Controls.Add(history);
            Controls.Add(bottom);
            Controls.Add(bar);
            var hg = PaneGrip.Attach(history, "agents.history", Ui.S(160));
            hg.SplitterMoving += delegate { historyGripDragging = true; };
            hg.SplitterMoved += delegate { historyGripDragging = false; };
            grid.Paint += PaintDividers;
            Ui.Theme(this);
        }
        bool historyGripDragging;

        void ShowLayouts()
        {
            if (layout == null) return;
            var menu = Ui.Menu();
            foreach (var id in LayoutPicker.Items)
            {
                string selected = id;
                int count = LayoutPicker.Count(id);
                string label = count == 1 ? "One pane" : id.Contains("x") ? id.Replace("x", " × ") + " grid" : count + " side by side";
                menu.Items.Add(new ToolStripMenuItem(label, null, delegate
                {
                    if (layout.Layout == selected) return;
                    layout.Layout = selected;
                    Arrange();
                    SaveLayout();
                }) { Checked = layout.Layout == id });
            }
            menu.Show(layoutButton, new Point(0, layoutButton.Height));
        }

        void ToggleHistory()
        {
            if (ClientSize.Width < Ui.S(1000)) { ShowHistory(); return; }
            layout.HistoryOff = !layout.HistoryOff;
            SaveLayout();
            PerformLayout();
        }

        void ShowActions(Button anchor)
        {
            var menu = Ui.Menu();
            menu.Items.Add("Model council", null, delegate
            {
                var p = active ?? panes.FirstOrDefault();
                if (p == null) return;
                if (!p.IsEmpty) { p = EmptyPaneOr(p); if (!p.IsEmpty) NewChatIn(p); }
                p.EditCouncil();
            });
            menu.Items.Add("Leader team", null, delegate
            {
                var p = active ?? panes.FirstOrDefault();
                if (p != null) p.OpenLeaderTeam();
            });
            menu.Items.Add("Folder sets", null, delegate
            {
                FolderSets.ShowMenu(anchor, new Point(0, anchor.Height), () => panes.Take(Visible_).Select(p => p.Chat != null ? p.Chat.Folder : "").ToList(), OpenSet, 6, "Agents");
            });
            menu.Items.Add("Chat history", null, delegate { ShowHistory(); });
            menu.Items.Add("Agent CLI updates", null, delegate { CliUpdates.Show(FindForm()); });
            var size = new ToolStripMenuItem("Chat text size · " + Math.Round(ChatView.Zoom * 100) + "%");
            size.DropDownItems.Add("Larger   Ctrl +", null, delegate { ChatView.SetZoom(ChatView.Zoom + 0.1f); });
            size.DropDownItems.Add("Smaller   Ctrl -", null, delegate { ChatView.SetZoom(ChatView.Zoom - 0.1f); });
            size.DropDownItems.Add("Reset to 100%   Ctrl 0", null, delegate { ChatView.SetZoom(1f); });
            foreach (var pct in new[] { 90, 110, 125, 150 })
            {
                float zoom = pct / 100f;
                size.DropDownItems.Add(pct + "%", null, delegate { ChatView.SetZoom(zoom); });
            }
            menu.Items.Add(size);
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        // Visible grip in every gap between panes (drag it to resize, double-click for equal sizes).
        void PaintDividers(object s, PaintEventArgs e)
        {
            int[] w = grid.GetColumnWidths(), h = grid.GetRowHeights();
            using (var b = new SolidBrush(Ui.Line))
            {
                int x = 0, top = grid.Padding.Top;
                for (int i = 0; i < w.Length - 1; i++)
                {
                    x += w[i];
                    e.Graphics.FillRectangle(b, x - 1, top + Ui.S(8), 2, grid.ClientSize.Height - top - Ui.S(16));
                    for (int k = -2; k <= 2; k++) e.Graphics.FillEllipse(b, x - 2, grid.ClientSize.Height / 2 + k * Ui.S(7) - 2, 5, 5);
                }
                int y = top;
                for (int i = 0; i < h.Length - 1; i++)
                {
                    y += h[i];
                    e.Graphics.FillRectangle(b, Ui.S(8), y - 1, grid.ClientSize.Width - Ui.S(16), 2);
                    for (int k = -2; k <= 2; k++) e.Graphics.FillEllipse(b, grid.ClientSize.Width / 2 + k * Ui.S(7) - 2, y - 2, 5, 5);
                }
            }
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (history != null && layout != null)
            {
                bool show = !layout.HistoryOff && ClientSize.Width >= Ui.S(1000);
                if (history.Visible != show) history.Visible = show;
                // Width the user dragged to wins; otherwise the old size by window width.
                int w = PaneGrip.Size("agents.history", DockStyle.Left, ClientSize.Width >= Ui.S(1700) ? Ui.S(290) : Ui.S(250), ClientSize.Width);
                if (history.Width != w && !historyGripDragging) history.Width = w;
            }
            base.OnLayout(e);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible) AgentLimits.Refresh(false);
            if (Visible && !started)
            {
                started = true;
                layout = AgentStore.LoadLayout();
                Arrange();
                AgentStore.LoadAll(() =>
                {
                    // Re-open the chats the panes showed last time.
                    for (int i = 0; i < panes.Count && i < layout.Panes.Count; i++)
                    {
                        var c = AgentStore.Find(layout.Panes[i]);
                        if (c != null && panes[i].IsEmpty && !panes[i].Busy) panes[i].SetChat(c);
                    }
                    UpdateInfo();
                });
                PerformLayout();
            }
            if (Visible && active != null && IsHandleCreated) BeginInvoke(new Action(() => {
                if (!IsDisposed && Visible && !ContainsFocus && FindForm() != null && FindForm().ContainsFocus) active.FocusInput();
            }));
        }

        AgentChat Blank(int index)
        {
            string folder = "";
            var used = panes.Select(p => p.Chat != null ? p.Chat.Folder : "").Where(f => f.Length > 0).ToList();
            var recent = MetaStore.Recent("folders", 1).FirstOrDefault();
            if (used.Count > 0) folder = used[0]; else if (recent != null && Directory.Exists(recent.Id)) folder = recent.Id;
            else folder = Store.Settings.TermRecent.FirstOrDefault(Directory.Exists) ?? "";
            // Different default agents per pane, so a 2-4 pane layout starts as a side-by-side comparison.
            var installed = AgentStore.Defs.Where(d => { string f, p; return AgentRun.Resolve(d.Exe, out f, out p); }).Select(d => d.Id).ToList();
            if (installed.Count == 0) installed = AgentStore.Defs.Select(d => d.Id).ToList();
            var c = new AgentChat { Id = DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N").Substring(0, 6), Created = Store.Now(), Updated = Store.Now(), Folder = folder };
            c.Agents.Add(installed[index % installed.Count]);
            return c;
        }

        void Arrange()
        {
            string l = layout.Layout;
            int count = LayoutPicker.Count(l);
            layoutButton.Text = count == 1 ? "1 pane" : l.Contains("x") ? l.Replace("x", " × ") + " panes" : count + " panes";
            layoutButton.AccessibleName = "Pane layout: " + layoutButton.Text;
            while (panes.Count < count)
            {
                var p = new ChatPane(Blank(panes.Count)) { Margin = new Padding(Ui.S(6)) };   // 12 px gap = grab zone for the divider
                p.Activated += SetActive;
                p.Changed += delegate { UpdateInfo(); history.Invalidate(true); SaveLayout(); };   // SaveLayout is batched (timer)
                panes.Add(p);
            }
            Ui.Batch(grid, () =>
            {
                grid.Controls.Clear(); grid.ColumnStyles.Clear(); grid.RowStyles.Clear();
                int cols = l == "2x2" ? 2 : l == "3x2" ? 3 : count, rowsN = l == "2x2" || l == "3x2" ? 2 : 1;
                grid.ColumnCount = cols; grid.RowCount = rowsN;
                bool cw = layout.ColW != null && layout.ColW.Count == cols, rh = layout.RowH != null && layout.RowH.Count == rowsN;
                for (int c = 0; c < cols; c++) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, cw ? layout.ColW[c] : 100f / cols));
                for (int r = 0; r < rowsN; r++) grid.RowStyles.Add(new RowStyle(SizeType.Percent, rh ? layout.RowH[r] : 100f / rowsN));
                for (int i = 0; i < count; i++) { panes[i].Dock = DockStyle.Fill; grid.Controls.Add(panes[i], i % cols, i / cols); }
            });
            // Panes beyond the layout keep running in the background; they come back when the layout grows.
            if (active == null || panes.IndexOf(active) >= count) SetActive(panes[0]);
            UpdateInfo();
        }

        void SetActive(ChatPane p) { active = p; foreach (var x in panes) x.IsActive = x == p; }

        int Visible_ { get { return LayoutPicker.Count(layout.Layout); } }

        // Many small changes while agents answer: save at most about once a second.
        readonly System.Windows.Forms.Timer saveTimer = new System.Windows.Forms.Timer { Interval = 900 };
        void SaveLayout() { saveTimer.Stop(); saveTimer.Start(); }
        void SaveLayoutNow()
        {
            if (layout == null || !AgentStore.Loaded) return;
            layout.Panes = panes.Select(p => p.Chat != null && p.Chat.HasContent ? p.Chat.Id : "").ToList();
            AgentStore.SaveLayout(layout);
        }

        readonly Label limitsLabel;
        readonly System.Windows.Forms.Timer limitsTimer = new System.Windows.Forms.Timer { Interval = 60000 };
        protected override void Dispose(bool disposing) { if (disposing) { AgentLimits.Updated -= ShowLimits; limitsTimer.Dispose(); } base.Dispose(disposing); }
        void ShowLimits()
        {
            if (IsDisposed || limitsLabel == null) return;
            limitsLabel.Text = AgentLimits.Summary();
            limitsLabel.ForeColor = AgentLimits.Last.Any(r => r.High) ? Ui.Danger : Ui.Muted;
        }

        void UpdateInfo()
        {
            int busy = panes.Take(Visible_).Count(p => p.Busy);
            info.Text = busy > 0 ? busy + " working" : "";
            info.Visible = busy > 0;
        }

        // ---------- draggable dividers between panes ----------
        int dragCol = -1, dragRow = -1, dragStart;
        int[] dragSizes;
        void Boundary(Point p, out int col, out int row)
        {
            col = row = -1;
            int[] w = grid.GetColumnWidths(), h = grid.GetRowHeights();
            int x = 0; for (int i = 0; i < w.Length - 1; i++) { x += w[i]; if (Math.Abs(p.X - x) <= Ui.S(7)) { col = i; return; } }
            int y = grid.Padding.Top; for (int i = 0; i < h.Length - 1; i++) { y += h[i]; if (Math.Abs(p.Y - y) <= Ui.S(7)) { row = i; return; } }
        }
        void GridMove(object s, MouseEventArgs e)
        {
            if (dragCol >= 0 || dragRow >= 0)
            {
                int d = (dragCol >= 0 ? e.X : e.Y) - dragStart, i = dragCol >= 0 ? dragCol : dragRow, min = Ui.S(dragCol >= 0 ? 240 : 160);
                var sz = (int[])dragSizes.Clone();
                d = Math.Max(min - sz[i], Math.Min(sz[i + 1] - min, d));
                sz[i] += d; sz[i + 1] -= d;
                float total = sz.Sum();
                grid.SuspendLayout();
                for (int k = 0; k < sz.Length; k++) { if (dragCol >= 0) grid.ColumnStyles[k].Width = sz[k] * 100f / total; else grid.RowStyles[k].Height = sz[k] * 100f / total; }
                grid.ResumeLayout(true);
                grid.Invalidate();
                return;
            }
            int c, r; Boundary(e.Location, out c, out r);
            grid.Cursor = c >= 0 ? Cursors.VSplit : r >= 0 ? Cursors.HSplit : Cursors.Default;
        }
        void GridDown(object s, MouseEventArgs e)
        {
            int c, r; Boundary(e.Location, out c, out r);
            if (c >= 0) { dragCol = c; dragStart = e.X; dragSizes = grid.GetColumnWidths(); grid.Capture = true; }
            else if (r >= 0) { dragRow = r; dragStart = e.Y; dragSizes = grid.GetRowHeights(); grid.Capture = true; }
        }
        void GridUp(object s, MouseEventArgs e)
        {
            if (dragCol < 0 && dragRow < 0) return;
            if (dragCol >= 0) layout.ColW = grid.ColumnStyles.Cast<ColumnStyle>().Select(x => x.Width).ToList();
            else layout.RowH = grid.RowStyles.Cast<RowStyle>().Select(x => x.Height).ToList();
            dragCol = dragRow = -1; grid.Capture = false; SaveLayout();
        }
        void GridDouble(object s, MouseEventArgs e)
        {
            int c, r; Boundary(e.Location, out c, out r);
            if (c < 0 && r < 0) return;
            if (c >= 0) layout.ColW = new List<float>(); else layout.RowH = new List<float>();   // equal sizes again
            Arrange(); SaveLayout();
        }

        // ---------- workspaces: saved arrangements of panes and their chats ----------
        void WorkspaceMenu()
        {
            if (layout.Saved == null) layout.Saved = new List<AgentWorkspace>();
            var m = Ui.Menu(); Ui.ThemeMenu(m);
            m.Items.Add("Save this arrangement as...", null, delegate
            {
                var n = Ui.Ask("Save workspace", "Name", "Workspace " + (layout.Saved.Count + 1), FindForm());
                if (string.IsNullOrWhiteSpace(n)) return;
                SaveLayoutNow();
                layout.Saved.Add(new AgentWorkspace { Name = n.Trim(), Layout = layout.Layout, Panes = layout.Panes.ToList(), ColW = (layout.ColW ?? new List<float>()).ToList(), RowH = (layout.RowH ?? new List<float>()).ToList() });
                SaveLayoutNow(); App.I.Status("Workspace saved.");
            });
            if (layout.Saved.Count > 0) m.Items.Add(new ToolStripSeparator());
            foreach (var w in layout.Saved.Where(x => x.Fav).Concat(layout.Saved.Where(x => !x.Fav))) { var ww = w; m.Items.Add((ww.Fav ? "★  " : "") + ww.Name + "   (" + LayoutPicker.Count(ww.Layout) + " panes)", null, delegate { OpenWorkspace(ww); }); }
            if (layout.Saved.Count > 0)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Manage workspaces...", null, delegate
                {
                    var L = layout.Saved;
                    using (var dlg = new ListManager("Agents workspaces", () => L.Select(x => x.Name + "   (" + LayoutPicker.Count(x.Layout) + " panes)").ToList(), i => L[i].Fav,
                        i => OpenWorkspace(L[i]),
                        i => { var n = Ui.Ask("Rename workspace", "Name", L[i].Name, FindForm()); if (!string.IsNullOrWhiteSpace(n)) L[i].Name = n.Trim(); SaveLayoutNow(); },
                        i => { L[i].Fav = !L[i].Fav; SaveLayoutNow(); },
                        i => { var w = L[i]; L.Insert(i + 1, new AgentWorkspace { Name = w.Name + " (copy)", Layout = w.Layout, Panes = w.Panes.ToList(), ColW = w.ColW.ToList(), RowH = w.RowH.ToList() }); SaveLayoutNow(); },
                        (i, d) => { int j = i + d; if (j < 0 || j >= L.Count) return; var w = L[i]; L.RemoveAt(i); L.Insert(j, w); SaveLayoutNow(); },
                        i => { L.RemoveAt(i); SaveLayoutNow(); }))
                        dlg.ShowDialog(FindForm());
                });
            }
            m.Show(Cursor.Position);
        }

        void OpenWorkspace(AgentWorkspace w)
        {
            if (panes.Any(p => p.Busy)) { App.I.Status("Wait for the agents to finish (or Stop all) before opening a workspace."); return; }
            layout.Layout = w.Layout; layout.ColW = (w.ColW ?? new List<float>()).ToList(); layout.RowH = (w.RowH ?? new List<float>()).ToList();
            Arrange();
            for (int i = 0; i < panes.Count && i < LayoutPicker.Count(w.Layout); i++)
            {
                var c = i < w.Panes.Count ? AgentStore.Find(w.Panes[i]) : null;
                panes[i].SetChat(c ?? Blank(i));
            }
            SaveLayout(); UpdateInfo();
            App.I.Status("Workspace opened: " + w.Name);
        }

        // A folder set: one new chat per folder (up to 6), with the same agents as the pane had.
        void OpenFolderSet(FolderSet s)
        {
            int n = Math.Max(1, Math.Min(6, s.Folders.Count));
            layout.Layout = n <= 4 ? n.ToString() : "6"; layout.ColW = new List<float>(); layout.RowH = new List<float>();
            Arrange();
            int skipped = 0;
            for (int i = 0; i < n && i < panes.Count; i++)
            {
                if (panes[i].Busy) { skipped++; continue; }
                var old = panes[i].Chat;
                var c = Blank(i); c.Folder = s.Folders[i];
                if (old != null && old.Agents.Count > 0) { c.Agents.Clear(); c.Agents.AddRange(old.Agents); }
                panes[i].SetChat(c);
            }
            SaveLayout(); UpdateInfo();
            App.I.Status("Folder set \"" + s.Name + "\": a new chat per folder." + (skipped > 0 ? " " + skipped + " busy pane(s) kept their chat." : ""));
        }

        // Folder sets: one new chat per folder (up to 6 panes). Busy panes keep their chat.
        void OpenSet(FolderSet s)
        {
            var list = s.Folders.Where(Directory.Exists).Take(6).ToList();
            if (list.Count == 0) { MessageBox.Show(FindForm(), "None of the folders of \"" + s.Name + "\" exist on this PC.", "Folder sets"); return; }
            layout.Layout = list.Count <= 4 ? list.Count.ToString() : "6";
            layout.ColW = new List<float>(); layout.RowH = new List<float>();
            Arrange();
            for (int i = 0; i < list.Count && i < panes.Count; i++)
            {
                if (panes[i].Busy) continue;
                var c = Blank(i); c.Folder = list[i]; c.Title = "";
                panes[i].SetChat(c);
            }
            SaveLayout(); UpdateInfo();
            App.I.Status("Opened folder set: " + s.Name + " (one chat per folder).");
        }

        // ---------- chat history manager: search, sort, many at once ----------
        void ShowHistory()
        {
            var cols = new[] { "Last message", "Chat", "Agents", "Folder", "Messages", "Created" };
            Func<List<HistRow>> rows = () => AgentStore.Chats.Where(c => !AssistantHarness.IsAssistant(c) && c.HasContent).Select(c => new HistRow
            {
                Tag = c, Fav = c.Fav, Time = new DateTime(Math.Max(c.Updated, c.Created)),
                Cells = new[] { new DateTime(Math.Max(c.Updated, c.Created)).ToString("yyyy-MM-dd HH:mm"), c.Title.Length > 0 ? c.Title : "(no title)",
                    c.Council ? "Model council (" + c.Members.Count + ")" : string.Join(", ", c.Agents.Select(AgentStore.NameOf)), c.Folder, c.Messages.Count.ToString(), new DateTime(c.Created).ToString("yyyy-MM-dd") }
            }).ToList();
            Func<List<HistRow>, List<AgentChat>> chats = sel => sel.Select(r => (AgentChat)r.Tag).ToList();
            var actions = new List<HistAction>
            {
                new HistAction { Name = "Open", Primary = true, CloseAfter = true, Run = sel => { foreach (var c in chats(sel).Take(Visible_)) OpenChat(c); } },
                new HistAction { Name = "★ Favorite on / off", Run = sel => { foreach (var c in chats(sel)) { c.Fav = !c.Fav; AgentStore.Save(c); } } },
                new HistAction { Name = "Rename...", Run = sel => { var c = chats(sel)[0]; var v = Ui.Ask("Chat name", "Name", c.Title, FindForm()); if (v != null) { c.Title = v.Trim(); AgentStore.Save(c); } } },
                new HistAction { Name = "Move to folder…", Run = sel => { var name = Ui.Ask("Move chats", "Folder name (empty removes folder)", "", FindForm()); if (name != null) foreach (var c in chats(sel)) { c.Collection = name.Trim(); AgentStore.Save(c); } } },
                new HistAction { Name = "Archive / restore", Run = sel => { foreach (var c in chats(sel)) { c.Archived = !c.Archived; AgentStore.Save(c); } } },
                new HistAction { Name = "Copy as Markdown", Run = sel => App.I.CopyText(string.Join("\r\n\r\n---\r\n\r\n", chats(sel).Select(AgentStore.Markdown))) },
                new HistAction { Name = "Export...", Run = sel => { foreach (var c in chats(sel).Take(20)) Export(c); } },
                new HistAction { Name = "Delete", Run = sel =>
                    {
                        var list = chats(sel).Where(c => !panes.Any(p => p.Chat == c)).ToList();
                        if (list.Count == 0 || MessageBox.Show(FindForm(), "Delete " + list.Count + " chat(s) for good? (Chats open in a pane are kept.)", "Agents", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                        foreach (var c in list) AgentStore.Delete(c);
                    } },
                new HistAction { Name = "Delete older than 30 days (not ★)", NeedsSelection = false, Run = sel =>
                    {
                        long cut = DateTime.Now.AddDays(-30).Ticks;
                        var list = AgentStore.Chats.Where(c => !AssistantHarness.IsAssistant(c) && !c.Fav && Math.Max(c.Updated, c.Created) < cut && !panes.Any(p => p.Chat == c)).ToList();
                        if (list.Count == 0) { App.I.Status("No chats older than 30 days."); return; }
                        if (MessageBox.Show(FindForm(), "Delete " + list.Count + " chat(s) older than 30 days (favorites kept)?", "Agents", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
                        foreach (var c in list) AgentStore.Delete(c);
                    } },
                new HistAction { Name = "Export CSV...", NeedsSelection = false, Run = sel => HistoryView.ExportCsv(FindForm(), "agent-chats", cols, sel.Count > 0 ? sel : rows()) },
            };
            using (var v = new HistoryView("Agents chat history", cols, new[] { 130, 300, 190, 300, 70, 90 }, rows, actions)) v.ShowDialog(FindForm());
            history.Invalidate(true); UpdateInfo();
        }

        // ---------- collaboration between panes ----------
        public void OpenChatPublic(AgentChat c) { if (!AgentStore.Loaded) { AgentStore.LoadAll(() => OpenChat(c)); return; } OpenChat(c); }
        public void SendToOthers(ChatPane from, string text)
        {
            int n = 0;
            foreach (var p in panes.Take(Visible_)) if (p != from && !p.Busy) { p.Send(text); n++; }
            App.I.Status(n == 0 ? "No other free pane. Add a pane with the layout buttons." : "Sent to " + n + " pane(s).");
        }
        public ChatPane EmptyPaneOr(ChatPane fallback)
        {
            return panes.Take(Visible_).FirstOrDefault(p => p.IsEmpty && !p.Busy) ?? fallback;
        }

        public void NewChatIn(ChatPane p)
        {
            if (p == null) return;
            if (p.Busy && MessageBox.Show(FindForm(), "This pane is working. Stop it and start a new chat?", App.Name, MessageBoxButtons.YesNo) != DialogResult.Yes) return;
            var old = p.Chat;
            var c = Blank(panes.IndexOf(p));
            if (old != null) { c.Agents.Clear(); c.Agents.AddRange(old.Agents); if (old.Folder.Length > 0) c.Folder = old.Folder; c.Mode = old.Mode; }
            p.SetChat(c); p.FocusInput(); SaveLayout();
        }

        void OpenChat(AgentChat c)
        {
            var already = panes.Take(Visible_).FirstOrDefault(p => p.Chat == c);
            if (already != null) { SetActive(already); already.FocusInput(); return; }
            // Prefer an empty pane, then the active one if it is idle.
            var target = panes.Take(Visible_).FirstOrDefault(p => p.IsEmpty && !p.Busy) ?? (active != null && !active.Busy ? active : panes.Take(Visible_).FirstOrDefault(p => !p.Busy));
            if (target == null) { MessageBox.Show(FindForm(), "Every pane is working. Wait, stop one, or pick a bigger layout.", App.Name); return; }
            target.SetChat(c); SetActive(target); target.FocusInput(); SaveLayout();
        }

        void Broadcast()
        {
            string text = broadcast.Text.Trim(); if (text.Length == 0) return;
            int sent = 0;
            foreach (var p in panes.Take(Visible_)) if (!p.Busy) { p.Send(text); sent++; }
            broadcast.Clear();
            App.I.Status("Sent to " + sent + " pane(s).");
        }

        public void Export(AgentChat c)
        {
            using (var d = new SaveFileDialog { Filter = "Markdown (*.md)|*.md|Text (*.txt)|*.txt", FileName = MakeName(c.Title.Length > 0 ? c.Title : "chat") + ".md" })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, AgentStore.Markdown(c), new UTF8Encoding(false)); } catch (Exception ex) { MessageBox.Show(FindForm(), ex.Message, App.Name); }
            }
        }
        static string MakeName(string s) { foreach (var ch in Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_'); return s.Length > 60 ? s.Substring(0, 60) : s; }

        // From other pages ("Agents here"): open a new chat in this folder.
        public void InsertText(string text)
        {
            if (!started) OnVisibleChanged(EventArgs.Empty);
            var p = active ?? panes[0];
            p.InsertText(text);
        }
        public void UseFolder(string folder)
        {
            if (!started) OnVisibleChanged(EventArgs.Empty);
            var p = panes.Take(Visible_).FirstOrDefault(x => x.IsEmpty && !x.Busy) ?? active ?? panes[0];
            if (p.Busy) { p = panes.Take(Visible_).FirstOrDefault(x => !x.Busy); if (p == null) return; }
            if (!p.IsEmpty) NewChatIn(p);
            p.Chat.Folder = folder; MetaStore.Touch("folders", folder);
            p.SetChat(p.Chat); SetActive(p); p.FocusInput();
        }
    }
}
