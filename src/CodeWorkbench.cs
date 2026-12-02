using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StickyPro
{
    sealed class WorkbenchFile
    {
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        public string Path, Text, Newline;
        public bool Bom;
        byte[] fingerprint;

        public static WorkbenchFile Read(string path)
        {
            byte[] bytes = System.IO.File.ReadAllBytes(path);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xef && bytes[1] == 0xbb && bytes[2] == 0xbf;
            string raw;
            try { raw = Utf8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)); }
            catch (DecoderFallbackException ex) { throw new InvalidDataException("The editor opens UTF-8 text files.", ex); }
            if (raw.IndexOf('\0') >= 0) throw new InvalidDataException("This file contains binary data.");
            string newline = "\n";
            int firstNewline = raw.IndexOfAny(new[] { '\n', '\r' });
            if (firstNewline >= 0 && raw[firstNewline] == '\r')
                newline = firstNewline + 1 < raw.Length && raw[firstNewline + 1] == '\n' ? "\r\n" : "\r";
            return new WorkbenchFile { Path = path, Text = Normalize(raw), Newline = newline, Bom = bom, fingerprint = Hash(bytes) };
        }

        static byte[] Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create()) return sha.ComputeHash(bytes);
        }

        public bool SameBytes(WorkbenchFile other) { return other != null && fingerprint.SequenceEqual(other.fingerprint); }
        public static string Normalize(string text) { return text.Replace("\r\n", "\n").Replace('\r', '\n'); }

        public WorkbenchFile Save(string text)
        {
            var source = Read(Path);
            if (!SameBytes(source)) throw new IOException("The file changed on disk. Review the changes before saving.");
            string temp = Path + ".aio-" + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var encoding = new UTF8Encoding(Bom, true);
                System.IO.File.WriteAllText(temp, Normalize(text).Replace("\n", Newline), encoding);
                var saved = Read(temp);
                if (!SameBytes(Read(Path))) throw new IOException("The file changed while the save was queued.");
                System.IO.File.Replace(temp, Path, null, true);
                saved.Path = Path;
                return saved;
            }
            finally
            {
                try { System.IO.File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public sealed class WorkbenchHit
    {
        public string Path, Text;
        public int Line;
        public override string ToString() { return System.IO.Path.GetFileName(Path) + ":" + Line + "   " + Text.Trim(); }
    }

    sealed class CodeWorkbench : Panel
    {
        sealed class Document
        {
            public WorkbenchFile File;
            public TabPage Tab;
            public RichTextBox Editor;
            public LineNumbers Gutter;
            public FlowLayoutPanel DiskAlert;
            public bool Saving, Updating, Dirty;
            public int ReloadGeneration;
            public string Text { get { return WorkbenchFile.Normalize(Editor.Text); } }
        }

        static readonly HashSet<string> Ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".git", "node_modules", "bin", "obj", "build-test", "dist" };
        static readonly HashSet<string> CodeExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { ".cs", ".ps1", ".psm1", ".json", ".html", ".htm", ".js", ".css", ".md", ".py", ".sql", ".txt", ".xml", ".yaml", ".yml", ".ini", ".csv", ".log" };
        static readonly Regex syntax = new Regex(@"(?<comment>//[^\n]*|/\*[\s\S]*?\*/|<!--(?:[\s\S]*?)-->|^[\t ]*(?:#|--)[^\n]*)|(?<string>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')|(?<number>\b\d+(?:\.\d+)?\b)|(?<keyword>\b(?:class|public|private|internal|static|void|new|return|if|else|for|foreach|while|using|try|catch|true|false|null|function|const|let|var|def|import|from|SELECT|AS|WHERE|JOIN|INSERT|UPDATE|begin|end)\b|</?[a-z][a-z0-9:-]*)",
            RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(150));
        readonly MainForm main;
        readonly TreeView tree;
        readonly ListBox searchResults;
        readonly TextBox filename, query;
        readonly TabControl tabs;
        readonly Label status;
        readonly Button save, close;
        readonly Panel searchPanel;
        readonly Dictionary<string, Document> docs = new Dictionary<string, Document>(StringComparer.OrdinalIgnoreCase);
        readonly Font codeFont = new Font(FontFamily.GenericMonospace, 10);
        readonly GitDiffPanel diffPanel;
        ProjectProfile profile;
        List<string> indexed = new List<string>();
        int bindingGeneration, fileGeneration, searchGeneration;
        bool started;

        public CodeWorkbench(MainForm main)
        {
            this.main = main;
            Dock = DockStyle.Fill;
            BackColor = Ui.Bg;
            var bar = MainForm.Bar();
            bar.Controls.Add(Ui.Btn("Open file…", delegate { ChooseFile(); }));
            save = Ui.Btn("Save", delegate { SaveClick(); }, true);
            close = Ui.Btn("Close tab", delegate { CloseActive(); });
            bar.Controls.AddRange(new Control[] { save, close, Ui.Btn("Find in file", delegate { FindInFile(); }),
                Ui.Btn("Search project", delegate { OpenSearch(); }), Ui.Btn("Refresh files", delegate { IndexFiles(); }) });

            var navigation = new Panel { Dock = DockStyle.Left, Width = Ui.S(204), Padding = new Padding(0, 0, Ui.S(7), 0) };
            filename = Ui.Search("Filter filenames");
            filename.AccessibleName = "Filter filenames";
            filename.Dock = DockStyle.Top;
            filename.TextChanged += delegate { RenderFileTree(); };
            tree = new TreeView { Dock = DockStyle.Fill, AccessibleName = "Project file tree", HideSelection = false,
                BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.None };
            tree.NodeMouseDoubleClick += delegate(object sender, TreeNodeMouseClickEventArgs e) { OpenFromUi(e.Node.Tag as string, 0); };
            tree.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter || tree.SelectedNode == null) return;
                e.SuppressKeyPress = true;
                OpenFromUi(tree.SelectedNode.Tag as string, 0);
            };
            navigation.Controls.Add(tree);
            navigation.Controls.Add(filename);

            searchPanel = new Panel { Dock = DockStyle.Bottom, Height = Ui.S(136), Visible = false };
            query = Ui.Search("Search project text…");
            query.AccessibleName = "Search project text";
            query.Dock = DockStyle.Fill;
            query.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SearchAsync(); }
                if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; searchPanel.Hide(); }
            };
            var searchBar = new Panel { Dock = DockStyle.Top, Height = Ui.S(31) };
            var go = Ui.Btn("Search", delegate { SearchAsync(); });
            var hide = Ui.Btn("Close", delegate { searchPanel.Hide(); });
            go.Dock = hide.Dock = DockStyle.Right;
            searchBar.Controls.AddRange(new Control[] { query, go, hide });
            searchResults = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "Project text matches" };
            searchResults.DoubleClick += delegate { OpenHit(); };
            searchResults.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; OpenHit(); } };
            searchPanel.Controls.Add(searchResults);
            searchPanel.Controls.Add(searchBar);

            tabs = new WorkspaceTabs { Dock = DockStyle.Fill, AccessibleName = "Open files" };
            tabs.SelectedIndexChanged += delegate { RefreshActions(); };
            status = new Label { Dock = DockStyle.Bottom, Height = Ui.S(24), ForeColor = Ui.Muted, Font = Ui.Small, AutoEllipsis = true };
            status.Text = "Choose a file from the project or open a UTF-8 file.";
            Controls.Add(tabs);
            Controls.Add(searchPanel);
            Controls.Add(navigation);
            Controls.Add(status);
            Controls.Add(bar);
            diffPanel = new GitDiffPanel(this);
            ProjectSync.FilesChanged += FilesChanged;
            RefreshActions();
        }

        public GitDiffPanel DiffPanel { get { return diffPanel; } }
        Document Active { get { return tabs.SelectedTab == null ? null : tabs.SelectedTab.Tag as Document; } }
        public string ActiveFile { get { return Active == null ? "" : Active.File.Path; } }
        public bool HasUnsaved { get { return docs.Values.Any(d => d.Saving || d.Dirty); } }

        public bool CanLeave()
        {
            if (!HasUnsaved) return true;
            Report("Save the edited files before continuing.");
            return false;
        }

        public bool Bind(ProjectProfile next)
        {
            if (SameScope(profile, next)) { profile = next; return true; }
            if (!CanLeave()) return false;
            profile = next;
            Interlocked.Increment(ref bindingGeneration);
            Interlocked.Increment(ref fileGeneration);
            Interlocked.Increment(ref searchGeneration);
            foreach (var doc in docs.Values) doc.Tab.Dispose();
            docs.Clear();
            indexed.Clear();
            searchResults.Items.Clear();
            RenderFileTree();
            diffPanel.Bind(profile == null ? "" : profile.Folder);
            started = false;
            if (Visible) ActivateFiles();
            return true;
        }

        static bool SameScope(ProjectProfile first, ProjectProfile second)
        {
            if (first == null || second == null) return first == second;
            return first.Id == second.Id && string.Equals(first.Folder, second.Folder, StringComparison.OrdinalIgnoreCase) &&
                first.ExtraFolders.SequenceEqual(second.ExtraFolders, StringComparer.OrdinalIgnoreCase);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && tree != null) ActivateFiles();
        }

        void ActivateFiles()
        {
            if (started || profile == null) return;
            started = true;
            IndexFiles();
            if (!string.IsNullOrEmpty(profile.LastWorkbenchFile)) OpenFromUi(profile.LastWorkbenchFile, 0);
        }

        async void IndexFiles()
        {
            if (profile == null) return;
            int request = Interlocked.Increment(ref fileGeneration);
            var roots = new[] { profile.Folder }.Concat(profile.ExtraFolders).ToArray();
            try
            {
                var result = await Task.Run(() => EnumerateFiles(roots, () => request != Volatile.Read(ref fileGeneration)).ToList());
                if (IsDisposed || request != fileGeneration) return;
                indexed = result;
                RenderFileTree();
            }
            catch (Exception ex) { if (!IsDisposed && request == fileGeneration) Report(ex.Message); }
        }

        static IEnumerable<string> EnumerateFiles(IEnumerable<string> roots, Func<bool> cancelled)
        {
            var pending = new Queue<string>(roots.Where(root => !string.IsNullOrWhiteSpace(root) && !DriveCache.IsSlowPath(root)));
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int total = 0;
            while (pending.Count > 0 && total < 12000 && !cancelled())
            {
                string folder = pending.Dequeue();
                if (!visited.Add(folder)) continue;
                string[] files, folders;
                try
                {
                    files = Directory.EnumerateFiles(folder).Take(12000 - total).ToArray();
                    folders = Directory.EnumerateDirectories(folder).Where(dir => !Ignored.Contains(Path.GetFileName(dir)) &&
                        (System.IO.File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0).Take(3000).ToArray();
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                foreach (var file in files)
                {
                    if (cancelled()) yield break;
                    total++;
                    yield return file;
                }
                foreach (var child in folders) pending.Enqueue(child);
            }
        }

        void RenderFileTree()
        {
            string filter = filename.Text.Trim();
            tree.BeginUpdate();
            try
            {
                tree.Nodes.Clear();
                var byPath = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
                var roots = profile == null ? new string[0] : new[] { profile.Folder }.Concat(profile.ExtraFolders).Where(r => !string.IsNullOrEmpty(r)).ToArray();
                foreach (string path in indexed.Where(p => Path.GetFileName(p).IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).Take(2000))
                {
                    string parent = Path.GetDirectoryName(path);
                    var group = TreeFolder(parent, byPath, roots);
                    group.Nodes.Add(new TreeNode(Path.GetFileName(path)) { Tag = path, ToolTipText = path });
                }
                foreach (TreeNode root in tree.Nodes) root.Expand();
                if (filter.Length > 0) tree.ExpandAll();
            }
            finally { tree.EndUpdate(); }
        }

        TreeNode TreeFolder(string path, Dictionary<string, TreeNode> nodes, string[] roots)
        {
            TreeNode node;
            if (nodes.TryGetValue(path, out node)) return node;
            string name = Path.GetFileName(path);
            node = new TreeNode(string.IsNullOrEmpty(name) ? path : name);
            string parent = Path.GetDirectoryName(path);
            if (parent == null || roots.Contains(path, StringComparer.OrdinalIgnoreCase)) tree.Nodes.Add(node);
            else TreeFolder(parent, nodes, roots).Nodes.Add(node);
            nodes.Add(path, node);
            return node;
        }

        public static bool IsCodeFile(string path) { return CodeExtensions.Contains(Path.GetExtension(path)); }

        public async Task<string> OpenAsync(string path, int line)
        {
            if (!Path.IsPathRooted(path)) path = GitDiff.FilePath(profile == null ? "" : profile.Folder, path);
            else path = ProjectStore.NormalizePath(path);
            if (path.Length == 0) throw new ArgumentException("Enter a file path.");
            Document doc;
            if (!docs.TryGetValue(path, out doc))
            {
                int scope = bindingGeneration;
                string filePath = path;
                var file = await Task.Run(() => WorkbenchFile.Read(filePath));
                if (IsDisposed || scope != bindingGeneration) throw new OperationCanceledException("The active workspace changed.");
                if (!docs.TryGetValue(path, out doc)) doc = CreateDocument(file);
            }
            tabs.SelectedTab = doc.Tab;
            JumpToLine(doc, line);
            if (ProjectStore.InProject(profile, path, true) && !string.Equals(profile.LastWorkbenchFile, path, StringComparison.OrdinalIgnoreCase))
                ProjectStore.Observe(ProjectStore.UpdateAsync(profile.Id, p => p.LastWorkbenchFile = path, profile, false));
            Report(path);
            return path;
        }

        Document CreateDocument(WorkbenchFile file)
        {
            GitDiff.CaptureSnapshot(file.Path, file.Text);
            var doc = new Document { File = file, Tab = new TabPage(Path.GetFileName(file.Path)) { BackColor = Ui.Card } };
            doc.Tab.Tag = doc;
            doc.Editor = new RichTextBox { Dock = DockStyle.Fill, Font = codeFont, DetectUrls = false, WordWrap = false,
                AcceptsTab = true, BackColor = Ui.Card, ForeColor = Ui.Text, BorderStyle = BorderStyle.None, AccessibleName = "Code editor" };
            doc.Gutter = new LineNumbers(doc.Editor) { Dock = DockStyle.Left, Width = Ui.S(46) };
            doc.DiskAlert = MainForm.Bar();
            doc.DiskAlert.Visible = false;
            doc.DiskAlert.AccessibleName = "File changed on disk";
            doc.DiskAlert.Controls.Add(new Label { Text = "File changed on disk", AutoSize = true,
                ForeColor = Ui.Warning, Margin = new Padding(Ui.S(4), Ui.S(7), Ui.S(7), 0) });
            doc.DiskAlert.Controls.Add(Ui.Btn("Reload", delegate { ReviewExternalFile(doc, true); }));
            doc.DiskAlert.Controls.Add(Ui.Btn("Diff", delegate { ReviewExternalFile(doc, false); }));
            doc.Tab.Controls.Add(doc.Editor);
            doc.Tab.Controls.Add(doc.Gutter);
            doc.Tab.Controls.Add(doc.DiskAlert);
            LoadEditor(doc, file);
            var highlight = Ui.Debounce(doc.Editor, 300, () => ColorCode(doc));
            doc.Editor.TextChanged += delegate
            {
                if (doc.Updating) return;
                SyncDocument(doc);
                highlight();
            };
            doc.Editor.VScroll += delegate { doc.Gutter.Invalidate(); };
            doc.Editor.SelectionChanged += delegate { doc.Gutter.Invalidate(); };
            docs[file.Path] = doc;
            tabs.TabPages.Add(doc.Tab);
            Ui.Theme(doc.Tab);
            return doc;
        }

        void LoadEditor(Document doc, WorkbenchFile file)
        {
            doc.File = file;
            doc.Updating = true;
            try { doc.Editor.Text = file.Text; }
            finally { doc.Updating = false; }
            ColorCode(doc);
            doc.Editor.ClearUndo();
            doc.DiskAlert.Visible = false;
            SyncDocument(doc);
        }

        void ColorCode(Document doc)
        {
            if (doc.Editor.IsDisposed || !IsCodeFile(doc.File.Path) || doc.Editor.TextLength > 12000) return;
            var editor = doc.Editor;
            int start = editor.SelectionStart, length = editor.SelectionLength;
            try
            {
                var matches = syntax.Matches(editor.Text).Cast<Match>().Take(700).ToArray();
                editor.SelectAll(); editor.SelectionColor = Ui.Text;
                foreach (var match in matches)
                {
                    editor.Select(match.Index, match.Length);
                    editor.SelectionColor = match.Groups["comment"].Success ? Ui.Muted : match.Groups["string"].Success ? (Ui.Dark ? Color.PaleGreen : Color.DarkGreen) :
                        match.Groups["number"].Success ? (Ui.Dark ? Color.Khaki : Color.SaddleBrown) : (Ui.Dark ? Color.LightSkyBlue : Color.MidnightBlue);
                }
            }
            catch (RegexMatchTimeoutException) { }
            finally { editor.Select(start, length); }
        }

        static void JumpToLine(Document doc, int line)
        {
            if (line <= 0) return;
            int index = doc.Editor.GetFirstCharIndexFromLine(Math.Min(line - 1, Math.Max(0, doc.Editor.Lines.Length - 1)));
            doc.Editor.Select(Math.Max(0, index), 0);
            doc.Editor.ScrollToCaret();
            doc.Editor.Focus();
        }

        async void OpenFromUi(string path, int line)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try { await OpenAsync(path, line); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) Report(ex.Message); }
        }

        void ChooseFile()
        {
            using (var dialog = new OpenFileDialog { Filter = "Text files|*.txt;*.cs;*.ps1;*.json;*.html;*.js;*.css;*.md;*.py;*.sql|All files|*.*" })
                if (dialog.ShowDialog(this) == DialogResult.OK) OpenFromUi(dialog.FileName, 0);
        }

        public async Task<bool> SaveActiveAsync()
        {
            var doc = Active;
            if (doc == null || doc.Saving) return false;
            if (!doc.Dirty) return true;
            var source = doc.File;
            string text = doc.Text;
            doc.Saving = true;
            SyncDocument(doc);
            try
            {
                var updated = await Task.Run(() => source.Save(text));
                if (!IsDisposed && !doc.Tab.IsDisposed)
                {
                    doc.File = updated;
                    doc.DiskAlert.Visible = false;
                    Report("Saved " + Path.GetFileName(updated.Path));
                }
                return true;
            }
            catch (Exception ex) { if (!IsDisposed) Report(ex.Message); return false; }
            finally { doc.Saving = false; if (!IsDisposed && !doc.Tab.IsDisposed) SyncDocument(doc); }
        }

        async void SaveClick()
        {
            try { await SaveActiveAsync(); }
            catch (Exception ex) { if (!IsDisposed) Report(ex.Message); }
        }

        public bool CloseActive()
        {
            var doc = Active;
            if (doc == null) return true;
            if (doc.Saving || doc.Dirty) { Report("Save this file before closing its tab."); return false; }
            docs.Remove(doc.File.Path);
            doc.Tab.Dispose();
            RefreshActions();
            return true;
        }

        void SyncDocument(Document doc)
        {
            doc.Dirty = doc.Text != doc.File.Text;
            doc.Tab.Text = (doc.Dirty || doc.Saving ? "● " : "") + Path.GetFileName(doc.File.Path);
            doc.Gutter.Invalidate();
            RefreshActions();
        }

        void RefreshActions()
        {
            var doc = Active;
            save.Enabled = doc != null && doc.Dirty && !doc.Saving;
            close.Enabled = doc != null && !doc.Saving;
        }

        public bool CanRevert(string path)
        {
            Document doc;
            if (docs.TryGetValue(path, out doc) && (doc.Dirty || doc.Saving)) { Report("Save the edited file before reverting it."); return false; }
            return true;
        }

        void FilesChanged(string[] paths, bool structural)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    foreach (string file in docs.Keys.ToArray())
                        if (paths == null || paths.Any(path => string.Equals(path, file, StringComparison.OrdinalIgnoreCase) ||
                            file.StartsWith(path.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                            RefreshOpenFile(file);
                    if (structural && Visible && profile != null) IndexFiles();
                }));
            }
            catch (InvalidOperationException) { }
        }

        async void ReviewExternalFile(Document doc, bool reload)
        {
            if (IsDisposed || doc.Tab.IsDisposed || doc.Saving) return;
            string path = doc.File.Path, draft = doc.Text;
            bool preserve = doc.Dirty;
            int request = ++doc.ReloadGeneration;
            try
            {
                string backup = null;
                var file = await Task.Run(() =>
                {
                    var current = WorkbenchFile.Read(path);
                    if (reload && preserve)
                    {
                        backup = Path.Combine(Store.SnapshotsDir, "workbench-reload-" + Store.NewId() + "-" + Path.GetFileName(path));
                        TeamClient.WriteAtomic(backup, draft);
                    }
                    return current;
                });
                if (IsDisposed || doc.Tab.IsDisposed || doc.Saving || request != doc.ReloadGeneration || draft != doc.Text) return;
                if (!reload)
                {
                    string patch = await Task.Run(() => GitDiff.CompareText(Path.GetFileName(path), draft, file.Text));
                    if (IsDisposed || doc.Tab.IsDisposed) return;
                    using (var view = new Form { Text = "Editor → disk diff", StartPosition = FormStartPosition.CenterParent,
                        ClientSize = Ui.S(710, 450), ShowInTaskbar = false })
                    {
                        view.Controls.Add(new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false,
                            Font = codeFont, Text = patch.Length == 0 ? "The editor and disk match." : patch });
                        Ui.Theme(view);
                        Ui.DarkTitle(view);
                        view.ShowDialog(this);
                    }
                    return;
                }
                LoadEditor(doc, file);
                Report(backup == null ? "Reloaded file." : "Reloaded file. Your edit was saved to " + backup);
            }
            catch (Exception ex) { if (!IsDisposed && !doc.Tab.IsDisposed) Report(ex.Message); }
        }

        public async void RefreshOpenFile(string path)
        {
            Document doc;
            if (!docs.TryGetValue(path, out doc)) return;
            int request = ++doc.ReloadGeneration;
            try
            {
                var file = await Task.Run(() => WorkbenchFile.Read(path));
                if (IsDisposed || doc.Tab.IsDisposed || request != doc.ReloadGeneration) return;
                if (doc.File.SameBytes(file)) { doc.DiskAlert.Visible = false; return; }
                if (doc.Dirty || doc.Saving) { doc.DiskAlert.Visible = true; return; }
                int caret = doc.Editor.SelectionStart;
                LoadEditor(doc, file);
                doc.Editor.Select(Math.Min(caret, doc.Editor.TextLength), 0);
            }
            catch (Exception ex)
            {
                if (!IsDisposed && !doc.Tab.IsDisposed && request == doc.ReloadGeneration) { doc.DiskAlert.Visible = true; Report(ex.Message); }
            }
        }

        void FindInFile()
        {
            var doc = Active;
            if (doc == null) return;
            using (var dialog = new Form { Text = "Find in file", StartPosition = FormStartPosition.CenterParent,
                ClientSize = Ui.S(340, 88), FormBorderStyle = FormBorderStyle.FixedToolWindow, ShowInTaskbar = false })
            {
                var term = Ui.Search("Find text"); term.Dock = DockStyle.Top;
                var next = Ui.Btn("Find next", delegate
                {
                    string text = doc.Editor.Text;
                    if (term.TextLength == 0) return;
                    int index = text.IndexOf(term.Text, Math.Min(text.Length, doc.Editor.SelectionStart + doc.Editor.SelectionLength), StringComparison.OrdinalIgnoreCase);
                    if (index < 0) index = text.IndexOf(term.Text, StringComparison.OrdinalIgnoreCase);
                    if (index >= 0) { doc.Editor.Select(index, term.TextLength); doc.Editor.ScrollToCaret(); }
                    else Report("No match in " + Path.GetFileName(doc.File.Path));
                });
                term.Text = doc.Editor.SelectedText;
                next.Dock = DockStyle.Bottom;
                dialog.Controls.Add(next); dialog.Controls.Add(term); dialog.AcceptButton = next;
                Ui.Theme(dialog);
                dialog.ShowDialog(this);
            }
        }

        void OpenSearch() { searchPanel.Show(); query.Focus(); query.SelectAll(); }

        async void SearchAsync()
        {
            if (profile == null || string.IsNullOrWhiteSpace(query.Text)) return;
            int request = Interlocked.Increment(ref searchGeneration);
            string term = query.Text.Trim();
            var roots = new[] { profile.Folder }.Concat(profile.ExtraFolders).ToArray();
            Report("Searching project…");
            try
            {
                var hits = await Task.Run(() => Search(roots, term, () => request != Volatile.Read(ref searchGeneration)));
                if (IsDisposed || request != searchGeneration) return;
                searchResults.BeginUpdate();
                try { searchResults.Items.Clear(); searchResults.Items.AddRange(hits.ToArray()); }
                finally { searchResults.EndUpdate(); }
                Report(hits.Count + " matching lines");
            }
            catch (Exception ex) { if (!IsDisposed && request == searchGeneration) Report(ex.Message); }
        }

        public static List<WorkbenchHit> Search(string[] roots, string query, Func<bool> cancelled)
        {
            var result = new List<WorkbenchHit>();
            if (string.IsNullOrWhiteSpace(query)) return result;
            foreach (string path in EnumerateFiles(roots, cancelled))
            {
                try
                {
                    if (new FileInfo(path).Length >= 2000000) continue;
                    var file = WorkbenchFile.Read(path);
                    int line = 0;
                    using (var reader = new StringReader(file.Text))
                    {
                        string text;
                        while ((text = reader.ReadLine()) != null)
                        {
                            if (cancelled() || result.Count == 400) return result;
                            line++;
                            if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                                result.Add(new WorkbenchHit { Path = path, Line = line, Text = Ui.OneLine(text, 260) });
                        }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (InvalidDataException) { }
            }
            return result;
        }

        void OpenHit()
        {
            var hit = searchResults.SelectedItem as WorkbenchHit;
            if (hit != null) OpenFromUi(hit.Path, hit.Line);
        }

        public void SendDiff(string path, string diff)
        {
            if (main != null) main.SendProjectFile(path, diff);
        }

        public void Report(string text)
        {
            status.Text = text;
            if (main != null) main.Status(text);
        }

        protected override bool ProcessCmdKey(ref Message message, Keys key)
        {
            if (key == (Keys.Control | Keys.S)) { SaveClick(); return true; }
            if (key == (Keys.Control | Keys.F)) { FindInFile(); return true; }
            if (key == (Keys.Control | Keys.Shift | Keys.F)) { OpenSearch(); return true; }
            if (key == (Keys.Control | Keys.W)) { CloseActive(); return true; }
            return base.ProcessCmdKey(ref message, key);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                ProjectSync.FilesChanged -= FilesChanged;
                Interlocked.Increment(ref bindingGeneration);
                Interlocked.Increment(ref fileGeneration);
                Interlocked.Increment(ref searchGeneration);
                diffPanel.Dispose();
            }
            base.Dispose(disposing);
            if (disposing) codeFont.Dispose();
        }

        sealed class LineNumbers : Control
        {
            readonly RichTextBox editor;
            public LineNumbers(RichTextBox editor) { this.editor = editor; DoubleBuffered = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width <= 0 || Height <= 0 || editor.IsDisposed) return;
                e.Graphics.Clear(Ui.Bg);
                int start = editor.GetLineFromCharIndex(editor.GetCharIndexFromPosition(new Point(1, 1)));
                for (int line = Math.Max(0, start); ; line++)
                {
                    int index = editor.GetFirstCharIndexFromLine(line);
                    if (index < 0) break;
                    int y = editor.GetPositionFromCharIndex(index).Y;
                    if (y >= Height) break;
                    TextRenderer.DrawText(e.Graphics, (line + 1).ToString(), Ui.Small, new Rectangle(0, y, Math.Max(1, Width - Ui.S(5)), editor.Font.Height), Ui.Muted,
                        TextFormatFlags.SingleLine | TextFormatFlags.Right | TextFormatFlags.NoPadding);
                }
            }
        }
    }
}
