using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace StickyPro
{
    public class ProjectProfile
    {
        public string Id = "", Name = "", Kind = "code", Folder = "";
        public List<string> ExtraFolders = new List<string>(), Aliases = new List<string>();
        public List<string> Tags = new List<string>(), PinnedFiles = new List<string>();
        public string TaskList = "", LayoutId = "", ThemeOverrideJson = "";
        public string LastWorkbenchFile = "", LastChatId = "", LastTerminalCmd = "";
        public bool Pinned;
        public long Created, Updated, LastOpened;
        public override string ToString() { return Name; }
    }

    static class ProjectStore
    {
        const string FileName = @"projects\profiles.json";
        static readonly object gate = new object();
        static readonly Regex slug = new Regex(@"\A[a-z0-9][a-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant);
        static List<ProjectProfile> saved = new List<ProjectProfile>();
        static List<ProjectProfile> discovered = new List<ProjectProfile>();
        static Task loaded, tail;
        static string dataFolder;
        static int discoveryGeneration;
        static readonly Dictionary<string, string> terminalDrafts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly System.Threading.Timer draftTimer = new System.Threading.Timer(_ => SaveTerminalDrafts());
        static int savingDrafts;
        public static event Action ProjectChanged;

        public static Task LoadAsync()
        {
            lock (gate)
            {
                if (loaded != null && dataFolder == Store.Dir) return loaded;
                dataFolder = Store.Dir;
                saved = new List<ProjectProfile>();
                discovered = new List<ProjectProfile>();
                string folder = dataFolder;
                loaded = tail = Task.Run(() =>
                {
                    Directory.CreateDirectory(Path.Combine(folder, "projects"));
                    var profiles = Store.Read<List<ProjectProfile>>(FileName) ?? new List<ProjectProfile>();
                    profiles.RemoveAll(p => p == null || string.IsNullOrEmpty(p.Id));
                    lock (gate)
                    {
                        if (folder != dataFolder) return;
                        saved = profiles.Select(Copy).ToList();
                        Store.RecordCollectionCount(FileName, saved.Count);
                    }
                    RaiseChanged();
                });
                return loaded;
            }
        }

        public static async Task DiscoverAsync()
        {
            int generation = System.Threading.Interlocked.Increment(ref discoveryGeneration);
            string folder = Store.Dir;
            await LoadAsync().ConfigureAwait(false);
            var projects = await Task.Run(() => Projects.All().Select(p => new ProjectProfile
            {
                Id = FolderId(p.Path), Name = p.Name, Folder = p.Path, Aliases = p.Aliases.ToList()
            }).ToList()).ConfigureAwait(false);
            lock (gate)
            {
                if (folder != dataFolder || generation != discoveryGeneration) return;
                discovered = projects;
            }
            RaiseChanged();
        }

        public static List<ProjectProfile> All()
        {
            lock (gate)
            {
                var paths = new HashSet<string>(saved.Select(p => NormalizePath(p.Folder)), StringComparer.OrdinalIgnoreCase);
                var ids = new HashSet<string>(saved.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
                return saved.Concat(discovered.Where(p => !paths.Contains(NormalizePath(p.Folder)) && !ids.Contains(p.Id)))
                    .OrderByDescending(p => p.Pinned).ThenByDescending(p => p.LastOpened)
                    .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(Copy).ToList();
            }
        }

        public static ProjectProfile Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            lock (gate)
            {
                var p = saved.FirstOrDefault(x => Same(x.Id, id));
                if (p == null)
                {
                    p = discovered.FirstOrDefault(x => Same(x.Id, id));
                    if (p != null && saved.Any(x => Same(NormalizePath(x.Folder), NormalizePath(p.Folder)))) p = null;
                }
                return p == null ? null : Copy(p);
            }
        }

        public static ProjectProfile Active { get { return Find(Store.Settings.ActiveProjectId); } }

        public static bool PendingDrafts { get { lock (gate) return terminalDrafts.Count > 0; } }

        public static List<ProjectProfile> Persisted()
        {
            lock (gate) return saved.Select(Copy).ToList();
        }

        public static string TerminalDraft(ProjectProfile profile)
        {
            string value;
            lock (gate) return terminalDrafts.TryGetValue(profile.Id, out value) ? value : profile.LastTerminalCmd ?? "";
        }

        public static void SetTerminalDraft(string id, string value)
        {
            lock (gate) terminalDrafts[id] = value;
            draftTimer.Change(500, System.Threading.Timeout.Infinite);
        }

        static async void SaveTerminalDrafts()
        {
            if (System.Threading.Interlocked.Exchange(ref savingDrafts, 1) != 0) return;
            try
            {
                KeyValuePair<string, string>[] drafts;
                lock (gate) drafts = terminalDrafts.ToArray();
                foreach (var draft in drafts)
                {
                    var profile = Find(draft.Key);
                    if (profile == null) { lock (gate) terminalDrafts.Remove(draft.Key); continue; }
                    try
                    {
                        await UpdateAsync(draft.Key, p => p.LastTerminalCmd = draft.Value, profile, false).ConfigureAwait(false);
                        lock (gate)
                        {
                            string latest;
                            if (terminalDrafts.TryGetValue(draft.Key, out latest) && latest == draft.Value) terminalDrafts.Remove(draft.Key);
                        }
                    }
                    catch (Exception ex) { App.Log("Project terminal draft: " + ex.Message); }
                }
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref savingDrafts, 0);
                if (PendingDrafts) draftTimer.Change(1000, System.Threading.Timeout.Infinite);
            }
        }

        public static bool Switch(string id)
        {
            var p = Find(id);
            if (p == null) return false;
            if (Same(Store.Settings.ActiveProjectId, p.Id)) return true;
            Store.Settings.ActiveProjectId = p.Id;
            Store.MarkSettings();
            Observe(UpdateAsync(p.Id, profile => profile.LastOpened = DateTime.UtcNow.Ticks, p, false));
            RaiseChanged();
            return true;
        }

        public static Task<ProjectProfile> SaveAsync(ProjectProfile profile)
        {
            if (profile == null) throw new ArgumentNullException("profile");
            var draft = Copy(profile);
            if (string.IsNullOrWhiteSpace(draft.Id)) draft.Id = "proj-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var found = Find(draft.Id);
            return UpdateAsync(draft.Id, p =>
            {
                p.Name = draft.Name; p.Kind = draft.Kind; p.Folder = draft.Folder;
                p.ExtraFolders = draft.ExtraFolders; p.Aliases = draft.Aliases; p.Tags = draft.Tags;
                p.PinnedFiles = draft.PinnedFiles; p.TaskList = draft.TaskList; p.Pinned = draft.Pinned;
                p.LayoutId = draft.LayoutId; p.ThemeOverrideJson = draft.ThemeOverrideJson;
                p.LastChatId = draft.LastChatId; p.LastWorkbenchFile = draft.LastWorkbenchFile; p.LastTerminalCmd = draft.LastTerminalCmd;
            }, found ?? draft);
        }

        public static Task<ProjectProfile> UpdateAsync(string id, Action<ProjectProfile> edit, ProjectProfile seed = null, bool contentChanged = true)
        {
            var initial = LoadAsync();
            lock (gate)
            {
                var next = tail.ContinueWith(previous =>
                {
                    initial.GetAwaiter().GetResult();
                    List<ProjectProfile> snapshot;
                    lock (gate) snapshot = saved.ToList();
                    var existing = snapshot.FirstOrDefault(x => Same(x.Id, id));
                    var profile = Copy(existing ?? seed ?? Find(id));
                    if (profile == null) throw new ArgumentException("Unknown project: " + id);
                    edit(profile);
                    Normalize(profile);
                    long now = DateTime.UtcNow.Ticks;
                    if (profile.Created == 0) profile.Created = now;
                    if (contentChanged || profile.Updated == 0) profile.Updated = Math.Max(now, profile.Updated + 1);
                    if (existing == null) snapshot.Add(profile); else snapshot[snapshot.IndexOf(existing)] = profile;
                    Commit(snapshot);
                    return Copy(profile);
                }, TaskScheduler.Default);
                tail = next;
                return next;
            }
        }

        public static Task<bool> DeleteAsync(string id)
        {
            var initial = LoadAsync();
            lock (gate)
            {
                var next = tail.ContinueWith(previous =>
                {
                    initial.GetAwaiter().GetResult();
                    List<ProjectProfile> snapshot;
                    lock (gate) snapshot = saved.ToList();
                    if (snapshot.RemoveAll(p => Same(p.Id, id)) == 0) return false;
                    Commit(snapshot);
                    return true;
                }, TaskScheduler.Default);
                tail = next;
                return next;
            }
        }

        public static Task ReconcileAsync(Func<List<ProjectProfile>, List<ProjectProfile>> merge)
        {
            var initial = LoadAsync();
            lock (gate)
            {
                var next = tail.ContinueWith(previous =>
                {
                    initial.GetAwaiter().GetResult();
                    var current = Persisted();
                    var updated = merge(current);
                    if (Store.Js().Serialize(current) != Store.Js().Serialize(updated)) Commit(updated);
                }, TaskScheduler.Default);
                tail = next;
                return next;
            }
        }

        static void Commit(List<ProjectProfile> profiles)
        {
            Store.WriteText(FileName, Store.Js().Serialize(profiles), profiles.Count);
            lock (gate) saved = profiles;
            RaiseChanged();
        }

        static void RaiseChanged() { var notify = ProjectChanged; if (notify != null) notify(); }

        public static void Observe(Task task)
        {
            task.ContinueWith(t => App.Log("Projects: " + t.Exception.GetBaseException().Message),
                System.Threading.CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }

        internal static ProjectProfile Copy(ProjectProfile p)
        {
            if (p == null) return null;
            return new ProjectProfile
            {
                Id = p.Id, Name = p.Name, Kind = p.Kind, Folder = p.Folder, ExtraFolders = List(p.ExtraFolders),
                Aliases = List(p.Aliases), Tags = List(p.Tags), PinnedFiles = List(p.PinnedFiles), TaskList = p.TaskList,
                LayoutId = p.LayoutId, ThemeOverrideJson = p.ThemeOverrideJson, LastWorkbenchFile = p.LastWorkbenchFile,
                LastChatId = p.LastChatId, LastTerminalCmd = p.LastTerminalCmd, Pinned = p.Pinned, Created = p.Created,
                Updated = p.Updated, LastOpened = p.LastOpened
            };
        }

        internal static void Normalize(ProjectProfile p)
        {
            p.Id = (p.Id ?? "").Trim().ToLowerInvariant();
            p.Name = (p.Name ?? "").Trim();
            p.Kind = (p.Kind ?? "").Trim().ToLowerInvariant();
            if (!slug.IsMatch(p.Id)) throw new ArgumentException("Project ID must be a slug of 1–40 characters.");
            if (p.Name.Length == 0) throw new ArgumentException("Enter a project name.");
            if (!new[] { "code", "factory", "strategy", "general" }.Contains(p.Kind)) throw new ArgumentException("Unknown project kind.");
            p.Folder = string.IsNullOrWhiteSpace(p.Folder) ? "" : RequirePath(p.Folder);
            p.ExtraFolders = Clean(Clean(List(p.ExtraFolders)).Select(RequirePath));
            p.PinnedFiles = Clean(Clean(List(p.PinnedFiles)).Select(RequirePath));
            p.Tags = Clean(List(p.Tags).Select(t => (t ?? "").Trim().TrimStart('#')));
            p.Aliases = Clean(p.Aliases);
            p.TaskList = (p.TaskList ?? "").Trim();
        }

        static List<string> List(List<string> value) { return value == null ? new List<string>() : value.ToList(); }
        static List<string> Clean(IEnumerable<string> values)
        {
            return values.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        internal static string NormalizePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return "";
            try
            {
                string full = Path.GetFullPath(path.Trim());
                string root = Path.GetPathRoot(full);
                return full.Length == root.Length ? root : full.TrimEnd('\\', '/');
            }
            catch (ArgumentException) { return ""; }
            catch (NotSupportedException) { return ""; }
            catch (PathTooLongException) { return ""; }
        }

        static string RequirePath(string path)
        {
            path = path.Trim();
            string full = NormalizePath(path);
            if (full.Length == 0 || !Path.IsPathRooted(path) || (path.Length > 1 && path[1] == ':' && (path.Length < 3 || (path[2] != '\\' && path[2] != '/'))))
                throw new ArgumentException("Enter a full path: " + path);
            return full;
        }

        static string FolderId(string path)
        {
            using (var sha = SHA256.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(NormalizePath(path).ToUpperInvariant()));
                return "proj-" + BitConverter.ToString(hash, 0, 4).Replace("-", "").ToLowerInvariant();
            }
        }

        static bool InFolder(string path, string folder)
        {
            string root = NormalizePath(folder);
            if (root.Length == 0) return false;
            return Same(path, root) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        public static bool InProject(ProjectProfile profile, string path, bool pinned)
        {
            string full = NormalizePath(path);
            return profile != null && full.Length > 0 && (InFolder(full, profile.Folder) || profile.ExtraFolders.Any(d => InFolder(full, d)) ||
                (pinned && profile.PinnedFiles.Any(d => Same(NormalizePath(d), full))));
        }

        public static bool IncludesTask(ProjectProfile profile, TaskItem item)
        {
            if (profile == null || item == null) return false;
            if (Same(profile.Id, item.ProjectId) || (profile.TaskList.Length > 0 && Same(profile.TaskList, item.List))) return true;
            return Regex.Matches((item.Title ?? "") + "\n" + (item.Notes ?? ""), @"(?<![\w#])#([\p{L}\p{M}\p{N}_-]+)").Cast<Match>()
                .Any(m => profile.Tags.Contains(m.Groups[1].Value, StringComparer.OrdinalIgnoreCase));
        }

        public static bool IncludesNote(ProjectProfile profile, Note item)
        {
            return profile != null && item != null && (Same(profile.Id, item.ProjectId) ||
                Store.SplitTags(item.Tags).Any(t => profile.Tags.Contains(t.TrimStart('#'), StringComparer.OrdinalIgnoreCase)));
        }

        public static bool IncludesChat(ProjectProfile profile, AgentChat chat)
        {
            return chat != null && !Same(chat.Collection, "Assistant") && InProject(profile, chat.Folder, false);
        }

        public static void Context(Dictionary<string, object> result)
        {
            var p = Active;
            result["project_id"] = p == null ? "" : p.Id;
            result["project_name"] = p == null ? "" : p.Name;
            result["project_kind"] = p == null ? "" : p.Kind;
            result["project_folder"] = p == null ? "" : p.Folder;
            result["project_chat_id"] = p == null ? "" : p.LastChatId;
            result["project_workbench_file"] = p == null ? "" : p.LastWorkbenchFile;
        }
    }
}
