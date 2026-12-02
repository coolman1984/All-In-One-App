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
    // Transcript: your messages on the right, agent answers as cards with code blocks, tool calls as quiet lines.
    // ---------------------------------------------------------------------------------------------------
    class ChatView : Panel
    {
        AgentChat chat;
        public string Working;         // "Codex is working" while a turn runs
        public Action<AgentMsg, ContextMenuStrip> CustomMenu;   // set by the Team page: replaces the right-click menu
        public string EmptyText;                                  // set by the Team page: text of an empty room
        public long WorkingSince;
        public string LastTool;
        class Seg { public string FileName, Info; public string Text; public bool Code; public int H; public List<MdBlock> Md; }
        class Item { public AgentMsg M; public List<Seg> Segs; public int Y, H; public Rectangle Box; public string Shown; }
        // A user bubble shows at most this many characters. Measuring and wrapping a whole inserted file (up to 256 KB)
        // on every layout and paint froze the pane, and GDI text measuring returns wrong sizes past about 43,000 characters.
        const int BubbleChars = 3000;
        // Text between ⟦ and ⟧ at the start of a message is context for the agent (page, note, rules); it is not shown.
        public static string ShownText(string text) { if (text != null && text.StartsWith("⟦")) { int e = text.IndexOf("⟧"); if (e > 0) return text.Substring(e + 1).TrimStart('\r', '\n', ' '); } return text ?? ""; }
        static string Bubble(string text)
        {
            text = ShownText(text);
            if (text.Length <= BubbleChars) return text;
            int cut = BubbleChars;
            if (char.IsHighSurrogate(text[cut - 1])) cut--;
            return text.Substring(0, cut) + "\r\n\r\n... " + (text.Length - cut).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) +
                " more characters not shown. The agent gets the full message; right-click > Copy message copies all of it.";
        }
        readonly List<Item> items = new List<Item>();
        AgentMsg foundMessage;
        int measuredFor = -1, measuredCount = -1;
        static Font mono;
        public event Action<string> Status;
        public event Action<string, string> Collab;   // ("quote" | "ask" | "panes", text)
        public event Action<AgentMsg> Branch;
        readonly ContextMenuStrip menu;
        const TextFormatFlags Wrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;

        // ----- chat text size (Settings.AgentTextScale): message text only, headers keep the interface size -----
        public static event Action ZoomChanged;
        public static float Zoom { get { return Store.Settings.AgentTextScale; } }
        static Font zBase, zSmall, zMono; static string zKey;
        static void ZFonts()
        {
            string key = Zoom + "|" + Ui.Base.GetHashCode() + "|" + Mono.GetHashCode();
            if (key == zKey) return;
            zKey = key;
            zBase = new Font(Ui.Base.FontFamily, Ui.Base.Size * Zoom); zSmall = new Font(Ui.Small.FontFamily, Ui.Small.Size * Zoom); zMono = new Font(Mono.FontFamily, Mono.Size * Zoom);
        }
        static Font TBase { get { ZFonts(); return zBase; } }
        static Font TSmall { get { ZFonts(); return zSmall; } }
        static Font TMono { get { ZFonts(); return zMono; } }
        public static void SetZoom(float z)
        {
            z = (float)Math.Round(Math.Max(0.7f, Math.Min(2.5f, z)), 2);
            if (z == Store.Settings.AgentTextScale) return;
            Store.Settings.AgentTextScale = z; Store.MarkSettings();
            var h = ZoomChanged; if (h != null) h();
        }
        void OnZoom() { if (IsDisposed) return; measuredFor = -1; Relayout(false); Invalidate(); }
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ZoomChanged += OnZoom; }
        protected override void OnHandleDestroyed(EventArgs e) { ZoomChanged -= OnZoom; base.OnHandleDestroyed(e); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0) { SetZoom(Zoom + (e.Delta > 0 ? 0.1f : -0.1f)); return; }   // Ctrl+wheel = text size
            base.OnMouseWheel(e);
        }

        public static Font Mono
        {
            get
            {
                if (mono == null)
                {
                    string f = Store.Settings.MonoFont; float sz = Math.Max(8f, Store.Settings.MonoFontSize - 0.5f);
                    foreach (var name in new[] { f, "Cascadia Mono", "Consolas" })
                    {
                        if (string.IsNullOrEmpty(name)) continue;
                        try { var t = new Font(name, sz); if (string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase)) { mono = t; break; } t.Dispose(); } catch { }
                    }
                    if (mono == null) mono = new Font(FontFamily.GenericMonospace, sz);
                }
                return mono;
            }
        }

        public ChatView()
        {
            DoubleBuffered = true; AutoScroll = true; BackColor = Ui.Bg;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            menu = Ui.Menu(true); Ui.ThemeMenu(menu);
        }
        public void SetChat(AgentChat c) { chat = c; foundMessage = null; measuredFor = -1; links.Clear(); Relayout(true); }
        public string FindMessage(string query, int direction)
        {
            if (chat != null && items.Count != chat.Messages.Count) Relayout(false);
            var matches = string.IsNullOrWhiteSpace(query) ? new List<Item>() :
                items.Where(i => i.M.Text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (matches.Count == 0)
            {
                foundMessage = null; Invalidate();
                return string.IsNullOrWhiteSpace(query) ? "" : "0 matches";
            }
            int previous = matches.FindIndex(i => i.M == foundMessage);
            int index = direction == 0 || previous < 0 ? (direction < 0 ? matches.Count - 1 : 0) :
                (previous + direction + matches.Count) % matches.Count;
            var hit = matches[index];
            foundMessage = hit.M;
            AutoScrollPosition = new Point(0, Math.Max(0, hit.Y - Ui.S(4)));
            Invalidate();
            return (index + 1) + " / " + matches.Count;
        }
        protected override void OnScroll(ScrollEventArgs se) { base.OnScroll(se); Invalidate(); }   // no half-moved pictures while scrolling
        readonly List<MdLink> links = new List<MdLink>();
        MdLink LinkAt(Point p) { var q = new Point(p.X, p.Y - AutoScrollPosition.Y); return links.LastOrDefault(l => l.R.Contains(q)); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); var l = LinkAt(e.Location); Cursor = l != null || FileAt(e.Location) != null ? Cursors.Hand : Cursors.Default; }

        static List<Seg> Split(string text)
        {
            var segs = new List<Seg>();
            var lines = (text ?? "").Replace("\r", "").Split('\n');
            var sb = new StringBuilder(); bool code = false; string fileName = null;
            int fenceWidth = 0;
            Action flush = () => {
                string value = sb.Length > 0 ? sb.ToString(0, sb.Length - 1) : "";
                if (fileName != null || value.Trim().Length > 0) segs.Add(new Seg { Text = value, Code = code, FileName = fileName, Info = fileName != null ? ChatFiles.Describe(fileName, value) : null });
                sb.Length = 0;
            };
            foreach (var l in lines)
            {
                string marker = l.Trim();
                int ticks = 0;
                while (ticks < marker.Length && marker[ticks] == (char)96) ticks++;
                bool closes = code && ticks >= fenceWidth && ticks == marker.Length;
                if (closes || (!code && ticks >= 3))
                {
                    flush(); code = !code; fileName = null;
                    fenceWidth = code ? ticks : 0;
                    string info = marker.Substring(ticks).Trim();
                    if (code && info.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    {
                        string proposed = info.Substring(5).Trim();
                        if (ChatFiles.IsName(proposed)) fileName = proposed;
                    }
                    continue;
                }
                if (!code && l.Trim().Length == 0 && sb.Length > 0) { flush(); continue; }
                sb.Append(l).Append('\n');
            }
            if (code) fileName = null; // A partial streamed file stays visible as code.
            flush();
            return segs;
        }

        public void Relayout(bool stickToBottom)
        {
            if (chat == null) { items.Clear(); AutoScrollMinSize = Size.Empty; Invalidate(); return; }
            bool atBottom = stickToBottom || -AutoScrollPosition.Y + ClientSize.Height >= AutoScrollMinSize.Height - Ui.S(40);
            int w = ClientSize.Width;
            if (w != measuredFor) { items.Clear(); measuredFor = w; links.Clear(); }
            // Only new messages are measured; existing ones keep their size until the width changes.
            if (items.Count > chat.Messages.Count) items.Clear();
            using (var g = CreateGraphics())
            {
                int y = items.Count > 0 ? items[items.Count - 1].Y + items[items.Count - 1].H : Ui.S(12);
                for (int i = items.Count; i < chat.Messages.Count; i++)
                {
                    var it = new Item { M = chat.Messages[i] };
                    Measure(g, it, w);
                    it.Y = y; y += it.H;
                    items.Add(it);
                }
                AutoScrollMinSize = new Size(0, y + Ui.S(Working != null ? 64 : 16));
            }
            measuredCount = chat.Messages.Count;
            if (atBottom) ScrollToBottom();
            Invalidate();
        }
        public void ScrollToBottom() { AutoScrollPosition = new Point(0, Math.Max(0, AutoScrollMinSize.Height - ClientSize.Height)); }
        public void JumpToVerdict()
        {
            var last = items.FindLastIndex(i => i.M.Role == "agent" && i.M.Label.StartsWith("Verdict · ", StringComparison.Ordinal));
            if (last < 0) { Say("This conversation has no council verdict yet."); return; }
            while (last > 0 && items[last - 1].M.Role == "agent" && items[last - 1].M.Label == items[last].M.Label) last--;
            foundMessage = items[last].M;
            AutoScrollPosition = new Point(0, Math.Max(0, items[last].Y - Ui.S(4))); Invalidate();
        }
        public void InvalidateWorking()
        {
            if (Working == null) return;
            int y = (items.Count > 0 ? items[items.Count - 1].Y + items[items.Count - 1].H : Ui.S(12)) + AutoScrollPosition.Y;
            Invalidate(new Rectangle(0, y, ClientSize.Width, Ui.S(52)));
        }

        void Measure(Graphics g, Item it, int w)
        {
            int pad = Ui.S(14);
            var m = it.M;
            if (m.Role == "tool")
            {
                it.H = Ui.S(22); it.Box = new Rectangle(pad + Ui.S(6), 0, w - pad * 2 - Ui.S(6), Ui.S(20));
                return;
            }
            if (m.Role == "info" || m.Role == "error")
            {
                int tw = w - pad * 2 - Ui.S(24);
                int th = TextRenderer.MeasureText(g, m.Text, TSmall, new Size(Math.Max(40, tw), int.MaxValue), Wrap).Height;
                it.H = th + Ui.S(m.Role == "error" ? 38 : 14); it.Box = new Rectangle(pad, Ui.S(4), w - pad * 2, it.H - Ui.S(8));
                return;
            }
            it.Segs = Split(m.Text);
            if (m.Role == "user")
            {
                int maxW = Math.Max(Ui.S(120), (w - pad * 2) * 82 / 100);
                it.Shown = Bubble(m.Text);
                var sz = TextRenderer.MeasureText(g, it.Shown, TBase, new Size(maxW - Ui.S(24), int.MaxValue), Wrap);
                int bw = Math.Min(maxW, sz.Width + Ui.S(26));
                it.Box = new Rectangle(w - pad - bw, Ui.S(4), bw, sz.Height + Ui.S(18));
                it.H = it.Box.Height + Ui.S(14);
                return;
            }
            // agent card
            int inner = w - pad * 2 - Ui.S(28);
            int h = Ui.S(30);
            foreach (var s in it.Segs)
            {
                if (s.FileName != null) s.H = Ui.S(38);
                else if (s.Code) s.H = TextRenderer.MeasureText(g, s.Text, TMono, new Size(Math.Max(40, inner - Ui.S(16)), int.MaxValue), Wrap).Height + Ui.S(16);
                else { s.Md = Md.Parse(s.Text); Md.Zoom = Zoom; try { s.H = Md.Layout(g, s.Md, Math.Max(40, inner)); } finally { Md.Zoom = 1f; } }   // tables, headings, lists, bold, links
                h += s.H + Ui.S(8);
            }
            it.Box = new Rectangle(pad, Ui.S(4), w - pad * 2, h + Ui.S(4));
            it.H = it.Box.Height + Ui.S(12);
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); if (chat != null && ClientSize.Width != measuredFor && ClientSize.Width > 0) Relayout(false); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(BackColor); g.SmoothingMode = SmoothingMode.AntiAlias;
            if (chat == null) return;
            if (chat.Messages.Count != measuredCount) Relayout(false);
            int oy = AutoScrollPosition.Y;
            var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;
            if (items.Count == 0 && Working == null && EmptyText != null)
            {
                TextRenderer.DrawText(g, EmptyText, Ui.Big, new Rectangle(0, ClientSize.Height / 2 - Ui.S(40), ClientSize.Width, Ui.S(60)), Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
                return;
            }
            if (items.Count == 0 && Working == null) return;
            var clip = e.ClipRectangle;
            links.RemoveAll(l => l.R.IntersectsWith(new Rectangle(clip.X, clip.Y - oy, clip.Width, clip.Height)));
            for (int i = FirstAt(clip.Top - oy); i < items.Count; i++)
            {
                var it = items[i];
                int top = it.Y + oy;
                if (top >= clip.Bottom) break;
                var m = it.M; var box = new Rectangle(it.Box.X, top + it.Box.Y, it.Box.Width, it.Box.Height);
                if (m == foundMessage) using (var marker = new SolidBrush(Ui.Accent))
                    g.FillRectangle(marker, Math.Max(0, box.Left - Ui.S(6)), box.Top, Ui.S(4), box.Height);
                if (m.Role == "tool")
                {
                    using (var b = new SolidBrush(AgentStore.ColorOf(m.Agent))) g.FillEllipse(b, box.X, box.Y + box.Height / 2 - Ui.S(3), Ui.S(6), Ui.S(6));
                    TextRenderer.DrawText(g, m.Text, Mono, new Rectangle(box.X + Ui.S(14), box.Y, box.Width - Ui.S(14), box.Height), Ui.Muted, flags | TextFormatFlags.PathEllipsis);
                }
                else if (m.Role == "info")
                    TextRenderer.DrawText(g, m.Text, TSmall, box, Ui.Muted, Wrap | TextFormatFlags.HorizontalCenter);
                else if (m.Role == "error")
                {
                    using (var path = Ui.Round(box, Ui.S(8))) { using (var b = new SolidBrush(Color.FromArgb(Ui.Dark ? 40 : 22, Ui.Danger))) g.FillPath(b, path); using (var p = new Pen(Color.FromArgb(120, Ui.Danger))) g.DrawPath(p, path); }
                    TextRenderer.DrawText(g, (m.Label.Length > 0 ? m.Label + ": " : m.Agent.Length > 0 ? AgentStore.NameOf(m.Agent) + ": " : ""), Ui.Bold, new Rectangle(box.X + Ui.S(12), box.Y + Ui.S(4), box.Width, Ui.S(18)), Ui.Danger, flags);
                    TextRenderer.DrawText(g, m.Text, TSmall, new Rectangle(box.X + Ui.S(12), box.Y + Ui.S(22), box.Width - Ui.S(24), box.Height - Ui.S(24)), Ui.Text, Wrap);
                }
                else if (m.Role == "user")
                {
                    using (var path = Ui.Round(box, Ui.S(12))) using (var b = new SolidBrush(Ui.AccentFill)) g.FillPath(b, path);
                    TextRenderer.DrawText(g, it.Shown ?? m.Text, TBase, new Rectangle(box.X + Ui.S(13), box.Y + Ui.S(9), box.Width - Ui.S(24), box.Height - Ui.S(14)), Color.White, Wrap);
                }
                else
                {
                    var col = AgentStore.ColorOf(m.Agent);
                    using (var path = Ui.Round(box, Ui.S(12))) { using (var b = new SolidBrush(Ui.Card)) g.FillPath(b, path); using (var p = new Pen(Ui.Line)) g.DrawPath(p, path); }
                    using (var b = new SolidBrush(col)) g.FillEllipse(b, box.X + Ui.S(14), box.Y + Ui.S(13), Ui.S(8), Ui.S(8));
                    string who = m.Label.Length > 0 ? m.Label : AgentStore.NameOf(m.Agent);
                    TextRenderer.DrawText(g, who, Ui.Bold, new Rectangle(box.X + Ui.S(28), box.Y + Ui.S(6), box.Width * 3 / 4, Ui.S(22)), col, flags);
                    if (!string.IsNullOrEmpty(m.Model))
                    {
                        int ww = TextRenderer.MeasureText(g, who, Ui.Bold, new Size(int.MaxValue, Ui.S(22)), TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width;
                        int mx = box.X + Ui.S(28) + ww + Ui.S(10), mw = box.Right - Ui.S(90) - mx;
                        if (mw > Ui.S(60)) TextRenderer.DrawText(g, m.Model, Ui.Small, new Rectangle(mx, box.Y + Ui.S(6), mw, Ui.S(22)), Ui.Muted, flags | TextFormatFlags.EndEllipsis);
                    }
                    TextRenderer.DrawText(g, new DateTime(m.Time).ToString("HH:mm"), Ui.Small, new Rectangle(box.Right - Ui.S(80), box.Y + Ui.S(6), Ui.S(66), Ui.S(22)), Ui.Muted, flags | TextFormatFlags.Right);
                    int y = box.Y + Ui.S(30), x = box.X + Ui.S(14), inner = box.Width - Ui.S(28);
                    foreach (var s in it.Segs)
                    {
                        if (y > clip.Bottom) break;
                        if (y + s.H < clip.Top) { y += s.H + Ui.S(8); continue; }
                        if (s.FileName != null)
                        {
                            var fileBox = new Rectangle(x, y, inner, s.H);
                            using (var path = Ui.Round(fileBox, Ui.S(6))) using (var brush = new SolidBrush(Ui.SelBg)) g.FillPath(brush, path);
                            TextRenderer.DrawText(g, "Click to save the file  ·  " + s.FileName + "  ·  " + s.Info, Ui.Bold, Rectangle.Inflate(fileBox, -Ui.S(10), 0), Ui.Accent, flags);
                        }
                        else if (s.Code)
                        {
                            var cr = new Rectangle(x, y, inner, s.H);
                            using (var path = Ui.Round(cr, Ui.S(6))) using (var b = new SolidBrush(Ui.Dark ? Color.FromArgb(18, 20, 26) : Color.FromArgb(244, 246, 250))) g.FillPath(b, path);
                            TextRenderer.DrawText(g, s.Text, TMono, new Rectangle(x + Ui.S(8), y + Ui.S(8), inner - Ui.S(16), s.H - Ui.S(12)), Ui.Text, Wrap);
                        }
                        else
                        {
                            var fresh = new List<MdLink>();
                            Md.Zoom = Zoom; try { Md.Draw(g, s.Md, x, y, inner, clip, Ui.Text, fresh); } finally { Md.Zoom = 1f; }
                            foreach (var l in fresh) { l.R.Offset(0, -oy); links.Add(l); }   // kept in content coordinates
                        }
                        y += s.H + Ui.S(8);
                    }
                }
            }
            if (Working != null)
            {
                int y = (items.Count > 0 ? items[items.Count - 1].Y + items[items.Count - 1].H : Ui.S(12)) + oy;
                long secs = Math.Max(0, (Store.Now() - WorkingSince) / TimeSpan.TicksPerSecond);
                int dots = (int)((uint)Environment.TickCount / 400 % 4);
                TextRenderer.DrawText(g, Working + new string('.', dots) + "   " + (secs >= 60 ? (secs / 60) + "m " : "") + (secs % 60) + "s", Ui.Bold, new Rectangle(Ui.S(20), y + Ui.S(4), ClientSize.Width - Ui.S(40), Ui.S(22)), Ui.Accent, flags);
                if (!string.IsNullOrEmpty(LastTool)) TextRenderer.DrawText(g, LastTool, Mono, new Rectangle(Ui.S(20), y + Ui.S(26), ClientSize.Width - Ui.S(40), Ui.S(20)), Ui.Muted, flags);
            }
        }

        int FirstAt(int y)
        {
            int lo = 0, hi = items.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (items[mid].Y + items[mid].H <= y) lo = mid + 1; else hi = mid;
            }
            return lo;
        }
        Item At(Point p)
        {
            int y = p.Y - AutoScrollPosition.Y, i = FirstAt(y);
            return i < items.Count && items[i].Y <= y ? items[i] : null;
        }
        Seg FileAt(Point point)
        {
            var it = At(point);
            if (it == null || it.M.Role != "agent" || it.Segs == null) return null;
            int top = it.Y + it.Box.Y + AutoScrollPosition.Y + Ui.S(30);
            foreach (var segment in it.Segs)
            {
                if (point.Y < top) break;
                if (segment.FileName != null && new Rectangle(it.Box.X + Ui.S(14), top, it.Box.Width - Ui.S(28), segment.H).Contains(point)) return segment;
                top += segment.H + Ui.S(8);
            }
            return null;
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button == MouseButtons.Left) {
                var file = FileAt(e.Location);
                if (file != null) { ChatFiles.Choose(this, file.FileName, file.Text); return; }
                var link = LinkAt(e.Location); if (link != null) Md.Open(link.Url); return; }
            if (e.Button != MouseButtons.Right || chat == null) return;
            var it = At(e.Location);
            menu.Items.Clear();
            if (CustomMenu != null) { CustomMenu(it != null ? it.M : null, menu); if (menu.Items.Count > 0) menu.Show(this, e.Location); return; }   // Team page: its own actions
            if (it != null)
            {
                string text = it.M.Text;
                if (it.M.Role == "user" || it.M.Role == "agent")
                    menu.Items.Add("Branch from this message", null, delegate { var h = Branch; if (h != null) h(it.M); });
                if (it.M.Role == "agent")
                {
                    var save = new ToolStripMenuItem("Save reply as");
                    for (int n = 0; n < ChatFiles.Extensions.Length; n++)
                    {
                        string name = "Reply." + ChatFiles.Extensions[n];
                        save.DropDownItems.Add(ChatFiles.Names[n] + "…", null, delegate { ChatFiles.Choose(this, name, text); });
                    }
                    menu.Items.Add(save);
                }
                menu.Items.Add("Copy message", null, delegate { App.I.CopyText(text); Say("Message copied."); });
                menu.Items.Add(AppLinks.SendTo(null, text, FindForm()));   // the answer to a note, task, prompt, Markdown, Browser...
                var code = it.Segs == null ? new List<Seg>() : it.Segs.Where(s => s.Code).ToList();
                if (code.Count > 0)
                {
                    var saveCode = new ToolStripMenuItem("Save code block as file");
                    for (int n = 0; n < code.Count; n++)
                    {
                        var segment = code[n];
                        saveCode.DropDownItems.Add("Block " + (n + 1) + "  ·  " + Short(segment.Text, 32), null,
                            delegate { ChatFiles.Choose(this, "Code.txt", segment.Text, true); });
                    }
                    menu.Items.Add(saveCode);
                }
                if (code.Count > 0) menu.Items.Add("Copy code", null, delegate { App.I.CopyText(string.Join("\n\n", code.Select(s => s.Text))); Say("Code copied."); });
                menu.Items.Add("Save as prompt", null, delegate { Store.NewPrompt(Short(text, 50), text, "Agents"); Say("Saved to Prompts."); });
                menu.Items.Add(new ToolStripSeparator());
                if (it.M.Role == "user") menu.Items.Add("Edit as a new question", null, delegate { var h = Collab; if (h != null) h("edit", text); });
                menu.Items.Add("Quote in my reply", null, delegate { var h = Collab; if (h != null) h("quote", text); });
                menu.Items.Add("Ask another agent about this...", null, delegate { var h = Collab; if (h != null) h("ask", text); });
                menu.Items.Add("Send to the other panes", null, delegate { var h = Collab; if (h != null) h("panes", text); });
                menu.Items.Add(new ToolStripSeparator());
            }
            menu.Items.Add("Copy whole chat (Markdown)", null, delegate { App.I.CopyText(AgentStore.Markdown(chat)); Say("Chat copied as Markdown."); });
            menu.Show(this, e.Location);
        }
        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            var it = At(e.Location);
            if (it != null) { App.I.CopyText(it.M.Text); Say("Message copied."); }
        }
        void Say(string s) { var h = Status; if (h != null) h(s); }
        static string Short(string s, int n) { s = (s ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); return s.Length > n ? s.Substring(0, n) + "..." : s; }
    }
}
