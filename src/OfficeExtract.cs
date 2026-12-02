using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace StickyPro
{
    static partial class OfficeCom
    {
        // =====================================================================
        // Background Read-Only Bulk COM Extractor + Live Editor Extractor
        // =====================================================================

        public static ExtractedDoc ExtractFromLiveEditor(OfficeEdit ed, int maxRowsPerSheet = 25000)
        {
            var doc = new ExtractedDoc();
            if (ed == null || ed.ComDoc == null)
            {
                doc.Error = "No active Office editor.";
                return doc;
            }
            if (maxRowsPerSheet <= 0) maxRowsPerSheet = 25000;
            doc.Path = ed.Path ?? "";
            doc.Kind = ed.Kind ?? "";
            FillFileMeta(doc, doc.Path);
            try
            {
                if (ed.Kind == "excel") ExtractExcelWorkbook(ed.ComDoc, doc, maxRowsPerSheet, false);
                else if (ed.Kind == "word") ExtractWordDocument(ed.ComDoc, doc, false);
                else if (ed.Kind == "powerpoint") ExtractPptPresentation(ed.ComDoc, doc);
                else doc.Error = "Unsupported live editor kind: " + ed.Kind;
            }
            catch (Exception ex)
            {
                doc.Error = UnwrapError(ex);
            }
            return doc;
        }

        public static ExtractedDoc ExtractFile(string path, int maxRowsPerSheet = 25000)
        {
            var doc = new ExtractedDoc { Path = path ?? "" };
            if (maxRowsPerSheet <= 0) maxRowsPerSheet = 25000;
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                doc.Error = "File not found: " + (path ?? "");
                return doc;
            }

            FillFileMeta(doc, path);
            string ext = Path.GetExtension(path).ToLowerInvariant();

            // Plain non-DRM CSV: fast direct RFC-4180 parser with zero COM overhead.
            if (ext == ".csv" && !doc.IsDrm)
            {
                doc.Kind = "csv";
                try { ExtractCsvDirect(path, doc, maxRowsPerSheet); }
                catch (Exception ex) { doc.Error = UnwrapError(ex); }
                return doc;
            }

            string mode = null;
            switch (ext)
            {
                case ".xlsx": case ".xlsm": case ".xlsb": case ".xls": case ".csv":
                    mode = "excel"; doc.Kind = "excel"; break;
                case ".docx": case ".docm": case ".doc": case ".rtf":
                    mode = "word"; doc.Kind = "word"; break;
                case ".pptx": case ".pptm": case ".ppt": case ".ppsx":
                    mode = "powerpoint"; doc.Kind = "powerpoint"; break;
                case ".pdf":
                    mode = "pdf"; doc.Kind = "pdf"; break;
                default:
                    doc.Kind = ext.TrimStart('.');
                    doc.Error = "Unsupported file type for Office extraction: " + ext;
                    return doc;
            }

            // Always run hidden COM work on a dedicated STA thread with en-US culture.
            int privatePid = 0;
            int timeoutMs = mode == "pdf" ? PdfExtractTimeoutMs : ExtractTimeoutMs;
            var thread = new Thread(delegate()
            {
                Thread.CurrentThread.CurrentCulture = EnUs;
                Thread.CurrentThread.CurrentUICulture = EnUs;
                try
                {
                    if (mode == "excel")
                    {
                        ExtractExcelHiddenCore(path, doc, maxRowsPerSheet, pid => Interlocked.Exchange(ref privatePid, pid));
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                    else if (mode == "word" || mode == "pdf")
                    {
                        ExtractWordOrPdfHiddenCore(path, doc, mode == "pdf", pid => Interlocked.Exchange(ref privatePid, pid));
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                    }
                    else if (mode == "powerpoint")
                    {
                        bool quitPpt = ExtractPptHiddenCore(path, doc);
                        if (quitPpt)
                        {
                            GC.Collect();
                            GC.WaitForPendingFinalizers();
                            GC.Collect();
                            GC.WaitForPendingFinalizers();
                        }
                    }
                }
                catch (Exception ex)
                {
                    doc.Error = UnwrapError(ex);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Name = "OfficeCom.Extract";
            thread.Start();

            if (!thread.Join(timeoutMs))
            {
                doc.Error = "Extraction timed out after " + (timeoutMs / 1000) + " s.";
                int pid = Interlocked.CompareExchange(ref privatePid, 0, 0);
                if (pid > 0)
                {
                    try { Process.GetProcessById(pid).Kill(); } catch (Exception) { }
                    // Give the worker thread a brief moment to run its finally block (e.g. registry restore).
                    thread.Join(2000);
                }
            }

            if (mode == "pdf" && !doc.IsDrm && string.IsNullOrWhiteSpace(doc.FullText) && doc.Tables.Count == 0)
            {
                TryExtractPdfTextFallback(path, doc);
            }

            return doc;
        }

        // ---------- Hidden Excel Extraction ----------
        static void ExtractExcelHiddenCore(string path, ExtractedDoc doc, int maxRowsPerSheet, Action<int> reportPid)
        {
            object app = null, workbooks = null, wb = null;
            try
            {
                app = Create("Excel.Application");
                try
                {
                    IntPtr hwnd = new IntPtr(Convert.ToInt64(Get(app, "Hwnd"), CultureInfo.InvariantCulture));
                    if (hwnd != IntPtr.Zero)
                    {
                        uint upid;
                        GetWindowThreadProcessId(hwnd, out upid);
                        if (upid != 0 && reportPid != null) reportPid((int)upid);
                    }
                }
                catch (Exception) { }

                Set(app, "Visible", false);
                Set(app, "DisplayAlerts", false);
                TrySet(app, "ScreenUpdating", false);
                TrySet(app, "AskToUpdateLinks", false);
                TrySet(app, "EnableEvents", false);
                TrySet(app, "AutomationSecurity", 3 /* msoAutomationSecurityForceDisable */);

                workbooks = Get(app, "Workbooks");
                object m = Type.Missing;
                // Open(Filename, UpdateLinks=0, ReadOnly=true, Format, Password, WriteResPassword, IgnoreReadOnlyRecommended=true, Origin, Delimiter, Editable, Notify=false, Converter, AddToMru=false)
                wb = Call(workbooks, "Open", path, 0, true, m, m, m, true, m, m, m, false, m, false);

                ExtractExcelWorkbook(wb, doc, maxRowsPerSheet, true);
            }
            finally
            {
                try { if (wb != null) Call(wb, "Close", false); } catch (Exception) { }
                FinalRelease(ref wb);
                FinalRelease(ref workbooks);
                try { if (app != null) Call(app, "Quit"); } catch (Exception) { }
                FinalRelease(ref app);
            }
        }

        static void ExtractExcelWorkbook(object wb, ExtractedDoc doc, int maxRowsPerSheet, bool releaseCom)
        {
            object sheets = null;
            var full = new StringBuilder();
            try
            {
                sheets = Get(wb, "Worksheets");
                int count = Convert.ToInt32(Get(sheets, "Count"), CultureInfo.InvariantCulture);
                for (int i = 1; i <= count; i++)
                {
                    object ws = null, used = null;
                    try
                    {
                        ws = Get(sheets, "Item", i);
                        string name = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? ("Sheet" + i);
                        used = Get(ws, "UsedRange");
                        object raw = Get(used, "Value2");

                        var rawRows = new List<List<string>>();
                        int totalRawRows = 0;

                        if (raw != null)
                        {
                            Array arr = raw as Array;
                            if (arr != null && arr.Rank == 2)
                            {
                                int r0 = arr.GetLowerBound(0), r1 = arr.GetUpperBound(0);
                                int c0 = arr.GetLowerBound(1), c1 = arr.GetUpperBound(1);
                                totalRawRows = r1 - r0 + 1;
                                int cols = c1 - c0 + 1;
                                // Read up to maxRowsPerSheet + 1 (header + data rows).
                                int take = Math.Min(totalRawRows, maxRowsPerSheet + 1);
                                for (int r = 0; r < take; r++)
                                {
                                    var row = new List<string>(cols);
                                    for (int c = 0; c < cols; c++)
                                        row.Add(FormatCellValue(arr.GetValue(r0 + r, c0 + c)));
                                    rawRows.Add(row);
                                }
                            }
                            else
                            {
                                totalRawRows = 1;
                                rawRows.Add(new List<string> { FormatCellValue(raw) });
                            }
                        }

                        var table = BuildExtractedTable(name, rawRows, totalRawRows, maxRowsPerSheet);
                        doc.Tables.Add(table);
                        AppendTableFullText(full, table);
                    }
                    finally
                    {
                        if (releaseCom)
                        {
                            FinalRelease(ref used);
                            FinalRelease(ref ws);
                        }
                    }
                }
            }
            finally
            {
                if (releaseCom) FinalRelease(ref sheets);
            }
            doc.FullText = TruncateText(full.ToString().Trim(), MaxFullTextChars);
        }

        // ---------- Hidden Word & PDF Extraction ----------
        static readonly object wordLaunchLock = new object();

        static void ExtractWordOrPdfHiddenCore(string path, ExtractedDoc doc, bool isPdf, Action<int> reportPid)
        {
            object app = null, docs = null, wdoc = null, opts = null;
            List<KeyValuePair<string, object>> savedPdfReg = isPdf ? SuppressWordPdfWarning() : null;
            try
            {
                // Snapshot WINWORD PIDs around private Word launch so timeout can kill ONLY our hidden instance.
                lock (wordLaunchLock)
                {
                    var before = GetProcessIdSet("WINWORD");
                    app = Create("Word.Application");
                    if (reportPid != null)
                    {
                        int spawned = FindNewProcessId("WINWORD", before);
                        if (spawned > 0) reportPid(spawned);
                    }
                }

                Set(app, "Visible", false);
                Set(app, "DisplayAlerts", 0 /* wdAlertsNone */);
                TrySet(app, "AutomationSecurity", 3 /* msoAutomationSecurityForceDisable */);
                try
                {
                    opts = Get(app, "Options");
                    TrySet(opts, "ConfirmConversions", false);
                }
                catch (Exception) { }

                docs = Get(app, "Documents");
                object m = Type.Missing;
                // Open(FileName, ConfirmConversions=false, ReadOnly=true, AddToRecentFiles=false, ..., Visible=false, OpenAndRepair=false, ..., NoEncodingDialog=true)
                wdoc = Call(docs, "Open", path, false, true, false, m, m, m, m, m, m, m, false, false, m, true);

                ExtractWordDocument(wdoc, doc, true);
                if (isPdf && string.IsNullOrWhiteSpace(doc.FullText) && doc.Tables.Count == 0 && string.IsNullOrEmpty(doc.Error))
                {
                    doc.Error = "PDF contains no extractable text (possibly image-only/scanned PDF).";
                }
            }
            finally
            {
                try { if (wdoc != null) Call(wdoc, "Close", 0 /* wdDoNotSaveChanges */); } catch (Exception) { }
                FinalRelease(ref wdoc);
                FinalRelease(ref docs);
                FinalRelease(ref opts);
                try { if (app != null) Call(app, "Quit", 0); } catch (Exception) { }
                FinalRelease(ref app);
                if (savedPdfReg != null) RestoreWordPdfWarning(savedPdfReg);
            }
        }

        static HashSet<int> GetProcessIdSet(string procName)
        {
            var set = new HashSet<int>();
            try
            {
                foreach (var p in Process.GetProcessesByName(procName))
                {
                    try { set.Add(p.Id); }
                    finally { p.Dispose(); }
                }
            }
            catch (Exception) { }
            return set;
        }

        static int FindNewProcessId(string procName, HashSet<int> before)
        {
            int found = 0;
            try
            {
                var procs = Process.GetProcessesByName(procName);
                DateTime newest = DateTime.MinValue;
                for (int i = 0; i < procs.Length; i++)
                {
                    var p = procs[i];
                    try
                    {
                        if (before.Contains(p.Id)) continue;
                        DateTime st = DateTime.MinValue;
                        try { st = p.StartTime; } catch (Exception) { }
                        if (found == 0 || st >= newest) { found = p.Id; newest = st; }
                    }
                    finally { p.Dispose(); }
                }
            }
            catch (Exception) { }
            return found;
        }

        // Suppresses Word's "Word will now convert your PDF to an editable Word document" modal prompt
        // (which DisplayAlerts=wdAlertsNone does not suppress in Office 15/16/365) and restores original state in finally.
        static List<KeyValuePair<string, object>> SuppressWordPdfWarning()
        {
            var saved = new List<KeyValuePair<string, object>>();
            string[] keys = { @"Software\Microsoft\Office\16.0\Word\Options", @"Software\Microsoft\Office\15.0\Word\Options" };
            for (int i = 0; i < keys.Length; i++)
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(keys[i], true))
                    {
                        if (k == null) continue;
                        object prev = k.GetValue("DisableConvertPdfWarning", null);
                        if (prev is int && (int)prev == 1) continue;
                        saved.Add(new KeyValuePair<string, object>(keys[i], prev));
                        k.SetValue("DisableConvertPdfWarning", 1, RegistryValueKind.DWord);
                    }
                }
                catch (Exception) { }
            }
            return saved;
        }

        static void RestoreWordPdfWarning(List<KeyValuePair<string, object>> saved)
        {
            for (int i = 0; i < saved.Count; i++)
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(saved[i].Key, true))
                    {
                        if (k == null) continue;
                        if (saved[i].Value == null) k.DeleteValue("DisableConvertPdfWarning", false);
                        else k.SetValue("DisableConvertPdfWarning", saved[i].Value, RegistryValueKind.DWord);
                    }
                }
                catch (Exception) { }
            }
        }

        // Pure managed fallback for plain (non-DRM) PDFs if Word PDF conversion is unavailable or stalled.
        // Supports FlateDecode/plain streams, /ToUnicode CMap (beginbfchar & beginbfrange), (literal) and <hex> strings.
        static void TryExtractPdfTextFallback(string path, ExtractedDoc doc)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                string latin = Encoding.GetEncoding(28591).GetString(bytes);
                var streams = new List<string>();
                int pos = 0;
                while (pos < latin.Length)
                {
                    int sIdx = latin.IndexOf("stream", pos, StringComparison.Ordinal);
                    if (sIdx < 0) break;
                    // Reject "endstream" or identifiers containing "stream".
                    if (sIdx > 0 && char.IsLetterOrDigit(latin[sIdx - 1])) { pos = sIdx + 6; continue; }
                    int dataStart = sIdx + 6;
                    if (dataStart < latin.Length && latin[dataStart] == '\r') dataStart++;
                    if (dataStart < latin.Length && latin[dataStart] == '\n') dataStart++;
                    else if (dataStart == sIdx + 6) { pos = sIdx + 6; continue; }

                    int eIdx = latin.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                    if (eIdx < 0) break;
                    pos = eIdx + 9;

                    int dictStart = Math.Max(0, sIdx - 512);
                    string header = latin.Substring(dictStart, sIdx - dictStart);
                    int dataLen = eIdx - dataStart;
                    if (dataLen <= 0 || dataLen > 16 * 1024 * 1024) continue;

                    string content = null;
                    if (header.IndexOf("/FlateDecode", StringComparison.Ordinal) >= 0)
                    {
                        byte[] inflated = InflateZlib(bytes, dataStart, dataLen);
                        if (inflated != null) content = Encoding.GetEncoding(28591).GetString(inflated);
                    }
                    else if (header.IndexOf("/DCTDecode", StringComparison.Ordinal) < 0 && header.IndexOf("/JPXDecode", StringComparison.Ordinal) < 0)
                    {
                        content = latin.Substring(dataStart, dataLen);
                    }

                    if (!string.IsNullOrEmpty(content)) streams.Add(content);
                }

                // Pass 1: collect /ToUnicode CMap tables (used by Word, Excel, Chrome, and TrueType CID fonts).
                var cmap = new Dictionary<int, string>();
                for (int s = 0; s < streams.Count; s++)
                {
                    if (streams[s].IndexOf("beginbfchar", StringComparison.Ordinal) >= 0
                        || streams[s].IndexOf("beginbfrange", StringComparison.Ordinal) >= 0)
                        ParsePdfCMap(streams[s], cmap);
                }

                // Pass 2: extract text from BT..ET content streams.
                var sb = new StringBuilder();
                for (int s = 0; s < streams.Count && sb.Length < MaxFullTextChars; s++)
                {
                    ExtractPdfStreamText(streams[s], cmap, sb);
                }

                string extracted = sb.ToString().Trim();
                if (extracted.Length > 0)
                {
                    doc.FullText = TruncateText(extracted, MaxFullTextChars);
                    doc.Sections.Clear();
                    doc.Sections.Add(new ExtractedSection { Index = 1, Title = Path.GetFileNameWithoutExtension(path), Text = doc.FullText });
                    doc.Error = "";
                }
            }
            catch (Exception) { }
        }

        static void ParsePdfCMap(string content, Dictionary<int, string> cmap)
        {
            int pos = 0;
            while (pos < content.Length)
            {
                int idx = content.IndexOf("beginbfchar", pos, StringComparison.Ordinal);
                if (idx < 0) break;
                int end = content.IndexOf("endbfchar", idx, StringComparison.Ordinal);
                if (end < 0) break;
                var hexes = ReadPdfHexTokens(content, idx + 11, end);
                for (int i = 0; i + 1 < hexes.Count; i += 2)
                {
                    int code;
                    if (int.TryParse(hexes[i], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                    {
                        string mapped = DecodePdfHexUnicode(hexes[i + 1]);
                        if (mapped.Length > 0 && !cmap.ContainsKey(code)) cmap[code] = mapped;
                    }
                }
                pos = end + 9;
            }

            pos = 0;
            while (pos < content.Length)
            {
                int idx = content.IndexOf("beginbfrange", pos, StringComparison.Ordinal);
                if (idx < 0) break;
                int end = content.IndexOf("endbfrange", idx, StringComparison.Ordinal);
                if (end < 0) break;
                int p = idx + 12;
                while (p < end)
                {
                    string h1 = NextPdfHex(content, ref p, end);
                    string h2 = NextPdfHex(content, ref p, end);
                    if (h1 == null || h2 == null) break;
                    int startCode, endCode;
                    if (!int.TryParse(h1, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out startCode)
                        || !int.TryParse(h2, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out endCode)) break;
                    while (p < end && char.IsWhiteSpace(content[p])) p++;
                    if (p < end && content[p] == '[')
                    {
                        int closeArr = content.IndexOf(']', p);
                        if (closeArr < 0 || closeArr > end) break;
                        var targets = ReadPdfHexTokens(content, p + 1, closeArr);
                        for (int k = 0; k < targets.Count && startCode + k <= endCode; k++)
                        {
                            string mapped = DecodePdfHexUnicode(targets[k]);
                            if (mapped.Length > 0 && !cmap.ContainsKey(startCode + k)) cmap[startCode + k] = mapped;
                        }
                        p = closeArr + 1;
                    }
                    else
                    {
                        string dst = NextPdfHex(content, ref p, end);
                        if (dst == null) break;
                        int baseVal;
                        if (int.TryParse(dst, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out baseVal))
                        {
                            int limit = Math.Min(endCode, startCode + 4096);
                            for (int code = startCode; code <= limit; code++)
                            {
                                int cp = baseVal + (code - startCode);
                                if (cp > 0 && cp <= 0xFFFF && !cmap.ContainsKey(code))
                                    cmap[code] = ((char)cp).ToString();
                            }
                        }
                    }
                }
                pos = end + 10;
            }
        }

        static List<string> ReadPdfHexTokens(string s, int start, int end)
        {
            var list = new List<string>();
            int p = start;
            while (p < end)
            {
                string tok = NextPdfHex(s, ref p, end);
                if (tok == null) break;
                list.Add(tok);
            }
            return list;
        }

        static string NextPdfHex(string s, ref int pos, int end)
        {
            int lt = s.IndexOf('<', pos);
            if (lt < 0 || lt >= end) { pos = end; return null; }
            int gt = s.IndexOf('>', lt + 1);
            if (gt < 0 || gt > end) { pos = end; return null; }
            pos = gt + 1;
            var sb = new StringBuilder(gt - lt);
            for (int i = lt + 1; i < gt; i++)
            {
                char c = s[i];
                if (!char.IsWhiteSpace(c)) sb.Append(c);
            }
            return sb.ToString();
        }

        static string DecodePdfHexUnicode(string hex)
        {
            if (string.IsNullOrEmpty(hex)) return "";
            if ((hex.Length % 2) != 0) hex += "0";
            if (hex.Length >= 4 && (hex.Length % 4) == 0)
            {
                var sb = new StringBuilder(hex.Length / 4);
                for (int i = 0; i + 3 < hex.Length; i += 4)
                {
                    int v;
                    if (int.TryParse(hex.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) && v > 0)
                        sb.Append((char)v);
                }
                return sb.ToString();
            }
            int b;
            if (hex.Length == 2 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b) && b > 0)
                return ((char)b).ToString();
            return "";
        }

        static string DecodePdfHexText(string hex, Dictionary<int, string> cmap)
        {
            if (string.IsNullOrEmpty(hex)) return "";
            if ((hex.Length % 2) != 0) hex += "0";
            var sb = new StringBuilder();
            if (cmap != null && cmap.Count > 0)
            {
                // Word/TrueType CID fonts use 4-hex-digit (2-byte) codes; fallback to 2-hex-digit (1-byte).
                int step = (hex.Length >= 4 && (hex.Length % 4) == 0) ? 4 : 2;
                int hits = 0, total = 0;
                for (int i = 0; i + step <= hex.Length; i += step)
                {
                    total++;
                    int code;
                    string mapped;
                    if (int.TryParse(hex.Substring(i, step), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)
                        && cmap.TryGetValue(code, out mapped))
                    {
                        sb.Append(mapped);
                        hits++;
                    }
                    else if (step == 4)
                    {
                        // Try two 1-byte codes if 2-byte wasn't mapped.
                        int b1, b2;
                        string m1, m2;
                        if (int.TryParse(hex.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b1) && cmap.TryGetValue(b1, out m1)) { sb.Append(m1); hits++; }
                        if (int.TryParse(hex.Substring(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b2) && cmap.TryGetValue(b2, out m2)) { sb.Append(m2); hits++; }
                    }
                }
                if (hits > 0 && total > 0) return sb.ToString();
                sb.Length = 0;
            }
            // Fallback without CMap: UTF-16BE BOM or plain 1-byte Latin-1.
            if (hex.StartsWith("FEFF", StringComparison.OrdinalIgnoreCase) && hex.Length >= 8)
                return DecodePdfHexUnicode(hex.Substring(4));
            for (int i = 0; i + 1 < hex.Length; i += 2)
            {
                int b;
                if (int.TryParse(hex.Substring(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b) && b >= 32 && b < 127)
                    sb.Append((char)b);
            }
            return sb.ToString();
        }

        static byte[] InflateZlib(byte[] data, int offset, int length)
        {
            if (length <= 2) return null;
            // Skip 2-byte zlib header (typically 0x78 0x9C / 0x78 0x01 / 0x78 0xDA).
            int skip = (data[offset] == 0x78) ? 2 : 0;
            try
            {
                using (var ms = new MemoryStream(data, offset + skip, length - skip))
                using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                using (var outMs = new MemoryStream())
                {
                    var buf = new byte[8192];
                    int read;
                    int total = 0;
                    while ((read = ds.Read(buf, 0, buf.Length)) > 0)
                    {
                        outMs.Write(buf, 0, read);
                        total += read;
                        if (total > 8 * 1024 * 1024) break;
                    }
                    return outMs.ToArray();
                }
            }
            catch (Exception) { return null; }
        }

        static void ExtractPdfStreamText(string content, Dictionary<int, string> cmap, StringBuilder sb)
        {
            if (content.IndexOf("BT", StringComparison.Ordinal) < 0) return;
            int i = 0, len = content.Length;
            bool inText = false;
            while (i < len && sb.Length < MaxFullTextChars)
            {
                if (!inText)
                {
                    int bt = content.IndexOf("BT", i, StringComparison.Ordinal);
                    if (bt < 0) break;
                    bool leftOk = (bt == 0 || char.IsWhiteSpace(content[bt - 1]));
                    bool rightOk = (bt + 2 >= len || char.IsWhiteSpace(content[bt + 2]));
                    if (leftOk && rightOk) { inText = true; i = bt + 2; }
                    else i = bt + 2;
                    continue;
                }

                char ch = content[i];
                if (ch == 'E' && i + 1 < len && content[i + 1] == 'T'
                    && (i == 0 || char.IsWhiteSpace(content[i - 1]))
                    && (i + 2 >= len || char.IsWhiteSpace(content[i + 2])))
                {
                    inText = false;
                    if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
                    i += 2;
                    continue;
                }

                if (ch == '(')
                {
                    var token = new StringBuilder();
                    int depth = 1;
                    i++;
                    while (i < len && depth > 0)
                    {
                        char c = content[i++];
                        if (c == '\\' && i < len)
                        {
                            char next = content[i++];
                            if (next == 'n') token.Append('\n');
                            else if (next == 'r') token.Append('\r');
                            else if (next == 't') token.Append('\t');
                            else if (next >= '0' && next <= '7')
                            {
                                int val = next - '0';
                                for (int k = 0; k < 2 && i < len && content[i] >= '0' && content[i] <= '7'; k++)
                                    val = val * 8 + (content[i++] - '0');
                                token.Append((char)val);
                            }
                            else token.Append(next);
                        }
                        else if (c == '(') { depth++; token.Append(c); }
                        else if (c == ')') { depth--; if (depth > 0) token.Append(c); }
                        else token.Append(c);
                    }
                    string s = token.ToString();
                    if (IsMostlyPrintable(s))
                    {
                        if (sb.Length > 0 && sb[sb.Length - 1] != '\n' && sb[sb.Length - 1] != ' ' && !s.StartsWith(" ")) sb.Append(' ');
                        sb.Append(s);
                    }
                }
                else if (ch == '<' && (i + 1 >= len || content[i + 1] != '<'))
                {
                    int gt = content.IndexOf('>', i + 1);
                    if (gt < 0) break;
                    var hexBuf = new StringBuilder(gt - i);
                    for (int k = i + 1; k < gt; k++)
                    {
                        char hc = content[k];
                        if (!char.IsWhiteSpace(hc)) hexBuf.Append(hc);
                    }
                    i = gt + 1;
                    string decoded = DecodePdfHexText(hexBuf.ToString(), cmap);
                    if (decoded.Length > 0)
                    {
                        if (string.IsNullOrWhiteSpace(decoded))
                        {
                            if (sb.Length > 0 && sb[sb.Length - 1] != ' ' && sb[sb.Length - 1] != '\n') sb.Append(' ');
                        }
                        else if (IsMostlyPrintable(decoded)) sb.Append(decoded);
                    }
                }
                else if (ch == '-' && i + 1 < len && char.IsDigit(content[i + 1]))
                {
                    // Negative kerning adjustment inside TJ array (e.g. -180) indicates a word space.
                    int startNum = i;
                    i++;
                    while (i < len && (char.IsDigit(content[i]) || content[i] == '.')) i++;
                    double kern;
                    if (double.TryParse(content.Substring(startNum, i - startNum), NumberStyles.Float, CultureInfo.InvariantCulture, out kern)
                        && kern <= -120.0 && sb.Length > 0 && sb[sb.Length - 1] != ' ' && sb[sb.Length - 1] != '\n')
                        sb.Append(' ');
                }
                else if (ch == 'T' && i + 1 < len && (content[i + 1] == 'd' || content[i + 1] == 'D' || content[i + 1] == '*')
                    && (i == 0 || char.IsWhiteSpace(content[i - 1]))
                    && (i + 2 >= len || char.IsWhiteSpace(content[i + 2])))
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ' && sb[sb.Length - 1] != '\n') sb.Append(' ');
                    i += 2;
                }
                else
                {
                    i++;
                }
            }
            if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.Append('\n');
        }

        static bool IsMostlyPrintable(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return false;
            int good = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c >= 32 && c < 127 || c == '\t' || c == '\n' || c == '\r' || c >= 0x0600) good++;
            }
            return good * 4 >= s.Length * 3;
        }

        static void ExtractWordDocument(object wdoc, ExtractedDoc doc, bool releaseCom)
        {
            object content = null;
            string rawText = "";
            try
            {
                content = Get(wdoc, "Content");
                rawText = Get(content, "Text") as string ?? "";
            }
            finally
            {
                if (releaseCom) FinalRelease(ref content);
            }

            string clean = CleanWordBodyText(rawText);
            doc.FullText = TruncateText(clean, MaxFullTextChars);

            // Split paragraphs into structured sections (~2000 char chunks or logical blocks).
            var lines = clean.Split('\n');
            var buf = new StringBuilder();
            string curTitle = "";
            int idx = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0) continue;
                if (buf.Length > 0 && buf.Length + line.Length > 2000)
                {
                    idx++;
                    doc.Sections.Add(new ExtractedSection
                    {
                        Index = idx,
                        Title = curTitle.Length > 0 ? curTitle : ("Section " + idx),
                        Text = buf.ToString().Trim()
                    });
                    buf.Clear();
                    curTitle = "";
                }
                if (curTitle.Length == 0) curTitle = line.Length > 80 ? line.Substring(0, 80) : line;
                if (buf.Length > 0) buf.Append('\n');
                buf.Append(line);
            }
            if (buf.Length > 0)
            {
                idx++;
                doc.Sections.Add(new ExtractedSection
                {
                    Index = idx,
                    Title = curTitle.Length > 0 ? curTitle : ("Section " + idx),
                    Text = buf.ToString().Trim()
                });
            }

            foreach (var tbl in ExtractWordTables(wdoc, releaseCom))
                doc.Tables.Add(tbl);
        }

        static List<ExtractedTable> ExtractWordTables(object wdoc, bool releaseCom)
        {
            var result = new List<ExtractedTable>();
            object tables = null;
            try
            {
                tables = Get(wdoc, "Tables");
                int count = Convert.ToInt32(Get(tables, "Count"), CultureInfo.InvariantCulture);
                for (int t = 1; t <= count; t++)
                {
                    object tbl = null;
                    try
                    {
                        tbl = Call(tables, "Item", t);
                        var rawRows = ReadSingleWordTable(tbl, releaseCom);
                        result.Add(BuildExtractedTable("Table " + t, rawRows, rawRows.Count, 25000));
                    }
                    catch (Exception) { }
                    finally { if (releaseCom) FinalRelease(ref tbl); }
                }
            }
            catch (Exception) { }
            finally { if (releaseCom) FinalRelease(ref tables); }
            return result;
        }

        static List<List<string>> ReadSingleWordTable(object tbl, bool releaseCom)
        {
            var rowsOut = new List<List<string>>();
            // Primary path: Table.Rows -> Row.Cells (fast and exact for unmerged tables).
            try
            {
                object rows = Get(tbl, "Rows");
                try
                {
                    int rCount = Convert.ToInt32(Get(rows, "Count"), CultureInfo.InvariantCulture);
                    for (int r = 1; r <= rCount; r++)
                    {
                        object rowObj = null, cells = null;
                        try
                        {
                            rowObj = Call(rows, "Item", r);
                            cells = Get(rowObj, "Cells");
                            int cCount = Convert.ToInt32(Get(cells, "Count"), CultureInfo.InvariantCulture);
                            var rowVals = new List<string>(cCount);
                            for (int c = 1; c <= cCount; c++)
                            {
                                object cell = null, cr = null;
                                try
                                {
                                    cell = Call(cells, "Item", c);
                                    cr = Get(cell, "Range");
                                    rowVals.Add(CleanWordCellText(Get(cr, "Text") as string ?? ""));
                                }
                                finally { if (releaseCom) { FinalRelease(ref cr); FinalRelease(ref cell); } }
                            }
                            rowsOut.Add(rowVals);
                        }
                        finally { if (releaseCom) { FinalRelease(ref cells); FinalRelease(ref rowObj); } }
                    }
                    return rowsOut;
                }
                finally { if (releaseCom) FinalRelease(ref rows); }
            }
            catch (Exception)
            {
                // Fallback for tables with vertically merged cells: iterate tbl.Range.Cells by RowIndex.
                rowsOut.Clear();
                object range = null, cells = null;
                try
                {
                    range = Get(tbl, "Range");
                    cells = Get(range, "Cells");
                    int total = Convert.ToInt32(Get(cells, "Count"), CultureInfo.InvariantCulture);
                    var byRow = new SortedDictionary<int, List<string>>();
                    for (int i = 1; i <= total; i++)
                    {
                        object cell = null, cr = null;
                        try
                        {
                            cell = Call(cells, "Item", i);
                            int rIdx = Convert.ToInt32(Get(cell, "RowIndex"), CultureInfo.InvariantCulture);
                            cr = Get(cell, "Range");
                            string txt = CleanWordCellText(Get(cr, "Text") as string ?? "");
                            List<string> rowList;
                            if (!byRow.TryGetValue(rIdx, out rowList)) { rowList = new List<string>(); byRow[rIdx] = rowList; }
                            rowList.Add(txt);
                        }
                        finally { if (releaseCom) { FinalRelease(ref cr); FinalRelease(ref cell); } }
                    }
                    foreach (var kv in byRow) rowsOut.Add(kv.Value);
                }
                finally { if (releaseCom) { FinalRelease(ref cells); FinalRelease(ref range); } }
            }
            return rowsOut;
        }

        // ---------- Hidden PowerPoint Extraction (Shared Process Safe) ----------
        // Returns true if PowerPoint was started by us and quit cleanly.
        static bool ExtractPptHiddenCore(string path, ExtractedDoc doc)
        {
            // CRITICAL: Check BEFORE Create("PowerPoint.Application") so we never quit a user's PowerPoint.
            bool startedByUs = Process.GetProcessesByName("POWERPNT").Length == 0;
            object app = null, presentations = null, pres = null;
            bool quitDone = false;
            try
            {
                app = Create("PowerPoint.Application");
                TrySet(app, "DisplayAlerts", 1 /* ppAlertsNone */);
                TrySet(app, "AutomationSecurity", 3 /* msoAutomationSecurityForceDisable */);

                presentations = Get(app, "Presentations");
                // Open(FileName, ReadOnly=-1 [msoTrue], Untitled=0 [msoFalse], WithWindow=0 [msoFalse])
                pres = Call(presentations, "Open", path, -1, 0, 0);

                ExtractPptPresentation(pres, doc);
            }
            finally
            {
                try
                {
                    if (pres != null)
                    {
                        TrySet(pres, "Saved", -1);
                        Call(pres, "Close");
                    }
                }
                catch (Exception) { }
                FinalRelease(ref pres);

                try
                {
                    if (app != null && startedByUs)
                    {
                        int remaining = 0;
                        try
                        {
                            if (presentations == null) presentations = Get(app, "Presentations");
                            remaining = Convert.ToInt32(Get(presentations, "Count"), CultureInfo.InvariantCulture);
                        }
                        catch (Exception) { }
                        if (remaining == 0)
                        {
                            Call(app, "Quit");
                            quitDone = true;
                        }
                    }
                }
                catch (Exception) { }

                // If PowerPoint was already running (e.g. user or OfficeEdit), NEVER FinalRelease the shared app RCW.
                if (quitDone)
                {
                    FinalRelease(ref presentations);
                    FinalRelease(ref app);
                }
                else
                {
                    SoftRelease(ref presentations);
                    SoftRelease(ref app);
                }
            }
            return quitDone;
        }

        static void ExtractPptPresentation(object pres, ExtractedDoc doc)
        {
            var slides = ReadPptSlides(pres);
            var full = new StringBuilder();
            for (int i = 0; i < slides.Count; i++)
            {
                var s = slides[i];
                int idx = Convert.ToInt32(s["index"], CultureInfo.InvariantCulture);
                string title = s["title"] as string ?? "";
                var texts = s["texts"] as List<string> ?? new List<string>();
                var tables = s["tables"] as List<List<List<string>>> ?? new List<List<List<string>>>();
                string notes = s["notes"] as string ?? "";

                var sb = new StringBuilder();
                if (title.Length > 0) sb.AppendLine(title);
                foreach (var t in texts)
                {
                    if (!string.IsNullOrWhiteSpace(t)) sb.AppendLine(t);
                }
                if (!string.IsNullOrWhiteSpace(notes))
                {
                    sb.AppendLine("[Notes] " + notes);
                }

                string secText = sb.ToString().Trim();
                doc.Sections.Add(new ExtractedSection
                {
                    Index = idx,
                    Title = title.Length > 0 ? title : ("Slide " + idx),
                    Text = secText
                });

                if (full.Length < MaxFullTextChars)
                {
                    if (full.Length > 0) full.Append("\n\n");
                    full.Append("--- Slide ").Append(idx);
                    if (title.Length > 0) full.Append(": ").Append(title);
                    full.Append(" ---\n").Append(secText);
                }

                for (int ti = 0; ti < tables.Count; ti++)
                {
                    var tbl = BuildExtractedTable("Slide " + idx + " Table " + (ti + 1), tables[ti], tables[ti].Count, 25000);
                    doc.Tables.Add(tbl);
                    AppendTableFullText(full, tbl);
                }
            }
            doc.FullText = TruncateText(full.ToString().Trim(), MaxFullTextChars);
        }

        static List<Dictionary<string, object>> ReadPptSlides(object pres)
        {
            var result = new List<Dictionary<string, object>>();
            object slides = Get(pres, "Slides");
            int count = Convert.ToInt32(Get(slides, "Count"), CultureInfo.InvariantCulture);

            for (int i = 1; i <= count; i++)
            {
                object slide = Call(slides, "Item", i);
                object shapes = Get(slide, "Shapes");
                int sc = Convert.ToInt32(Get(shapes, "Count"), CultureInfo.InvariantCulture);

                string title = "";
                try
                {
                    if (IsMsoTrue(Get(shapes, "HasTitle")))
                    {
                        title = CleanPptText(Get(Get(Get(Get(shapes, "Title"), "TextFrame"), "TextRange"), "Text") as string ?? "");
                    }
                }
                catch (Exception) { }

                var texts = new List<string>();
                var tables = new List<List<List<string>>>();

                for (int j = 1; j <= sc; j++)
                {
                    object sh = Call(shapes, "Item", j);
                    try
                    {
                        if (IsMsoTrue(Get(sh, "HasTextFrame")))
                        {
                            object tf = Get(sh, "TextFrame");
                            if (IsMsoTrue(Get(tf, "HasText")))
                            {
                                string txt = CleanPptText(Get(Get(tf, "TextRange"), "Text") as string ?? "");
                                if (txt.Length > 0)
                                {
                                    if (title.Length == 0 && IsPptTitlePlaceholder(sh))
                                        title = txt;
                                    else if (!string.Equals(txt, title, StringComparison.Ordinal))
                                        texts.Add(txt);
                                }
                            }
                        }
                    }
                    catch (Exception) { }

                    try
                    {
                        if (IsMsoTrue(Get(sh, "HasTable")))
                        {
                            object tbl = Get(sh, "Table");
                            int rc = Convert.ToInt32(Get(Get(tbl, "Rows"), "Count"), CultureInfo.InvariantCulture);
                            int cc = Convert.ToInt32(Get(Get(tbl, "Columns"), "Count"), CultureInfo.InvariantCulture);
                            var rows = new List<List<string>>(rc);
                            for (int r = 1; r <= rc; r++)
                            {
                                var row = new List<string>(cc);
                                for (int c = 1; c <= cc; c++)
                                {
                                    string cellText = "";
                                    try
                                    {
                                        object cell = Call(tbl, "Cell", r, c);
                                        cellText = CleanPptText(Get(Get(Get(Get(cell, "Shape"), "TextFrame"), "TextRange"), "Text") as string ?? "");
                                    }
                                    catch (Exception) { }
                                    row.Add(cellText);
                                }
                                rows.Add(row);
                            }
                            tables.Add(rows);
                        }
                    }
                    catch (Exception) { }
                }

                string notes = ReadPptSlideNotes(slide);
                result.Add(new Dictionary<string, object>
                {
                    { "index", i },
                    { "title", title },
                    { "texts", texts },
                    { "tables", tables },
                    { "notes", notes }
                });
            }
            return result;
        }

        static string ReadPptSlideNotes(object slide)
        {
            try
            {
                if (!IsMsoTrue(Get(slide, "HasNotesPage"))) return "";
                object notesPage = Get(slide, "NotesPage");
                object nShapes = Get(notesPage, "Shapes");
                int nCount = Convert.ToInt32(Get(nShapes, "Count"), CultureInfo.InvariantCulture);
                for (int k = 1; k <= nCount; k++)
                {
                    object sh = Call(nShapes, "Item", k);
                    try
                    {
                        if (Convert.ToInt32(Get(sh, "Type"), CultureInfo.InvariantCulture) == 14 /* msoPlaceholder */)
                        {
                            int pt = Convert.ToInt32(Get(Get(sh, "PlaceholderFormat"), "Type"), CultureInfo.InvariantCulture);
                            if (pt == 2 /* ppPlaceholderBody */ && IsMsoTrue(Get(sh, "HasTextFrame")))
                            {
                                object tf = Get(sh, "TextFrame");
                                if (IsMsoTrue(Get(tf, "HasText")))
                                    return CleanPptText(Get(Get(tf, "TextRange"), "Text") as string ?? "");
                            }
                        }
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
            return "";
        }

        static bool IsPptTitlePlaceholder(object shape)
        {
            try
            {
                if (Convert.ToInt32(Get(shape, "Type"), CultureInfo.InvariantCulture) != 14) return false;
                int pt = Convert.ToInt32(Get(Get(shape, "PlaceholderFormat"), "Type"), CultureInfo.InvariantCulture);
                return pt == 1 /* ppPlaceholderTitle */ || pt == 3 /* ppPlaceholderCenterTitle */;
            }
            catch (Exception) { return false; }
        }

        static object FindPptBodyShape(object shapes, object titleShape)
        {
            int sc = Convert.ToInt32(Get(shapes, "Count"), CultureInfo.InvariantCulture);
            object fallbackText = null;
            int titleId = -1;
            if (titleShape != null)
            {
                try { titleId = Convert.ToInt32(Get(titleShape, "Id"), CultureInfo.InvariantCulture); } catch (Exception) { }
            }
            for (int j = 1; j <= sc; j++)
            {
                object sh = Call(shapes, "Item", j);
                try
                {
                    int shId = Convert.ToInt32(Get(sh, "Id"), CultureInfo.InvariantCulture);
                    if (titleId >= 0 && shId == titleId) continue;
                    if (Convert.ToInt32(Get(sh, "Type"), CultureInfo.InvariantCulture) == 14)
                    {
                        int pt = Convert.ToInt32(Get(Get(sh, "PlaceholderFormat"), "Type"), CultureInfo.InvariantCulture);
                        if (pt == 2 /* ppPlaceholderBody */ || pt == 7 /* ppPlaceholderObject */ || pt == 4 /* ppPlaceholderSubtitle */)
                            return sh;
                    }
                    if (fallbackText == null && IsMsoTrue(Get(sh, "HasTextFrame"))) fallbackText = sh;
                }
                catch (Exception) { }
            }
            return fallbackText;
        }

        // ---------- Direct RFC-4180 CSV Extraction ----------
        static void ExtractCsvDirect(string path, ExtractedDoc doc, int maxRows)
        {
            var rawRows = new List<List<string>>();
            int totalRawRows = 0;

            using (var sr = new StreamReader(path, Encoding.UTF8, true))
            {
                var curRow = new List<string>();
                var field = new StringBuilder();
                bool inQuotes = false;
                bool fieldStarted = false;
                int ch;

                while ((ch = sr.Read()) != -1)
                {
                    char c = (char)ch;
                    if (inQuotes)
                    {
                        if (c == '"')
                        {
                            if (sr.Peek() == '"')
                            {
                                sr.Read();
                                field.Append('"');
                            }
                            else
                            {
                                inQuotes = false;
                            }
                        }
                        else
                        {
                            field.Append(c);
                        }
                    }
                    else
                    {
                        if (c == '"' && !fieldStarted && field.Length == 0)
                        {
                            inQuotes = true;
                            fieldStarted = true;
                        }
                        else if (c == ',')
                        {
                            curRow.Add(field.ToString());
                            field.Clear();
                            fieldStarted = false;
                        }
                        else if (c == '\r' || c == '\n')
                        {
                            if (c == '\r' && sr.Peek() == '\n') sr.Read();
                            curRow.Add(field.ToString());
                            field.Clear();
                            fieldStarted = false;
                            totalRawRows++;
                            if (rawRows.Count < maxRows + 1) rawRows.Add(curRow);
                            curRow = new List<string>();
                        }
                        else
                        {
                            field.Append(c);
                            fieldStarted = true;
                        }
                    }
                }

                // Flush last line if non-empty.
                if (field.Length > 0 || curRow.Count > 0 || fieldStarted)
                {
                    curRow.Add(field.ToString());
                    totalRawRows++;
                    if (rawRows.Count < maxRows + 1) rawRows.Add(curRow);
                }
            }

            string name = Path.GetFileNameWithoutExtension(path);
            var table = BuildExtractedTable(string.IsNullOrEmpty(name) ? "CSV" : name, rawRows, totalRawRows, maxRows);
            doc.Tables.Add(table);
            var full = new StringBuilder();
            AppendTableFullText(full, table);
            doc.FullText = TruncateText(full.ToString().Trim(), MaxFullTextChars);
        }

        // =====================================================================
        // Table Normalization & Formatting Helpers
        // =====================================================================

        static ExtractedTable BuildExtractedTable(string name, List<List<string>> rawRows, int totalRawRows, int maxDataRows)
        {
            var table = new ExtractedTable { Name = name ?? "" };
            if (rawRows == null || rawRows.Count == 0) return table;

            // Find first non-empty row as header.
            int hdrIdx = -1;
            for (int i = 0; i < rawRows.Count; i++)
            {
                if (HasAnyNonEmpty(rawRows[i])) { hdrIdx = i; break; }
            }
            if (hdrIdx < 0) return table;

            int maxCols = 0;
            for (int i = hdrIdx; i < rawRows.Count; i++)
                if (rawRows[i] != null && rawRows[i].Count > maxCols) maxCols = rawRows[i].Count;
            if (maxCols <= 0) return table;

            // Build unique, non-empty SQL-ready column names.
            var seenCols = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var hdrRow = rawRows[hdrIdx];
            for (int c = 0; c < maxCols; c++)
            {
                string rawName = (hdrRow != null && c < hdrRow.Count && hdrRow[c] != null) ? hdrRow[c].Trim() : "";
                string baseName = rawName.Length > 0 ? rawName : ("Col" + (c + 1));
                int dup;
                if (seenCols.TryGetValue(baseName, out dup))
                {
                    dup++;
                    seenCols[baseName] = dup;
                    string candidate = baseName + "_" + dup;
                    while (seenCols.ContainsKey(candidate)) { dup++; candidate = baseName + "_" + dup; }
                    seenCols[candidate] = 1;
                    table.Columns.Add(candidate);
                }
                else
                {
                    seenCols[baseName] = 1;
                    table.Columns.Add(baseName);
                }
            }

            // Populate data rows after header row, padded to maxCols.
            int keptDataRows = 0;
            for (int i = hdrIdx + 1; i < rawRows.Count; i++)
            {
                var r = rawRows[i];
                if (!HasAnyNonEmpty(r)) continue;
                keptDataRows++;
                if (table.Rows.Count >= maxDataRows) continue;
                var padded = new List<string>(maxCols);
                for (int c = 0; c < maxCols; c++)
                    padded.Add((r != null && c < r.Count && r[c] != null) ? r[c] : "");
                table.Rows.Add(padded);
            }

            int skippedByCap = Math.Max(0, totalRawRows - rawRows.Count);
            table.TotalRows = keptDataRows + skippedByCap;
            table.TotalCols = maxCols;
            return table;
        }

        static bool HasAnyNonEmpty(List<string> row)
        {
            if (row == null) return false;
            for (int i = 0; i < row.Count; i++)
                if (!string.IsNullOrWhiteSpace(row[i])) return true;
            return false;
        }

        static void AppendTableFullText(StringBuilder sb, ExtractedTable table)
        {
            if (table == null || (table.Columns.Count == 0 && table.Rows.Count == 0)) return;
            if (sb.Length >= MaxFullTextChars) return;
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("=== ").Append(table.Name).Append(" (").Append(table.TotalRows).Append(" rows x ").Append(table.TotalCols).Append(" cols) ===\n");
            if (table.Columns.Count > 0) sb.Append(string.Join("\t", table.Columns)).Append('\n');
            for (int i = 0; i < table.Rows.Count && sb.Length < MaxFullTextChars; i++)
            {
                sb.Append(string.Join("\t", table.Rows[i])).Append('\n');
            }
        }

        static string TruncateText(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Length > max ? s.Substring(0, max) : s;
        }

        static void FillFileMeta(ExtractedDoc doc, string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                var fi = new FileInfo(path);
                if (fi.Exists)
                {
                    doc.FileSize = fi.Length;
                    doc.ModifiedTicks = fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch (Exception) { }
            try { doc.IsDrm = Mail.IsDrm(path); } catch (Exception) { }
        }

        static string FormatCellValue(object v)
        {
            if (v == null || v == DBNull.Value) return "";
            string s = v as string;
            if (s != null) return s;
            if (v is bool) return ((bool)v) ? "TRUE" : "FALSE";
            if (v is DateTime)
            {
                DateTime dt = (DateTime)v;
                return dt.TimeOfDay == TimeSpan.Zero
                    ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            }
            if (v is int)
            {
                int iv = (int)v;
                switch (iv)
                {
                    case -2146826288: return "#NULL!";
                    case -2146826281: return "#DIV/0!";
                    case -2146826273: return "#VALUE!";
                    case -2146826265: return "#REF!";
                    case -2146826259: return "#NAME?";
                    case -2146826252: return "#NUM!";
                    case -2146826246: return "#N/A";
                    case -2146826245: return "#GETTING_DATA";
                }
                return iv.ToString(CultureInfo.InvariantCulture);
            }
            if (v is double)
            {
                double d = (double)v;
                if (double.IsNaN(d) || double.IsInfinity(d)) return d.ToString(CultureInfo.InvariantCulture);
                if (Math.Floor(d) == d && Math.Abs(d) < 1e15) return d.ToString("0", CultureInfo.InvariantCulture);
                return d.ToString("G15", CultureInfo.InvariantCulture);
            }
            if (v is decimal) return ((decimal)v).ToString(CultureInfo.InvariantCulture);
            if (v is float) return ((float)v).ToString("G7", CultureInfo.InvariantCulture);
            return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        }

        static object NormalizeExcelInput(object raw)
        {
            if (raw == null || raw == DBNull.Value) return null;
            if (raw is string || raw is bool || raw is int || raw is double) return raw;
            if (raw is decimal) return Convert.ToDouble((decimal)raw, CultureInfo.InvariantCulture);
            if (raw is float) return (double)(float)raw;
            if (raw is long)
            {
                long l = (long)raw;
                return (l >= int.MinValue && l <= int.MaxValue) ? (object)(int)l : (double)l;
            }
            if (raw is short || raw is byte || raw is sbyte || raw is ushort) return Convert.ToInt32(raw, CultureInfo.InvariantCulture);
            if (raw is DateTime) return ((DateTime)raw).ToOADate();
            return Convert.ToString(raw, CultureInfo.InvariantCulture);
        }

        static int ParseHexToOleColor(string hex)
        {
            string s = (hex ?? "").Trim();
            if (s.StartsWith("#")) s = s.Substring(1);
            if (s.Length == 3)
            {
                s = new string(new[] { s[0], s[0], s[1], s[1], s[2], s[2] });
            }
            if (s.Length == 6)
            {
                int r, g, b;
                if (int.TryParse(s.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r)
                    && int.TryParse(s.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g)
                    && int.TryParse(s.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b))
                {
                    return (b << 16) | (g << 8) | r;
                }
            }
            Color named = Color.FromName(hex.Trim());
            if (named.IsKnownColor) return (named.B << 16) | (named.G << 8) | named.R;
            throw new ArgumentException("Invalid color: \"" + hex + "\". Use #RRGGBB hex format.");
        }

        static string SanitizeSheetName(string name, HashSet<string> existing)
        {
            string s = (name ?? "").Trim();
            if (s.Length == 0) return "";
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\' || c == '/' || c == '?' || c == '*' || c == '[' || c == ']' || c == ':') sb.Append('_');
                else sb.Append(c);
            }
            s = sb.ToString().Trim('\'', ' ');
            if (s.Length == 0) s = "Sheet";
            if (s.Length > 31) s = s.Substring(0, 31).Trim();
            if (existing == null || !existing.Contains(s)) return s;

            for (int n = 2; n < 1000; n++)
            {
                string suffix = " " + n;
                string stem = s.Length + suffix.Length > 31 ? s.Substring(0, 31 - suffix.Length).Trim() : s;
                string candidate = stem + suffix;
                if (!existing.Contains(candidate)) return candidate;
            }
            return s;
        }

        static string CleanWordBodyText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            // Word tables delimit cell ends with "\r\a" and row ends with "\r\a\r\a".
            string t = s.Replace("\r\a\r\a", "\n").Replace("\r\a", "\t").Replace("\a", "").Replace("\f", "\n").Replace("\r\n", "\n").Replace("\r", "\n");
            return t.TrimEnd('\n');
        }

        static string CleanWordCellText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\a", "").Replace("\a", "").Replace("\r\n", "\n").Replace("\r", "\n").Trim();
        }

        static string CleanPptText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\v", "\n").Trim();
        }

        static string NormalizePptNewlines(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace("\r\n", "\r").Replace("\n", "\r");
        }

        // =====================================================================
        // Excel Navigation Helpers
        // =====================================================================

        static void RequireEditor(OfficeEdit ed, string expectedKind)
        {
            if (ed == null) throw new InvalidOperationException("No active " + expectedKind + " editor is open.");
            if (!string.Equals(ed.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Active editor is " + (ed.Kind ?? "unknown") + ", expected " + expectedKind + ".");
            if (ed.ComApp == null || ed.ComDoc == null)
                throw new InvalidOperationException("The " + expectedKind + " COM session is not connected.");
        }

        static object ResolveWorksheet(object wb, string sheet)
        {
            object sheets = Get(wb, "Worksheets");
            int count = Convert.ToInt32(Get(sheets, "Count"), CultureInfo.InvariantCulture);
            if (count <= 0) throw new InvalidOperationException("Workbook contains no worksheets.");

            if (string.IsNullOrWhiteSpace(sheet))
            {
                try
                {
                    object act = Get(wb, "ActiveSheet");
                    if (act != null)
                    {
                        // Verify ActiveSheet is a worksheet (has UsedRange), otherwise fall back to Worksheets[1].
                        Get(act, "UsedRange");
                        return act;
                    }
                }
                catch (Exception) { }
                return Get(sheets, "Item", 1);
            }

            string want = sheet.Trim();
            var names = new List<string>(count);
            for (int i = 1; i <= count; i++)
            {
                object ws = Get(sheets, "Item", i);
                string nm = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? "";
                names.Add(nm);
                if (string.Equals(nm, want, StringComparison.OrdinalIgnoreCase)) return ws;
            }
            throw new ArgumentException("Worksheet \"" + want + "\" not found. Available sheets: " + string.Join(", ", names));
        }

        static string GetActiveSheetName(object wb)
        {
            try
            {
                object act = Get(wb, "ActiveSheet");
                return act != null ? (Convert.ToString(Get(act, "Name"), CultureInfo.InvariantCulture) ?? "") : "";
            }
            catch (Exception) { return ""; }
        }

        static string GetSelectionAddress(object app)
        {
            try
            {
                object sel = Get(app, "Selection");
                return sel != null ? GetRangeAddress(sel) : "";
            }
            catch (Exception) { return ""; }
        }

        static string GetRangeAddress(object rng)
        {
            try
            {
                object a = Get(rng, "Address", false, false);
                if (a != null) return Convert.ToString(a, CultureInfo.InvariantCulture) ?? "";
            }
            catch (Exception) { }
            try
            {
                object a = Get(rng, "Address");
                return a != null ? (Convert.ToString(a, CultureInfo.InvariantCulture) ?? "").Replace("$", "") : "";
            }
            catch (Exception) { return ""; }
        }

        static string GetRangeAddressFast(object rng)
        {
            try
            {
                object a = GetOnce(rng, "Address", false, false);
                if (a != null) return Convert.ToString(a, CultureInfo.InvariantCulture) ?? "";
            }
            catch (Exception) { }
            try
            {
                object a = GetOnce(rng, "Address");
                return a != null ? (Convert.ToString(a, CultureInfo.InvariantCulture) ?? "").Replace("$", "") : "";
            }
            catch (Exception) { return ""; }
        }

        static bool IsMsoTrue(object v)
        {
            if (v == null) return false;
            if (v is bool) return (bool)v;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture) != 0; }
            catch (Exception) { return false; }
        }

        // =====================================================================
        // Late-Bound COM Primitives (C# 5, en-US Culture, Retry on Busy)
        // =====================================================================

        static object Create(string progId)
        {
            var t = Type.GetTypeFromProgID(progId);
            if (t == null) throw new InvalidOperationException(progId.Split('.')[0] + " is not installed.");
            return Activator.CreateInstance(t);
        }

        static object GetOnce(object o, string name, params object[] args)
        {
            object[] a = (args != null && args.Length > 0) ? args : null;
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, a, null, EnUs, null);
        }

        static object Get(object o, string name, params object[] args)
        {
            object[] a = (args != null && args.Length > 0) ? args : null;
            return InvokeCom(o, name, BindingFlags.GetProperty, a);
        }

        static void Set(object o, string name, object val)
        {
            InvokeCom(o, name, BindingFlags.SetProperty, new object[] { val });
        }

        static void TrySet(object o, string name, object val)
        {
            try { Set(o, name, val); } catch (Exception) { }
        }

        static object Call(object o, string name, params object[] args)
        {
            object[] a = (args != null && args.Length > 0) ? args : null;
            return InvokeCom(o, name, BindingFlags.InvokeMethod, a);
        }

        static object InvokeCom(object o, string name, BindingFlags flags, object[] args)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    return o.GetType().InvokeMember(name, flags, null, o, args, null, EnUs, null);
                }
                catch (TargetInvocationException ex)
                {
                    var comEx = ex.InnerException as COMException;
                    if (comEx != null && (comEx.ErrorCode == RpcCallRejected || comEx.ErrorCode == RpcRetryLater) && attempt < 4)
                    {
                        Thread.Sleep(150);
                        continue;
                    }
                    if (ex.InnerException != null) throw new InvalidOperationException(ex.InnerException.Message, ex.InnerException);
                    throw;
                }
                catch (COMException ex)
                {
                    if ((ex.ErrorCode == RpcCallRejected || ex.ErrorCode == RpcRetryLater) && attempt < 4)
                    {
                        Thread.Sleep(150);
                        continue;
                    }
                    throw;
                }
            }
            return null;
        }

        static void FinalRelease(ref object o)
        {
            if (o != null)
            {
                try { if (Marshal.IsComObject(o)) Marshal.FinalReleaseComObject(o); }
                catch (Exception) { }
                o = null;
            }
        }

        static void SoftRelease(ref object o)
        {
            if (o != null)
            {
                try { if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
                catch (Exception) { }
                o = null;
            }
        }

        static string UnwrapError(Exception ex)
        {
            if (ex == null) return "";
            Exception cur = ex;
            while (cur is TargetInvocationException && cur.InnerException != null) cur = cur.InnerException;
            return cur.Message;
        }
    }
}
