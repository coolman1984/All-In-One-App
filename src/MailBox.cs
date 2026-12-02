using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;

namespace StickyPro
{
    // Knox Desktop mail, read from the files Knox Desktop "batch save" writes (one NASCA-wrapped MIME e-mail per .mysingle file).
    //  - Where: C:\mySingle\DesktopMessage\DesktopMessageEnv.xml <storage> -> <root>\<epID>_<user>\ (AUTO_INBOX, AUTO_OUTBOX, ML_T_USER\<box>, ...).
    //  - Knox's own database (mysingleV7) is encrypted and its MCP host needs an SSO token, so neither is used.
    //  - Plain MIME uses a bounded header probe. Word COM opens everything the probe cannot read.
    //  - A single worker handles selected messages and bounded batches of headers.
    class MailEntry
    {
        public string Path, Folder, Subject = "", From = "", FromAddr = "", To = "", Cc = "";
        public long Size, Mtime; public DateTime Date; public bool Read = true, Attach;
        public volatile bool Indexed, HeaderFailed;
    }

    class MailFolder { public string Key, Name, Dir, Group; public int Count; }

    static class MailBox
    {
        public static string Root;          // the user's Knox Desktop folder
        public static string Me = "";       // Recipient prefix from the folder name
        internal static string RootOverride = null;
        public static List<MailFolder> Folders = new List<MailFolder>();
        public static List<MailEntry> All = new List<MailEntry>();
        public static string Error;
        static int indexedCount, indexVersion;
        public static int IndexedCount { get { return Volatile.Read(ref indexedCount); } }
        public static int IndexVersion { get { return Volatile.Read(ref indexVersion); } }
        static string IndexFile { get { return System.IO.Path.Combine(Store.Dir, "mail", "index.tsv"); } }

        public static string FindRoot()
        {
            var roots = new List<string>();
            try
            {
                var x = new XmlDocument(); x.Load(@"C:\mySingle\DesktopMessage\DesktopMessageEnv.xml");
                foreach (XmlNode n in x.SelectNodes("//storage")) if (Directory.Exists(n.InnerText.Trim())) roots.Add(n.InnerText.Trim());
            }
            catch { }
            foreach (var r in roots)
                foreach (var d in Directory.GetDirectories(r).OrderByDescending(d => Directory.GetLastWriteTime(d)))
                    if (File.Exists(System.IO.Path.Combine(d, "UserSavedBoxInfo.xml"))) return d;
            return null;
        }

        // Scan folders and files (fast: names and sizes only), merge with the cached headers.
        static void Load()
        {
            Root = RootOverride ?? FindRoot();
            Error = Root == null ? "Knox Desktop saved mail was not found (no batch-save folder in DesktopMessageEnv.xml)." : null;
            var folders = new List<MailFolder>();
            if (Root == null)
            {
                Folders = folders;
                All = new List<MailEntry>();
                Volatile.Write(ref indexedCount, 0);
                Interlocked.Increment(ref indexVersion);
                return;
            }
            var m = Regex.Match(System.IO.Path.GetFileName(Root), @"_(.+)$"); Me = m.Success ? m.Groups[1].Value.ToLowerInvariant() + "@" : "";
            Action<string, string, string, string> add = (key, name, dir, group) => folders.Add(new MailFolder { Key = key, Name = name, Dir = dir, Group = group });
            add("inbox", "Inbox", "AUTO_INBOX", "Mail"); add("sent", "Sent", "AUTO_OUTBOX", "Mail");
            string user = System.IO.Path.Combine(Root, "ML_T_USER");
            if (Directory.Exists(user)) foreach (var d in Directory.GetDirectories(user).OrderBy(d => d)) add("box:" + System.IO.Path.GetFileName(d), System.IO.Path.GetFileName(d), "ML_T_USER\\" + System.IO.Path.GetFileName(d), "My mailboxes");
            add("archive", "Mail archive", "ML_T_ARCHIVE", "My mailboxes");
            add("notice", "Notice", "AUTO_NOTICE", "Approval"); add("processed", "Processed", "AUTO_PROCESSED", "Approval"); add("submitted", "Submitted", "AUTO_SUBMITTED", "Approval");
            add("trash", "Trash", "ML_T_TRASH", "Other");

            var cache = ReadCache();
            var list = new List<MailEntry>();
            foreach (var f in folders)
            {
                string dir = System.IO.Path.Combine(Root, f.Dir); if (!Directory.Exists(dir)) continue;
                foreach (var fi in new DirectoryInfo(dir).EnumerateFiles("*.mysingle"))
                {
                    MailEntry e;
                    long mt = fi.LastWriteTimeUtc.Ticks;
                    if (cache.TryGetValue(fi.FullName, out e) && e.Size == fi.Length && e.Mtime == mt) { e.Folder = f.Key; list.Add(e); }
                    else list.Add(new MailEntry { Path = fi.FullName, Folder = f.Key, Size = fi.Length, Mtime = mt, Date = fi.LastWriteTime, Subject = fi.Name });
                    f.Count++;
                }
            }
            folders.RemoveAll(f => f.Count == 0 && f.Group != "Mail");
            Folders = folders;
            All = list.OrderByDescending(e => e.Mtime).ToList();
            Volatile.Write(ref indexedCount, list.Count(e => e.Indexed));
            Interlocked.Increment(ref indexVersion);
        }

        static Dictionary<string, MailEntry> ReadCache()
        {
            var d = new Dictionary<string, MailEntry>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(IndexFile)) return d;
                foreach (var line in File.ReadLines(IndexFile, Encoding.UTF8))
                {
                    var c = line.Split('\t');
                    long size, mtime, date;
                    if (c.Length != 10 || c[0].Length == 0 || !long.TryParse(c[1], out size) ||
                        !long.TryParse(c[2], out mtime) || !long.TryParse(c[3], out date) ||
                        date < 0 || date > DateTime.MaxValue.Ticks || c[8].StartsWith("(could not read: ", StringComparison.Ordinal)) continue;
                    var e = new MailEntry
                    {
                        Path = c[0], Size = size, Mtime = mtime, Date = new DateTime(date),
                        From = c[4], FromAddr = c[5], To = c[6], Cc = c[7], Subject = c[8], Read = c[9].Contains("r"), Attach = c[9].Contains("a"), Indexed = true
                    };
                    d[e.Path] = e;
                }
            }
            catch (Exception ex) { App.Log("Mail index: " + ex.Message); }
            return d;
        }

        // Only the mailbox worker writes. Appending changed rows keeps small batches cheap even with a large old cache.
        static readonly List<MailEntry> dirtyHeaders = new List<MailEntry>();
        static void SaveCache()
        {
            if (dirtyHeaders.Count == 0) return;
            try
            {
                string path = IndexFile;
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                using (var writer = new StreamWriter(path, true, new UTF8Encoding(false)))
                {
                    writer.WriteLine(); // isolate a partial last record after an interrupted append
                    foreach (var e in dirtyHeaders)
                        writer.WriteLine(string.Join("\t", e.Path, e.Size.ToString(), e.Mtime.ToString(), e.Date.Ticks.ToString(),
                            C(e.From), C(e.FromAddr), C(e.To), C(e.Cc), C(e.Subject), (e.Read ? "r" : "") + (e.Attach ? "a" : "") + "-"));
                }
                dirtyHeaders.Clear();
            }
            catch (Exception ex) { App.Log("Mail index save: " + ex.Message); }
        }
        static string C(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' '); }

        // ---------- header -> entry ----------
        static void Fill(MailEntry e, string head)
        {
            var h = Mail.Headers(head);
            Func<string, string> g = k => { string v; return h.TryGetValue(k, out v) ? v : ""; };
            e.Subject = g("Subject").Trim(); if (e.Subject.Length == 0) e.Subject = "(no subject)";
            string from = g("From");
            var am = Regex.Match(from, "<([^>]+)>"); e.FromAddr = am.Success ? am.Groups[1].Value : from.Trim();
            string name = am.Success ? from.Substring(0, am.Index).Trim().Trim('"') : from;
            // Knox's own sender line: "Name\x1BTeam\x1BCompany\x1B" -> "Name/Team"
            var gs = g("X-Global-Sender").Split('\x1B').Where(s => s.Trim().Length > 0).ToList();
            if (gs.Count > 0) name = string.Join("/", gs.Take(2));
            e.From = name.Length > 0 ? name : e.FromAddr;
            e.To = g("To"); e.Cc = g("Cc");
            DateTime dt; if (TryDate(g("Date"), out dt)) e.Date = dt;
            string flags = g("X-MsgFlags").ToUpperInvariant();   // "0-READ" when read
            e.Read = flags.Length == 0 || (flags.Contains("READ") && !flags.Contains("UNREAD"));
            string ct = g("Content-Type").ToLowerInvariant();
            e.Attach = ct.StartsWith("multipart/mixed");
            e.HeaderFailed = false;
            e.Indexed = true;
            dirtyHeaders.Add(e);
            Interlocked.Increment(ref indexedCount);
            Interlocked.Increment(ref indexVersion);
        }

        static bool TryDate(string s, out DateTime d)
        {
            s = Regex.Replace(s ?? "", @"\s*\([^)]*\)\s*$", "").Trim();
            s = Regex.Replace(s, @"^[A-Za-z]{3},\s*", "");
            var m = Regex.Match(s, @"([+-])(\d\d)(\d\d)$");
            if (m.Success) s = s.Substring(0, m.Index) + m.Groups[1].Value + m.Groups[2].Value + ":" + m.Groups[3].Value;
            return DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out d);
        }

        public static string TypeFor(MailEntry e)
        {
            if (e.Folder == "sent") return "Sent";
            if (Me.Length == 0) return "";
            if (e.To.IndexOf(Me, StringComparison.OrdinalIgnoreCase) >= 0) return "To";
            if (e.Cc.IndexOf(Me, StringComparison.OrdinalIgnoreCase) >= 0) return "Cc";
            return "Bcc";
        }

        // The mailbox worker owns Office COM and the header cache. A preview goes ahead of pending headers.
        public const int RecentBatch = 24, MoreBatch = 64;
        const long BackgroundLimit = 1024 * 1024;
        const int HeaderLimit = 128 * 1024;
        static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        static Thread worker;
        static readonly object gate = new object();
        static Queue<MailEntry> headers = new Queue<MailEntry>();
        static bool indexingHeader;
        static bool previewWaiting;
        static Action reloaded;
        static Tuple<MailEntry, Action<byte[], string>> preview;

        public static bool Indexing { get { lock (gate) return indexingHeader || headers.Count != 0; } }

        public static void Reload(Action done)
        {
            lock (gate) { headers.Clear(); preview = null; previewWaiting = false; reloaded = done; Wake(); }
        }

        static bool CanIndex(MailEntry e, string folder)
        { return (folder == "*" || e.Folder == folder) && e.Size <= BackgroundLimit && !e.Indexed && !e.HeaderFailed; }

        public static bool HasHeaders(string folder) { return All.Any(e => CanIndex(e, folder)); }

        public static void StartIndexing(string folder, int count)
        {
            var batch = new Queue<MailEntry>(All.Where(e => CanIndex(e, folder)).Take(count));
            lock (gate)
            {
                if (reloaded != null) return;
                headers = batch;
                if (headers.Count != 0) Wake();
            }
        }

        public static void StopIndexing() { lock (gate) headers.Clear(); }
        public static void ReserveRead() { lock (gate) { preview = null; previewWaiting = true; } }
        public static void CancelRead() { lock (gate) { preview = null; previewWaiting = false; Monitor.PulseAll(gate); } }

        public static void ReadFull(MailEntry entry, Action<byte[], string> done)
        {
            lock (gate) { previewWaiting = false; preview = Tuple.Create(entry, done); Wake(); }
        }

        // Called with gate held.
        static void Wake()
        {
            if (worker != null) { Monitor.PulseAll(gate); return; }
            worker = new Thread(Work) { IsBackground = true, Name = "Mail worker", Priority = ThreadPriority.BelowNormal };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        static object word; static int uses;
        static string TmpDir { get { string d = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AllInOne-mail", "w"); Directory.CreateDirectory(d); return d; } }

        static void Work()
        {
            try
            {
                while (true)
                {
                    Action loaded;
                    Tuple<MailEntry, Action<byte[], string>> job = null;
                    MailEntry next = null;
                    lock (gate)
                    {
                        loaded = reloaded;
                        reloaded = null;
                        if (loaded == null && preview != null) { job = preview; preview = null; }
                        if (loaded == null && job == null && !previewWaiting && headers.Count != 0)
                        {
                            next = headers.Dequeue();
                            indexingHeader = true;
                        }
                    }
                    if (loaded != null)
                    {
                        SaveCache();
                        try { Load(); } catch (Exception ex) { Error = ex.Message; }
                        try { loaded(); } catch { }
                        continue;
                    }
                    if (job != null)
                    {
                        ReadSelected(job);
                        continue;
                    }
                    if (next != null)
                    {
                        try { if (!next.Indexed && !next.HeaderFailed) IndexHeader(next); }
                        finally { lock (gate) indexingHeader = false; }
                        if (dirtyHeaders.Count >= RecentBatch) SaveCache();
                        continue;
                    }
                    SaveCache();
                    lock (gate)
                        if (reloaded == null && preview == null && (headers.Count == 0 || previewWaiting) &&
                            !Monitor.Wait(gate, 15000) && headers.Count == 0) return;
                }
            }
            finally
            {
                QuitWord();
                lock (gate)
                {
                    worker = null;
                    if (reloaded != null || preview != null || headers.Count != 0) Wake();
                }
            }
        }

        static void IndexHeader(MailEntry entry)
        {
            try
            {
                string header;
                TryReadPlain(entry.Path, false, out header);
                if (header == null)
                {
                    var prefix = ReadText(entry.Path, HeaderLimit);
                    header = GetHeader(prefix, prefix.Length);
                }
                if (header == null) throw new InvalidDataException("The mail header could not be read.");
                Fill(entry, header);
            }
            catch
            {
                entry.HeaderFailed = true;
                Interlocked.Increment(ref indexVersion);
            }
        }

        static void ReadSelected(Tuple<MailEntry, Action<byte[], string>> job)
        {
            byte[] bytes = null;
            string error = null;
            try
            {
                string header;
                bytes = TryReadPlain(job.Item1.Path, true, out header);
                if (bytes == null)
                {
                    bytes = ReadText(job.Item1.Path, int.MaxValue);
                    header = GetHeader(bytes, bytes.Length);
                    if (header == null) throw new InvalidDataException("Word could not read the message as mail.");
                }
                if (!job.Item1.Indexed) Fill(job.Item1, header);
            }
            catch (Exception ex) { bytes = null; error = ex.Message; }
            try { job.Item2(bytes, error); } catch { }
        }

        // Require a recognizable MIME header block before treating a file as plaintext.
        // An unrecognized prefix, inaccessible file, or failed body read goes through Word.
        internal static byte[] TryReadPlain(string path, bool full, out string header)
        {
            header = null;
            try
            {
                using (var file = File.OpenRead(path))
                {
                    var prefix = new byte[(int)Math.Min(file.Length, HeaderLimit)];
                    int length = 0, read;
                    while (length < prefix.Length && (read = file.Read(prefix, length, prefix.Length - length)) != 0) length += read;
                    header = GetHeader(prefix, length);
                    if (header == null || !full) return null;
                    if (length == file.Length) return prefix;
                    if (file.Length > int.MaxValue) throw new IOException("The message is too large to load.");
                    var body = new byte[(int)file.Length];
                    Buffer.BlockCopy(prefix, 0, body, 0, length);
                    while (length < body.Length && (read = file.Read(body, length, body.Length - length)) != 0) length += read;
                    if (length != body.Length) throw new EndOfStreamException();
                    return body;
                }
            }
            catch (IOException) { header = null; return null; }
            catch (UnauthorizedAccessException) { header = null; return null; }
        }

        static readonly Regex mimeHeader = new Regex(@"(?im)^(From|Subject|Message-ID|MIME-Version|X-Global-Sender):");
        static string GetHeader(byte[] bytes, int count)
        {
            if (count == 0 || bytes[0] == '<') return null;
            for (int i = 0; i < count - 1; i++)
            {
                if (bytes[i] == 0) return null;
                bool blank = bytes[i] == 10 && bytes[i + 1] == 10 ||
                    i + 3 < count && bytes[i] == 13 && bytes[i + 1] == 10 && bytes[i + 2] == 13 && bytes[i + 3] == 10;
                if (!blank) continue;
                string header = Latin1.GetString(bytes, 0, i);
                return mimeHeader.IsMatch(header) ? header : null;
            }
            return null;
        }

        // The file through Word: a .txt copy opened as Latin-1 text gives the original bytes back.
        static byte[] ReadText(string path, int maxChars)
        {
            if (word == null || uses > 400) { QuitWord(); StartWord(); }
            uses++;
            string copy = System.IO.Path.Combine(TmpDir, Guid.NewGuid().ToString("N") + ".txt");
            object docs = null, doc = null, content = null, range = null;
            try
            {
                string target = copy;
                try { File.Copy(path, copy, true); }
                catch (IOException) { target = path; }
                catch (UnauthorizedAccessException) { target = path; }
                docs = Get(word, "Documents");
                object missing = Type.Missing;
                doc = docs.GetType().InvokeMember("Open", BindingFlags.InvokeMethod, null, docs,
                    new object[] { target, false, true, false, missing, missing, missing, missing, missing, 4, 28591 });
                content = Get(doc, "Content");
                string text;
                if (maxChars == int.MaxValue) text = Get(content, "Text") as string ?? "";
                else
                {
                    int end = Convert.ToInt32(Get(content, "End"));
                    range = doc.GetType().InvokeMember("Range", BindingFlags.InvokeMethod, null, doc, new object[] { 0, Math.Min(end, maxChars) });
                    text = Get(range, "Text") as string ?? "";
                }
                return Latin1.GetBytes(Mail.WordLines(text));
            }
            finally
            {
                ReleaseCom(range);
                ReleaseCom(content);
                try { if (doc != null) doc.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, doc, new object[] { 0 }); } catch { }
                ReleaseCom(doc);
                ReleaseCom(docs);
                try { File.Delete(copy); } catch { }
            }
        }

        static void ReleaseCom(object value)
        {
            if (value != null) try { System.Runtime.InteropServices.Marshal.ReleaseComObject(value); } catch { }
        }

        static void StartWord()
        {
            var t = Type.GetTypeFromProgID("Word.Application");
            if (t == null) throw new InvalidOperationException("Word is needed to read NASCA-protected mail.");
            var before = new HashSet<int>(System.Diagnostics.Process.GetProcessesByName("WINWORD").Select(p => p.Id));
            word = Activator.CreateInstance(t);   // its own hidden Word process, quit when idle
            uses = 0;
            // Remember which Word is ours: if the app ends while it works, only that process is closed.
            var mine = System.Diagnostics.Process.GetProcessesByName("WINWORD").Where(p => !before.Contains(p.Id)).ToList();
            wordPid = mine.Count == 1 ? mine[0].Id : 0;
            if (!exitHooked) { exitHooked = true; AppDomain.CurrentDomain.ProcessExit += delegate { KillOurWord(); }; }
            Set(word, "Visible", false); Set(word, "DisplayAlerts", 0);
            try { Set(word, "ScreenUpdating", false); } catch { }
        }
        static int wordPid; static bool exitHooked;
        static void QuitWord()
        {
            if (word == null) return;
            try { word.GetType().InvokeMember("Quit", BindingFlags.InvokeMethod, null, word, new object[] { 0 }); } catch { }
            try { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(word); } catch { }
            word = null; wordPid = 0;
        }
        static void KillOurWord()
        {
            int pid = wordPid; if (pid == 0) return;
            try { var p = System.Diagnostics.Process.GetProcessById(pid); if (p.ProcessName.Equals("WINWORD", StringComparison.OrdinalIgnoreCase)) p.Kill(); } catch { }
        }
        static object Get(object o, string n) { return o.GetType().InvokeMember(n, BindingFlags.GetProperty, null, o, null); }
        static void Set(object o, string n, object v) { o.GetType().InvokeMember(n, BindingFlags.SetProperty, null, o, new[] { v }); }
    }
}
