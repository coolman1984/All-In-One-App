using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace StickyPro
{
    // Tools the app offers to AI agents (MCP) and scripts (App API). Each returns JSON text.
    static partial class ApiTools
    {
        static void AddProjectTools(List<Dictionary<string, object>> tools)
        {
            tools.Add(T("project_list", "List projects", "Return saved and discovered projects, the active project ID and workspace sync status.", true, new string[0]));
            tools.Add(T("project_switch", "Switch project", "Select a known project by ID and restore its workspace.", false,
                new[] { "id|string|Project ID" }, "id"));
            tools.Add(T("project_save", "Save project", "Create or update a project. Omitted fields on an existing profile stay as saved.", false,
                new[] { "id|string|Project ID (optional for new profiles)", "name|string|Display name", "kind|string|code, factory, strategy or general",
                    "folder|string|Primary root", "extra_folders|array|Additional roots", "aliases|array|Alternate names", "tags|array|Associated tags",
                    "pinned_files|array|Pinned paths", "task_list|string|Associated task list", "pinned|boolean|Pin the project",
                    "layout_id|string|Selected layout", "last_chat_id|string|Last selected chat", "last_workbench_file|string|Last open file" }));
            tools.Add(T("workbench_open", "Open a Workbench file", "Open editable UTF-8 text at a one-based line in the built-in editor.", false,
                new[] { "path|string|Full path or path relative to the active project", "line|integer|One-based line" }, "path"));
            tools.Add(T("workbench_diff", "Read a project diff", "Return the project or file diff with Git status, or a snapshot comparison if Git is unavailable.", true,
                new[] { "project_id|string|Project ID (defaults to active project)", "path|string|Optional file path" }));
            tools.Add(T("ui_reshape", "Reshape the workspace", "List layouts, select a preset, save a layout, add a slot, set a theme, undo or redo.", false,
                new[] { "action|string|list, set_layout, add_slot, set_theme, undo, redo", "project_id|string|Project ID (defaults to active project)",
                    "layout_id|string|Existing layout or preset ID", "layout|object|WorkspaceLayoutSpec", "slot|object|SlotSpec",
                    "design|string|flow, serq, soft, atelier, nordic, nexus or classic", "dark|boolean|Apply dark mode", "accent_hex|string|Accent in #RRGGBB" }, "action"));
            tools.Add(T("ui_action_manage", "Manage custom actions", "List, add, update, delete or run custom workspace actions.", false,
                new[] { "action|string|list, add, update, delete, run", "id|string|Action ID", "definition|object|CustomActionDef" }, "action"));
            tools.Add(T("ui_page_manage", "Manage custom pages", "List, create, update or delete native layouts and Live Canvas pages.", false,
                new[] { "action|string|list, create, update, delete", "slug|string|Page slug", "definition|object|CustomPageDef" }, "action"));
        }

        static string RunProjectTool(string tool, Dictionary<string, object> args)
        {
            ProjectStore.LoadAsync().GetAwaiter().GetResult();
            if (tool.StartsWith("ui_", StringComparison.Ordinal)) return RunReshapeTool(tool, args);
            if (tool == "workbench_open")
            {
                string path = S(args, "path");
                int line = I(args, "line", 0);
                try
                {
                    System.Threading.Tasks.Task<string> opened = null;
                    UI(() =>
                    {
                        var main = App.I == null ? null : App.I.MainView;
                        if (main == null && App.I != null) { App.I.ShowMain("workbench"); main = App.I.MainView; }
                        if (main == null) main = Application.OpenForms.OfType<MainForm>().FirstOrDefault(f => !f.IsDisposed);
                        if (main == null) throw new InvalidOperationException("Open All in One to use the Workbench editor.");
                        opened = main.OpenWorkbenchFile(path, line);
                        return "";
                    });
                    return J(new { ok = true, path = opened.GetAwaiter().GetResult(), line = line });
                }
                catch (Exception ex) { return J(new { ok = false, error = ex.Message }); }
            }
            if (tool == "workbench_diff")
            {
                string projectId = S(args, "project_id");
                var profile = projectId.Length == 0 ? ProjectStore.Active : ProjectStore.Find(projectId);
                if (profile == null && projectId.Length > 0)
                {
                    ProjectStore.DiscoverAsync().GetAwaiter().GetResult();
                    profile = ProjectStore.Find(projectId);
                }
                if (profile == null) return J(new { ok = false, error = "Select or specify a known project." });
                try { return J(new { ok = true, project_id = profile.Id, diff = GitDiff.Read(profile.Folder, S(args, "path")) }); }
                catch (Exception ex) { return J(new { ok = false, error = ex.Message }); }
            }
            if (tool == "project_list")
            {
                ProjectStore.DiscoverAsync().GetAwaiter().GetResult();
                return J(new { active_project_id = Store.Settings.ActiveProjectId, projects = ProjectStore.All(), sync_status = ProjectSync.Status });
            }
            string id = S(args, "id").Trim();
            if (tool == "project_switch")
            {
                if (ProjectStore.Find(id) == null) ProjectStore.DiscoverAsync().GetAwaiter().GetResult();
                return UI(() =>
                {
                    var main = App.I == null ? null : App.I.MainView;
                    bool ok = main == null ? ProjectStore.Switch(id) : main.SwitchProject(id);
                    var result = new Dictionary<string, object> { { "ok", ok } };
                    if (!ok) result["error"] = ProjectStore.Find(id) == null ? "Unknown project." : "Project switch was blocked by unfinished work.";
                    ProjectStore.Context(result);
                    return J(result);
                });
            }
            try
            {
                if (id.Length == 0) id = "proj-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                var project = ProjectStore.UpdateAsync(id, p =>
                {
                    if (Has(args, "name")) p.Name = S(args, "name");
                    if (Has(args, "kind")) p.Kind = S(args, "kind");
                    if (Has(args, "folder")) p.Folder = S(args, "folder");
                    if (Has(args, "extra_folders")) p.ExtraFolders = ProjectStrings(args, "extra_folders");
                    if (Has(args, "aliases")) p.Aliases = ProjectStrings(args, "aliases");
                    if (Has(args, "tags")) p.Tags = ProjectStrings(args, "tags");
                    if (Has(args, "pinned_files")) p.PinnedFiles = ProjectStrings(args, "pinned_files");
                    if (Has(args, "task_list")) p.TaskList = S(args, "task_list");
                    if (Has(args, "layout_id")) p.LayoutId = S(args, "layout_id");
                    if (Has(args, "last_chat_id")) p.LastChatId = S(args, "last_chat_id");
                    if (Has(args, "last_workbench_file")) p.LastWorkbenchFile = S(args, "last_workbench_file");
                    if (Has(args, "pinned")) p.Pinned = B(args, "pinned") == true;
                }, ProjectStore.Find(id) ?? new ProjectProfile { Id = id }).GetAwaiter().GetResult();
                return J(new { ok = true, project = project });
            }
            catch (Exception ex) { return J(new { ok = false, error = ex.Message }); }
        }

        static string RunReshapeTool(string tool, Dictionary<string, object> args)
        {
            try
            {
                UiReshape.LoadAsync().GetAwaiter().GetResult();
                string action = S(args, "action");
                if (action == "list") return J(new { ok = true, state = UiReshape.Canonical(UiReshape.Snapshot()), presets = UiReshape.Presets(), can_undo = UiReshape.CanUndo, can_redo = UiReshape.CanRedo });
                var project = ProjectStore.Active;
                string projectId = Has(args, "project_id") ? S(args, "project_id") : project == null ? "" : project.Id;
                var custom = tool == "ui_action_manage" && action == "run" ? UiReshape.Snapshot().Actions.FirstOrDefault(a => a.Id == S(args, "id")) : null;
                if (tool == "ui_action_manage" && action == "run" && custom == null) throw new ArgumentException("Unknown custom action.");
                if ((custom == null || custom.Kind == "layout") && UI(() =>
                {
                    var main = App.I == null ? null : App.I.MainView;
                    return main == null || main.CanApplyReshape() ? "yes" : "no";
                }) == "no") throw new InvalidOperationException("Save active edits before reshaping the workspace.");
                if (custom != null) return J(new { ok = true, result = UiReshape.RunAction(custom, project) });

                UiReshape.State result;
                if (tool == "ui_reshape" && (action == "undo" || action == "redo"))
                    result = UiReshape.Travel(action == "redo").GetAwaiter().GetResult();
                else result = UiReshape.Change(action.Replace('_', ' '), state =>
                {
                    if (tool == "ui_reshape")
                    {
                        if (action == "set_layout")
                        {
                            if (Has(args, "layout")) UiReshape.SaveLayout(state, WorkspaceObject<WorkspaceLayoutSpec>(args, "layout"), true, projectId);
                            else UiReshape.Select(state, S(args, "layout_id"), projectId);
                        }
                        else if (action == "add_slot") UiReshape.AddSlot(state, projectId, S(args, "layout_id"), WorkspaceObject<SlotSpec>(args, "slot"));
                        else if (action == "set_theme")
                        {
                            if (Has(args, "design")) UiReshape.SetAppearance(state, "Design", S(args, "design"));
                            if (Has(args, "dark")) UiReshape.SetAppearance(state, "Dark", (B(args, "dark") == true).ToString());
                            if (Has(args, "accent_hex")) UiReshape.SetAppearance(state, "AccentColor", S(args, "accent_hex"));
                            if (Has(args, "corner_radius")) UiReshape.SetAppearance(state, "CornerRadius", S(args, "corner_radius"));
                            if (Has(args, "heading_font")) UiReshape.SetAppearance(state, "HeadingFont", S(args, "heading_font"));
                            if (Has(args, "mono_font")) UiReshape.SetAppearance(state, "MonoFont", S(args, "mono_font"));
                        }
                        else throw new ArgumentException("Unknown reshape action.");
                    }
                    else if (tool == "ui_action_manage")
                    {
                        if (action == "delete") state.Actions.RemoveAll(a => a.Id == S(args, "id"));
                        else if (action == "add" || action == "update") UiReshape.SaveAction(state, WorkspaceObject<CustomActionDef>(args, "definition"));
                        else throw new ArgumentException("Unknown action operation.");
                    }
                    else
                    {
                        if (action == "delete") state.Pages.RemoveAll(p => p.Slug == S(args, "slug"));
                        else if (action == "create" || action == "update") UiReshape.SavePage(state, WorkspaceObject<CustomPageDef>(args, "definition"));
                        else throw new ArgumentException("Unknown page operation.");
                    }
                }).GetAwaiter().GetResult();
                return J(new { ok = true, state = UiReshape.Canonical(result), can_undo = UiReshape.CanUndo, can_redo = UiReshape.CanRedo });
            }
            catch (Exception ex) { return J(new { ok = false, error = ex.Message }); }
        }

        static T WorkspaceObject<T>(Dictionary<string, object> args, string name)
        {
            object value;
            if (!args.TryGetValue(name, out value) || value == null) throw new ArgumentException(name + " is required.");
            return Store.Js().ConvertToType<T>(value);
        }

        static List<string> ProjectStrings(Dictionary<string, object> args, string key)
        {
            var values = args[key] as System.Collections.IList;
            if (values == null || values.Cast<object>().Any(v => !(v is string))) throw new ArgumentException(key + " must be an array of strings.");
            return values.Cast<string>().ToList();
        }
        // ---------- Office COM Helpers & Background Extractor ----------
        static string OfficeExtract(Dictionary<string, object> a)
        {
            string p = S(a, "path").Trim();
            if (p.Length == 0) throw new Exception("path is required.");
            if (!File.Exists(p)) throw new Exception("File not found: " + p);
            int maxRows = Math.Max(1, Math.Min(200000, I(a, "max_rows", 25000)));
            int previewRows = Math.Max(0, Math.Min(500, I(a, "preview_rows", 50)));

            AssistantHarness.Report("Extracting " + Path.GetFileName(p) + "...");
            ExtractedDoc doc = OfficeCom.ExtractFile(p, maxRows);
            AssistantHarness.Report("Extracted " + Path.GetFileName(p) + " (" + doc.Tables.Count + " tables, " + doc.Sections.Count + " sections)");

            return J(new
            {
                path = doc.Path,
                kind = doc.Kind,
                is_drm = doc.IsDrm,
                file_size = doc.FileSize,
                modified_ticks = doc.ModifiedTicks,
                error = doc.Error,
                table_count = doc.Tables.Count,
                section_count = doc.Sections.Count,
                tables = doc.Tables.Select(t => new
                {
                    name = t.Name,
                    total_rows = t.TotalRows,
                    total_cols = t.TotalCols,
                    columns = t.Columns,
                    preview_rows = t.Rows.Take(previewRows).ToList()
                }).ToList(),
                sections = doc.Sections.Select(s => new
                {
                    index = s.Index,
                    title = s.Title,
                    text = Cut(s.Text, 4000)
                }).ToList(),
                full_text_length = doc.FullText != null ? doc.FullText.Length : 0,
                full_text_preview = Cut(doc.FullText, 20000)
            });
        }

        // ---------- Phase 3 Tool Handlers (Off-UI-Thread) ----------
        static string VaultExtract(Dictionary<string, object> a)
        {
            string p = S(a, "path").Trim();
            if (p.Length == 0) throw new Exception("path is required.");
            bool force = B(a, "force") == true;
            int maxRows = Math.Max(1, Math.Min(200000, I(a, "max_rows", 25000)));
            var res = SqliteVault.ExtractAndStore(p, force, maxRows);
            bool cached = res.ContainsKey("cached") && true.Equals(res["cached"]);
            if (!cached && !res.ContainsKey("error"))
                AssistantHarness.Report("Indexed " + Path.GetFileName(p) + " -> vault.db");
            return J(res);
        }

        static string ToolCreate(Dictionary<string, object> a)
        {
            BuiltInSchema();
            object argsSchema = Has(a, "args_schema") ? a["args_schema"] : null;
            return J(AgentMemory.ToolCreate(
                S(a, "name"),
                S(a, "title"),
                S(a, "description"),
                S(a, "kind"),
                S(a, "script"),
                argsSchema,
                B(a, "read_only"),
                builtInNames));
        }

        static string TodoPlanTool(Dictionary<string, object> a)
        {
            string action = S(a, "action");
            string chatId = S(a, "chat_id");
            var steps = new List<Dictionary<string, object>>();
            if (Has(a, "steps"))
            {
                object raw = a["steps"];
                string rawStr = raw as string;
                if (rawStr != null && rawStr.Trim().StartsWith("["))
                {
                    try { raw = Js.DeserializeObject(rawStr); }
                    catch (Exception) { }
                }
                var seq = raw as IEnumerable;
                if (seq != null && !(raw is string))
                {
                    foreach (var item in seq)
                    {
                        var d = item as Dictionary<string, object>;
                        if (d != null) steps.Add(d);
                        else if (item != null)
                            steps.Add(new Dictionary<string, object> { { "text", Convert.ToString(item, CultureInfo.InvariantCulture) }, { "status", "pending" } });
                    }
                }
            }
            return J(AgentMemory.TodoManage(chatId, action, steps, I(a, "step", 0), S(a, "status"), S(a, "text")));
        }

        static string ChatStepsTool(Dictionary<string, object> a)
        {
            string chatId = S(a, "chat_id");
            string action = Has(a, "action") ? S(a, "action").Trim().ToLowerInvariant() : "list";
            if (action == "fork")
                return J(SqliteVault.ForkAt(chatId, L64(a, "step_id", 0), S(a, "new_chat_id")));
            return J(SqliteVault.GetSteps(chatId, I(a, "limit", 200)));
        }

        static string ChatCompactTool(Dictionary<string, object> a)
        {
            string chatId = S(a, "chat_id").Trim();
            if (chatId.Length == 0) throw new Exception("chat_id is required.");
            int keepN = I(a, "protect_last_n", AgentMemory.ProtectLastN);
            if (App.I != null)
            {
                EnsureChats();
                return UI(() =>
                {
                    var c = AgentStore.Find(chatId);
                    if (c == null) throw new Exception("No chat with id " + chatId);
                    return J(AgentMemory.CompactChat(c, keepN));
                });
            }
            var chat = AgentStore.Find(chatId);
            if (chat == null) throw new Exception("No chat with id " + chatId);
            return J(AgentMemory.CompactChat(chat, keepN));
        }

        static string CronManageTool(Dictionary<string, object> a)
        {
            return J(CronEngine.Manage(
                S(a, "action"),
                S(a, "id"),
                S(a, "name"),
                S(a, "schedule"),
                Has(a, "prompt") ? S(a, "prompt") : null,
                Has(a, "skill") ? S(a, "skill") : null,
                S(a, "precheck_type"),
                Has(a, "precheck_arg") ? S(a, "precheck_arg") : null,
                B(a, "enabled"),
                B(a, "one_shot"),
                I(a, "in_minutes", 0),
                Has(a, "tool") ? S(a, "tool") : null,
                Has(a, "tool_args") ? (a["tool_args"] as Dictionary<string, object> ?? new Dictionary<string, object>()) : null,
                Has(a, "agent") ? S(a, "agent") : null,
                Has(a, "folder") ? S(a, "folder") : null));
        }

        static string WatchFolderTool(Dictionary<string, object> a)
        {
            string act = Has(a, "action") ? S(a, "action").Trim().ToLowerInvariant() : "add";
            if (act == "list")
                return J(new { watched_folders = CronEngine.WatchedFolders() });
            if (act == "remove" || act == "unwatch" || act == "delete")
                return J(CronEngine.UnwatchFolder(S(a, "path")));
            return J(CronEngine.WatchFolder(S(a, "path")));
        }

        // ---------- Phase 4 Tool Handlers ----------
        static string RecordListTool(Dictionary<string, object> a)
        {
            string id = S(a, "id").Trim();
            if (id.Length > 0) return J(WorkflowRecorder.Get(id));
            return J(WorkflowRecorder.List(I(a, "limit", 20)));
        }

        static string ExplorerListTool(Dictionary<string, object> a)
        {
            string path = S(a, "path").Trim();
            string paneSpec = S(a, "pane").Trim();
            string filter = S(a, "filter").Trim();
            bool recursive = B(a, "recursive") == true;
            int limit = Math.Max(1, Math.Min(2000, I(a, "limit", 200)));

            var selectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (App.I != null)
            {
                UI(() =>
                {
                    var ev = App.I.ExplorerView;
                    if (ev != null)
                    {
                        var pane = ev.GetPane(paneSpec);
                        if (pane != null)
                        {
                            if (path.Length == 0) path = pane.Current ?? "";
                            foreach (var sp in pane.SelectedPaths()) selectedSet.Add(sp);
                        }
                    }
                    return "";
                });
            }
            if (path.Length == 0 && Store.Settings != null && Store.Settings.ExplorerPaths != null && Store.Settings.ExplorerPaths.Count > 0)
            {
                int pIdx = (paneSpec == "right" || paneSpec == "1") && Store.Settings.ExplorerPaths.Count > 1 ? 1 : 0;
                path = Store.Settings.ExplorerPaths[pIdx] ?? "";
            }
            if (path.Length == 0) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!Directory.Exists(path))
                throw new Exception("Directory not found: " + path);

            string searchPattern = "*";
            string subFilter = "";
            if (filter.Length > 0)
            {
                if (filter.IndexOf('*') >= 0 || filter.IndexOf('?') >= 0) searchPattern = filter;
                else subFilter = filter;
            }

            var entries = new List<Dictionary<string, object>>();
            var dirInfo = new DirectoryInfo(path);
            SearchOption opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

            foreach (var fsi in dirInfo.EnumerateFileSystemInfos(searchPattern, opt))
            {
                if (subFilter.Length > 0 && fsi.Name.IndexOf(subFilter, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                bool isDir = (fsi.Attributes & FileAttributes.Directory) != 0;
                long sz = 0;
                if (!isDir)
                {
                    try { sz = ((FileInfo)fsi).Length; } catch { }
                }
                entries.Add(new Dictionary<string, object>
                {
                    { "name", fsi.Name },
                    { "path", fsi.FullName },
                    { "is_dir", isDir },
                    { "size", sz },
                    { "modified", fsi.LastWriteTime.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture) },
                    { "extension", isDir ? "" : (fsi.Extension ?? "") },
                    { "attributes", fsi.Attributes.ToString() },
                    { "selected", selectedSet.Contains(fsi.FullName) }
                });
                if (entries.Count >= limit) break;
            }

            return J(new Dictionary<string, object>
            {
                { "ok", true },
                { "folder", path },
                { "pane", paneSpec.Length > 0 ? paneSpec : "active" },
                { "count", entries.Count },
                { "selected_paths", selectedSet.ToList() },
                { "entries", entries }
            });
        }

        static string ExplorerActionTool(Dictionary<string, object> a)
        {
            string act = S(a, "action").Trim().ToLowerInvariant();
            string path = S(a, "path").Trim();
            string dest = S(a, "dest").Trim();
            string paneSpec = S(a, "pane").Trim();

            if (act.Length == 0) throw new Exception("action is required for explorer_action.");
            if (path.Length == 0) throw new Exception("path is required for explorer_action.");

            string resultTarget = path;

            switch (act)
            {
                case "mkdir":
                {
                    Directory.CreateDirectory(path);
                    resultTarget = path;
                    break;
                }
                case "rename":
                {
                    if (dest.Length == 0) throw new Exception("dest is required for explorer_action(rename).");
                    string targetPath = Path.IsPathRooted(dest) ? dest : Path.Combine(Path.GetDirectoryName(path.TrimEnd('\\', '/')) ?? "", dest);
                    if (Directory.Exists(path)) Directory.Move(path, targetPath);
                    else if (File.Exists(path)) File.Move(path, targetPath);
                    else throw new Exception("Path not found: " + path);
                    resultTarget = targetPath;
                    break;
                }
                case "copy":
                {
                    if (dest.Length == 0) throw new Exception("dest is required for explorer_action(copy).");
                    string targetPath = dest;
                    if (Directory.Exists(dest))
                        targetPath = Path.Combine(dest, Path.GetFileName(path.TrimEnd('\\', '/')));
                    if (Directory.Exists(path))
                    {
                        DataFiles.CopyTree(path, targetPath);
                    }
                    else if (File.Exists(path))
                    {
                        string parent = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        File.Copy(path, targetPath, true);
                    }
                    else throw new Exception("Source path not found: " + path);
                    resultTarget = targetPath;
                    break;
                }
                case "move":
                {
                    if (dest.Length == 0) throw new Exception("dest is required for explorer_action(move).");
                    string targetPath = dest;
                    if (Directory.Exists(dest))
                        targetPath = Path.Combine(dest, Path.GetFileName(path.TrimEnd('\\', '/')));
                    if (Directory.Exists(path))
                    {
                        if (Directory.Exists(targetPath)) Directory.Delete(targetPath, true);
                        Directory.Move(path, targetPath);
                    }
                    else if (File.Exists(path))
                    {
                        string parent = Path.GetDirectoryName(targetPath);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        if (File.Exists(targetPath)) File.Delete(targetPath);
                        File.Move(path, targetPath);
                    }
                    else throw new Exception("Source path not found: " + path);
                    resultTarget = targetPath;
                    break;
                }
                case "delete_recycle":
                case "delete":
                {
                    if (!File.Exists(path) && !Directory.Exists(path))
                        throw new Exception("Path not found for delete_recycle: " + path);
                    bool recycled = Leftovers.Recycle(path, true);
                    if (!recycled)
                    {
                        if (Directory.Exists(path)) Directory.Delete(path, true);
                        else if (File.Exists(path)) File.Delete(path);
                    }
                    resultTarget = path;
                    break;
                }
                case "navigate":
                {
                    if (!Directory.Exists(path)) throw new Exception("Directory not found: " + path);
                    if (App.I != null)
                    {
                        UI(() =>
                        {
                            App.I.ShowMain("explorer");
                            var ev = App.I.ExplorerView;
                            if (ev != null)
                            {
                                var pane = ev.GetPane(paneSpec);
                                if (pane != null) pane.Navigate(path);
                            }
                            return "";
                        });
                    }
                    break;
                }
                case "select":
                {
                    if (App.I != null)
                    {
                        UI(() =>
                        {
                            App.I.ShowMain("explorer");
                            var ev = App.I.ExplorerView;
                            if (ev != null)
                            {
                                var pane = ev.GetPane(paneSpec);
                                if (pane != null) pane.SelectPath(path);
                            }
                            return "";
                        });
                    }
                    break;
                }
                default:
                    throw new Exception("Unknown explorer_action: " + act + ". Use mkdir, rename, copy, move, delete_recycle, navigate, or select.");
            }

            if (App.I != null && act != "navigate" && act != "select")
            {
                UI(() =>
                {
                    var ev = App.I.ExplorerView;
                    if (ev != null) ev.RefreshAllPanes();
                    return "";
                });
            }

            AssistantHarness.Report("Explorer " + act + ": " + Path.GetFileName(resultTarget.TrimEnd('\\', '/')));
            return J(new Dictionary<string, object>
            {
                { "ok", true },
                { "action", act },
                { "path", path },
                { "target", resultTarget }
            });
        }

        static string SystemProcessesTool(Dictionary<string, object> a)
        {
            string filter = S(a, "filter").Trim();
            string sortBy = S(a, "sortBy").Trim().ToLowerInvariant();
            int limit = Math.Max(1, Math.Min(500, I(a, "limit", 50)));

            var sampledByPid = new Dictionary<int, ProcInfo>();
            try
            {
                var snap = ProcessSampler.Last;
                if (snap != null)
                {
                    foreach (var sp in snap) sampledByPid[sp.Pid] = sp;
                }
            }
            catch { }

            var list = new List<Dictionary<string, object>>();
            Process[] procs = Process.GetProcesses();
            foreach (var p in procs)
            {
                try
                {
                    int pid = p.Id;
                    string name = p.ProcessName ?? "";
                    string title = "";
                    try { title = p.MainWindowTitle ?? ""; } catch { }
                    long ws = 0;
                    try { ws = p.WorkingSet64; } catch { }
                    double cpu = 0;
                    string exePath = "";

                    ProcInfo pi;
                    if (sampledByPid.TryGetValue(pid, out pi))
                    {
                        cpu = Math.Round(pi.Cpu, 1);
                        if (pi.Mem > 0) ws = pi.Mem;
                        exePath = pi.Path ?? "";
                    }

                    if (filter.Length > 0)
                    {
                        bool match = name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                            || title.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0
                            || pid.ToString(CultureInfo.InvariantCulture) == filter;
                        if (!match) continue;
                    }

                    list.Add(new Dictionary<string, object>
                    {
                        { "pid", pid },
                        { "name", name },
                        { "windowTitle", title },
                        { "workingSetMB", Math.Round(ws / (1024.0 * 1024.0), 2) },
                        { "cpuPercent", cpu },
                        { "path", exePath }
                    });
                }
                catch { }
                finally { p.Dispose(); }
            }

            IEnumerable<Dictionary<string, object>> sorted;
            if (sortBy == "cpu")
                sorted = list.OrderByDescending(x => Convert.ToDouble(x["cpuPercent"], CultureInfo.InvariantCulture)).ThenByDescending(x => Convert.ToDouble(x["workingSetMB"], CultureInfo.InvariantCulture));
            else if (sortBy == "name")
                sorted = list.OrderBy(x => Convert.ToString(x["name"], CultureInfo.InvariantCulture), StringComparer.OrdinalIgnoreCase);
            else if (sortBy == "pid")
                sorted = list.OrderBy(x => Convert.ToInt32(x["pid"], CultureInfo.InvariantCulture));
            else
                sorted = list.OrderByDescending(x => Convert.ToDouble(x["workingSetMB"], CultureInfo.InvariantCulture));

            var results = sorted.Take(limit).ToList();
            return J(new Dictionary<string, object>
            {
                { "ok", true },
                { "count", results.Count },
                { "totalRunning", list.Count },
                { "processes", results }
            });
        }

        static string SystemDrivesTool()
        {
            var list = new List<Dictionary<string, object>>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    bool ready = d.DriveType != DriveType.Network && d.IsReady;
                    long total = ready ? d.TotalSize : 0;
                    long free = ready ? d.AvailableFreeSpace : 0;
                    long used = Math.Max(0, total - free);
                    double totalGb = Math.Round(total / (1024.0 * 1024.0 * 1024.0), 2);
                    double freeGb = Math.Round(free / (1024.0 * 1024.0 * 1024.0), 2);
                    double usedGb = Math.Round(used / (1024.0 * 1024.0 * 1024.0), 2);
                    double pct = total > 0 ? Math.Round((used * 100.0) / total, 1) : 0.0;
                    string label = "";
                    string fmt = "";
                    if (ready)
                    {
                        try { label = d.VolumeLabel ?? ""; } catch { }
                        try { fmt = d.DriveFormat ?? ""; } catch { }
                    }
                    list.Add(new Dictionary<string, object>
                    {
                        { "name", d.Name },
                        { "letter", d.Name.Substring(0, 1).ToUpperInvariant() },
                        { "driveType", d.DriveType.ToString() },
                        { "isReady", ready },
                        { "volumeLabel", label },
                        { "format", fmt },
                        { "totalGB", totalGb },
                        { "freeGB", freeGb },
                        { "usedGB", usedGb },
                        { "usagePercent", pct }
                    });
                }
                catch { }
            }
            return J(new Dictionary<string, object>
            {
                { "ok", true },
                { "count", list.Count },
                { "drives", list }
            });
        }

        static string ProcessKillTool(Dictionary<string, object> a)
        {
            int targetPid = I(a, "pid", 0);
            string targetName = S(a, "name").Trim();
            int selfPid = Process.GetCurrentProcess().Id;

            if (targetPid == selfPid)
                throw new Exception("Refusing to terminate the current All in One process.");

            if (targetName.Length > 0)
            {
                string clean = targetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? targetName.Substring(0, targetName.Length - 4)
                    : targetName;
                if (string.Equals(clean, "AllInOne", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(clean, "StickyNotesPro", StringComparison.OrdinalIgnoreCase)
                    || ProcessSampler.IsCritical(clean) || ProcessSampler.IsCritical(clean + ".exe"))
                {
                    throw new Exception("Refusing to terminate protected or critical process: " + targetName);
                }
            }

            var pids = new List<int>();
            if (targetPid > 0)
            {
                pids.Add(targetPid);
            }
            else if (targetName.Length > 0)
            {
                string clean = targetName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? targetName.Substring(0, targetName.Length - 4)
                    : targetName;
                foreach (var p in Process.GetProcessesByName(clean))
                {
                    try { if (p.Id != selfPid) pids.Add(p.Id); }
                    finally { p.Dispose(); }
                }
            }
            else
            {
                throw new Exception("Specify pid or name for process_kill.");
            }

            int[] res = ProcessSampler.Kill(pids);
            return J(new Dictionary<string, object>
            {
                { "ok", res[0] > 0 },
                { "killedCount", res[0] },
                { "failedCount", res[1] },
                { "targetPids", pids }
            });
        }

        static string BrowserCdpTool(Dictionary<string, object> a)
        {
            string method = Has(a, "method") ? S(a, "method").Trim() : "ax_snapshot";
            string paramsJson = Has(a, "paramsJson") ? S(a, "paramsJson").Trim() : "{}";
            int tabIndex = I(a, "tabIndex", -1);

            if (App.I == null || App.I.Sync == null || !App.I.Sync.IsHandleCreated)
            {
                return J(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "method", method },
                    { "error", "Browser UI is not active in headless mode." }
                });
            }

            var done = new ManualResetEvent(false);
            string rawResult = null, error = null;
            App.I.Sync.BeginInvoke(new Action(async () =>
            {
                try
                {
                    rawResult = await App.I.BrowserCdp(method, paramsJson, tabIndex);
                }
                catch (Exception ex) { error = ex.Message; }
                done.Set();
            }));
            if (!done.WaitOne(30000)) throw new Exception("browser_cdp timed out after 30 s.");
            if (error != null)
            {
                return J(new Dictionary<string, object>
                {
                    { "ok", false },
                    { "method", method },
                    { "error", error }
                });
            }

            object parsed = rawResult;
            if (!string.IsNullOrEmpty(rawResult))
            {
                try
                {
                    if (rawResult.StartsWith("\"") && (string.Equals(method, "ax_snapshot", StringComparison.OrdinalIgnoreCase) || string.Equals(method, "dom_snapshot", StringComparison.OrdinalIgnoreCase)))
                    {
                        string inner = Js.Deserialize<string>(rawResult);
                        parsed = Js.DeserializeObject(inner);
                    }
                    else if (rawResult.StartsWith("{") || rawResult.StartsWith("["))
                    {
                        parsed = Js.DeserializeObject(rawResult);
                    }
                }
                catch { }
            }

            return J(new Dictionary<string, object>
            {
                { "ok", true },
                { "method", method },
                { "result", parsed }
            });
        }

        static string ChromeBookmarksTool(Dictionary<string, object> a)
        {
            string query = S(a, "query").Trim();
            int limit = Math.Max(1, Math.Min(500, I(a, "limit", 50)));
            var results = new List<Dictionary<string, object>>();

            var rootsToScan = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Chrome", ChromeInfo.UserData),
                new KeyValuePair<string, string>("Edge", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\User Data"))
            };

            foreach (var browserRoot in rootsToScan)
            {
                string userData = browserRoot.Value;
                if (string.IsNullOrEmpty(userData) || !Directory.Exists(userData)) continue;
                var bmFiles = new List<string>();
                string defBm = Path.Combine(userData, "Default", "Bookmarks");
                if (File.Exists(defBm)) bmFiles.Add(defBm);
                try
                {
                    foreach (var dir in Directory.GetDirectories(userData, "Profile *"))
                    {
                        string f = Path.Combine(dir, "Bookmarks");
                        if (File.Exists(f)) bmFiles.Add(f);
                    }
                }
                catch { }

                foreach (var bmFile in bmFiles)
                {
                    if (results.Count >= limit) break;
                    string profileName = Path.GetFileName(Path.GetDirectoryName(bmFile));
                    try
                    {
                        var doc = Js.DeserializeObject(File.ReadAllText(bmFile, Encoding.UTF8)) as Dictionary<string, object>;
                        if (doc == null || !doc.ContainsKey("roots")) continue;
                        var roots = doc["roots"] as Dictionary<string, object>;
                        if (roots == null) continue;
                        foreach (var key in new[] { "bookmark_bar", "other", "synced" })
                        {
                            if (!roots.ContainsKey(key)) continue;
                            var node = roots[key] as Dictionary<string, object>;
                            if (node != null)
                                CollectBookmarksRecursive(node, "", browserRoot.Key, profileName, query, limit, results);
                        }
                    }
                    catch { }
                }
            }

            return J(new Dictionary<string, object>
            {
                { "ok", true },
                { "count", results.Count },
                { "query", query },
                { "bookmarks", results }
            });
        }

        static void CollectBookmarksRecursive(Dictionary<string, object> node, string folderPath, string browser, string profile, string query, int limit, List<Dictionary<string, object>> results)
        {
            if (node == null || results.Count >= limit) return;
            string type = node.ContainsKey("type") && node["type"] != null ? Convert.ToString(node["type"], CultureInfo.InvariantCulture) : "";
            string name = node.ContainsKey("name") && node["name"] != null ? Convert.ToString(node["name"], CultureInfo.InvariantCulture) : "";
            string url = node.ContainsKey("url") && node["url"] != null ? Convert.ToString(node["url"], CultureInfo.InvariantCulture) : "";

            if (type == "url" && url.Length > 0)
            {
                if (Match(name + " " + url + " " + folderPath, query))
                {
                    results.Add(new Dictionary<string, object>
                    {
                        { "title", name },
                        { "url", url },
                        { "folder", folderPath },
                        { "browser", browser },
                        { "profile", profile }
                    });
                }
                return;
            }

            string nextFolder = string.IsNullOrEmpty(folderPath) ? name : (string.IsNullOrEmpty(name) ? folderPath : folderPath + "/" + name);
            if (!node.ContainsKey("children") || node["children"] == null) return;
            var children = node["children"] as IEnumerable;
            if (children == null) return;
            foreach (var c in children)
            {
                if (results.Count >= limit) break;
                var childDict = c as Dictionary<string, object>;
                if (childDict != null)
                    CollectBookmarksRecursive(childDict, nextFolder, browser, profile, query, limit, results);
            }
        }

        static string TaggedListTool(Dictionary<string, object> a)
        {
            string tag = S(a, "tag").Trim();
            string query = S(a, "query").Trim();
            int limit = Math.Max(1, Math.Min(500, I(a, "limit", 100)));

            return UI(() =>
            {
                var q = Store.Tagged.Where(t =>
                    (tag.Length == 0 || string.Equals(t.Category, tag, StringComparison.OrdinalIgnoreCase))
                    && Match((t.Path ?? "") + " " + (t.Category ?? "") + " " + (t.Note ?? ""), query))
                    .OrderByDescending(t => t.Added)
                    .Take(limit)
                    .Select(t => new Dictionary<string, object>
                    {
                        { "id", t.Id },
                        { "path", t.Path },
                        { "name", Path.GetFileName((t.Path ?? "").TrimEnd('\\', '/')) },
                        { "category", t.Category },
                        { "isFolder", t.IsFolder },
                        { "note", t.Note ?? "" },
                        { "added", Iso(t.Added) }
                    }).ToList();

                return J(new Dictionary<string, object>
                {
                    { "ok", true },
                    { "count", q.Count },
                    { "categories", Store.TagCats.Select(c => c.Name).ToList() },
                    { "items", q }
                });
            });
        }

        static string TaggedAddTool(Dictionary<string, object> a)
        {
            string path = S(a, "path").Trim();
            if (path.Length == 0) throw new Exception("path is required for tagged_add.");
            string fullPath = Path.GetFullPath(path);
            string tag = S(a, "tag").Trim();
            string note = Has(a, "note") ? S(a, "note") : null;

            return UI(() =>
            {
                if (Store.TagCats.Count == 0)
                {
                    Store.TagCats.Add(new TagCategory { Name = "Urgent", Color = "Red" });
                    Store.TagCats.Add(new TagCategory { Name = "Review", Color = "Yellow" });
                    Store.TagCats.Add(new TagCategory { Name = "Important", Color = "Green" });
                }
                if (tag.Length == 0) tag = Store.TagCats[0].Name;
                var cat = Store.TagCats.FirstOrDefault(c => string.Equals(c.Name, tag, StringComparison.OrdinalIgnoreCase));
                if (cat == null)
                {
                    cat = new TagCategory { Name = tag, Color = "Blue" };
                    Store.TagCats.Add(cat);
                }
                else
                {
                    tag = cat.Name;
                }

                bool isFolder = Directory.Exists(fullPath);
                var existing = Store.Tagged.FirstOrDefault(t => string.Equals(t.Path, fullPath, StringComparison.OrdinalIgnoreCase));
                bool created = false;
                if (existing != null)
                {
                    existing.Category = tag;
                    existing.IsFolder = isFolder;
                    if (note != null) existing.Note = note;
                    existing.Added = Store.Now();
                }
                else
                {
                    existing = new TaggedFile
                    {
                        Id = Store.NewId(),
                        Path = fullPath,
                        IsFolder = isFolder,
                        Category = tag,
                        Note = note ?? "",
                        Added = Store.Now()
                    };
                    Store.Tagged.Insert(0, existing);
                    created = true;
                }

                Store.MarkTagged();
                Store.RaiseTagged();
                AssistantHarness.Report("Tagged " + Path.GetFileName(fullPath.TrimEnd('\\', '/')) + " as " + tag);

                return J(new Dictionary<string, object>
                {
                    { "ok", true },
                    { "created", created },
                    { "id", existing.Id },
                    { "path", existing.Path },
                    { "category", existing.Category },
                    { "note", existing.Note },
                    { "isFolder", existing.IsFolder }
                });
            });
        }

        static string ActivityRecentTool(Dictionary<string, object> a)
        {
            int limit = Math.Max(1, Math.Min(500, I(a, "limit", 50)));
            string kind = S(a, "kind").Trim();
            string query = S(a, "query").Trim();

            return UI(() =>
            {
                var items = Store.Activity.Where(r =>
                    (kind.Length == 0 || string.Equals(r.Process, kind, StringComparison.OrdinalIgnoreCase) || string.Equals(r.Event, kind, StringComparison.OrdinalIgnoreCase))
                    && Match((r.Path ?? "") + " " + (r.Process ?? "") + " " + (r.Event ?? ""), query))
                    .OrderByDescending(r => r.Time)
                    .Take(limit)
                    .Select(r => new Dictionary<string, object>
                    {
                        { "id", r.Id },
                        { "process", r.Process },
                        { "path", r.Path },
                        { "name", ActivityMonitor.SafeName(r.Path) },
                        { "event", r.Event },
                        { "time", Iso(r.Time) },
                        { "size", r.Size },
                        { "favorite", r.Fav }
                    }).ToList();

                return J(new Dictionary<string, object>
                {
                    { "ok", true },
                    { "count", items.Count },
                    { "activityOn", Store.Settings != null && Store.Settings.ActivityOn },
                    { "items", items }
                });
            });
        }

        static string SnipOcrTool(Dictionary<string, object> a)
        {
            string path = S(a, "path").Trim();
            string region = S(a, "region").Trim();
            string lang = Has(a, "lang") ? S(a, "lang").Trim() : (Store.Settings != null ? Store.Settings.OcrLang : "");

            Bitmap bmp = null;
            try
            {
                if (path.Length > 0)
                {
                    if (!File.Exists(path)) throw new Exception("Image file not found for snip_ocr: " + path);
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var src = Image.FromStream(fs))
                    {
                        bmp = new Bitmap(src);
                    }
                }
                else
                {
                    Rectangle rect = Shot.Virtual;
                    if (region.Length > 0 && !string.Equals(region, "full", StringComparison.OrdinalIgnoreCase))
                    {
                        var parts = region.Split(',');
                        int rx, ry, rw, rh;
                        if (parts.Length == 4
                            && int.TryParse(parts[0].Trim(), out rx)
                            && int.TryParse(parts[1].Trim(), out ry)
                            && int.TryParse(parts[2].Trim(), out rw)
                            && int.TryParse(parts[3].Trim(), out rh)
                            && rw > 2 && rh > 2)
                        {
                            rect = new Rectangle(rx, ry, rw, rh);
                        }
                        else throw new Exception("Invalid region format. Use 'x,y,w,h' or 'full'.");
                    }
                    bmp = Shot.Capture(rect);
                }

                string err;
                string text = Ocr.RecognizeSync(bmp, lang, out err);
                var lines = string.IsNullOrEmpty(text)
                    ? new string[0]
                    : text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

                return J(new Dictionary<string, object>
                {
                    { "ok", err == null },
                    { "path", path },
                    { "region", region },
                    { "language", lang },
                    { "text", text },
                    { "lineCount", lines.Length },
                    { "error", err ?? "" }
                });
            }
            finally
            {
                if (bmp != null) bmp.Dispose();
            }
        }

        static string AppScreenshotTool(Dictionary<string, object> a)
        {
            string target = Has(a, "target") ? S(a, "target").Trim().ToLowerInvariant() : "app";
            string customPath = S(a, "path").Trim();
            string shotsDir = Path.Combine(AssistantHarness.StorageDir, "screenshots");
            Directory.CreateDirectory(shotsDir);
            string outPath = customPath.Length > 0
                ? Path.GetFullPath(customPath)
                : Path.Combine(shotsDir, "shot-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 4) + ".png");

            string parentDir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

            int width = 0, height = 0;
            UI(() =>
            {
                Bitmap bmp = null;
                try
                {
                    MainForm mf = App.I != null ? App.I.MainView : null;
                    if (mf == null)
                        mf = Application.OpenForms.OfType<MainForm>().FirstOrDefault(f => !f.IsDisposed);

                    if ((target == "app" || target == "page") && mf != null)
                    {
                        bmp = mf.CaptureAppScreenshot(target);
                    }
                    else
                    {
                        try
                        {
                            bmp = Shot.Capture(Shot.Virtual);
                        }
                        catch
                        {
                            bmp = new Bitmap(800, 500, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                            using (var g = Graphics.FromImage(bmp))
                            {
                                g.Clear(Ui.Bg);
                                TextRenderer.DrawText(g, Ui.AppTitle + " Screenshot (" + target + ")", Ui.Title, new Point(24, 24), Ui.Text);
                            }
                        }
                    }

                    width = bmp.Width;
                    height = bmp.Height;
                    bmp.Save(outPath, System.Drawing.Imaging.ImageFormat.Png);
                }
                finally
                {
                    if (bmp != null) bmp.Dispose();
                }
                return "";
            });

            long bytes = File.Exists(outPath) ? new FileInfo(outPath).Length : 0;
            AssistantHarness.Report("Captured " + target + " screenshot (" + width + "x" + height + ")");
            return J(new Dictionary<string, object>
            {
                { "ok", File.Exists(outPath) && bytes > 0 },
                { "target", target },
                { "path", outPath },
                { "width", width },
                { "height", height },
                { "bytes", bytes }
            });
        }

        static string UiaInspectTool(Dictionary<string, object> a)
        {
            string hwnd = S(a, "hwnd");
            string proc = S(a, "process");
            string title = S(a, "title");
            int? x = Has(a, "x") ? (int?)I(a, "x", 0) : null;
            int? y = Has(a, "y") ? (int?)I(a, "y", 0) : null;
            int depth = I(a, "depth", 2);
            return J(UiaEngine.Inspect(hwnd, proc, title, x, y, depth));
        }

        static string UiaActionTool(Dictionary<string, object> a)
        {
            string action = S(a, "action");
            string hwnd = S(a, "hwnd");
            string ctrlHwnd = S(a, "controlHwnd");
            int? x = Has(a, "x") ? (int?)I(a, "x", 0) : null;
            int? y = Has(a, "y") ? (int?)I(a, "y", 0) : null;
            string text = Has(a, "text") ? S(a, "text") : null;
            string keys = Has(a, "keys") ? S(a, "keys") : null;
            return J(UiaEngine.PerformAction(action, hwnd, ctrlHwnd, x, y, text, keys));
        }

        static string SessionsSpawnTool(Dictionary<string, object> a)
        {
            return J(SubagentRunner.Spawn(
                S(a, "prompt"),
                S(a, "role"),
                S(a, "cli"),
                S(a, "model"),
                S(a, "parentSessionId"),
                I(a, "depth", 1),
                S(a, "folder")));
        }

        static long L64(Dictionary<string, object> a, string k, long def)
        {
            long v;
            return Has(a, k) && long.TryParse(S(a, k), NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : def;
        }

        static OfficeEdit ResolveOfficeEditor(string path, string expectedKind)
        {
            var dv = App.I != null ? App.I.DocumentsView : null;
            string p = (path ?? "").Trim();

            if (p.Length > 0)
            {
                if (dv != null)
                {
                    var ed = FindEditorIn(dv, p, expectedKind);
                    if (ed != null)
                    {
                        if (!string.Equals(dv.CurrentPath, ed.Path, StringComparison.OrdinalIgnoreCase))
                            dv.SwitchTo(ed.Path);
                        return ed;
                    }
                }
                if (!File.Exists(p)) throw new Exception("File not found: " + p);
                string kind = OfficeEdit.KindOf(p);
                if (!string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("File is " + (kind ?? Path.GetExtension(p)) + ", expected " + expectedKind + ": " + p);
                App.I.OpenDocument(p, true);
                dv = App.I.DocumentsView;
                var opened = dv != null ? dv.EditorFor(p) : null;
                if (opened == null)
                    throw new Exception("Could not open " + Path.GetFileName(p) + " in live " + expectedKind + " Edit mode (check if it is already open in another app). Use office_extract for read-only extraction.");
                return opened;
            }

            if (dv != null && dv.ActiveEditor != null && string.Equals(dv.ActiveEditor.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                return dv.ActiveEditor;

            if (dv != null && !string.IsNullOrEmpty(dv.CurrentPath)
                && string.Equals(OfficeEdit.KindOf(dv.CurrentPath), expectedKind, StringComparison.OrdinalIgnoreCase)
                && File.Exists(dv.CurrentPath))
            {
                App.I.OpenDocument(dv.CurrentPath, true);
                dv = App.I.DocumentsView;
                if (dv != null && dv.ActiveEditor != null && string.Equals(dv.ActiveEditor.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                    return dv.ActiveEditor;
            }

            if (dv != null)
            {
                var matches = new List<OfficeEdit>();
                foreach (var tab in dv.OpenTabs)
                {
                    var e = dv.EditorFor(tab);
                    if (e != null && string.Equals(e.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                        matches.Add(e);
                }
                if (matches.Count == 1) return matches[0];
            }

            throw new Exception("No active " + expectedKind + " document is open in Edit mode. Pass a file path or open one on the Documents page.");
        }

        static OfficeEdit FindEditorIn(DocumentsPage dv, string pathOrName, string expectedKind)
        {
            var exact = dv.EditorFor(pathOrName);
            if (exact != null)
            {
                if (!string.Equals(exact.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Open document is " + exact.Kind + ", expected " + expectedKind + ".");
                return exact;
            }
            var byName = new List<OfficeEdit>();
            foreach (var tab in dv.OpenTabs)
            {
                if (string.Equals(Path.GetFileName(tab), pathOrName, StringComparison.OrdinalIgnoreCase))
                {
                    var e = dv.EditorFor(tab);
                    if (e != null && string.Equals(e.Kind, expectedKind, StringComparison.OrdinalIgnoreCase))
                        byName.Add(e);
                }
            }
            return byName.Count == 1 ? byName[0] : null;
        }

        static List<List<object>> Matrix(Dictionary<string, object> a, string k)
        {
            if (!Has(a, k)) return new List<List<object>>();
            object raw = a[k];
            string s = raw as string;
            if (s != null)
            {
                string trimmed = s.Trim();
                if (trimmed.StartsWith("["))
                {
                    try { raw = Js.DeserializeObject(trimmed); }
                    catch (Exception ex) { throw new Exception("Invalid JSON array for " + k + ": " + ex.Message); }
                }
                else
                {
                    return new List<List<object>> { new List<object> { s } };
                }
            }
            var outer = raw as IEnumerable;
            if (outer == null || raw is string)
                return new List<List<object>> { new List<object> { raw } };

            var rows = new List<List<object>>();
            var flat = new List<object>();
            foreach (var item in outer)
            {
                var inner = item as IEnumerable;
                if (inner != null && !(item is string) && !(item is IDictionary))
                {
                    var row = new List<object>();
                    foreach (var cell in inner) row.Add(cell);
                    rows.Add(row);
                }
                else
                {
                    flat.Add(item);
                }
            }
            if (flat.Count > 0) rows.Add(flat);
            return rows;
        }

        static List<List<string>> StrMatrix(Dictionary<string, object> a, string k)
        {
            var m = Matrix(a, k);
            var outRows = new List<List<string>>(m.Count);
            foreach (var r in m)
            {
                var row = new List<string>(r.Count);
                foreach (var c in r)
                    row.Add(c == null ? "" : Convert.ToString(c, CultureInfo.InvariantCulture));
                outRows.Add(row);
            }
            return outRows;
        }

        static string MailSendSeegTool(Dictionary<string, object> a)
        {
            double maxMb = 3.5;
            if (Has(a, "max_mb")) double.TryParse(S(a, "max_mb"), NumberStyles.Float, CultureInfo.InvariantCulture, out maxMb);
            var inline = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (Has(a, "inline_images"))
            {
                var dict = a["inline_images"] as IDictionary;
                if (dict != null)
                    foreach (DictionaryEntry de in dict)
                        if (de.Key != null && de.Value != null) inline[Convert.ToString(de.Key)] = Convert.ToString(de.Value);
            }
            return J(MailApi.SendSeeg(
                S(a, "to"), S(a, "cc"), S(a, "subject"), S(a, "html"),
                L(a, "attachments"), inline,
                B(a, "send") == true, B(a, "real_recipients") == true,
                maxMb, B(a, "strip_knox_notice") != false, S(a, "url")));
        }

    }
}
