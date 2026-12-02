using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace StickyPro
{
    // On-demand Assistant MCP helpers for Knox batch-save mail (.mysingle, bounded, never blocks UI)
    // and internal SEEG Mail API (GenericSend, sender SEEG.AX@samsung.com, dry-run by default).
    static class MailApi
    {
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 64 };
        const string DefaultSeegUrl = "http://106.139.80.8/seegapi/api/Mail/GenericSend";
        const string FixedFromAddress = "SEEG.AX@samsung.com";
        const string FixedDisplayName = "SEEG AX";

        static bool EnsureLoaded(bool forceReload)
        {
            if (!forceReload && MailBox.Root != null && MailBox.Folders != null && MailBox.Folders.Count > 0) return true;
            using (var done = new ManualResetEventSlim(false))
            {
                MailBox.Reload(delegate { done.Set(); });
                done.Wait(15000);
            }
            return MailBox.Root != null;
        }

        public static Dictionary<string, object> Folders(bool refresh = false)
        {
            bool ok = EnsureLoaded(refresh);
            var list = (MailBox.Folders ?? new List<MailFolder>()).Select(f => new Dictionary<string, object>
            {
                { "key", f.Key },
                { "name", f.Name },
                { "group", f.Group },
                { "count", f.Count }
            }).ToList();
            return new Dictionary<string, object>
            {
                { "ok", ok },
                { "root", MailBox.Root ?? "" },
                { "error", MailBox.Error ?? "" },
                { "total_messages", MailBox.All != null ? MailBox.All.Count : 0 },
                { "indexed_count", MailBox.IndexedCount },
                { "folders", list }
            };
        }

        // Bounded search over Knox mail: queries cached headers and optionally indexes up to 24 recent unindexed files.
        public static Dictionary<string, object> Search(string query, string folder, int limit, int indexRecent)
        {
            if (limit <= 0) limit = 20;
            if (limit > 100) limit = 100;
            indexRecent = Math.Max(0, Math.Min(24, indexRecent));
            string folderKey = string.IsNullOrWhiteSpace(folder) ? "inbox" : folder.Trim();
            bool ok = EnsureLoaded(false);
            if (!ok)
                return new Dictionary<string, object> { { "ok", false }, { "error", MailBox.Error ?? "Knox mailbox not found." }, { "hits", new List<object>() } };

            if (indexRecent > 0)
            {
                int beforeVer = MailBox.IndexVersion;
                MailBox.StartIndexing(folderKey, indexRecent);
                var sw = Stopwatch.StartNew();
                while (MailBox.Indexing && sw.ElapsedMilliseconds < 12000) Thread.Sleep(120);
                if (MailBox.Indexing) MailBox.StopIndexing();
                GC.KeepAlive(beforeVer);
            }

            string q = (query ?? "").Trim();
            string[] words = q.Length == 0 ? new string[0] : q.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var pool = (MailBox.All ?? new List<MailEntry>())
                .Where(e => folderKey == "*" || string.Equals(e.Folder, folderKey, StringComparison.OrdinalIgnoreCase));

            var hits = new List<Dictionary<string, object>>();
            foreach (var e in pool)
            {
                if (words.Length > 0)
                {
                    string hay = (e.Subject ?? "") + " " + (e.From ?? "") + " " + (e.FromAddr ?? "") + " " + (e.To ?? "") + " " + (e.Cc ?? "") + " " + Path.GetFileName(e.Path ?? "");
                    bool allMatch = true;
                    foreach (var w in words)
                        if (hay.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0) { allMatch = false; break; }
                    if (!allMatch) continue;
                }
                hits.Add(new Dictionary<string, object>
                {
                    { "path", e.Path },
                    { "folder", e.Folder },
                    { "subject", e.Subject },
                    { "from", e.From },
                    { "from_addr", e.FromAddr },
                    { "to", e.To },
                    { "date", e.Date.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) },
                    { "size", e.Size },
                    { "attach", e.Attach },
                    { "indexed", e.Indexed }
                });
                if (hits.Count >= limit) break;
            }

            return new Dictionary<string, object>
            {
                { "ok", true },
                { "folder", folderKey },
                { "query", q },
                { "indexed_count", MailBox.IndexedCount },
                { "total_messages", MailBox.All != null ? MailBox.All.Count : 0 },
                { "count", hits.Count },
                { "hits", hits }
            };
        }

        // Read a single .mysingle or .eml message on demand (plain MIME first, bounded Word COM fallback for NASCA DRM).
        public static Dictionary<string, object> Read(string path, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required.");
            path = path.Trim();
            if (!File.Exists(path)) throw new FileNotFoundException("Mail file not found: " + path);

            string header;
            byte[] bytes = MailBox.TryReadPlain(path, true, out header);
            if (bytes == null)
            {
                var entry = (MailBox.All ?? new List<MailEntry>()).FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase))
                    ?? new MailEntry { Path = path, Size = new FileInfo(path).Length };
                byte[] comBytes = null;
                string comErr = null;
                using (var done = new ManualResetEventSlim(false))
                {
                    MailBox.ReadFull(entry, (b, err) => { comBytes = b; comErr = err; done.Set(); });
                    if (!done.Wait(28000))
                    {
                        MailBox.CancelRead();
                        throw new TimeoutException("Timed out reading protected mail via Word COM (28 s).");
                    }
                }
                if (comBytes == null) throw new IOException(string.IsNullOrEmpty(comErr) ? "Could not read mail." : comErr);
                bytes = comBytes;
            }
            var parsed = Mail.ParseToDict(bytes, path, maxChars > 0 ? maxChars : 20000);
            parsed["ok"] = true;
            return parsed;
        }

        // Send or dry-run HTML e-mail via internal SEEG Mail API (GenericSend, SEEG.AX@samsung.com, proxy bypassed).
        public static Dictionary<string, object> SendSeeg(
            string to, string cc, string subject, string htmlBody,
            List<string> attachments, Dictionary<string, string> inlineImages,
            bool send, bool realRecipients, double maxMb, bool stripKnoxNotice, string endpointOverride)
        {
            to = NormalizeRecipients(to);
            cc = NormalizeRecipients(cc);
            subject = (subject ?? "").Trim();
            if (to.Length == 0) throw new ArgumentException("to recipient address is required.");
            if (subject.Length == 0) throw new ArgumentException("subject is required.");
            if (maxMb <= 0) maxMb = 3.5;

            var allRecipients = SplitRecipients(to).Concat(SplitRecipients(cc)).ToList();
            if (send && allRecipients.Count > 1 && !realRecipients)
                throw new InvalidOperationException("Safety rule: more than one recipient requires real_recipients=true (test to the owner alone first).");

            string body = htmlBody ?? "";
            if (inlineImages != null)
            {
                foreach (var kv in inlineImages)
                {
                    if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value) || !File.Exists(kv.Value)) continue;
                    string cid = kv.Key.StartsWith("cid:", StringComparison.OrdinalIgnoreCase) ? kv.Key.Substring(4) : kv.Key;
                    string mime = MimeForExt(Path.GetExtension(kv.Value));
                    string dataUri = "data:" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(kv.Value));
                    body = body.Replace("cid:" + cid, dataUri);
                }
            }
            if (stripKnoxNotice)
                body = Regex.Replace(body, @"(?is)<table[^>]*>[^<]*(?:confidential|restricted|knox\s+notice|unauthorized\s+disclosure).*?</table>", "");

            var attList = new List<Dictionary<string, object>>();
            var attSummary = new List<Dictionary<string, object>>();
            if (attachments != null)
            {
                foreach (var p in attachments)
                {
                    if (string.IsNullOrWhiteSpace(p)) continue;
                    if (!File.Exists(p)) throw new FileNotFoundException("Attachment not found: " + p);
                    var raw = File.ReadAllBytes(p);
                    string fn = Path.GetFileName(p);
                    string mt = MimeForExt(Path.GetExtension(p));
                    attList.Add(new Dictionary<string, object>
                    {
                        { "Data", Convert.ToBase64String(raw) },
                        { "FileName", fn },
                        { "MediaType", mt }
                    });
                    attSummary.Add(new Dictionary<string, object> { { "file_name", fn }, { "bytes", raw.Length }, { "media_type", mt } });
                }
            }

            var payload = new Dictionary<string, object>
            {
                { "FromAddress", FixedFromAddress },
                { "DisplayName", FixedDisplayName },
                { "Subject", subject },
                { "Body", body },
                { "ToRecipients", to },
                { "CCRecipients", cc },
                { "Attachments", attList }
            };
            string json = Js.Serialize(payload);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
            double sizeMb = Math.Round(jsonBytes.Length / (1024.0 * 1024.0), 3);
            string url = !string.IsNullOrWhiteSpace(endpointOverride) ? endpointOverride.Trim()
                : (Environment.GetEnvironmentVariable("SEEG_SENDMAIL_URL") ?? "").Trim();
            if (url.Length == 0) url = DefaultSeegUrl;

            bool tooBig = sizeMb > maxMb;
            if (!send)
            {
                return new Dictionary<string, object>
                {
                    { "ok", !tooBig },
                    { "dry_run", true },
                    { "sent", false },
                    { "endpoint", url },
                    { "from", FixedFromAddress },
                    { "to", to },
                    { "cc", cc },
                    { "recipient_count", allRecipients.Count },
                    { "subject", subject },
                    { "payload_bytes", jsonBytes.Length },
                    { "payload_mb", sizeMb },
                    { "max_mb", maxMb },
                    { "exceeds_limit", tooBig },
                    { "attachments", attSummary },
                    { "note", tooBig ? "Payload exceeds safe limit (~3.5 MB). Shrink attachments before sending." : "Dry run OK. Pass send=true to deliver (test to owner first)." }
                };
            }

            if (tooBig)
                throw new InvalidOperationException("Refused to send: payload is " + sizeMb.ToString("0.00", CultureInfo.InvariantCulture) + " MB (limit " + maxMb.ToString("0.00", CultureInfo.InvariantCulture) + " MB; requests above ~4 MB are silently dropped by SEEG API).");

            var sw = Stopwatch.StartNew();
            int statusCode = 0;
            string respText = "";
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Proxy = null; // mandatory: bypass corporate proxy for internal SEEG host
            req.Timeout = 45000;
            req.ReadWriteTimeout = 45000;
            req.ContentLength = jsonBytes.Length;
            using (var s = req.GetRequestStream()) s.Write(jsonBytes, 0, jsonBytes.Length);
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                {
                    statusCode = (int)resp.StatusCode;
                    using (var sr = new StreamReader(resp.GetResponseStream() ?? Stream.Null, Encoding.UTF8)) respText = sr.ReadToEnd();
                }
            }
            catch (WebException wex)
            {
                var errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    statusCode = (int)errResp.StatusCode;
                    try { using (var sr = new StreamReader(errResp.GetResponseStream() ?? Stream.Null, Encoding.UTF8)) respText = sr.ReadToEnd(); } catch { }
                    errResp.Dispose();
                }
                else throw;
            }
            sw.Stop();

            bool likelyDropped = statusCode == 204 && sw.ElapsedMilliseconds < 500;
            LogSeegSend(url, to, cc, subject, sizeMb, statusCode, sw.ElapsedMilliseconds, likelyDropped);

            return new Dictionary<string, object>
            {
                { "ok", statusCode >= 200 && statusCode < 300 && !likelyDropped },
                { "dry_run", false },
                { "sent", statusCode >= 200 && statusCode < 300 },
                { "status_code", statusCode },
                { "elapsed_ms", sw.ElapsedMilliseconds },
                { "likely_dropped", likelyDropped },
                { "payload_mb", sizeMb },
                { "from", FixedFromAddress },
                { "to", to },
                { "cc", cc },
                { "subject", subject },
                { "response", respText.Length > 400 ? respText.Substring(0, 400) : respText },
                { "warning", likelyDropped ? "HTTP 204 returned in <0.5 s — LIKELY DROPPED by server. Check size and verify arrival." : "" }
            };
        }

        static string NormalizeRecipients(string raw)
        {
            return string.Join(",", SplitRecipients(raw));
        }

        static List<string> SplitRecipients(string raw)
        {
            return (raw ?? "").Split(new[] { ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        static string MimeForExt(string ext)
        {
            switch ((ext ?? "").ToLowerInvariant())
            {
                case ".png": return "image/png";
                case ".jpg": case ".jpeg": return "image/jpeg";
                case ".gif": return "image/gif";
                case ".pdf": return "application/pdf";
                case ".xlsx": return "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                case ".xls": return "application/vnd.ms-excel";
                case ".docx": return "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
                case ".pptx": return "application/vnd.openxmlformats-officedocument.presentationml.presentation";
                case ".csv": return "text/csv";
                case ".txt": return "text/plain";
                case ".html": case ".htm": return "text/html";
                case ".zip": return "application/zip";
                default: return "application/octet-stream";
            }
        }

        static void LogSeegSend(string url, string to, string cc, string subject, double mb, int code, long ms, bool dropped)
        {
            try
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "seeg-mail");
                Directory.CreateDirectory(dir);
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                    + "\tstatus=" + code + "\tms=" + ms + "\tmb=" + mb.ToString("0.00", CultureInfo.InvariantCulture)
                    + (dropped ? "\tLIKELY_DROPPED" : "") + "\tto=" + to + "\tcc=" + cc + "\tsubject=" + subject.Replace('\t', ' ') + "\turl=" + url;
                File.AppendAllText(Path.Combine(dir, "sent.log"), line + Environment.NewLine, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
