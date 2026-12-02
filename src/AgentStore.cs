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
    // ===================================================================================================
    // Agents: chat with coding-agent CLIs (Claude Code, Codex, Cline, Antigravity, OpenCode, or any CLI you add)
    // in 1-6 panes. Every pane is a chat with one or more agents working in one folder; several agents in one chat
    // answer in turn and each sees what the others said. Chats, sessions and layout live in <data folder>\agents.
    // ===================================================================================================

    public class AgentDef
    {
        public string Id = "", Name = "", Exe = "", Args = "", Resume = "", Format = "text", Color = "#3366F0";
        public bool Stdin;
        public string ModeAsk = "", ModeEdit = "", ModeAuto = "";
        // Model and effort: "--model {model}" style templates, the choices, and the CLI command that lists models live.
        public string ModelArg = "", EffortArg = "", ModelsCmd = "";
        public List<string> Models = new List<string>(), Efforts = new List<string>();
    }

    public class AgentMsg { public string Role = "", Agent = "", Text = "", Label = "", Model = ""; public long Time; public List<string> Files; }   // Model: model, effort and account that wrote an answer   // Files: attachments of a user message   // Label: who spoke, when not just the agent (council members)

    public class AgentChat
    {
        public string Id = "", Title = "", Folder = "", Mode = "edit";
        public List<string> Agents = new List<string>();
        public Dictionary<string, string> Sessions = new Dictionary<string, string>();
        public Dictionary<string, int> Seen = new Dictionary<string, int>();
        public Dictionary<string, string> Accounts = new Dictionary<string, string>();
        public Dictionary<string, string> Models = new Dictionary<string, string>(), Efforts = new Dictionary<string, string>();   // per agent; empty = CLI default
        public List<string> Off = new List<string>();   // agents of the chat that do not answer now
        public bool Separate;   // each agent answers only your message (does not see the other agents' answers)
        public bool Council, LeaderTeam; public int Rounds = 1; public string Chair = "";   // model council mode
        public bool Web;   // agents search the web (and GitHub) before answering
        public int BranchPrefix;
        internal string PendingInput = "";
        internal bool Persisted;
        public string Collection = "";
        public bool Archived;
        internal bool HasContent { get { return Messages.Count > 0 || !string.IsNullOrEmpty(PendingInput) || Fav || Archived || !string.IsNullOrEmpty(Collection) || !string.IsNullOrEmpty(Title); } }
        public List<CouncilMember> Members = new List<CouncilMember>();
        public long Created, Updated;
        public bool Fav;
        public List<AgentMsg> Messages = new List<AgentMsg>();
    }

    public class AgentLayout
    {
        public string Layout = "2"; public List<string> Panes = new List<string>(); public bool HistoryOff;
        public List<float> ColW = new List<float>(), RowH = new List<float>();   // pane sizes you dragged (percent)
        public List<AgentWorkspace> Saved = new List<AgentWorkspace>();           // saved arrangements
    }

    static class AgentStore
    {
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
        public static string Dir { get { return Path.Combine(Store.Dir, "agents"); } }
        static string ChatsDir { get { return Path.Combine(Dir, "chats"); } }
        public static string DefsFile { get { return Path.Combine(Dir, "agents.json"); } }
        static readonly object writeLock = new object();
        static readonly object fileLock = new object();
        static readonly HashSet<string> recoveredFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, int> lastChatMsgCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public static List<AgentChat> Chats = new List<AgentChat>();
        public static bool Loaded;
        public static event Action Changed;
        static List<AgentDef> defs;

        public static List<AgentDef> Defaults()
        {
            return new List<AgentDef>
            {
                new AgentDef { Id = "claude", Name = "Claude Code", Exe = "claude", Format = "claude", Color = "#D97757", Stdin = true,
                    Args = "-p --output-format stream-json --verbose --permission-mode {mode} {resume}", Resume = "--resume {session}",
                    ModeAsk = "plan", ModeEdit = "acceptEdits", ModeAuto = "bypassPermissions" },
                new AgentDef { Id = "codex", Name = "Codex", Exe = "codex", Format = "codex", Color = "#10A37F", Stdin = true,
                    Args = "exec --json --skip-git-repo-check {mode} {resume} -", Resume = "resume {session}",
                    ModeAsk = "-s read-only", ModeEdit = "-s workspace-write", ModeAuto = "--dangerously-bypass-approvals-and-sandbox" },
                new AgentDef { Id = "cline", Name = "Cline", Exe = "cline", Format = "cline", Color = "#6366F1",
                    Args = "--json {mode} {resume} {prompt}", Resume = "--id {session}", ModeAsk = "-p", ModeEdit = "", ModeAuto = "-y" },
                new AgentDef { Id = "agy", Name = "Antigravity", Exe = "agy", Format = "agy", Color = "#4285F4",
                    Args = "--output-format stream-json --mode {mode} {resume} -p {prompt}", Resume = "--conversation {session}",
                    ModeAsk = "plan", ModeEdit = "accept-edits", ModeAuto = "auto" },
                new AgentDef { Id = "opencode", Name = "OpenCode", Exe = "opencode", Format = "opencode", Color = "#F59E0B",
                    Args = "run --format json {resume} {prompt}", Resume = "--session {session}" },
            };
        }

        // Agent list: data\agents\agents.json (written with the defaults the first time, so you can add any CLI there).
        public static List<AgentDef> Defs
        {
            get
            {
                if (defs != null) return defs;
                try
                {
                    if (File.Exists(DefsFile)) defs = Js.Deserialize<List<AgentDef>>(File.ReadAllText(DefsFile, Encoding.UTF8));
                }
                catch (Exception ex) { App.Log("Agents file: " + ex.Message); }
                if (defs == null || defs.Count == 0)
                {
                    defs = Defaults();
                    foreach (var d in defs) AgentModels.Fill(d);
                    try { Directory.CreateDirectory(Dir); File.WriteAllText(DefsFile, Pretty(Js.Serialize(defs)), new UTF8Encoding(false)); } catch { }
                }
                // Older agents.json files have no model / effort settings: add the built-in ones.
                foreach (var d in defs) { if (d.Models == null) d.Models = new List<string>(); if (d.Efforts == null) d.Efforts = new List<string>(); AgentModels.Fill(d); }
                return defs;
            }
        }
        public static void ReloadDefs() { defs = null; }
        public static AgentDef Def(string id) { return Defs.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)); }
        public static string NameOf(string id) { var d = Def(id); return d != null ? d.Name : id; }
        public static Color ColorOf(string id)
        {
            var d = Def(id);
            try { if (d != null && d.Color.Length > 0) return ColorTranslator.FromHtml(d.Color); } catch { }
            return Ui.Accent;
        }

        static string Pretty(string json)
        {
            var sb = new StringBuilder(); int indent = 0; bool str = false;
            for (int i = 0; i < json.Length; i++)
            {
                char c = json[i];
                if (c == '"' && (i == 0 || json[i - 1] != '\\')) str = !str;
                if (str) { sb.Append(c); continue; }
                if (c == '{' || c == '[') { sb.Append(c).Append('\n').Append(' ', ++indent * 2); }
                else if (c == '}' || c == ']') { sb.Append('\n').Append(' ', --indent * 2).Append(c); }
                else if (c == ',') { sb.Append(c).Append('\n').Append(' ', indent * 2); }
                else if (c == ':') sb.Append(": ");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        static bool loading;
        static readonly List<Action> afterLoad = new List<Action>();
        static string ChatDirFor(AgentChat c) { return AssistantHarness.IsAssistant(c) ? AssistantHarness.ChatsDir : ChatsDir; }
        static string ChatFile(AgentChat c) { return Path.Combine(ChatDirFor(c), c.Id + ".json"); }

        public static void LoadAll(Action done)
        {
            if (Loaded) { if (done != null) done(); return; }
            if (done != null) afterLoad.Add(done);
            if (loading) return;
            loading = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                var byId = new Dictionary<string, AgentChat>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (string dir in new[] { ChatsDir, AssistantHarness.ChatsDir })
                    {
                        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                        foreach (var f in Directory.GetFiles(dir, "*.json*")
                            .Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".json.bak", StringComparison.OrdinalIgnoreCase))
                            .Select(p => p.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? p.Substring(0, p.Length - 4) : p)
                            .Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            var c = ReadChat(f);
                            if (c != null) byId[c.Id] = c;
                        }
                    }
                }
                catch (Exception ex) { App.Log("Agent chats: " + ex.Message); }
                var list = byId.Values.ToList();
                Action finish = () =>
                {
                    // Keep chats created before loading finished.
                    var live = new HashSet<string>(Chats.Select(c => c.Id), StringComparer.OrdinalIgnoreCase);
                    list.RemoveAll(c => live.Contains(c.Id)); list.AddRange(Chats);
                    Chats = list; Loaded = true; loading = false;
                    var callbacks = afterLoad.ToArray(); afterLoad.Clear();
                    foreach (var callback in callbacks) callback();
                    Raise();
                };
                try
                {
                    if (App.I != null && App.I.Sync != null && !App.I.Sync.IsDisposed) App.I.Sync.BeginInvoke(finish);
                    else finish();
                }
                catch { loading = false; }
            });
        }
        internal static AgentChat ReadChat(string file)
        {
            var js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
            foreach (var path in new[] { file, file + ".bak" })
            {
                if (!File.Exists(path)) continue;
                try
                {
                    var c = js.Deserialize<AgentChat>(File.ReadAllText(path, Encoding.UTF8));
                    if (c == null) continue;
                    c.Id = Path.GetFileNameWithoutExtension(file);
                    Normalize(c); c.Persisted = true;
                    lock (fileLock) lastChatMsgCounts[file] = c.Messages != null ? c.Messages.Count : 0;
                    if (path != file) lock (fileLock) recoveredFiles.Add(file);
                    foreach (var draft in new[] { file + ".draft", file + ".draft.bak" })
                    {
                        if (!File.Exists(draft)) continue;
                        try {
                            c.PendingInput = js.Deserialize<string>(File.ReadAllText(draft, Encoding.UTF8)) ?? "";
                            if (draft.EndsWith(".bak")) lock (fileLock) recoveredFiles.Add(file + ".draft");
                            break;
                        }
                        catch (Exception ex) { App.Log("Read chat draft: " + ex.Message); }
                    }
                    return c;
                }
                catch (Exception ex) { App.Log("Read chat " + Path.GetFileName(path) + ": " + ex.Message); }
            }
            return null;
        }

        static readonly Dictionary<string, string> drafts = new Dictionary<string, string>();
        static readonly System.Threading.Timer draftTimer = new System.Threading.Timer(o => FlushDrafts(), null, -1, -1);
        public static void SetDraft(AgentChat c, string value)
        {
            if (c == null || c.PendingInput == value) return;
            bool wasVisible = c.HasContent;
            c.PendingInput = value;
            if (!c.Persisted && c.HasContent) Save(c);
            else if (wasVisible != c.HasContent) Raise();
            lock (writeLock)
            {
                if (drafts.Count == 0) draftTimer.Change(450, -1);
                drafts[ChatFile(c) + ".draft"] = value;
            }
        }
        static void FlushDrafts()
        {
            lock (writeLock)
            {
                foreach (var entry in drafts) QueueWrite(entry.Key, entry.Value);
                drafts.Clear();
            }
        }

        static void Normalize(AgentChat c)
        {
            if (c.Agents == null) c.Agents = new List<string>();
            if (c.Sessions == null) c.Sessions = new Dictionary<string, string>();
            if (c.Seen == null) c.Seen = new Dictionary<string, int>();
            if (c.Accounts == null) c.Accounts = new Dictionary<string, string>();
            if (c.Models == null) c.Models = new Dictionary<string, string>();
            if (c.Efforts == null) c.Efforts = new Dictionary<string, string>();
            if (c.Off == null) c.Off = new List<string>();
            string cm;
            if (c.Models != null && c.Models.TryGetValue("cline", out cm) && (cm == "cline-pass: stealth/ox-alpha" || cm == "cline-pass: z-ai/glm-5.3-flash")) c.Models.Remove("cline");
            if (c.Members == null) c.Members = new List<CouncilMember>();
            c.Members.RemoveAll(m => m == null || string.IsNullOrEmpty(m.Agent));
            foreach (var m in c.Members) { if (m.Model == null) m.Model = ""; if (m.Effort == null) m.Effort = ""; if (m.Role == null) m.Role = ""; if (string.IsNullOrEmpty(m.Key)) m.Key = Guid.NewGuid().ToString("N").Substring(0, 8); }
            if (c.Messages == null) c.Messages = new List<AgentMsg>();
            c.Agents.RemoveAll(a => string.IsNullOrWhiteSpace(a));
            c.Messages.RemoveAll(m => m == null);
            foreach (var message in c.Messages)
            {
                if (message.Text == null) message.Text = "";
                if (message.Role == null) message.Role = "";
                if (message.Agent == null) message.Agent = "";
                if (message.Label == null) message.Label = ""; if (message.Model == null) message.Model = "";
                if (message.Time < 0 || message.Time > DateTime.MaxValue.Ticks) message.Time = 0;
            }
            c.Created = Math.Max(0, Math.Min(DateTime.MaxValue.Ticks, c.Created));
            c.Updated = Math.Max(0, Math.Min(DateTime.MaxValue.Ticks, c.Updated));
            if (c.Title == null) c.Title = ""; if (c.Folder == null) c.Folder = ""; if (string.IsNullOrEmpty(c.Mode)) c.Mode = "edit";
        }
        public static void Raise() { var h = Changed; if (h != null) h(); }
        // Chats being answered right now (Agents page or MCP agent_ask), and a chat changed outside its pane.
        public static readonly HashSet<string> Busy = new HashSet<string>();
        public static event Action<AgentChat> ChatUpdated;
        public static void RaiseChat(AgentChat c) { var h = ChatUpdated; if (h != null) h(c); }

        // What an agent has not seen yet: the user's new message, plus what the other agents answered since its last turn.
        public static string PromptFor(AgentChat c, string agentId)
        {
            string prompt = DocumentPrompt(c, ConversationPrompt(c, agentId));
            string sharedHint = AssistantHarness.SharedHarnessHint(c, agentId);
            if (!string.IsNullOrEmpty(sharedHint) && prompt.IndexOf("session_search", StringComparison.OrdinalIgnoreCase) < 0)
                prompt += "\n\n" + sharedHint;
            return prompt;
        }
        internal static string DocumentPrompt(AgentChat c, string prompt)
        {
            var latest = c.Messages.LastOrDefault(m => m.Role == "user");
            // Only an explicit request for a file ("create an Excel workbook", "export as pdf") switches the reply to a
            // file card. Before, any mention matched ("summarize this pdf", an inserted "notes.md"), so normal answers
            // were hidden inside a "Save" card.
            if (latest != null && latest.Text.IndexOf("file:filename.", StringComparison.OrdinalIgnoreCase) < 0 &&
                System.Text.RegularExpressions.Regex.IsMatch(latest.Text,
                    @"\b(create|make|generate|export|save|build|produce|prepare|convert|turn)\b[^\r\n.?!]{0,60}?(\b(xlsx|docx|pptx|pdf|csv|txt|md|excel|powerpoint|spreadsheet|workbook|slides?|deck)\b|\b(word|markdown|text)\s+(document|file))",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                prompt += "\n\nWhen delivering a requested document, put the complete Markdown content inside a fenced block starting with ```file:filename.ext using a descriptive filename and the requested extension (xlsx, docx, pptx, pdf, csv, md or txt). Use Markdown tables for spreadsheets and one heading per slide for presentations. If the file contains code fences, use a longer outer backtick fence.";
            return prompt;
        }
        static string ConversationPrompt(AgentChat c, string agentId)
        {
            string session = AgentAccounts.Session(agentId, AgentAccounts.Selected(c, agentId));
            int seen; c.Seen.TryGetValue(session, out seen);
            int prefix = Math.Min(c.Messages.Count, Math.Max(0, c.BranchPrefix));
            seen = Math.Max(prefix, seen);
            var news = c.Messages.Skip(Math.Min(seen, c.Messages.Count)).Where(m => (m.Role == "user" || m.Role == "agent") && !(m.Role == "agent" && m.Agent == agentId)).ToList();
            if (c.Separate) news = news.Where(m => m.Role == "user").ToList();   // answers on its own
            // Agents that cannot resume a session (Cline): give them the recent conversation so they keep the thread.
            var def = Def(agentId);
            string earlier = def != null && string.IsNullOrEmpty(def.Resume) && seen > 0 ? History(c, agentId, Math.Min(seen, c.Messages.Count)) :
                prefix > 0 && !c.Sessions.ContainsKey(session) ? History(c, agentId, seen) : "";
            if (earlier.Length > 0) return earlier + "New since your last turn:\n\n" + string.Join("\n\n", news.Select(m => "[" + (m.Role == "user" ? "User" : NameOf(m.Agent)) + "]\n" + m.Text)) + "\n\nAnswer the user's latest message.";
            if (news.Count == 1 && news[0].Role == "user") return news[0].Text;
            if (c.Separate) return string.Join("\n\n", news.Select(m => m.Text));
            var sb = new StringBuilder();
            sb.Append("You are in a group chat with the user and other coding agents (" + string.Join(", ", c.Agents.Where(a => a != agentId).Select(NameOf)) + "), all working in this folder. New messages since your last turn:\n\n");
            foreach (var m in news)
            {
                string t = m.Role == "agent" && m.Text.Length > 12000 ? m.Text.Substring(0, 12000) + "\n[...]" : m.Text;   // your own text is never cut
                sb.Append("[").Append(m.Role == "user" ? "User" : NameOf(m.Agent)).Append("]\n").Append(t).Append("\n\n");
            }
            sb.Append("Answer the user's latest message. Build on the other agents' answers instead of repeating them.");
            return sb.ToString();
        }

        // The last messages before "upTo" (yours and the agents', this agent's own as "You"), at most about 12000 characters.
        internal static string History(AgentChat c, string agentId, int upTo)
        {
            var parts = new List<string>(); int size = 0;
            for (int i = Math.Min(upTo, c.Messages.Count) - 1; i >= 0 && parts.Count < 12; i--)
            {
                var m = c.Messages[i];
                if (m.Role != "user" && m.Role != "agent") continue;
                if (c.Separate && m.Role == "agent" && m.Agent != agentId) continue;
                string who = m.Role == "user" ? "User" : m.Agent == agentId && m.Label.Length == 0 ? "You" : (m.Label.Length > 0 ? m.Label : NameOf(m.Agent));
                string t = m.Text.Length > 3000 ? m.Text.Substring(0, 3000) + " [...]" : m.Text;
                if (size + t.Length > 12000 && parts.Count > 0) break;
                parts.Insert(0, "[" + who + "]\n" + t); size += t.Length;
            }
            return parts.Count == 0 ? "" : "Earlier in this chat (for context):\n\n" + string.Join("\n\n", parts) + "\n\n";
        }

        public static AgentChat New(string folder, IEnumerable<string> agents)
        {
            var c = new AgentChat { Id = DateTime.Now.ToString("yyyyMMdd-HHmmss-") + Guid.NewGuid().ToString("N").Substring(0, 6), Created = Store.Now(), Updated = Store.Now(), Folder = folder ?? "" };
            c.Agents.AddRange(agents);
            Chats.Add(c);
            return c;
        }
        public static AgentChat Find(string id) { return Chats.FirstOrDefault(c => c.Id == id); }

        public static AgentChat CopyThrough(AgentChat source, int count)
        {
            var c = new AgentChat { Id = Guid.NewGuid().ToString("N"), Created = Store.Now(), Updated = Store.Now(),
                Folder = source.Folder, Collection = source.Collection, Mode = source.Mode, Separate = source.Separate, Council = source.Council,
                Rounds = source.Rounds, Chair = source.Chair, Web = source.Web, LeaderTeam = source.LeaderTeam };
            c.Agents.AddRange(source.Agents); c.Off.AddRange(source.Off);
            c.Accounts = new Dictionary<string, string>(source.Accounts);
            c.Models = new Dictionary<string, string>(source.Models); c.Efforts = new Dictionary<string, string>(source.Efforts);
            c.Members = source.Members.Select(x => new CouncilMember { Agent = x.Agent, Model = x.Model, Effort = x.Effort, Role = x.Role, Off = x.Off, Key = x.Key, Account = x.Account }).ToList();
            c.Messages = source.Messages.Take(count).Select(x => new AgentMsg { Role = x.Role, Agent = x.Agent, Label = x.Label, Model = x.Model, Text = x.Text, Time = x.Time, Files = x.Files == null ? null : x.Files.ToList() }).ToList();
            c.BranchPrefix = c.Messages.Count;
            c.Title = count > 0 ? "Branch · " + source.Title : source.Title.Length > 0 ? source.Title + " (copy)" : "";
            return c;
        }

        // Snapshot on the UI thread, write on a worker (temp file + replace, so a crash never leaves half a file).
        public static void Save(AgentChat c)
        {
            if (c == null || (!c.HasContent && !c.Persisted)) return;
            if (!c.Persisted && !Chats.Contains(c)) Chats.Add(c);
            c.Persisted = true;
            object snapshot; try { snapshot = DataSnapshot.Copy(c); } catch (Exception ex) { App.Log("Agent save: " + ex.Message); return; }
            string file = ChatFile(c);
            QueueWrite(file, snapshot);
            SqliteVault.IndexChatAsync(c);
            Raise();
        }
        static readonly Dictionary<string, object> pending = new Dictionary<string, object>();
        static readonly Dictionary<string, object> failed = new Dictionary<string, object>();
        static bool writing;
        static readonly HashSet<string> deleted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static void QueueWrite(string file, object snapshot)
        {
            lock (writeLock)
            {
                deleted.Remove(file);
                pending[file] = snapshot;
                if (writing) return;
                writing = true;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                while (true)
                {
                    string path; object value;
                    lock (writeLock)
                    {
                        if (pending.Count == 0) { writing = false; deleted.Clear(); Monitor.PulseAll(writeLock); return; }
                        var next = pending.First(); path = next.Key; value = next.Value; pending.Remove(path);
                    }
                    bool ok = false;
                    var chatSnap = value as AgentChat;
                    int msgCount = chatSnap != null && chatSnap.Messages != null ? chatSnap.Messages.Count : -1;
                    try { ok = WriteFile(path, new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 }.Serialize(value), msgCount); }
                    catch (Exception ex) { App.Log("Agent save: " + ex.Message); }
                    lock (writeLock) { if (ok || deleted.Contains(path)) failed.Remove(path); else failed[path] = value; }
                }
            });
        }
        public static bool FlushWrites()
        {
            FlushDrafts();
            List<KeyValuePair<string, object>> retry;
            lock (writeLock)
            {
                var wait = Stopwatch.StartNew();
                while (writing && wait.ElapsedMilliseconds < 10000) Monitor.Wait(writeLock, 100);
                if (writing) return false;
                retry = failed.ToList();
            }
            foreach (var entry in retry)
            {
                try
                {
                    if (WriteFile(entry.Key, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(entry.Value)))
                        lock (writeLock) failed.Remove(entry.Key);
                }
                catch (Exception ex) { App.Log("Agent retry: " + ex.Message); }
            }
            lock (writeLock) return failed.Count == 0;
        }

        static bool WriteFile(string file, string text, int msgCount = -1)
        {
            lock (fileLock)
            {
                try
                {
                    lock (writeLock) if (deleted.Contains(file)) return true;
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    if (msgCount >= 0 && File.Exists(file))
                    {
                        int prev;
                        if (lastChatMsgCounts.TryGetValue(file, out prev) && prev >= 4 && msgCount * 2 < prev)
                        {
                            try
                            {
                                string root = Store.SnapshotsDir;
                                Directory.CreateDirectory(root);
                                string stem = Path.GetFileNameWithoutExtension(file);
                                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 4);
                                string dest = Path.Combine(root, "shrink-chat-" + stem + "-" + stamp + ".json");
                                File.Copy(file, dest, true);
                                App.Log("Chat shrink guard saved " + Path.GetFileName(dest) + " (" + prev + " -> " + msgCount + " msgs)");
                            }
                            catch (Exception ex) { App.Log("Chat shrink guard: " + ex.Message); }
                        }
                    }
                    string tmp = file + ".tmp";
                    File.WriteAllText(tmp, text, new UTF8Encoding(false));
                    for (int attempt = 0; ; attempt++)
                    {
                        try { if (File.Exists(file)) File.Replace(tmp, file, recoveredFiles.Contains(file) ? null : file + ".bak", true); else File.Move(tmp, file); break; }
                        catch (IOException) { if (attempt >= 4) throw; Thread.Sleep(120 * (attempt + 1)); }
                        catch (UnauthorizedAccessException) { if (attempt >= 4) throw; Thread.Sleep(120 * (attempt + 1)); }
                    }
                    recoveredFiles.Remove(file);
                    if (msgCount >= 0) lastChatMsgCounts[file] = msgCount;
                    return true;
                }
                catch (Exception ex) { App.Log("Agent write " + Path.GetFileName(file) + ": " + ex.Message); return false; }
            }
        }
        public static void Delete(AgentChat c)
        {
            Chats.Remove(c);
            var paths = new[] { Path.Combine(ChatsDir, c.Id + ".json"), Path.Combine(AssistantHarness.ChatsDir, c.Id + ".json") }
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            lock (fileLock)
            {
                foreach (string path in paths)
                {
                    lock (writeLock) { drafts.Remove(path + ".draft"); }
                    foreach (string target in new[] { path, path + ".draft" })
                    {
                        lock (writeLock) { if (writing) deleted.Add(target); pending.Remove(target); failed.Remove(target); }
                        recoveredFiles.Remove(target);
                        try { File.Delete(target); File.Delete(target + ".bak"); }
                        catch (Exception ex) { App.Log("Delete chat: " + ex.Message); }
                    }
                }
            }
            Raise();
        }

        public static AgentLayout LoadLayout()
        {
            string file = Path.Combine(Dir, "layout.json");
            foreach (string candidate in new[] { file, file + ".bak" })
            {
                try {
                    if (!File.Exists(candidate)) continue;
                    var l = Js.Deserialize<AgentLayout>(File.ReadAllText(candidate, Encoding.UTF8));
                    if (l == null) continue;
                    if (l.Panes == null) l.Panes = new List<string>();
                    if (l.Saved == null) l.Saved = new List<AgentWorkspace>();
                    if (!LayoutPicker.Items.Contains(l.Layout)) l.Layout = "2";
                    if (candidate != file) lock (fileLock) recoveredFiles.Add(file);
                    return l;
                } catch (Exception ex) { App.Log("Read chat layout: " + ex.Message); }
            }
            return new AgentLayout();
        }
        public static void SaveLayout(AgentLayout l)
        {
            object snapshot = DataSnapshot.Copy(l); string file = Path.Combine(Dir, "layout.json");
            QueueWrite(file, snapshot);
        }

        public static string Markdown(AgentChat c)
        {
            var sb = new StringBuilder();
            sb.Append("# ").Append(c.Title.Length > 0 ? c.Title : "Chat").Append("\n\n");
            sb.Append("Folder: ").Append(c.Folder).Append("  \nAgents: ").Append(string.Join(", ", c.Agents.Select(NameOf))).Append("\n\n");
            foreach (var m in c.Messages)
            {
                string who = m.Role == "user" ? Ui.UserName : m.Role == "agent" ? NameOf(m.Agent) : m.Role == "tool" ? NameOf(m.Agent) + " (tool)" : m.Role;
                sb.Append("**").Append(who).Append("** - ").Append(new DateTime(m.Time).ToString("yyyy-MM-dd HH:mm")).Append("\n\n");
                sb.Append(m.Role == "tool" ? "`" + m.Text + "`" : m.Text).Append("\n\n");
            }
            return sb.ToString();
        }
    }
}
