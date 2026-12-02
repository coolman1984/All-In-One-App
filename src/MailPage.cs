using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace StickyPro
{
    // Mail: the Knox Desktop mailbox inside the app, read only (see MailBox.cs for where the data comes from).
    //  Folders | message list (instant search, Unread / Attached filters, sort by any column) | the mail as HTML.
    class MailPage : Panel
    {
        readonly TreeView tree;
        readonly ListView list;
        readonly TextBox search;
        readonly CheckBox allBoxes, unreadOnly, attachOnly;
        readonly Label status, readerInfo;
        readonly Control moreHeaders;
        readonly WebView2 web;
        readonly Panel reader;
        List<MailEntry> view = new List<MailEntry>();
        string folder = "inbox"; int sortCol = 4; bool sortDesc = true;
        bool webReady, webStarting, loaded, loading, filling, buildingTree;
        string pendingPage;
        MailEntry shown;
        readonly System.Windows.Forms.Timer refresh, searchDelay, readDelay;
        int viewSeq, lastVersion = -1;
        bool wasIndexing, readPending, moreAvailable;
        Font bold;

        public MailPage()
        {
            Dock = DockStyle.Fill; Visible = false;
            var bar = MainForm.Bar();
            bar.Controls.Add(MainForm.Heading("Mail"));
            search = Ui.Search("Search subject, sender, recipients");
            search.Width = Ui.S(245);
            search.TextChanged += delegate { searchDelay.Stop(); searchDelay.Start(); };
            bar.Controls.Add(search);
            allBoxes = new CheckBox { Text = "All folders", AutoSize = true, Margin = new Padding(Ui.S(8), Ui.S(8), 0, 0) };
            unreadOnly = new CheckBox { Text = "Unread", AutoSize = true, Margin = new Padding(Ui.S(8), Ui.S(8), 0, 0) };
            attachOnly = new CheckBox { Text = "Attached", AutoSize = true, Margin = new Padding(Ui.S(8), Ui.S(8), 0, 0) };
            allBoxes.CheckedChanged += delegate { ScopeChanged(); };
            unreadOnly.CheckedChanged += delegate { Fill(); };
            attachOnly.CheckedChanged += delegate { Fill(); };
            foreach (var c in new[] { allBoxes, unreadOnly, attachOnly }) bar.Controls.Add(c);
            bar.Controls.Add(Ui.Btn("Refresh", delegate { Reload(); }));
            moreHeaders = Ui.Btn("Load more headers", delegate { StartHeaders(MailBox.MoreBatch); });
            bar.Controls.Add(moreHeaders);
            bar.Controls.Add(Ui.Btn("Open Knox Desktop", delegate { try { Process.Start(@"C:\mySingle\DesktopMessage\mySingleDesktopMessage.exe"); } catch (Exception ex) { status.Text = ex.Message; } }));

            searchDelay = new System.Windows.Forms.Timer { Interval = 250 };
            searchDelay.Tick += delegate { searchDelay.Stop(); Fill(); };
            readDelay = new System.Windows.Forms.Timer { Interval = 150 };
            readDelay.Tick += delegate { readDelay.Stop(); ReadMail(); };

            // folders
            tree = new TreeView { Dock = DockStyle.Left, Width = Ui.S(230), BorderStyle = BorderStyle.None, HideSelection = false, FullRowSelect = true, ShowLines = false, ItemHeight = Ui.S(28), Font = Ui.Base };
            tree.AfterSelect += (s, e) =>
            {
                var key = e.Node.Tag as string;
                if (key == null || buildingTree || key == folder) return;
                folder = key;
                ScopeChanged();
            };

            // list
            list = new ListView { Dock = DockStyle.Left, Width = Ui.S(700), View = View.Details, VirtualMode = true, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, MultiSelect = false, Font = Ui.Base };
            list.Columns.Add("", Ui.S(26)); list.Columns.Add("Subject", Ui.S(330)); list.Columns.Add("From", Ui.S(170)); list.Columns.Add("Type", Ui.S(50)); list.Columns.Add("Date", Ui.S(120));
            list.RetrieveVirtualItem += (s, e) => e.Item = Item(e.ItemIndex);
            list.SelectedIndexChanged += delegate { if (!filling) ShowSelected(); };
            list.ColumnClick += (s, e) => { if (sortCol == e.Column) sortDesc = !sortDesc; else { sortCol = e.Column; sortDesc = e.Column == 4; } Fill(); };
            list.ItemActivate += delegate { if (shown != null) App.I.OpenInBrowser(shown.Path); };
            list.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.F) { search.Focus(); e.SuppressKeyPress = true; } };
            list.ContextMenuStrip = ListMenu();

            // reader
            reader = new Panel { Dock = DockStyle.Fill, BackColor = Ui.Card };
            readerInfo = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted, Font = Ui.Base, Text = "No item has been selected.\nPlease select an item from the list." };
            web = new WebView2 { Dock = DockStyle.Fill, Visible = false, DefaultBackgroundColor = Color.White };
            reader.Controls.Add(web); reader.Controls.Add(readerInfo);

            status = new Label { Dock = DockStyle.Bottom, Height = Ui.S(22), ForeColor = Ui.Muted, Font = Ui.Small, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
            var body = new Panel { Dock = DockStyle.Fill };
            body.Controls.Add(reader); body.Controls.Add(list); body.Controls.Add(tree);
            Controls.Add(body); Controls.Add(status); Controls.Add(bar);
            PaneGrip.Attach(list, "mail.list", Ui.S(260));
            PaneGrip.Attach(tree, "mail.folders", Ui.S(140));

            refresh = new System.Windows.Forms.Timer { Interval = 400 };
            refresh.Tick += delegate { if (Visible) Progress(); };
            Ui.Theme(this);
            reader.BackColor = Ui.Card;
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (refresh == null || Disposing || IsDisposed) return;
            refresh.Enabled = Visible;
            if (Visible)
            {
                if (!loaded) Reload();
                else { StartHeaders(MailBox.RecentBatch); ShowSelected(); }
            }
            else
            {
                searchDelay.Stop();
                MailBox.StopIndexing();
                if (readPending) ClearPreview();
            }
        }

        void Reload()
        {
            if (loading) return;
            if (!IsHandleCreated) CreateControl();
            if (readPending) ClearPreview();
            loading = true;
            moreHeaders.Enabled = false;
            status.Text = "Reading the Knox Desktop mail folder...";
            MailBox.Reload(() =>
            {
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        loading = false;
                        loaded = true;
                        lastVersion = MailBox.IndexVersion;
                        BuildTree();
                        Fill();
                        StartHeaders(MailBox.RecentBatch);
                    }));
                }
                catch (InvalidOperationException) { }
            });
        }

        string Scope { get { return allBoxes.Checked ? "*" : folder; } }

        void ScopeChanged()
        {
            ClearPreview();
            Fill();
            StartHeaders(MailBox.RecentBatch);
        }

        void StartHeaders(int count)
        {
            if (!loading && loaded && Visible && MailBox.Error == null)
            {
                MailBox.StartIndexing(Scope, count);
                moreAvailable = MailBox.Indexing || MailBox.HasHeaders(Scope);
            }
            Progress();
        }

        void BuildTree()
        {
            buildingTree = true;
            tree.BeginUpdate(); tree.Nodes.Clear();
            var all = tree.Nodes.Add("All mail  " + MailBox.All.Count.ToString("N0")); all.Tag = "*";
            if (folder == "*") tree.SelectedNode = all;
            foreach (var g in MailBox.Folders.GroupBy(f => f.Group))
            {
                var gn = tree.Nodes.Add(g.Key); gn.NodeFont = new Font(Ui.Base, FontStyle.Bold); gn.ForeColor = Ui.Muted;
                foreach (var f in g) { var n = gn.Nodes.Add(f.Name + "  " + f.Count.ToString("N0")); n.Tag = f.Key; if (f.Key == folder) tree.SelectedNode = n; }
                gn.Expand();
            }
            if (tree.SelectedNode == null) { folder = "*"; tree.SelectedNode = all; }
            tree.EndUpdate();
            buildingTree = false;
        }

        // The archive can contain tens of thousands of messages. Filter and sort away from WinForms.
        void Fill()
        {
            if (loading || !loaded) return;
            int token = Interlocked.Increment(ref viewSeq), column = sortCol;
            string scope = Scope;
            bool unread = unreadOnly.Checked, attached = attachOnly.Checked, descending = sortDesc;
            var source = MailBox.All;
            var terms = search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var rows = new List<MailEntry>();
                foreach (var entry in source)
                {
                    if (token != Volatile.Read(ref viewSeq)) return;
                    if (scope != "*" && entry.Folder != scope) continue;
                    if (!entry.Indexed && (unread || attached || terms.Length > 0)) continue;
                    if (unread && entry.Read || attached && !entry.Attach) continue;
                    if (terms.All(t => Contains(entry.Subject, t) || Contains(entry.From, t) || Contains(entry.FromAddr, t) ||
                        Contains(entry.To, t) || Contains(entry.Cc, t))) rows.Add(entry);
                }
                switch (column)
                {
                    case 0: rows = Sorted(rows, e => e.Attach, descending); break;
                    case 1: rows = Sorted(rows, e => e.Subject, descending); break;
                    case 2: rows = Sorted(rows, e => e.From, descending); break;
                    case 3: rows = Sorted(rows, e => MailBox.TypeFor(e), descending); break;
                    default: rows = Sorted(rows, e => e.Date, descending); break;
                }
                try { BeginInvoke((Action)(() => { if (token == viewSeq) SetRows(rows); })); }
                catch (InvalidOperationException) { }
            });
        }

        static bool Contains(string field, string value) { return field.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0; }

        static List<MailEntry> Sorted<T>(List<MailEntry> rows, Func<MailEntry, T> key, bool desc)
        { return (desc ? rows.OrderByDescending(key) : rows.OrderBy(key)).ToList(); }

        void SetRows(List<MailEntry> rows)
        {
            int oldIndex = list.SelectedIndices.Count == 0 ? -1 : list.SelectedIndices[0];
            string selected = oldIndex >= 0 && oldIndex < view.Count ? view[oldIndex].Path : null;
            int top = list.TopItem == null ? 0 : list.TopItem.Index;
            int i = selected == null ? -1 : rows.FindIndex(e => string.Equals(e.Path, selected, StringComparison.OrdinalIgnoreCase));
            filling = true;
            list.BeginUpdate();
            try
            {
                list.SelectedIndices.Clear();
                view = rows;
                list.VirtualListSize = view.Count;
                if (i >= 0) list.SelectedIndices.Add(i);
                if (view.Count > 0 && top > 0) list.TopItem = list.Items[Math.Min(top, view.Count - 1)];
            }
            finally { list.EndUpdate(); filling = false; }
            if (i >= 0) ShowMail(rows[i]);
            else if (selected != null) ClearPreview();
            list.Invalidate();
            Progress();
        }

        ListViewItem Item(int i)
        {
            if (i < 0 || i >= view.Count) return new ListViewItem("");
            var e = view[i];
            var it = new ListViewItem(e.Attach ? "\U0001F4CE" : "");
            it.SubItems.Add(e.Indexed ? e.Subject : Path.GetFileName(e.Path));
            it.SubItems.Add(e.From);
            it.SubItems.Add(e.Indexed ? MailBox.TypeFor(e) : "");
            it.SubItems.Add(e.Date.ToString("yyyy-MM-dd HH:mm"));
            if (!e.Read) { if (bold == null) bold = new Font(list.Font, FontStyle.Bold); it.Font = bold; }
            if (!e.Indexed) it.ForeColor = Ui.Muted;
            return it;
        }

        void Progress()
        {
            if (loading) return;
            if (MailBox.Error != null) { status.Text = MailBox.Error; return; }
            int version = MailBox.IndexVersion, done = MailBox.IndexedCount, total = MailBox.All.Count;
            bool indexing = MailBox.Indexing;
            if (version != lastVersion || wasIndexing && !indexing)
            {
                lastVersion = version;
                list.Invalidate();
                if (!indexing) moreAvailable = MailBox.HasHeaders(Scope);
                if (!indexing || search.TextLength != 0 || unreadOnly.Checked || attachOnly.Checked) Fill();
            }
            wasIndexing = indexing;
            moreHeaders.Enabled = loaded && !indexing && moreAvailable;
            status.Text = view.Count.ToString("N0") + " shown  ·  " + done.ToString("N0") + " of " + total.ToString("N0") + " headers searchable" +
                (indexing ? "  ·  Loading headers…" : "");
        }

        // ---------- reading ----------
        async void InitWeb()
        {
            webStarting = true;
            try
            {
                WebViewHost.Runtime();
                string profile = Path.Combine(Store.Dir, "browser", "mail");
                Directory.CreateDirectory(profile);
                var env = await CoreWebView2Environment.CreateAsync(null, profile, null);
                if (IsDisposed || web.IsDisposed) return;
                await web.EnsureCoreWebView2Async(env);
                if (IsDisposed || web.IsDisposed || web.CoreWebView2 == null) return;
                var core = web.CoreWebView2;
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.IsStatusBarEnabled = true;
                string mailDir = new Uri(Path.Combine(Path.GetTempPath(), "AllInOne-mail") + "\\").AbsoluteUri;
                core.NavigationStarting += (s, e) =>
                {
                    string u = e.Uri ?? "";
                    if (u.StartsWith("data:") || u.StartsWith("about:")) return;
                    bool attachment = u.IndexOf("/AllInOne-mail/att/", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!attachment && u.StartsWith(mailDir, StringComparison.OrdinalIgnoreCase)) return;
                    e.Cancel = true;
                    BeginInvoke((Action)(() => OpenLink(u)));
                };
                core.NewWindowRequested += (s, e) => { e.Handled = true; string u = e.Uri; BeginInvoke((Action)(() => OpenLink(u))); };
                webReady = true;
                if (pendingPage != null) { var p = pendingPage; pendingPage = null; Navigate(p); }
            }
            catch (Exception ex)
            {
                App.Log("Mail reader: " + ex.Message);
                if (pendingPage != null && !IsDisposed) readerInfo.Text = "The mail reader needs Microsoft Edge WebView2.";
                pendingPage = null;
            }
            finally { webStarting = false; }
        }

        void OpenLink(string u)
        {
            try
            {
                if (u.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                {
                    string path = new Uri(u).LocalPath;
                    if (DocumentsPage.Handles(path)) App.I.OpenDocument(path, false);
                    else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                else if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) App.I.OpenInBrowser(u);
                else if (u.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)) App.I.CopyText(u.Substring(7));
            }
            catch (Exception ex) { status.Text = ex.Message; }
        }

        int readSeq;
        void ShowSelected()
        {
            if (!Visible) return;
            if (list.SelectedIndices.Count == 0) { if (shown != null) ClearPreview(); return; }
            int row = list.SelectedIndices[0];
            if (row < view.Count) ShowMail(view[row]);
        }

        void ClearPreview()
        {
            Interlocked.Increment(ref readSeq);
            readDelay.Stop();
            MailBox.CancelRead();
            pendingPage = null;
            shown = null;
            readPending = false;
            web.Visible = false;
            readerInfo.Visible = true;
            readerInfo.Text = "Select a message.";
        }

        void ShowMail(MailEntry e)
        {
            if (shown != null && e.Mtime == shown.Mtime && e.Size == shown.Size &&
                string.Equals(e.Path, shown.Path, StringComparison.OrdinalIgnoreCase)) { shown = e; return; }
            Interlocked.Increment(ref readSeq);
            MailBox.ReserveRead();
            pendingPage = null;
            shown = e;
            readPending = true;
            web.Visible = false; readerInfo.Visible = true;
            readerInfo.Text = "Opening message" + (e.Size > 5000000 ? " (" + (e.Size / 1048576) + " MB)" : "") + "…";
            readDelay.Stop();
            readDelay.Start();
        }

        void ReadMail()
        {
            var entry = shown;
            if (entry == null || !Visible) return;
            int seq = readSeq;
            MailBox.ReadFull(entry, (bytes, err) =>
            {
                if (seq != Volatile.Read(ref readSeq)) return;
                string page = null;
                if (bytes != null)
                    try { page = Mail.BytesToHtml(bytes, entry.Path, () => seq != Volatile.Read(ref readSeq)); }
                    catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (seq != readSeq) return;
                        readPending = false;
                        if (page == null) { readerInfo.Text = "Could not open this mail: " + err; return; }
                        Navigate(page);
                    }));
                }
                catch { }
            });
        }

        void Navigate(string page)
        {
            if (!webReady) { pendingPage = page; if (!webStarting) InitWeb(); return; }
            readerInfo.Visible = false; web.Visible = true;
            web.CoreWebView2.Navigate(new Uri(page).AbsoluteUri);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && refresh != null)
            {
                MailBox.StopIndexing();
                MailBox.CancelRead();
                Interlocked.Increment(ref readSeq);
                Interlocked.Increment(ref viewSeq);
                refresh.Dispose();
                searchDelay.Dispose();
                readDelay.Dispose();
                if (bold != null) bold.Dispose();
            }
            base.Dispose(disposing);
        }

        ContextMenuStrip ListMenu()
        {
            var m = Ui.Menu();
            m.Items.Add("Open in a Browser tab", null, delegate { if (shown != null) App.I.OpenInBrowser(shown.Path); });
            m.Items.Add("Show the file in Explorer", null, delegate { if (shown != null) App.I.OpenInExplorerPage(Path.GetDirectoryName(shown.Path)); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Copy subject", null, delegate { if (shown != null) App.I.CopyText(shown.Subject); });
            m.Items.Add("Copy sender address", null, delegate { if (shown != null) App.I.CopyText(shown.FromAddr); });
            m.Items.Add("Copy file path", null, delegate { if (shown != null) App.I.CopyText(shown.Path); });
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Search mails from this sender", null, delegate { if (shown != null) { allBoxes.Checked = true; search.Text = shown.FromAddr; } });
            m.Items.Add("Search this conversation", null, delegate { if (shown != null) { allBoxes.Checked = true; search.Text = System.Text.RegularExpressions.Regex.Replace(shown.Subject, @"^((re|fw|fwd)\s*:\s*|\[[^\]]*\]\s*)+", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Trim(); } });
            Ui.ThemeMenu(m);
            return m;
        }

        // For the Assistant / MCP: what the page shows now.
        public string CurrentFolder { get { return folder; } }
        public MailEntry Current { get { return shown; } }
        public int ShownCount { get { return view.Count; } }
    }
}
