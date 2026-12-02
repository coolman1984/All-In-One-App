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
    // Runs one agent turn as a hidden process and turns its JSON lines into chat events.
    // ---------------------------------------------------------------------------------------------------
    // How full an agent's context is after its latest model call (Window 0 = not reported yet).
    class AgentUsage { public string Agent = "", Account = ""; public long Used, Window; }

    class AgentRun
    {
        public event Action<string, string> Event;   // kind (text, tool, error, session, info), payload
        public event Action<int> Exited;
        public event Action<AgentUsage> Usage;        // context readings; a separate event so transcripts never show them
        public List<string> Attach = new List<string>();   // files of this message (images go to Codex as --image)
        public string AgentId { get; private set; }
        public string Account { get; private set; }
        // Claude Code with --input-format stream-json keeps stdin open while it works, so a message written now
        // reaches it after the current tool calls ("steer"). Input closes at the first result; the CLI still answers
        // what it already received, then exits.
        System.Collections.Concurrent.BlockingCollection<string> writer;
        bool streamInput;
        long lastUsed;
        public bool CanSteer { get { var w = writer; return streamInput && w != null && !w.IsAddingCompleted && !stopped && Running; } }
        public bool Steer(string text)
        {
            var w = writer;
            if (!CanSteer || string.IsNullOrWhiteSpace(text)) return false;
            try { return w.TryAdd(UserLine(text)); } catch (InvalidOperationException) { return false; }
        }
        void CloseInput() { var w = writer; if (w != null) try { w.CompleteAdding(); } catch { } }
        static string UserLine(string text)
        {
            var message = new Dictionary<string, object> { { "role", "user" }, { "content", text ?? "" } };
            return Js.Serialize(new Dictionary<string, object> { { "type", "user" }, { "message", message }, { "parent_tool_use_id", null } }) + "\n";
        }
        public static bool IsImage(string path)
        {
            string e = (Path.GetExtension(path) ?? "").ToLowerInvariant();
            return e == ".png" || e == ".jpg" || e == ".jpeg" || e == ".gif" || e == ".webp" || e == ".bmp";
        }
        void ReportUsage(long used, long window)
        {
            if (used > 0) lastUsed = used;
            var h = Usage; if (h != null && lastUsed > 0) h(new AgentUsage { Agent = AgentId ?? "", Account = Account ?? "", Used = lastUsed, Window = window });
        }
        // Claude's rate_limit_event: rate_limit_info.unifiedWindows.five_hour / seven_day (utilization 0..1, resetsAt epoch).
        void ClaudeLimits(Dictionary<string, object> o)
        {
            var info = D(o, "rate_limit_info");
            if (info == null) return;
            var row = new LimitRow { Agent = "Claude Code", Account = string.IsNullOrEmpty(Account) ? "main" : Account, Observed = DateTime.Now };
            var windows = D(info, "unifiedWindows");
            if (windows != null) { LimitWindow(D(windows, "five_hour"), out row.FiveHour, out row.FiveResets); LimitWindow(D(windows, "seven_day"), out row.Weekly, out row.WeekResets); }
            else
            {
                double? used; DateTime? at; LimitWindow(info, out used, out at);
                string kind = S(info, "rateLimitType") ?? "";
                if (kind == "five_hour") { row.FiveHour = used; row.FiveResets = at; }
                else if (kind.StartsWith("seven_day")) { row.Weekly = used; row.WeekResets = at; }
            }
            AgentLimits.Report(row);
        }
        static void LimitWindow(Dictionary<string, object> w, out double? used, out DateTime? resets)
        {
            used = null; resets = null;
            if (w == null) return;
            double u, at;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            if (double.TryParse(S(w, "utilization") ?? "", System.Globalization.NumberStyles.Float, inv, out u)) used = Math.Round(u <= 1.0001 ? u * 100 : u, 1);
            if (double.TryParse(S(w, "resetsAt") ?? "", System.Globalization.NumberStyles.Float, inv, out at) && at > 0)
                resets = DateTimeOffset.FromUnixTimeMilliseconds((long)(at > 1e11 ? at : at * 1000)).LocalDateTime;
            if (resets != null && resets <= DateTime.Now) used = 0;
        }
        public Action<string> PlainLine;
        Process proc;
        volatile bool stopped;
        readonly StringBuilder stderr = new StringBuilder();
        readonly StringBuilder plain = new StringBuilder();
        bool sawText, sawError;
        readonly Dictionary<string, StringBuilder> steps = new Dictionary<string, StringBuilder>();
        string sessionSeen;
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };

        // Finds the program behind a command name: .exe on PATH, or an npm shim (.cmd/.ps1) resolved to node + script.
        public static bool Resolve(string exe, out string file, out string prefix)
        {
            file = null; prefix = "";
            if (string.IsNullOrWhiteSpace(exe)) return false;
            exe = Environment.ExpandEnvironmentVariables(exe.Trim().Trim('"'));
            if (Path.IsPathRooted(exe) && File.Exists(exe)) { file = exe; return FixShim(ref file, ref prefix); }
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(d => d.Trim().Length > 0).ToList();
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            dirs.Add(Path.Combine(home, ".local\\bin")); dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm"));
            dirs.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), exe + "\\bin"));
            foreach (var ext in new[] { ".exe", ".cmd", ".bat", "" })
                foreach (var d in dirs)
                {
                    try { string p = Path.Combine(d.Trim().Trim('"'), exe + ext); if (File.Exists(p) && (ext.Length > 0 || Path.HasExtension(p))) { file = p; return FixShim(ref file, ref prefix); } }
                    catch { }
                }
            return false;
        }
        static bool FixShim(ref string file, ref string prefix)
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (ext == ".exe") return true;
            if (ext == ".cmd" || ext == ".bat")
            {
                try
                {
                    var m = Regex.Match(File.ReadAllText(file), "\"%dp0%\\\\([^\"]+)\"\\s+%\\*");
                    if (m.Success)
                    {
                        string script = Path.Combine(Path.GetDirectoryName(file), m.Groups[1].Value);
                        string node = Path.Combine(Path.GetDirectoryName(file), "node.exe");
                        string n2; string pre;
                        if (!File.Exists(node) && Resolve("node", out n2, out pre)) node = n2;
                        if (File.Exists(script) && File.Exists(node)) { prefix = Quote(script) + " "; file = node; return true; }
                    }
                }
                catch { }
                prefix = "/d /s /c \"\"" + file + "\" "; file = Path.Combine(Environment.SystemDirectory, "cmd.exe");   // fallback (closing quote added in Start)
                return true;
            }
            return true;
        }

        // Windows command-line quoting (backslashes before quotes doubled).
        public static string Quote(string s)
        {
            if (s == null) s = "";
            if (s.Length > 0 && s.IndexOfAny(new[] { ' ', '\t', '"', '\n', '\r' }) < 0) return s;
            var sb = new StringBuilder("\"");
            int bs = 0;
            foreach (char c in s)
            {
                if (c == '\\') { bs++; continue; }
                if (c == '"') { sb.Append('\\', bs * 2 + 1).Append('"'); bs = 0; continue; }
                sb.Append('\\', bs); bs = 0; sb.Append(c);
            }
            sb.Append('\\', bs * 2).Append('"');
            return sb.ToString();
        }

        public string ModelOverride, EffortOverride, SessionKey, AccountOverride;
        public string UsedLabel = "";
        public string ActiveSessionKey { get; private set; }
        public const string WebNote = "[Search the web for current information before you answer, and GitHub when code, libraries or repositories are involved. List the links you used at the end.]\n\n";
        public bool Start(AgentDef d, AgentChat chat, string prompt, out string error)
        {
            error = null;
            string file, prefix;
            if (!Resolve(d.Exe, out file, out prefix)) { error = d.Name + " is not installed (\"" + d.Exe + "\" was not found on PATH). Install it or fix agents.json."; return false; }
            string mode = chat.Mode == "ask" ? d.ModeAsk : chat.Mode == "auto" ? d.ModeAuto : d.ModeEdit;
            string account = AccountOverride ?? AgentAccounts.Selected(chat, d.Id);
            ActiveSessionKey = AgentAccounts.Session(SessionKey ?? d.Id, account);
            string session; chat.Sessions.TryGetValue(ActiveSessionKey, out session);
            string resume = string.IsNullOrEmpty(session) || string.IsNullOrEmpty(d.Resume) ? "" : d.Resume.Replace("{session}", Quote(session));
            // Many projects, never mixed: tell the agent which project it works on and which one the message names.
            prompt = Projects.ScopeBlock(chat, prompt, resume.Length == 0) + prompt;
            var namedProject = Projects.Target(chat.Messages.Where(m => m.Role == "user").Select(m => m.Text).LastOrDefault() ?? "");
            if (d.Id == "codex" && Store.Settings.CodexManaged)
            {
                // The company policy (enterprise requirements) allows only sandbox read-only / workspace-write and
                // approval on-request; asking for more only prints an error and falls back anyway.
                if ((mode ?? "").Contains("--dangerously-bypass-approvals-and-sandbox") || (mode ?? "").Contains("danger-full-access")) mode = "-s workspace-write";
                mode = (mode ?? "") + " -c approval_policy=on-request";
            }
            string args = d.Args.Replace("{mode}", mode ?? "").Replace("{resume}", resume).Replace("{folder}", Quote(chat.Folder));
            // Arguments that carry the prompt: cmd.exe would mangle & | % ^, so only real programs get it inline.
            if (!d.Stdin && prompt.Length > 6000)
            {
                try
                {
                    string dir = Path.Combine(Path.GetTempPath(), "AllInOne-agents"); Directory.CreateDirectory(dir);
                    string msgFile = Path.Combine(dir, "message-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + ".md");
                    File.WriteAllText(msgFile, prompt, new UTF8Encoding(false));
                    prompt = "My full message is long, so it is saved in this file: " + msgFile + "\nRead the whole file first, then answer it as my message.";
                }
                catch (Exception ex) { App.Log("Long message file: " + ex.Message); }
            }
            if (chat.Web && d.Id == "claude" && !args.Contains("--allowedTools")) args += " --allowedTools WebSearch WebFetch";   // headless Claude may search
            // The Assistant (collection "Assistant") works the app itself via AssistantHarness.
            if (AssistantHarness.IsAssistant(chat))
                args = AssistantHarness.ApplyMcpArgs(d, chat, args);
            string clineModel = null;
            if (d.Id == "cline")
            {
                string selected = ModelOverride ?? AgentModels.ChatModel(chat, d.Id);
                if (string.IsNullOrWhiteSpace(selected)) selected = AgentModels.DefaultModel(d);
                clineModel = AgentModels.CanonicalClineModel(selected);
                if (!string.IsNullOrWhiteSpace(selected) && clineModel == null)
                {
                    error = "Choose a Cline model in provider: model format.";
                    return false;
                }
            }
            args = AgentModels.Inject(args, ModelOverride != null ? AgentModels.ArgsFor(d, ModelOverride, EffortOverride) : AgentModels.Args(d, chat));   // chosen model and effort
            if (d.Id == "codex" && account.Length > 0) args = "-c cli_auth_credentials_store=file " + args;
            AgentId = d.Id; Account = account;
            // What actually answers: shown in the answer header ("claude-opus-5-5 · high · work").
            {
                string um = ModelOverride, ue = EffortOverride;
                if (um == null) { if (chat.Models != null) chat.Models.TryGetValue(d.Id, out um); if (chat.Efforts != null) chat.Efforts.TryGetValue(d.Id, out ue); }
                if (string.IsNullOrWhiteSpace(um)) um = AgentModels.DefaultModel(d);
                if (string.IsNullOrWhiteSpace(ue)) ue = AgentModels.DefaultEffort(d);
                var parts = new List<string>();
                parts.Add(string.IsNullOrWhiteSpace(um) ? "default model" : um.Trim());
                if (!string.IsNullOrWhiteSpace(ue) && AgentModels.HasEffort(d)) parts.Add(ue.Trim());
                if (!string.IsNullOrEmpty(account)) parts.Add(account);
                UsedLabel = string.Join(" · ", parts);
            }
            var files = (Attach ?? new List<string>()).Where(File.Exists).ToList();
            if (d.Format == "claude" && files.Count > 0)   // headless Claude may read the attachments (outside the project folder)
                foreach (var folder in files.Select(Path.GetDirectoryName).Distinct(StringComparer.OrdinalIgnoreCase)) args += " --add-dir " + Quote(folder);
            // The message names another project than the chat folder: headless Claude may work in that folder too.
            if (d.Format == "claude" && namedProject != null && !string.Equals(Projects.RootOf(chat.Folder), namedProject.Path, StringComparison.OrdinalIgnoreCase))
                args += " --add-dir " + Quote(namedProject.Path);
            var images = files.Where(IsImage).ToList();
            if (d.Format == "codex" && images.Count > 0)   // real image input; "=" keeps the list from swallowing the "-" (stdin) argument
                args = Regex.Replace(args, @"(^|\s)exec(\s|$)", m => m.Value.TrimEnd() + " " + Quote("--image=" + string.Join(",", images)) + " ", RegexOptions.None, TimeSpan.FromSeconds(1));
            streamInput = d.Stdin && d.Format == "claude" && args.Contains("--output-format stream-json") && !args.Contains("--input-format");
            if (streamInput) args += " --input-format stream-json";
            args = Regex.Replace(args, "\\s{2,}", " ").Trim();
            bool viaCmd = file.EndsWith("cmd.exe", StringComparison.OrdinalIgnoreCase) && prefix.StartsWith("/d");
            if (viaCmd && !d.Stdin) { error = "This CLI needs an executable or a Node entry point to receive a message."; return false; }
            args = args.Replace("{prompt}", d.Stdin ? "" : Quote(prompt));
            var psi = new ProcessStartInfo(file, prefix + args + (viaCmd ? "\"" : ""))
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
                WorkingDirectory = Directory.Exists(chat.Folder) ? chat.Folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            psi.EnvironmentVariables["NO_COLOR"] = "1";
            psi.EnvironmentVariables["FORCE_COLOR"] = "0";
            if (psi.EnvironmentVariables.ContainsKey("CLAUDECODE")) psi.EnvironmentVariables.Remove("CLAUDECODE");
            if (clineModel == null) return StartProcess(psi, d, account, prompt, out error);

            AgentModels.LoadClineModels(d, false).ContinueWith(task =>
            {
                string reason;
                if (stopped) Emit("info", "Stopped.");
                else if (task.Result.Length > 0 && !task.Result.Contains(clineModel, StringComparer.Ordinal))
                    Emit("error", "Cline model is unavailable in the configured provider catalog: " + clineModel + ". Choose a model from the Model menu.");
                else if (!StartProcess(psi, d, account, prompt, out reason)) Emit("error", reason);
                else
                {
                    if (stopped) Stop();
                    return;
                }
                var exited = Exited; if (exited != null) exited(-1);
            }, System.Threading.Tasks.TaskScheduler.Default);
            return true;
        }

        bool StartProcess(ProcessStartInfo psi, AgentDef d, string account, string prompt, out string error)
        {
            error = null;
            try
            {
                AgentAccounts.Apply(psi, d.Id, account);
                proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.Start();
                ConsoleGuard.Watch(proc);   // consoles its helpers open stay hidden
            }
            catch (Exception ex) { error = "Could not start " + d.Name + ": " + ex.Message; return false; }
            string format = d.Format ?? "text";
            var p = proc;
            if (streamInput)
            {
                var w = new System.Collections.Concurrent.BlockingCollection<string>();
                w.Add(UserLine(prompt));
                writer = w;
                new Thread(() =>
                {
                    try
                    {
                        var input = p.StandardInput.BaseStream; var utf8 = new UTF8Encoding(false);
                        foreach (var line in w.GetConsumingEnumerable()) { var bytes = utf8.GetBytes(line); input.Write(bytes, 0, bytes.Length); input.Flush(); }
                        input.Close();
                    }
                    catch { }
                }) { IsBackground = true, Name = "agent stdin" }.Start();
            }
            else ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    var input = p.StandardInput.BaseStream;
                    if (d.Stdin) { var bytes = new UTF8Encoding(false).GetBytes(prompt); input.Write(bytes, 0, bytes.Length); }
                    input.Close();
                }
                catch { }
            });
            var errThread = new Thread(() => { try { string l; while ((l = p.StandardError.ReadLine()) != null) lock (stderr) { if (stderr.Length < 20000) stderr.AppendLine(l); } } catch { } }) { IsBackground = true };
            errThread.Start();
            var outThread = new Thread(() =>
            {
                try { string l; while ((l = p.StandardOutput.ReadLine()) != null) { try { Parse(format, l); } catch (Exception ex) { App.Log("Agent parse: " + ex.Message); } } }
                catch { }
                try { p.WaitForExit(); } catch { }
                errThread.Join(2000);
                int code = -1; try { code = p.ExitCode; } catch { }
                if (format == "text" && plain.Length > 0) Emit("text", plain.ToString().TrimEnd());
                if (!sawText && !stopped)
                {
                    string err; lock (stderr) err = stderr.ToString().Trim();
                    if (err.Length > 0) Emit("error", err.Length > 1500 ? "..." + err.Substring(err.Length - 1500) : err);
                    else if (code != 0 && !sawError) Emit("error", d.Name + " exited with code " + code + " and no answer.");
                }
                if (stopped) Emit("info", "Stopped.");
                CloseInput();
                if (format == "codex" && !string.IsNullOrEmpty(sessionSeen))   // Codex writes context and limits to its session log
                    try { long used, window; if (AgentLimits.CodexContext(Account, sessionSeen, out used, out window)) ReportUsage(used, window); }
                    catch (Exception ex) { App.Log("Codex context: " + ex.Message); }
                var h = Exited; if (h != null) h(code);
            }) { IsBackground = true };
            outThread.Start();
            return true;
        }

        public bool Running { get { try { return proc != null && !proc.HasExited; } catch { return false; } } }

        // Ends the agent and every process it started (shells, node workers).
        public void Stop()
        {
            stopped = true;
            CloseInput();
            try
            {
                if (proc != null && !proc.HasExited)
                {
                    var k = new ProcessStartInfo("taskkill.exe", "/PID " + proc.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true };
                    using (var kp = Process.Start(k)) kp.WaitForExit(5000);
                }
            }
            catch { try { proc.Kill(); } catch { } }
        }

        bool policyNoted;
        void Emit(string kind, string text)
        {
            if (string.IsNullOrEmpty(text) && kind != "session") return;
            if (kind == "error" || kind == "info") text = Clean(text);
            // Codex under a company policy: say it once, plainly, and use the allowed settings from the next run on.
            if ((kind == "error" || kind == "info") && text.IndexOf("disallowed by requirements", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                bool first = !Store.Settings.CodexManaged;
                if (first) { Store.Settings.CodexManaged = true; Store.MarkSettings(); }
                if (policyNoted) return;
                policyNoted = true;
                kind = "info";
                text = "Your company limits Codex to working inside the project folder and asking before risky steps, so \"Full auto\" runs as \"Edit\" here." + (first ? " The app uses these settings from now on." : "");
            }
            if (kind == "text") sawText = true;
            if (kind == "error") sawError = true;
            if (kind == "session") { if (text == sessionSeen || string.IsNullOrEmpty(text)) return; sessionSeen = text; }
            var h = Event; if (h != null) h(kind, text);
        }

        // Error text with a whole web page in it (a company web gateway / proxy answering instead of the AI service):
        // keep one readable line - status, the page title and the address - instead of the HTML.
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text) || (text.IndexOf("<html", StringComparison.OrdinalIgnoreCase) < 0 && text.IndexOf("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) < 0)) return text;
            string head = text.Substring(0, Math.Max(0, Math.Min(text.Length, text.IndexOf('<') > 0 ? text.IndexOf('<') : 0))).Trim().TrimEnd(':');
            var title = Regex.Match(text, @"<title>\s*(.*?)\s*</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var url = Regex.Match(text, @"url:\s*(\S+)");
            var status = Regex.Match(text, @"status (\d{3})[^:<]*");
            string why = title.Success ? title.Groups[1].Value : "a web page";
            bool gateway = Regex.IsMatch(why, "gateway|proxy|blocked|notification|security", RegexOptions.IgnoreCase);
            return (head.Length > 0 ? head + " " : "") + "(" + (status.Success ? status.Value.Trim() : "error") + ": " + why +
                (url.Success ? ", " + url.Groups[1].Value.TrimEnd(',', '.') : "") + ")" +
                (gateway ? "\nYour company network gateway answered instead of the AI service (often a short block or a rate limit). The CLI retries by itself; if it keeps failing, try again later or ask IT to allow this address." : "");
        }

        // ---------- JSON helpers ----------
        static Dictionary<string, object> D(object o, string key) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null; }
        static string S(object o, string key) { var d = o as Dictionary<string, object>; object v; return d != null && d.TryGetValue(key, out v) && v != null && !(v is Dictionary<string, object>) && !(v is object[]) ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null; }
        static IEnumerable<object> A(object o, string key)
        {
            var d = o as Dictionary<string, object>; object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null || v is string) return Enumerable.Empty<object>();
            var e = v as System.Collections.IEnumerable; return e != null ? e.Cast<object>() : Enumerable.Empty<object>();
        }
        static string Short(string s, int max) { if (s == null) return ""; s = s.Replace("\r", "").Replace("\n", " "); return s.Length > max ? s.Substring(0, max) + "..." : s; }
        // One line that says what a tool call does: the file, command, pattern or query it got.
        static string Describe(string name, object input)
        {
            var d = input as Dictionary<string, object>;
            string detail = null;
            if (d != null)
                foreach (var k in new[] { "command", "file_path", "path", "notebook_path", "pattern", "query", "url", "description", "prompt", "skill" })
                { var v = S(d, k); if (!string.IsNullOrEmpty(v)) { detail = v; break; } }
            else if (input is string) detail = (string)input;
            return Short(name + (detail != null ? "  " + detail : ""), 220);
        }

        void Parse(string format, string line)
        {
            line = line.Trim();
            if (format == "text" || !line.StartsWith("{")) { if (format == "text") { plain.AppendLine(line); if (PlainLine != null) PlainLine(line); } return; }
            Dictionary<string, object> o;
            try { o = Js.DeserializeObject(line) as Dictionary<string, object>; } catch { return; }
            if (o == null) return;
            string type = S(o, "type") ?? "";
            switch (format)
            {
                case "claude":
                    {
                        var sid = S(o, "session_id"); if (sid != null) Emit("session", sid);
                        if (type == "rate_limit_event") { ClaudeLimits(o); break; }
                        if (type == "assistant" && S(o, "parent_tool_use_id") == null)
                        {   // context now = everything the model read for this call (subagent calls have their own context)
                            var use = D(D(o, "message"), "usage");
                            long total = 0, n;
                            foreach (var k in new[] { "input_tokens", "cache_creation_input_tokens", "cache_read_input_tokens", "output_tokens" })
                                if (long.TryParse(S(use, k) ?? "", out n)) total += n;
                            if (total > 0) ReportUsage(total, 0);
                        }
                        if (type == "result")
                        {
                            CloseInput();
                            long window = 0, w;
                            var models = o.ContainsKey("modelUsage") ? o["modelUsage"] as Dictionary<string, object> : null;
                            if (models != null) foreach (var mu in models.Values) if (long.TryParse(S(mu, "contextWindow") ?? "", out w)) window = Math.Max(window, w);
                            if (window > 0) ReportUsage(0, window);
                        }
                        if (type == "assistant")
                        {
                            foreach (var c in A(D(o, "message"), "content"))
                            {
                                string ct = S(c, "type");
                                if (ct == "text") Emit("text", S(c, "text"));
                                else if (ct == "tool_use") { var cd = c as Dictionary<string, object>; object inp = null; if (cd != null) cd.TryGetValue("input", out inp); Emit("tool", Describe(S(c, "name"), inp)); }
                            }
                        }
                        else if (type == "result")
                        {
                            bool err = S(o, "is_error") == "True" || (S(o, "subtype") ?? "success") != "success";
                            if (err) Emit("error", S(o, "result") ?? ("Turn ended: " + S(o, "subtype")));
                            else if (!sawText) Emit("text", S(o, "result"));
                        }
                        break;
                    }
                case "codex":
                    {
                        if (type == "thread.started") Emit("session", S(o, "thread_id"));
                        else if (type == "item.completed")
                        {
                            var it = D(o, "item"); string it_ = S(it, "type") ?? "";
                            if (it_ == "agent_message") Emit("text", S(it, "text"));
                            else if (it_ == "command_execution") { string ec = S(it, "exit_code"); Emit("tool", Short("$ " + S(it, "command"), 220) + (ec != null && ec != "0" ? "   (exit " + ec + ")" : "")); }
                            else if (it_ == "file_change") Emit("tool", "Changed  " + Short(string.Join(", ", A(it, "changes").Select(c => S(c, "path")).Where(x => x != null)), 200));
                            else if (it_ == "mcp_tool_call") Emit("tool", "MCP  " + S(it, "server") + "." + S(it, "tool"));
                            else if (it_ == "web_search") Emit("tool", "Search  " + S(it, "query"));
                            else if (it_ == "error") { string m = S(it, "message") ?? ""; if (m.IndexOf("deprecated", StringComparison.OrdinalIgnoreCase) < 0) Emit("error", m); }
                        }
                        else if (type == "turn.failed") Emit("error", S(D(o, "error"), "message") ?? "Turn failed.");
                        else if (type == "error") Emit("error", S(o, "message"));
                        break;
                    }
                case "agy":
                    {
                        string ev = S(o, "event") ?? "";
                        var sid = S(o, "conversation_id"); if (sid != null) Emit("session", sid);
                        if (ev == "step_update")
                        {
                            var su = D(o, "step_update"); string idx = S(su, "step_index") ?? "0", st = S(su, "state") ?? "", kind = S(su, "step_type") ?? "";
                            if (kind == "agent_response")
                            {
                                StringBuilder sb; if (!steps.TryGetValue(idx, out sb)) steps[idx] = sb = new StringBuilder();
                                sb.Append(S(su, "text_delta") ?? "");
                                if (st == "DONE") { Emit("text", sb.ToString().Trim()); steps.Remove(idx); }
                            }
                            else if (st == "DONE" && kind != "user_input")
                            {
                                string what = S(su, "tool_name") ?? S(su, "title") ?? S(su, "command") ?? S(su, "summary");
                                Emit("tool", Short(kind.Replace('_', ' ') + (what != null ? "  " + what : ""), 220));
                            }
                        }
                        else if (ev == "result")
                        {
                            var r = D(o, "result");
                            if ((S(r, "status") ?? "SUCCESS") != "SUCCESS") Emit("error", "Antigravity: " + S(r, "status") + " " + (S(r, "error") ?? ""));
                            else if (!sawText) Emit("text", (S(r, "response") ?? "").Trim());
                        }
                        else if (ev == "error") Emit("error", S(o, "message") ?? S(D(o, "error"), "message"));
                        break;
                    }
                case "cline":
                    {
                        var tid = S(o, "taskId"); if (tid != null) Emit("session", tid);
                        if (type == "agent_event")
                        {
                            var e = D(o, "event"); string et = S(e, "type") ?? "";
                            if (et == "content_end")
                            {
                                string ct = S(e, "contentType") ?? "";
                                if (ct == "text") Emit("text", S(e, "text"));
                                else if (ct != "reasoning" && ct != "thinking") { var ed = e as Dictionary<string, object>; object inp = null; if (ed != null && !ed.TryGetValue("input", out inp)) ed.TryGetValue("toolInput", out inp); Emit("tool", Describe(S(e, "toolName") ?? S(e, "name") ?? ct, inp)); }
                            }
                            else if (et == "done" && !sawText) Emit("text", S(e, "text"));
                            else if (et == "error") Emit("error", S(e, "message") ?? S(e, "error"));
                        }
                        else if (type == "error") Emit("error", S(o, "message"));
                        break;
                    }
                case "opencode":
                    {
                        var sid = S(o, "sessionID"); if (sid != null) Emit("session", sid);
                        var part = D(o, "part");
                        if (type == "text") Emit("text", S(part, "text"));
                        else if (type == "tool_use" || type == "tool") { var stt = D(part, "state"); object inp = stt != null && stt.ContainsKey("input") ? stt["input"] : null; Emit("tool", Describe(S(part, "tool") ?? "tool", inp)); }
                        else if (type == "error") Emit("error", S(D(D(o, "error"), "data"), "message") ?? S(D(o, "error"), "message") ?? "Error");
                        break;
                    }
                default:
                    {
                        string t = S(o, "text") ?? S(o, "result") ?? S(o, "content") ?? S(o, "message");
                        if (t != null) Emit("text", t);
                        break;
                    }
            }
        }
    }

    // Auto Account/Model Fallback selector when a run fails with rate-limit, quota, or transient provider errors.
    static class AgentFallback
    {
        public static bool IsRetryableError(string errorText)
        {
            if (string.IsNullOrWhiteSpace(errorText)) return false;
            string s = errorText.ToLowerInvariant();
            return s.Contains("rate limit") || s.Contains("rate_limit") || s.Contains("429")
                || s.Contains("too many requests") || s.Contains("quota") || s.Contains("usage limit")
                || s.Contains("overloaded") || s.Contains("capacity") || s.Contains("529")
                || s.Contains("502") || s.Contains("503") || s.Contains("temporarily unavailable")
                || s.Contains("routing discovery timed out") || s.Contains("account/read failed");
        }

        public static bool PickAlternate(AgentDef def, AgentChat chat, string failedAccount, string failedModel, out string nextAccount, out string nextModel)
        {
            nextAccount = null;
            nextModel = null;
            if (def == null) return false;
            string curAcc = failedAccount ?? "";
            string curModel = failedModel ?? "";

            // 1. Prefer another configured account for the same CLI (skipping accounts with >= 90% usage).
            if (AgentAccounts.Supported(def.Id))
            {
                var candidates = new List<string>();
                try
                {
                    foreach (var n in AgentAccounts.Names(def.Id))
                        if (!string.Equals(n, curAcc, StringComparison.OrdinalIgnoreCase)) candidates.Add(n);
                }
                catch (Exception) { }
                if (curAcc.Length > 0) candidates.Add(""); // CLI default as fallback when a named account fails

                for (int i = 0; i < candidates.Count; i++)
                {
                    string acc = candidates[i];
                    LimitRow lim = null;
                    try { lim = AgentLimits.Find(def.Id, acc); }
                    catch (Exception) { }
                    if (lim != null && lim.High) continue;
                    nextAccount = acc;
                    return true;
                }
            }

            // 2. Otherwise pick an alternate model from user favorites or built-in model list.
            if (AgentModels.HasModels(def))
            {
                string effectiveCur = curModel.Length > 0 ? curModel : AgentModels.DefaultModel(def);
                var models = new List<string>();
                try { models.AddRange(AgentModels.Mine(def)); }
                catch (Exception) { }
                if (def.Models != null) models.AddRange(def.Models);

                for (int i = 0; i < models.Count; i++)
                {
                    string m = (models[i] ?? "").Trim();
                    if (m.Length == 0) continue;
                    if (string.Equals(m, effectiveCur, StringComparison.OrdinalIgnoreCase)) continue;
                    if (AgentModels.IsDead(def, m)) continue;
                    nextModel = m;
                    return true;
                }
            }

            return false;
        }
    }
}
