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
    // Serializable extraction DTOs shared by OfficeCom (Phase 2) and SQLite Vault (Phase 3).
    class ExtractedTable
    {
        public string Name = "";
        public List<string> Columns = new List<string>();
        public List<List<string>> Rows = new List<List<string>>();
        public int TotalRows, TotalCols;
    }

    class ExtractedSection
    {
        public string Title = "";
        public string Text = "";
        public int Index;
    }

    class ExtractedDoc
    {
        public string Path = "", Kind = "", Error = "";
        public bool IsDrm;
        public long FileSize, ModifiedTicks;
        public List<ExtractedTable> Tables = new List<ExtractedTable>();
        public List<ExtractedSection> Sections = new List<ExtractedSection>();
        public string FullText = "";
    }

    // Live Office COM automation (Excel / Word / PowerPoint tabs inside DocumentsPage)
    // and background read-only bulk COM extraction (Excel / CSV / Word / PowerPoint / PDF, NASCA DRM-safe).
    static partial class OfficeCom
    {
        static readonly CultureInfo EnUs = CultureInfo.GetCultureInfo("en-US");
        const int ExtractTimeoutMs = 90000;
        const int PdfExtractTimeoutMs = 25000;
        const int MaxFullTextChars = 250000;
        const int RpcCallRejected = unchecked((int)0x80010001);
        const int RpcRetryLater = unchecked((int)0x8001010A);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

        // =====================================================================
        // Excel Live COM
        // =====================================================================

        // Fast, non-blocking Excel snapshot for MainForm.PageContext(). Never sleeps or retries.
        public static Dictionary<string, object> ExcelQuickContext(OfficeEdit ed)
        {
            if (ed == null || ed.Kind != "excel" || ed.ComApp == null || ed.ComDoc == null) return null;
            try
            {
                object app = ed.ComApp;
                object wb = ed.ComDoc;
                string activeSheet = "";
                try
                {
                    object act = GetOnce(wb, "ActiveSheet");
                    if (act != null) activeSheet = Convert.ToString(GetOnce(act, "Name"), CultureInfo.InvariantCulture) ?? "";
                }
                catch (Exception) { }

                string selection = "";
                try
                {
                    object sel = GetOnce(app, "Selection");
                    if (sel != null) selection = GetRangeAddressFast(sel);
                }
                catch (Exception) { }

                var sheetNames = new List<string>();
                try
                {
                    object sheets = GetOnce(wb, "Worksheets");
                    int count = Convert.ToInt32(GetOnce(sheets, "Count"), CultureInfo.InvariantCulture);
                    for (int i = 1; i <= count; i++)
                    {
                        object ws = GetOnce(sheets, "Item", i);
                        string nm = Convert.ToString(GetOnce(ws, "Name"), CultureInfo.InvariantCulture) ?? "";
                        if (nm.Length > 0) sheetNames.Add(nm);
                    }
                }
                catch (Exception) { }

                return new Dictionary<string, object>
                {
                    { "excel_active_sheet", activeSheet },
                    { "excel_selection", selection },
                    { "excel_sheets", sheetNames }
                };
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static Dictionary<string, object> ExcelInfo(OfficeEdit ed)
        {
            RequireEditor(ed, "excel");
            object app = ed.ComApp;
            object wb = ed.ComDoc;

            string activeSheet = GetActiveSheetName(wb);
            string selection = GetSelectionAddress(app);
            var sheetsOut = new List<Dictionary<string, object>>();

            object sheets = Get(wb, "Worksheets");
            int count = Convert.ToInt32(Get(sheets, "Count"), CultureInfo.InvariantCulture);
            for (int i = 1; i <= count; i++)
            {
                object ws = Get(sheets, "Item", i);
                string name = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? "";
                int rows = 0, cols = 0;
                try
                {
                    object used = Get(ws, "UsedRange");
                    rows = Convert.ToInt32(Get(Get(used, "Rows"), "Count"), CultureInfo.InvariantCulture);
                    cols = Convert.ToInt32(Get(Get(used, "Columns"), "Count"), CultureInfo.InvariantCulture);
                    if (rows == 1 && cols == 1 && Get(used, "Value2") == null) { rows = 0; cols = 0; }
                }
                catch (Exception) { }
                sheetsOut.Add(new Dictionary<string, object>
                {
                    { "name", name },
                    { "rows", rows },
                    { "cols", cols }
                });
            }

            return new Dictionary<string, object>
            {
                { "path", ed.Path ?? "" },
                { "dirty", ed.Dirty },
                { "active_sheet", activeSheet },
                { "selection", selection },
                { "sheets", sheetsOut }
            };
        }

        public static Dictionary<string, object> ExcelRead(OfficeEdit ed, string sheet, string range, int maxRows, int maxCols)
        {
            RequireEditor(ed, "excel");
            if (maxRows <= 0) maxRows = 200;
            if (maxCols <= 0) maxCols = 40;

            object app = ed.ComApp;
            object wb = ed.ComDoc;
            object ws = ResolveWorksheet(wb, sheet);
            string sheetName = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? "";
            string activeSheet = GetActiveSheetName(wb);
            string selection = GetSelectionAddress(app);

            bool usedDefault = string.IsNullOrWhiteSpace(range);
            object rng = usedDefault ? Get(ws, "UsedRange") : Get(ws, "Range", range.Trim());
            string rangeAddr = GetRangeAddress(rng);

            // Single bulk COM read of the entire range.
            object raw = Get(rng, "Value2");
            int totalRows = 0, totalCols = 0;
            var rows = new List<List<string>>();
            var headers = new List<string>();

            if (raw != null)
            {
                Array arr = raw as Array;
                if (arr != null && arr.Rank == 2)
                {
                    int r0 = arr.GetLowerBound(0), r1 = arr.GetUpperBound(0);
                    int c0 = arr.GetLowerBound(1), c1 = arr.GetUpperBound(1);
                    totalRows = r1 - r0 + 1;
                    totalCols = c1 - c0 + 1;
                    int takeRows = Math.Min(totalRows, maxRows);
                    int takeCols = Math.Min(totalCols, maxCols);
                    for (int r = 0; r < takeRows; r++)
                    {
                        var row = new List<string>(takeCols);
                        for (int c = 0; c < takeCols; c++)
                            row.Add(FormatCellValue(arr.GetValue(r0 + r, c0 + c)));
                        rows.Add(row);
                    }
                    if (rows.Count > 0) headers = new List<string>(rows[0]);
                }
                else
                {
                    totalRows = 1;
                    totalCols = 1;
                    string s = FormatCellValue(raw);
                    headers.Add(s);
                    rows.Add(new List<string> { s });
                }
            }
            else if (!usedDefault)
            {
                // Explicit empty cell or empty range requested: report its dimensions with empty strings.
                try
                {
                    totalRows = Convert.ToInt32(Get(Get(rng, "Rows"), "Count"), CultureInfo.InvariantCulture);
                    totalCols = Convert.ToInt32(Get(Get(rng, "Columns"), "Count"), CultureInfo.InvariantCulture);
                    int takeRows = Math.Min(totalRows, maxRows);
                    int takeCols = Math.Min(totalCols, maxCols);
                    for (int r = 0; r < takeRows; r++)
                    {
                        var row = new List<string>(takeCols);
                        for (int c = 0; c < takeCols; c++) row.Add("");
                        rows.Add(row);
                    }
                    if (rows.Count > 0) headers = new List<string>(rows[0]);
                }
                catch (Exception) { }
            }

            return new Dictionary<string, object>
            {
                { "sheet", sheetName },
                { "range", rangeAddr },
                { "active_sheet", activeSheet },
                { "selection", selection },
                { "total_rows", totalRows },
                { "total_cols", totalCols },
                { "headers", headers },
                { "rows", rows }
            };
        }

        public static Dictionary<string, object> ExcelWrite(OfficeEdit ed, string sheet, string startCell, List<List<object>> values, bool save)
        {
            RequireEditor(ed, "excel");
            if (values == null || values.Count == 0) throw new ArgumentException("values must contain at least one row.");

            int numRows = values.Count;
            int numCols = 0;
            for (int r = 0; r < numRows; r++)
            {
                if (values[r] != null && values[r].Count > numCols) numCols = values[r].Count;
            }
            if (numCols <= 0) throw new ArgumentException("values must contain at least one cell.");

            object wb = ed.ComDoc;
            object ws = ResolveWorksheet(wb, sheet);
            string sheetName = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? "";

            string cellAddr = string.IsNullOrWhiteSpace(startCell) ? "A1" : startCell.Trim();
            object startRange = Get(ws, "Range", cellAddr);
            object origin = Get(Get(startRange, "Cells"), "Item", 1, 1);
            object target = (numRows == 1 && numCols == 1) ? origin : Get(origin, "Resize", numRows, numCols);

            bool hasFormula = false;
            object[,] grid = new object[numRows, numCols];
            for (int r = 0; r < numRows; r++)
            {
                var row = values[r];
                for (int c = 0; c < numCols; c++)
                {
                    object raw = (row != null && c < row.Count) ? row[c] : null;
                    object norm = NormalizeExcelInput(raw);
                    string strVal = norm as string;
                    if (strVal != null && strVal.Length > 1 && strVal[0] == '=') hasFormula = true;
                    grid[r, c] = norm;
                }
            }

            // One bulk assignment to Excel COM (Formula handles both values and "=..." formulas; Value2 is fastest for pure data).
            object payload = (numRows == 1 && numCols == 1) ? grid[0, 0] : (object)grid;
            if (hasFormula) Set(target, "Formula", payload);
            else Set(target, "Value2", payload);

            string writtenRange = GetRangeAddress(target);
            bool saved = false;
            if (save) saved = ed.Save();

            var res = new Dictionary<string, object>
            {
                { "sheet", sheetName },
                { "range", writtenRange },
                { "rows_written", numRows },
                { "cols_written", numCols },
                { "saved", saved }
            };
            if (save && !saved && !string.IsNullOrEmpty(ed.Error)) res["save_error"] = ed.Error;
            return res;
        }

        public static Dictionary<string, object> ExcelFormula(OfficeEdit ed, string sheet, string cell, string formula, bool save)
        {
            RequireEditor(ed, "excel");
            if (string.IsNullOrWhiteSpace(cell)) throw new ArgumentException("cell is required.");
            if (string.IsNullOrWhiteSpace(formula)) throw new ArgumentException("formula is required.");

            string f = formula.Trim();
            if (!f.StartsWith("=")) f = "=" + f;

            object wb = ed.ComDoc;
            object ws = ResolveWorksheet(wb, sheet);
            string sheetName = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? "";
            object rng = Get(ws, "Range", cell.Trim());

            Set(rng, "Formula", f);
            try { Call(rng, "Calculate"); } catch (Exception) { }

            object val = Get(rng, "Value2");
            string text = "";
            try { text = Convert.ToString(Get(rng, "Text"), CultureInfo.InvariantCulture) ?? ""; } catch (Exception) { }

            bool saved = false;
            if (save) saved = ed.Save();

            var res = new Dictionary<string, object>
            {
                { "sheet", sheetName },
                { "cell", GetRangeAddress(rng) },
                { "formula", f },
                { "value", FormatCellValue(val) },
                { "text", text },
                { "saved", saved }
            };
            if (save && !saved && !string.IsNullOrEmpty(ed.Error)) res["save_error"] = ed.Error;
            return res;
        }

        public static Dictionary<string, object> ExcelSheetAdd(OfficeEdit ed, string name, bool activate)
        {
            RequireEditor(ed, "excel");
            object wb = ed.ComDoc;
            object prevActive = null;
            if (!activate)
            {
                try { prevActive = Get(wb, "ActiveSheet"); } catch (Exception) { }
            }

            object sheets = Get(wb, "Worksheets");
            int count = Convert.ToInt32(Get(sheets, "Count"), CultureInfo.InvariantCulture);
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i <= count; i++)
            {
                object s = Get(sheets, "Item", i);
                string nm = Convert.ToString(Get(s, "Name"), CultureInfo.InvariantCulture) ?? "";
                if (nm.Length > 0) existing.Add(nm);
            }

            object lastSheet = Get(sheets, "Item", count);
            object newSheet = Call(sheets, "Add", Type.Missing, lastSheet);

            string safeName = SanitizeSheetName(name, existing);
            if (!string.IsNullOrEmpty(safeName))
            {
                Set(newSheet, "Name", safeName);
            }
            string finalName = Convert.ToString(Get(newSheet, "Name"), CultureInfo.InvariantCulture) ?? "";

            if (activate)
            {
                try { Call(newSheet, "Activate"); } catch (Exception) { }
            }
            else if (prevActive != null)
            {
                try { Call(prevActive, "Activate"); } catch (Exception) { }
            }

            var allNames = new List<string>();
            int newCount = Convert.ToInt32(Get(sheets, "Count"), CultureInfo.InvariantCulture);
            for (int i = 1; i <= newCount; i++)
            {
                object s = Get(sheets, "Item", i);
                allNames.Add(Convert.ToString(Get(s, "Name"), CultureInfo.InvariantCulture) ?? "");
            }

            return new Dictionary<string, object>
            {
                { "sheet", finalName },
                { "sheets", allNames }
            };
        }

        public static Dictionary<string, object> ExcelFormat(OfficeEdit ed, string sheet, string range, bool? bold, string bgHex, string fontHex, string numberFormat, bool autoFit)
        {
            RequireEditor(ed, "excel");
            object wb = ed.ComDoc;
            object ws = ResolveWorksheet(wb, sheet);
            string sheetName = Convert.ToString(Get(ws, "Name"), CultureInfo.InvariantCulture) ?? "";
            object rng = string.IsNullOrWhiteSpace(range) ? Get(ws, "UsedRange") : Get(ws, "Range", range.Trim());

            if (bold.HasValue)
            {
                Set(Get(rng, "Font"), "Bold", bold.Value);
            }
            if (!string.IsNullOrWhiteSpace(bgHex))
            {
                string trimmed = bgHex.Trim().ToLowerInvariant();
                if (trimmed == "none" || trimmed == "clear")
                {
                    Set(Get(rng, "Interior"), "ColorIndex", -4142 /* xlColorIndexNone */);
                }
                else
                {
                    Set(Get(rng, "Interior"), "Color", ParseHexToOleColor(bgHex));
                }
            }
            if (!string.IsNullOrWhiteSpace(fontHex))
            {
                Set(Get(rng, "Font"), "Color", ParseHexToOleColor(fontHex));
            }
            if (!string.IsNullOrWhiteSpace(numberFormat))
            {
                Set(rng, "NumberFormat", numberFormat);
            }
            if (autoFit)
            {
                Call(Get(rng, "Columns"), "AutoFit");
            }

            return new Dictionary<string, object>
            {
                { "sheet", sheetName },
                { "range", GetRangeAddress(rng) },
                { "formatted", true }
            };
        }

        // =====================================================================
        // Word Live COM
        // =====================================================================

        public static Dictionary<string, object> WordRead(OfficeEdit ed, int maxChars)
        {
            RequireEditor(ed, "word");
            if (maxChars <= 0) maxChars = 30000;
            object wdoc = ed.ComDoc;

            string raw = Get(Get(wdoc, "Content"), "Text") as string ?? "";
            string clean = CleanWordBodyText(raw);
            int totalChars = clean.Length;
            bool truncated = totalChars > maxChars;
            string shown = truncated ? clean.Substring(0, maxChars) : clean;

            var tables = ExtractWordTables(wdoc, false);
            var tablesOut = new List<Dictionary<string, object>>();
            foreach (var t in tables)
            {
                var allRows = new List<List<string>>();
                if (t.Columns.Count > 0) allRows.Add(t.Columns);
                allRows.AddRange(t.Rows);
                tablesOut.Add(new Dictionary<string, object>
                {
                    { "name", t.Name },
                    { "rows", allRows }
                });
            }

            return new Dictionary<string, object>
            {
                { "path", ed.Path ?? "" },
                { "dirty", ed.Dirty },
                { "total_chars", totalChars },
                { "truncated", truncated },
                { "text", shown },
                { "table_count", tablesOut.Count },
                { "tables", tablesOut }
            };
        }

        public static Dictionary<string, object> WordWrite(OfficeEdit ed, string mode, string text, string findText, List<List<string>> tableRows, bool save)
        {
            RequireEditor(ed, "word");
            string m = string.IsNullOrWhiteSpace(mode) ? "append" : mode.Trim().ToLowerInvariant();
            object wdoc = ed.ComDoc;
            bool replacedAny = false;
            int rowsInserted = 0, colsInserted = 0;

            if (m == "append")
            {
                if (text == null) throw new ArgumentException("text is required for mode=append.");
                object content = Get(wdoc, "Content");
                string existing = (Get(content, "Text") as string ?? "").Trim('\r', '\n', '\a');
                string norm = text.Replace("\r\n", "\r").Replace("\n", "\r");
                if (existing.Length > 0 && !norm.StartsWith("\r")) norm = "\r" + norm;
                Call(content, "InsertAfter", norm);
            }
            else if (m == "replace")
            {
                if (string.IsNullOrEmpty(findText)) throw new ArgumentException("find is required for mode=replace.");
                string rep = text ?? "";
                if (findText.Length > 255 || rep.Length > 255)
                    throw new ArgumentException("Word Find/Replace text cannot exceed 255 characters.");
                object content = Get(wdoc, "Content");
                object find = Get(content, "Find");
                Call(find, "ClearFormatting");
                Call(Get(find, "Replacement"), "ClearFormatting");
                // Execute(FindText, MatchCase, MatchWholeWord, MatchWildcards, MatchSoundsLike, MatchAllWordForms, Forward, Wrap, Format, ReplaceWith, Replace)
                object ok = Call(find, "Execute",
                    findText, false, false, false, false, false, true, 1 /* wdFindContinue */, false, rep, 2 /* wdReplaceAll */);
                replacedAny = ok is bool && (bool)ok;
            }
            else if (m == "insert_table")
            {
                if (tableRows == null || tableRows.Count == 0) throw new ArgumentException("rows is required for mode=insert_table.");
                rowsInserted = tableRows.Count;
                for (int r = 0; r < rowsInserted; r++)
                    if (tableRows[r] != null && tableRows[r].Count > colsInserted) colsInserted = tableRows[r].Count;
                if (colsInserted <= 0) throw new ArgumentException("rows must contain at least one cell.");

                object content = Get(wdoc, "Content");
                string existing = (Get(content, "Text") as string ?? "").Trim('\r', '\n', '\a');
                if (existing.Length > 0) Call(content, "InsertAfter", "\r");
                Call(content, "Collapse", 0 /* wdCollapseEnd */);

                object tbl = Call(Get(wdoc, "Tables"), "Add", content, rowsInserted, colsInserted);
                try { Set(Get(tbl, "Borders"), "Enable", 1); } catch (Exception) { }
                for (int r = 0; r < rowsInserted; r++)
                {
                    var row = tableRows[r];
                    for (int c = 0; c < colsInserted; c++)
                    {
                        string val = (row != null && c < row.Count && row[c] != null) ? row[c] : "";
                        object cell = Call(tbl, "Cell", r + 1, c + 1);
                        object cr = Get(cell, "Range");
                        Set(cr, "Text", val);
                        if (r == 0)
                        {
                            try { Set(Get(cr, "Font"), "Bold", -1); } catch (Exception) { }
                        }
                    }
                }
            }
            else
            {
                throw new ArgumentException("Unknown Word write mode: " + mode + ". Use append, replace, or insert_table.");
            }

            bool saved = false;
            if (save) saved = ed.Save();

            var res = new Dictionary<string, object>
            {
                { "path", ed.Path ?? "" },
                { "mode", m },
                { "saved", saved }
            };
            if (m == "replace") res["replaced"] = replacedAny;
            if (m == "insert_table") { res["rows_inserted"] = rowsInserted; res["cols_inserted"] = colsInserted; }
            if (save && !saved && !string.IsNullOrEmpty(ed.Error)) res["save_error"] = ed.Error;
            return res;
        }

        // =====================================================================
        // PowerPoint Live COM
        // =====================================================================

        public static Dictionary<string, object> PptRead(OfficeEdit ed)
        {
            RequireEditor(ed, "powerpoint");
            object pres = ed.ComDoc;
            var slidesOut = ReadPptSlides(pres);
            return new Dictionary<string, object>
            {
                { "path", ed.Path ?? "" },
                { "dirty", ed.Dirty },
                { "slide_count", slidesOut.Count },
                { "slides", slidesOut }
            };
        }

        public static Dictionary<string, object> PptWrite(OfficeEdit ed, int slideIndex, string title, string body, bool addSlide, bool save)
        {
            RequireEditor(ed, "powerpoint");
            object pres = ed.ComDoc;
            object slides = Get(pres, "Slides");
            int count = Convert.ToInt32(Get(slides, "Count"), CultureInfo.InvariantCulture);

            object slide;
            int targetIdx;
            bool added = addSlide || count == 0;
            if (added)
            {
                targetIdx = (slideIndex > 0 && slideIndex <= count + 1) ? slideIndex : (count + 1);
                slide = Call(slides, "Add", targetIdx, 2 /* ppLayoutText */);
            }
            else
            {
                targetIdx = slideIndex > 0 ? slideIndex : 1;
                if (targetIdx < 1 || targetIdx > count)
                    throw new ArgumentOutOfRangeException("slideIndex", "Slide index " + targetIdx + " is out of range (1.." + count + ").");
                slide = Call(slides, "Item", targetIdx);
            }

            object shapes = Get(slide, "Shapes");
            object titleShape = null;

            if (title != null)
            {
                if (IsMsoTrue(Get(shapes, "HasTitle")))
                {
                    titleShape = Get(shapes, "Title");
                    Set(Get(Get(titleShape, "TextFrame"), "TextRange"), "Text", NormalizePptNewlines(title));
                }
                else
                {
                    titleShape = Call(shapes, "AddTextbox", 1 /* msoTextOrientationHorizontal */, 36f, 24f, 648f, 60f);
                    Set(Get(Get(titleShape, "TextFrame"), "TextRange"), "Text", NormalizePptNewlines(title));
                }
            }
            else if (IsMsoTrue(Get(shapes, "HasTitle")))
            {
                try { titleShape = Get(shapes, "Title"); } catch (Exception) { }
            }

            if (body != null)
            {
                object bodyShape = FindPptBodyShape(shapes, titleShape);
                if (bodyShape == null)
                {
                    bodyShape = Call(shapes, "AddTextbox", 1 /* msoTextOrientationHorizontal */, 48f, 110f, 624f, 360f);
                }
                Set(Get(Get(bodyShape, "TextFrame"), "TextRange"), "Text", NormalizePptNewlines(body));
            }

            bool saved = false;
            if (save) saved = ed.Save();

            int newCount = Convert.ToInt32(Get(slides, "Count"), CultureInfo.InvariantCulture);
            var res = new Dictionary<string, object>
            {
                { "path", ed.Path ?? "" },
                { "slide", targetIdx },
                { "slide_count", newCount },
                { "added", added },
                { "saved", saved }
            };
            if (save && !saved && !string.IsNullOrEmpty(ed.Error)) res["save_error"] = ed.Error;
            return res;
        }
    }
}
