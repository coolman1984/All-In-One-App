using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace StickyPro
{
    public class SyncBundle
    {
        public int SchemaVersion = 1;
        public string DeviceId = "", Machine = "";
        public long ExportedUtcTicks;
        public List<ProjectProfile> Projects = new List<ProjectProfile>();
        public List<WorkspaceLayoutSpec> Layouts = new List<WorkspaceLayoutSpec>();
        public List<CustomActionDef> Actions = new List<CustomActionDef>();
        public List<CustomPageDef> Pages = new List<CustomPageDef>();
        public Dictionary<string, string> VisualSettings = new Dictionary<string, string>();
        public Dictionary<string, string> SelectedLayouts = new Dictionary<string, string>();
        public Dictionary<string, long> DeletedIds = new Dictionary<string, long>();
        public Dictionary<string, SyncVersion> Versions = new Dictionary<string, SyncVersion>();
    }

    public class SyncVersion
    {
        public long Ticks;
        public string DeviceId = "";
    }

    static class ProjectSync
    {
        const int DebounceMs = 350, IntervalMs = 60000;
        const string OutboxFile = "workspace-outbox.json", PendingFile = "workspace-pending.json";
        const string Room = "general";
        static readonly Regex deviceName = new Regex(@"\A[a-zA-Z0-9][a-zA-Z0-9_-]{0,95}\z", RegexOptions.CultureInvariant);
        static readonly object watchGate = new object();
        static readonly Timer eventTimer = new Timer(_ => Deliver());
        static readonly Timer syncTimer = new Timer(_ => SyncNow());
        static readonly HashSet<string> filePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static FileSystemWatcher watcher;
        static string activeFolder = "";
        static int generation, syncing, configuration;
        static long eventDue;
        static bool recheckFiles, fileTreeChanged;
        static volatile bool started;
        static volatile string status = "disabled";
        public static event Action LiveChanged, StatusChanged;
        public static event Action<string[], bool> FilesChanged;

        public static string Status { get { return status; } }
        public static string StatusText
        {
            get
            {
                switch (status)
                {
                    case "synced": return "Synced";
                    case "syncing": return "Syncing…";
                    case "offline": return "Offline — local changes safe";
                    case "disabled": return "Sync off";
                    default: return "Ready to sync";
                }
            }
        }

        public static void Start()
        {
            if (started) return;
            started = true;
            Store.TasksChanged += Notify;
            Store.NotesChanged += Notify;
            AgentStore.Changed += Notify;
            AgentStore.ChatUpdated += ChatUpdated;
            SqliteVault.IndexChanged += Notify;
            ProjectStore.ProjectChanged += ActiveChanged;
            ActiveChanged();
            ProjectStore.Observe(ProjectStore.LoadAsync());
            Configure();
        }

        public static void Stop()
        {
            if (!started) return;
            started = false;
            Interlocked.Increment(ref configuration);
            Store.TasksChanged -= Notify;
            Store.NotesChanged -= Notify;
            AgentStore.Changed -= Notify;
            AgentStore.ChatUpdated -= ChatUpdated;
            SqliteVault.IndexChanged -= Notify;
            ProjectStore.ProjectChanged -= ActiveChanged;
            syncTimer.Change(Timeout.Infinite, Timeout.Infinite);
            WatchActive("");
        }

        static void ActiveChanged()
        {
            var project = ProjectStore.Active;
            WatchActive(project == null ? "" : project.Folder);
        }

        static void ChatUpdated(AgentChat chat) { Notify(); }
        internal static void AgentTurnCompleted() { if (started) Notify(); }
        static void Notify() { QueueEvent(null, null, false, false); }

        public static void WatchActive(string folder)
        {
            folder = folder ?? "";
            FileSystemWatcher previous;
            int request;
            lock (watchGate)
            {
                if (string.Equals(activeFolder, folder, StringComparison.OrdinalIgnoreCase)) return;
                activeFolder = folder;
                request = ++generation;
                previous = watcher;
                watcher = null;
                filePaths.Clear();
                recheckFiles = false;
                fileTreeChanged = false;
            }
            Task.Run(() =>
            {
                if (previous != null) previous.Dispose();
                if (folder.Length == 0 || DriveCache.IsSlowPath(folder) || !Directory.Exists(folder)) return;
                FileSystemWatcher next = null;
                try
                {
                    next = new FileSystemWatcher(folder) { IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                    next.Changed += (s, e) => QueuePath(request, folder, e.FullPath, false);
                    next.Created += (s, e) => QueuePath(request, folder, e.FullPath, true);
                    next.Deleted += (s, e) => QueuePath(request, folder, e.FullPath, true);
                    next.Renamed += (s, e) => { QueuePath(request, folder, e.OldFullPath, true); QueuePath(request, folder, e.FullPath, true); };
                    next.Error += (s, e) => QueueEvent(request, null, true, true);
                    next.EnableRaisingEvents = true;
                    lock (watchGate)
                    {
                        if (request == generation) { watcher = next; next = null; }
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                finally { if (next != null) next.Dispose(); }
            });
        }

        public static bool IgnorePath(string relative)
        {
            var parts = relative.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                if (string.Equals(parts[i], "build-test", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(parts[i], "node_modules", StringComparison.OrdinalIgnoreCase)) return true;
                if (i + 1 < parts.Length && string.Equals(parts[i], ".git", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(parts[i + 1], "objects", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        static void QueuePath(int request, string folder, string path, bool structural)
        {
            if (path.Length > folder.Length && !IgnorePath(path.Substring(folder.Length))) QueueEvent(request, path, false, structural);
        }

        static void QueueEvent(int? request, string path, bool allFiles, bool structural)
        {
            lock (watchGate)
            {
                if (request.HasValue && request.Value != generation) return;
                if (path != null) filePaths.Add(path);
                recheckFiles |= allFiles || filePaths.Count > 1024;
                fileTreeChanged |= structural;
                if (recheckFiles) filePaths.Clear();
                eventDue = DateTime.UtcNow.AddMilliseconds(DebounceMs).Ticks;
                eventTimer.Change(DebounceMs, Timeout.Infinite);
            }
        }

        static void Deliver()
        {
            string[] paths;
            bool allFiles, structural;
            int request;
            lock (watchGate)
            {
                if (DateTime.UtcNow.Ticks < eventDue) return;
                paths = filePaths.ToArray();
                filePaths.Clear();
                allFiles = recheckFiles;
                structural = fileTreeChanged;
                recheckFiles = false;
                fileTreeChanged = false;
                request = generation;
            }
            var live = LiveChanged;
            if (live != null) live();
            var files = FilesChanged;
            if (files != null && (allFiles || paths.Length > 0) && request == Volatile.Read(ref generation))
                files(allFiles ? null : paths, structural);
        }

        public static void Configure()
        {
            Interlocked.Increment(ref configuration);
            bool enabled = Store.Settings.SyncEnabled;
            syncTimer.Change(enabled ? 0 : Timeout.Infinite, enabled ? IntervalMs : Timeout.Infinite);
            if (!enabled) SetStatus("disabled");
        }

        static void SetStatus(string value)
        {
            if (status == value) return;
            status = value;
            var changed = StatusChanged;
            if (changed != null) changed();
        }

        public static Task SyncNow()
        {
            if (!Store.Settings.SyncEnabled || Interlocked.Exchange(ref syncing, 1) != 0)
                return Task.FromResult(0);
            int request = Volatile.Read(ref configuration);
            string syncFolder = Store.Settings.SyncFolder;
            SetStatus("syncing");
            return Task.Run(async () =>
            {
                try
                {
                    await ProjectStore.LoadAsync().ConfigureAwait(false);
                    await UiReshape.LoadAsync().ConfigureAwait(false);
                    string data = Store.Dir;
                    string root = syncFolder;
                    TeamClient team = string.IsNullOrWhiteSpace(root) ? TeamNet.Me : null;
                    if (team != null) root = team.Root;
                    string local = Path.Combine(data, "sync");
                    Directory.CreateDirectory(local);
                    string device = team != null && team.Configured ? team.Me : ReadDevice(local);
                    var sample = TakeSample(ProjectStore.Persisted(), UiReshape.Snapshot(), device);
                    bool ok = Exchange(root, data, sample, team, (before, after) => Apply(before, after),
                        () => request == Volatile.Read(ref configuration), () => Store.Js().Serialize(new
                        {
                            Projects = ProjectStore.Persisted(), Workspace = UiReshape.Snapshot(), VisualSettings = UiReshape.ReadAppearance()
                        }));
                    if (request == Volatile.Read(ref configuration)) SetStatus(ok ? "synced" : "offline");
                }
                catch (Exception ex)
                {
                    App.Log("Project sync: " + ex.Message);
                    if (request == Volatile.Read(ref configuration)) SetStatus("offline");
                }
                finally
                {
                    Interlocked.Exchange(ref syncing, 0);
                    if (started && request != Volatile.Read(ref configuration) && Store.Settings.SyncEnabled)
                        syncTimer.Change(0, IntervalMs);
                }
            });
        }

        static string ReadDevice(string local)
        {
            string path = Path.Combine(local, "workspace-device.txt");
            string id = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            if (deviceName.IsMatch(id)) return id;
            id = "dev-" + Guid.NewGuid().ToString("N");
            TeamClient.WriteAtomic(path, id);
            return id;
        }

        static SyncBundle TakeSample(List<ProjectProfile> projects, UiReshape.State state, string id)
        {
            return new SyncBundle { DeviceId = id, Machine = Environment.MachineName,
                Projects = projects.Select(PortableProject).ToList(), Layouts = state.Layouts, Actions = state.Actions,
                Pages = state.Pages, SelectedLayouts = state.Selected, VisualSettings = UiReshape.ReadAppearance() };
        }

        static ProjectProfile PortableProject(ProjectProfile source)
        {
            var profile = ProjectStore.Copy(source);
            profile.LastOpened = 0;
            profile.LastWorkbenchFile = profile.LastChatId = profile.LastTerminalCmd = "";
            return profile;
        }

        static void Apply(SyncBundle before, SyncBundle after)
        {
            ProjectStore.ReconcileAsync(projects =>
            {
                var changed = Patch(projects.Select(PortableProject).ToList(), before.Projects, after.Projects, p => p.Id);
                var original = projects.ToDictionary(p => p.Id, StringComparer.Ordinal);
                foreach (var p in changed)
                {
                    ProjectProfile old;
                    ProjectStore.Normalize(p);
                    if (!original.TryGetValue(p.Id, out old)) continue;
                    p.LastOpened = old.LastOpened; p.LastWorkbenchFile = old.LastWorkbenchFile;
                    p.LastChatId = old.LastChatId; p.LastTerminalCmd = old.LastTerminalCmd;
                }
                return changed;
            }).GetAwaiter().GetResult();
            UiReshape.Change("Sync workspace", state =>
            {
                state.Layouts = Patch(state.Layouts, before.Layouts, after.Layouts, p => p.Id);
                state.Actions = Patch(state.Actions, before.Actions, after.Actions, p => p.Id);
                state.Pages = Patch(state.Pages, before.Pages, after.Pages, p => p.Slug);
                var layoutIds = new HashSet<string>(state.Layouts.Select(p => p.Id).Concat(UiReshape.Presets().Select(p => p.Id)));
                state.Pages.RemoveAll(p => p.Kind == "layout" && !layoutIds.Contains(p.LayoutId));
                state.Selected = PatchMap(state.Selected, before.SelectedLayouts, after.SelectedLayouts);
                foreach (string key in state.Selected.Where(p => !layoutIds.Contains(p.Value)).Select(p => p.Key).ToList())
                    state.Selected.Remove(key);
                var visual = UiReshape.ReadAppearance();
                foreach (var pair in PatchMap(visual, before.VisualSettings, after.VisualSettings))
                    UiReshape.SetAppearance(state, pair.Key, pair.Value);
            }).GetAwaiter().GetResult();
        }

        static List<T> Patch<T>(List<T> current, List<T> before, List<T> after, Func<T, string> id)
        {
            var previous = before.ToDictionary(id, x => x, StringComparer.Ordinal);
            var next = after.ToDictionary(id, x => x, StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<T>();
            foreach (var item in current)
            {
                string key = id(item);
                seen.Add(key);
                T old, replacement;
                if (!previous.TryGetValue(key, out old) || !Same(item, old)) result.Add(item);
                else if (next.TryGetValue(key, out replacement)) result.Add(replacement);
            }
            foreach (var item in after)
                if (!seen.Contains(id(item)) && !previous.ContainsKey(id(item))) result.Add(item);
            return result;
        }

        static Dictionary<string, string> PatchMap(Dictionary<string, string> current, Dictionary<string, string> before,
            Dictionary<string, string> after)
        {
            return Patch(current.ToList(), before.ToList(), after.ToList(), p => p.Key).ToDictionary(p => p.Key, p => p.Value);
        }

        static bool Same(object left, object right)
        {
            return Store.Js().Serialize(UiReshape.Canonical(left)) == Store.Js().Serialize(UiReshape.Canonical(right));
        }

        sealed class Entry
        {
            public object Value;
            public SyncVersion Clock;
        }

        static void Add(Dictionary<string, Entry> data, SyncBundle bundle, string key, object value, long ticks)
        {
            SyncVersion clock;
            if (!bundle.Versions.TryGetValue(key, out clock))
                clock = new SyncVersion { Ticks = ticks, DeviceId = bundle.DeviceId };
            if (clock == null || !deviceName.IsMatch(clock.DeviceId ?? "") || clock.Ticks < 0 || clock.Ticks > DateTime.MaxValue.Ticks)
                throw new InvalidDataException("Invalid workspace item version.");
            data.Add(key, new Entry { Value = value, Clock = clock });
        }

        static Dictionary<string, Entry> Entries(SyncBundle bundle)
        {
            var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
            if (bundle == null) return entries;
            if (bundle.SchemaVersion != 1 || !deviceName.IsMatch(bundle.DeviceId ?? ""))
                throw new InvalidDataException("Invalid workspace bundle identity or schema.");
            foreach (var p in bundle.Projects)
            {
                if (p == null || !UiReshape.ValidSlug(p.Id)) throw new InvalidDataException("Invalid project ID.");
                Add(entries, bundle, "project:" + p.Id, p, p.Updated);
            }
            foreach (var p in bundle.Layouts) { UiReshape.ValidateLayout(p); Add(entries, bundle, "layout:" + p.Id, p, p.Updated); }
            foreach (var p in bundle.Actions) { UiReshape.ValidateAction(p); Add(entries, bundle, "action:" + p.Id, p, bundle.ExportedUtcTicks); }
            foreach (var p in bundle.Pages)
            {
                if (p == null || !UiReshape.ValidSlug(p.Slug) || string.IsNullOrWhiteSpace(p.Title) ||
                    !new[] { "General", "Tools", "System" }.Contains(p.Group) ||
                    (!string.IsNullOrEmpty(p.ProjectId) && !UiReshape.ValidSlug(p.ProjectId)) ||
                    !((p.Kind == "layout" && UiReshape.ValidSlug(p.LayoutId)) || (p.Kind == "canvas" && UiReshape.ValidSlug(p.CanvasSlug))))
                    throw new InvalidDataException("Invalid workspace page.");
                Add(entries, bundle, "page:" + p.Slug, p, p.Updated);
            }
            var visual = new UiReshape.State();
            foreach (var p in bundle.VisualSettings)
            {
                UiReshape.SetAppearance(visual, p.Key, p.Value);
                Add(entries, bundle, "visual:" + p.Key, p.Value, bundle.ExportedUtcTicks);
            }
            foreach (var p in bundle.SelectedLayouts)
            {
                if ((p.Key != "*" && !UiReshape.ValidSlug(p.Key)) || !UiReshape.ValidSlug(p.Value))
                    throw new InvalidDataException("Invalid workspace layout selection.");
                Add(entries, bundle, "selection:" + p.Key, p.Value, bundle.ExportedUtcTicks);
            }
            foreach (var p in bundle.DeletedIds)
            {
                if (!(p.Key.StartsWith("project:", StringComparison.Ordinal) || p.Key.StartsWith("layout:", StringComparison.Ordinal) ||
                    p.Key.StartsWith("action:", StringComparison.Ordinal) || p.Key.StartsWith("page:", StringComparison.Ordinal) ||
                    p.Key.StartsWith("selection:", StringComparison.Ordinal))) throw new InvalidDataException("Invalid workspace deletion.");
                Add(entries, bundle, p.Key, null, p.Value);
                if (entries[p.Key].Clock.Ticks != p.Value) throw new InvalidDataException("Mismatched workspace deletion version.");
            }
            return entries;
        }

        static SyncBundle Pack(SyncBundle template, Dictionary<string, Entry> entries, long now)
        {
            var bundle = new SyncBundle { DeviceId = template.DeviceId, Machine = template.Machine, ExportedUtcTicks = now };
            foreach (var pair in entries.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                var entry = pair.Value;
                if (entry.Value == null)
                {
                    if (entry.Clock.Ticks < now - TimeSpan.FromDays(30).Ticks) continue;
                    bundle.DeletedIds.Add(pair.Key, entry.Clock.Ticks);
                }
                else
                {
                    int colon = pair.Key.IndexOf(':');
                    string key = pair.Key.Substring(colon + 1);
                    switch (pair.Key.Substring(0, colon))
                    {
                        case "project": bundle.Projects.Add((ProjectProfile)entry.Value); break;
                        case "layout": bundle.Layouts.Add((WorkspaceLayoutSpec)entry.Value); break;
                        case "action": bundle.Actions.Add((CustomActionDef)entry.Value); break;
                        case "page": bundle.Pages.Add((CustomPageDef)entry.Value); break;
                        case "visual": bundle.VisualSettings.Add(key, (string)entry.Value); break;
                        case "selection": bundle.SelectedLayouts.Add(key, (string)entry.Value); break;
                    }
                }
                bundle.Versions.Add(pair.Key, entry.Clock);
            }
            return bundle;
        }

        static int Compare(Entry incoming, Entry current)
        {
            int result = incoming.Clock.Ticks.CompareTo(current.Clock.Ticks);
            if (result != 0) return result;
            result = string.CompareOrdinal(incoming.Clock.DeviceId, current.Clock.DeviceId);
            if (result != 0) return result;
            if (incoming.Value == null) return current.Value == null ? 0 : 1;
            if (current.Value == null) return -1;
            return string.CompareOrdinal(Store.Js().Serialize(UiReshape.Canonical(incoming.Value)),
                Store.Js().Serialize(UiReshape.Canonical(current.Value)));
        }

        static void Merge(Dictionary<string, Entry> target, Dictionary<string, Entry> source)
        {
            foreach (var p in source)
            {
                Entry current;
                if (!target.TryGetValue(p.Key, out current) || Compare(p.Value, current) > 0) target[p.Key] = p.Value;
            }
        }

        static Dictionary<string, Entry> Capture(SyncBundle sample, SyncBundle previous, SyncBundle pending, long now)
        {
            var current = Entries(sample);
            var prior = Entries(previous);
            var interrupted = Entries(pending);
            foreach (string key in current.Keys.ToArray())
            {
                var item = current[key];
                Entry old, staged;
                prior.TryGetValue(key, out old);
                if (interrupted.TryGetValue(key, out staged) && Same(staged.Value, item.Value) &&
                    (old == null || Compare(staged, old) > 0)) current[key] = staged;
                else if (old != null && Same(old.Value, item.Value)) current[key] = old;
                else
                {
                    long ticks = item.Clock.Ticks;
                    if (old != null && (ticks == 0 || ticks <= EntityUpdated(old.Value)))
                        ticks = Math.Max(now, NextTicks(old.Clock.Ticks));
                    else if (ticks == 0 && !key.StartsWith("visual:", StringComparison.Ordinal)) ticks = now;
                    current[key] = new Entry { Value = item.Value, Clock = new SyncVersion { DeviceId = sample.DeviceId, Ticks = ticks } };
                }
            }
            foreach (var pair in prior)
            {
                if (current.ContainsKey(pair.Key) || pair.Key.StartsWith("visual:", StringComparison.Ordinal)) continue;
                Entry staged;
                if (interrupted.TryGetValue(pair.Key, out staged) && staged.Value == null && Compare(staged, pair.Value) > 0)
                    current.Add(pair.Key, staged);
                else if (pair.Value.Value == null) current.Add(pair.Key, pair.Value);
                else current.Add(pair.Key, new Entry { Clock = new SyncVersion
                    { DeviceId = sample.DeviceId, Ticks = Math.Max(now, NextTicks(pair.Value.Clock.Ticks)) } });
            }
            return current;
        }

        static long NextTicks(long value) { return value < DateTime.MaxValue.Ticks ? value + 1 : value; }

        static long EntityUpdated(object value)
        {
            var project = value as ProjectProfile;
            if (project != null) return project.Updated;
            var layout = value as WorkspaceLayoutSpec;
            if (layout != null) return layout.Updated;
            var page = value as CustomPageDef;
            return page == null ? 0 : page.Updated;
        }

        static bool ContentChanged(Dictionary<string, Entry> left, Dictionary<string, Entry> right)
        {
            return left.Keys.Concat(right.Keys).Distinct().Any(key =>
            {
                Entry a, b;
                return !Same(left.TryGetValue(key, out a) ? a.Value : null, right.TryGetValue(key, out b) ? b.Value : null);
            });
        }

        static void ResolveLayoutReferences(Dictionary<string, Entry> entries)
        {
            var builtIn = new HashSet<string>(UiReshape.Presets().Select(p => p.Id), StringComparer.Ordinal);
            foreach (var pair in entries.ToArray())
            {
                var page = pair.Value.Value as CustomPageDef;
                string id = page != null && page.Kind == "layout" ? page.LayoutId :
                    pair.Key.StartsWith("selection:", StringComparison.Ordinal) ? pair.Value.Value as string : null;
                if (id == null || builtIn.Contains(id)) continue;
                Entry layout;
                if (entries.TryGetValue("layout:" + id, out layout) && layout.Value != null) continue;
                if (layout == null) { entries.Remove(pair.Key); continue; }
                entries[pair.Key] = new Entry { Clock = Compare(layout, pair.Value) > 0 ? layout.Clock : pair.Value.Clock };
            }
        }

        // The folder fixture and the app share this exchange path. Local state is durable before any share access.
        public static bool Exchange(string root, string data, SyncBundle sample, TeamClient team, Action<SyncBundle, SyncBundle> apply,
            Func<bool> stillCurrent, Func<string> localBackup)
        {
            long now = DateTime.UtcNow.Ticks;
            string local = Path.Combine(data, "sync");
            Directory.CreateDirectory(local);
            string outboxPath = Path.Combine(local, OutboxFile), pendingPath = Path.Combine(local, PendingFile);
            var previous = ReadLocalBundle(outboxPath);
            var pending = ReadLocalBundle(pendingPath);
            var current = Capture(sample, previous, pending, now);
            var outgoing = Pack(sample, current, now);
            WriteBundle(outboxPath, outgoing);
            if ((stillCurrent != null && !stillCurrent()) || string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return false;
            if (team != null && (!team.Reachable || !team.Can("room", "room:" + Room) ||
                TeamSecurity.RoomKey(team, Room, TeamSecurity.LatestEpoch(team, Room)) == null)) return false;

            string share = Path.Combine(root, "sync");
            string file = team == null ? "bundle.json" : "bundle.enc";
            var combined = Entries(outgoing);
            try
            {
                EnsureChild(share);
                foreach (var device in Directory.EnumerateDirectories(share))
                {
                    string id = Path.GetFileName(device);
                    if (!deviceName.IsMatch(id) || string.Equals(id, sample.DeviceId, StringComparison.OrdinalIgnoreCase)) continue;
                    string path = Path.Combine(device, file);
                    if (!File.Exists(path)) continue;
                    try
                    {
                        var incoming = team == null ? ReadBundle(path) : OpenTeamBundle(team, id, TeamClient.ReadShared(path));
                        if (incoming != null && string.Equals(id, incoming.DeviceId, StringComparison.Ordinal))
                            Merge(combined, Entries(incoming));
                    }
                    catch (Exception ex) { App.Log("Workspace bundle " + id + ": " + ex.Message); }
                }
                if (!Directory.Exists(share) || (stillCurrent != null && !stillCurrent())) return false;
                ResolveLayoutReferences(combined);
                var merged = Pack(sample, combined, now);
                if (ContentChanged(Entries(outgoing), Entries(merged)))
                {
                    string stamp = now.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                    string backup = Path.Combine(data, "snapshots", "pre-sync-" + stamp + ".json");
                    if (localBackup == null) WriteBundle(backup, outgoing);
                    else TeamClient.WriteRecoverable(backup, localBackup());
                    WriteBundle(pendingPath, merged);
                    apply(outgoing, merged);
                }
                WriteBundle(outboxPath, merged);
                if (File.Exists(pendingPath)) File.Delete(pendingPath);
                if (File.Exists(pendingPath + ".bak")) File.Delete(pendingPath + ".bak");
                if (stillCurrent != null && !stillCurrent()) return false;
                string own = Path.Combine(share, sample.DeviceId);
                EnsureChild(own);
                string payload = team == null ? Store.Js().Serialize(merged) : SealTeamBundle(team, merged);
                TeamClient.WriteAtomicExisting(Path.Combine(own, file), payload);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (Win32Exception) { return false; }
        }

        static SyncBundle ReadBundle(string path)
        {
            return File.Exists(path) ? Store.Js().Deserialize<SyncBundle>(TeamClient.ReadShared(path)) : null;
        }

        static SyncBundle ReadLocalBundle(string path)
        {
            try { return ReadBundle(path); }
            catch (ArgumentException)
            {
                var backup = ReadBundle(path + ".bak");
                if (backup == null) throw;
                return backup;
            }
        }

        static void WriteBundle(string path, SyncBundle value) { TeamClient.WriteRecoverable(path, Store.Js().Serialize(value)); }

        // Single-level creation lets a dropped share fail without recreating its parent path.
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateDirectory(string path, IntPtr securityAttributes);

        static void EnsureChild(string path)
        {
            if (CreateDirectory(path, IntPtr.Zero)) return;
            int error = Marshal.GetLastWin32Error();
            if (error == 183 && Directory.Exists(path)) return;
            throw new Win32Exception(error);
        }

        public sealed class TeamBundle
        {
            public string TeamId, DeviceId, Ciphertext, Signature;
            public int Epoch;
        }

        static string SignedText(TeamBundle bundle)
        {
            return "workspace-sync-v1\n" + bundle.TeamId + "\n" + bundle.DeviceId + "\n" +
                bundle.Epoch.ToString(CultureInfo.InvariantCulture) + "\n" + bundle.Ciphertext;
        }

        static string SealTeamBundle(TeamClient team, SyncBundle bundle)
        {
            int epoch = TeamSecurity.LatestEpoch(team, Room);
            byte[] key = TeamSecurity.RoomKey(team, Room, epoch);
            if (key == null) throw new IOException("Workspace sync is waiting for the Team room key.");
            var envelope = new TeamBundle { TeamId = team.Local.TeamId, DeviceId = team.Me, Epoch = epoch,
                Ciphertext = TeamSecurity.SealText(key, Store.Js().Serialize(bundle)) };
            envelope.Signature = TeamSecurity.SignDevice(team, SignedText(envelope));
            return Store.Js().Serialize(envelope);
        }

        static SyncBundle OpenTeamBundle(TeamClient team, string device, string text)
        {
            var envelope = Store.Js().Deserialize<TeamBundle>(text);
            var member = TeamSecurity.Member(team.Policy, device);
            if (envelope == null || envelope.DeviceId != device || envelope.TeamId != team.Local.TeamId ||
                member == null || !TeamSecurity.Allowed(team.Policy, device, "room", "room:" + Room) || envelope.Epoch <= 0 ||
                !TeamSecurity.VerifyDevice(member.PublicKey, SignedText(envelope), envelope.Signature)) return null;
            byte[] key = TeamSecurity.RoomKey(team, Room, envelope.Epoch);
            if (key == null) return null;
            return Store.Js().Deserialize<SyncBundle>(TeamSecurity.OpenText(key, envelope.Ciphertext));
        }
    }
}
