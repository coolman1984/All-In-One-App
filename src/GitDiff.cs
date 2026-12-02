using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace StickyPro
{
    public class GitChangedFile
    {
        public string Status, Path, PreviousPath;
        public override string ToString() { return Status + "  " + Path; }
    }

    public class GitDiffResult
    {
        public bool Git;
        public List<GitChangedFile> Files = new List<GitChangedFile>();
        public string Text = "", Notice = "";
    }

    static class GitDiff
    {
        const int Timeout = 5000;
        static readonly object snapshotGate = new object(), changeGate = new object();
        static readonly Dictionary<string, string> snapshots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Queue<string> snapshotOrder = new Queue<string>();

        sealed class Output { public int Exit; public string Text, Error; }

        public static void CaptureSnapshot(string path, string text)
        {
            if (text.Length >= 2000000) return;
            lock (snapshotGate)
            {
                if (snapshots.ContainsKey(path)) return;
                snapshots[path] = text;
                snapshotOrder.Enqueue(path);
                if (snapshotOrder.Count > 32) snapshots.Remove(snapshotOrder.Dequeue());
            }
        }

        public static GitDiffResult Read(string folder, string path)
        {
            string scope = ProjectStore.NormalizePath(folder);
            string target = string.IsNullOrEmpty(path) ? scope : FilePath(scope, path);
            string root = RepoRoot(scope);
            if (root == null) return SnapshotDiff(scope, target);

            string filter = GitPath(root, scope);
            var status = Require(Run(root, "--literal-pathspecs status --porcelain -uall -z -- " + Arg(filter)));
            var result = new GitDiffResult { Git = true, Files = ParseStatus(root, status) };
            string relative = GitPath(root, target);
            string options = "--literal-pathspecs diff --no-color --no-ext-diff -- ";
            var statusAtPath = result.Files.FirstOrDefault(x => string.Equals(x.Path, target, StringComparison.OrdinalIgnoreCase));
            if (statusAtPath != null && statusAtPath.Status == "??")
            {
                result.Text = Untracked(target, relative);
            }
            else
            {
                // HEAD can be missing before the first commit. In that case show both index and working tree changes.
                var diff = Run(root, "--literal-pathspecs diff --no-color --no-ext-diff HEAD -- " + Arg(relative));
                result.Text = diff.Exit == 0 ? diff.Text : Require(Run(root, "--literal-pathspecs diff --cached --no-color --no-ext-diff -- " + Arg(relative))) +
                    Require(Run(root, options + Arg(relative)));
            }
            return result;
        }

        static List<GitChangedFile> ParseStatus(string root, string status)
        {
            var files = new List<GitChangedFile>();
            string[] entries = status.Split('\0');
            for (int i = 0; i < entries.Length; i++)
            {
                string entry = entries[i];
                if (entry.Length < 4 || entry[2] != ' ') continue;
                var file = new GitChangedFile { Status = entry.Substring(0, 2), Path = FilePath(root, entry.Substring(3)) };
                if (file.Status.IndexOfAny(new[] { 'R', 'C' }) >= 0 && i + 1 < entries.Length)
                    file.PreviousPath = FilePath(root, entries[++i]);
                files.Add(file);
            }
            return files;
        }

        public static void Stage(string folder, string path)
        {
            string file = FilePath(folder, path);
            string root = RequireRepo(folder);
            lock (changeGate) Require(Run(root, "--literal-pathspecs add -- " + Arg(GitPath(root, file))));
        }

        public static string Revert(string folder, string path)
        {
            string file = FilePath(folder, path);
            string root = RequireRepo(folder);
            string name = GitPath(root, file);
            lock (changeGate)
            {
                // A working-tree revert reads from the index. Verify the index entry before creating a backup.
                Require(Run(root, "--literal-pathspecs ls-files --error-unmatch -- " + Arg(name)));
                Directory.CreateDirectory(Store.SnapshotsDir);
                string prefix = "revert-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + "-";
                string backup = Path.Combine(Store.SnapshotsDir, prefix + Path.GetFileName(file) + ".bak");
                try { File.Copy(file, backup, false); }
                catch (FileNotFoundException)
                {
                    // A deleted working file has no bytes. Record its absence so recovery can restore that state.
                    backup += ".json";
                    File.WriteAllText(backup, Store.Js().Serialize(new { path = file, existed = false }), new UTF8Encoding(false));
                }
                Require(Run(root, "--literal-pathspecs checkout -- " + Arg(name)));
                return backup;
            }
        }

        public static string Commit(string folder, string message)
        {
            if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("Enter a commit message.");
            string root = RequireRepo(folder);
            lock (changeGate) return Require(Run(root, "commit -m " + Arg(message.Trim())));
        }

        public static string FilePath(string folder, string path)
        {
            string root = ProjectStore.NormalizePath(folder);
            if (root.Length == 0 || string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Select a project folder and file.");
            string full = ProjectStore.NormalizePath(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
            if (full.Length == 0 || !full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("The file is outside the project folder.");
            return full;
        }

        static string GitPath(string root, string path)
        {
            if (string.Equals(root, path, StringComparison.OrdinalIgnoreCase)) return ".";
            return FilePath(root, path).Substring(root.TrimEnd('\\').Length + 1).Replace('\\', '/');
        }

        static string RepoRoot(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder) || DriveCache.IsSlowPath(folder) || !Directory.Exists(folder)) return null;
            try
            {
                var output = Run(folder, "rev-parse --show-toplevel");
                return output.Exit == 0 ? ProjectStore.NormalizePath(output.Text.Trim()) : null;
            }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }

        static string RequireRepo(string folder)
        {
            var root = RepoRoot(folder);
            if (string.IsNullOrEmpty(root)) throw new InvalidOperationException("Git is unavailable for this folder.");
            return root;
        }

        static string Require(Output output)
        {
            if (output.Exit != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(output.Error) ? "Git exited with code " + output.Exit + "." : output.Error.Trim());
            return output.Text;
        }

        static string Arg(string value) { return AgentRun.Quote(value); }

        static Output Run(string folder, string args)
        {
            var info = new ProcessStartInfo("git.exe", "-c core.quotepath=false " + args)
            {
                WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            info.EnvironmentVariables["GIT_TERMINAL_PROMPT"] = "0";
            info.EnvironmentVariables["GIT_OPTIONAL_LOCKS"] = "0";
            var started = Stopwatch.StartNew();
            using (var process = Process.Start(info))
            {
                var text = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(Timeout) || !Task.WaitAll(new Task[] { text, error }, Math.Max(0, Timeout - (int)started.ElapsedMilliseconds)))
                {
                    try { if (!process.HasExited) process.Kill(); }
                    catch (InvalidOperationException) { }
                    throw new TimeoutException("Git did not finish within 5 seconds.");
                }
                return new Output { Exit = process.ExitCode, Text = text.Result, Error = error.Result };
            }
        }

        static GitDiffResult SnapshotDiff(string folder, string path)
        {
            var result = new GitDiffResult { Notice = "Snapshot comparison" };
            if (folder.Length == 0 || DriveCache.IsSlowPath(folder)) return result;
            KeyValuePair<string, string>[] saved;
            lock (snapshotGate) saved = snapshots.ToArray();
            var body = new StringBuilder();
            foreach (var entry in saved.Where(p => p.Key.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            {
                string text = File.Exists(entry.Key) ? WorkbenchFile.Read(entry.Key).Text : "";
                if (text == entry.Value) continue;
                result.Files.Add(new GitChangedFile { Path = entry.Key, Status = text.Length == 0 && !File.Exists(entry.Key) ? " D" : " M" });
                if (path == folder || string.Equals(path, entry.Key, StringComparison.OrdinalIgnoreCase))
                    body.Append(CompareText(GitPath(folder, entry.Key), entry.Value, text));
            }
            result.Text = body.ToString();
            return result;
        }

        static string Untracked(string path, string label)
        {
            try { return CompareText(label, "", WorkbenchFile.Read(path).Text); }
            catch (InvalidDataException) { return "Binary file: " + label; }
        }

        internal static string CompareText(string label, string before, string after)
        {
            string[] oldLines = before.Length == 0 ? new string[0] : before.Split('\n');
            string[] newLines = after.Length == 0 ? new string[0] : after.Split('\n');
            int first = 0, last = 0;
            while (first < oldLines.Length && first < newLines.Length && oldLines[first] == newLines[first]) first++;
            while (last < oldLines.Length - first && last < newLines.Length - first && oldLines[oldLines.Length - last - 1] == newLines[newLines.Length - last - 1]) last++;
            int removed = oldLines.Length - first - last, added = newLines.Length - first - last;
            if (removed == 0 && added == 0) return "";
            var diff = new StringBuilder();
            diff.AppendLine("--- a/" + label).AppendLine("+++ b/" + label);
            diff.AppendLine(string.Format("@@ -{0},{1} +{2},{3} @@", removed == 0 ? first : first + 1, removed, added == 0 ? first : first + 1, added));
            for (int i = first; i < first + removed; i++) diff.AppendLine("-" + oldLines[i]);
            for (int i = first; i < first + added; i++) diff.AppendLine("+" + newLines[i]);
            return diff.ToString();
        }
    }

    sealed class GitDiffPanel : Panel
    {
        readonly CodeWorkbench workbench;
        readonly ListBox files;
        readonly RichTextBox diff;
        readonly Label status;
        readonly Button stage, revert, commit, send;
        readonly TextBox message;
        string folder;
        int generation;
        bool binding, operating, isGit;

        public GitDiffPanel(CodeWorkbench workbench)
        {
            this.workbench = workbench;
            Dock = DockStyle.Fill;
            Padding = new Padding(Ui.S(8));
            var bar = MainForm.Bar();
            bar.Controls.Add(Ui.Btn("Refresh", delegate { RefreshDiff(null); }));
            stage = Ui.Btn("Stage file", delegate { Mutate("stage"); });
            revert = Ui.Btn("Revert file", delegate { Mutate("revert"); });
            message = Ui.Search("Commit message");
            message.Width = Ui.S(156);
            message.Margin = new Padding(0, Ui.S(7), Ui.S(6), 0);
            commit = Ui.Btn("Quick commit", delegate { Mutate("commit"); });
            send = Ui.Btn("Send file / diff to Agent", delegate { workbench.SendDiff(Selected == null ? "" : Selected.Path, diff.Text); });
            bar.Controls.AddRange(new Control[] { stage, revert, message, commit, send });
            status = new Label { Dock = DockStyle.Top, Height = Ui.S(24), ForeColor = Ui.Muted, Font = Ui.Small, AutoEllipsis = true };
            files = new ListBox { Dock = DockStyle.Left, Width = Ui.S(220), IntegralHeight = false, AccessibleName = "Changed files" };
            files.SelectedIndexChanged += delegate { if (!binding && !operating && Selected != null) RefreshDiff(Selected.Path); };
            diff = new RichTextBox { ReadOnly = true, Dock = DockStyle.Fill, DetectUrls = false, WordWrap = false,
                AccessibleName = "File diff", BackColor = Ui.Card, ForeColor = Ui.Text, Font = new Font(FontFamily.GenericMonospace, 10) };
            Controls.Add(diff);
            Controls.Add(files);
            Controls.Add(status);
            Controls.Add(bar);
            EnableActions();
        }

        GitChangedFile Selected { get { return files.SelectedItem as GitChangedFile; } }

        public void Bind(string root)
        {
            if (folder == root) return;
            folder = root;
            Interlocked.Increment(ref generation);
            binding = true;
            files.Items.Clear();
            binding = false;
            diff.Clear();
            status.Text = string.IsNullOrEmpty(root) ? "Select a project folder." : "";
            isGit = false;
            EnableActions();
        }

        public async void RefreshDiff(string path)
        {
            if (string.IsNullOrEmpty(folder)) return;
            string root = folder;
            int request = Interlocked.Increment(ref generation);
            status.Text = "Reading changes…";
            try
            {
                var result = await Task.Run(() => GitDiff.Read(root, path));
                if (IsDisposed || request != generation) return;
                isGit = result.Git;
                binding = true;
                files.BeginUpdate();
                try
                {
                    files.Items.Clear();
                    files.Items.AddRange(result.Files.ToArray());
                    files.SelectedItem = result.Files.FirstOrDefault(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
                }
                finally { files.EndUpdate(); binding = false; }
                PaintText(result.Text);
                status.Text = result.Files.Count + " changed files" + (result.Notice.Length > 0 ? " · " + result.Notice : "");
                EnableActions();
            }
            catch (Exception ex) { if (!IsDisposed && request == generation) { isGit = false; status.Text = ex.Message; EnableActions(); } }
        }

        void PaintText(string value)
        {
            const int displayLimit = 180000;
            diff.Text = value.Length > displayLimit ? value.Substring(0, displayLimit) + "\n…" : value;
            string contents = diff.Text;
            int start = 0;
            while (start < contents.Length)
            {
                int end = contents.IndexOf('\n', start);
                if (end < 0) end = contents.Length;
                char marker = contents[start];
                if (marker == '+' || marker == '-' || marker == '@')
                {
                    diff.Select(start, end - start);
                    diff.SelectionColor = marker == '+' ? (Ui.Dark ? Color.LightGreen : Color.DarkGreen) : marker == '-' ? Ui.Danger : Ui.Muted;
                }
                start = end + 1;
            }
            diff.Select(0, 0);
        }

        async void Mutate(string action)
        {
            if (operating || !isGit) return;
            string path = Selected == null ? "" : Selected.Path;
            if (action != "commit" && (path.Length == 0 || (action == "revert" && !workbench.CanRevert(path)))) return;
            string root = folder, note = message.Text;
            operating = true;
            EnableActions();
            try
            {
                string saved = await Task.Run(() =>
                {
                    if (action == "commit") { GitDiff.Commit(root, note); return ""; }
                    if (action == "revert") return GitDiff.Revert(root, path);
                    GitDiff.Stage(root, path);
                    return "";
                });
                if (IsDisposed || folder != root) return;
                if (action == "commit" && message.Text == note) message.Clear();
                if (action == "revert") { workbench.Report("Pre-revert copy: " + saved); workbench.RefreshOpenFile(path); }
                RefreshDiff(path.Length == 0 ? null : path);
            }
            catch (Exception ex) { if (!IsDisposed && folder == root) status.Text = ex.Message; }
            finally { operating = false; if (!IsDisposed) EnableActions(); }
        }

        void EnableActions()
        {
            stage.Enabled = revert.Enabled = isGit && !operating && Selected != null;
            commit.Enabled = isGit && !operating;
            send.Enabled = Selected != null || diff.TextLength > 0;
        }
    }
}
