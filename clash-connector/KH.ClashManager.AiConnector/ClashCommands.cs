using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using KH.ClashManager.Core.Detection;
using KH.ClashManager.Core.DetectionRun;
using KH.ClashManager.Core.Navigation;
using KH.ClashManager.Core.Persistence.Production;
using KH.ClashManager.Core.Saving;
using KH.ClashManager.Import.Navisworks;
using KH.ClashManager.Revit2022;
using KH.ClashManager.Revit2022.Detection;
using KH.ClashManager.Revit2022.Navigation;
using KH.ClashManager.Revit2022.Persistence.Production;
using KH.ClashManager.Revit2022.Saving;
using KH.ClashManager.Revit2022.UI;
using KH.ClashManager.UI.Models;
using KH.ClashManager.UI.ViewModels;

namespace KH.ClashManager.AiConnector
{
    /// <summary>
    /// The clash commands the AI can call. Everything goes through KH Clash Manager's own public services, so results are exactly
    /// what its window shows and its own rules apply. Reading, detection runs (in memory), Navisworks import and show/isolate never
    /// write model data. Only clash_update and clash_save_run write, through Clash Manager's SaveService: the KH Elec. add-in asks the user
    /// first (showing exactly what changes), Clash Manager's own "Enable saving" switch must be on, and it checks for conflicts.
    /// Every handler is called on Revit's main thread (API context); answers may come later, from Clash Manager's own events.
    /// </summary>
    internal static class ClashCommands
    {
        const string SourceArg = "source: 'model' (records saved in the model, default), 'run' (last detection run) or 'navisworks' (last imported report)";

        public static IEnumerable<ClashCommand> All()
        {
            yield return Cmd("clash_sources", "Host model and links that can be checked, with the clash categories present in each.", Sources);
            yield return Cmd("clash_run", "Run a clash detection test (in memory, nothing saved). Args: test (name of a saved test) OR name, type hard|clearance, clearance_mm, a {sources[], categories[]}, b {sources[], categories[]}. Sources and categories by name or id.", RunDetection);
            yield return Cmd("clash_tests", "Clash tests saved in the model (KH Clash Manager 'Saved tests'): name, type, sets A and B.", Tests);
            yield return Cmd("clash_save_test", "Save the last clash_run's setup as a reusable test in the model (same name replaces it). Args: name (optional).", SaveTest, DescribeSaveTest);
            yield return Cmd("clash_import_navisworks", "Read a Navisworks clash report (XML) for review. Args: path.", ImportNavisworks);
            yield return Cmd("clash_summary", "Clash counts by status, test, type and discipline pair. Args: " + SourceArg + ", refresh.", Summary);
            yield return Cmd("clash_list", "List clashes with filters. Args: " + SourceArg + ", status, test, discipline, category, search, limit (50), offset.", ListClashes);
            yield return Cmd("clash_show", "Show a clash in the active view. Args: id, source, action select|zoom|isolate|hide|reset (isolate/hide are temporary view modes).", Show);
            yield return Cmd("clash_snapshot", "Save a PNG of the active view framed on a clash (needs a clash saved in the model). Args: id, source.", Snapshot);
            if (WriteExcel != null)
                yield return Cmd("clash_export_excel", "Excel report of clashes in Documents\\KH-Elec\\Exports (works in My Tools buttons). Args: " + SourceArg + ", status, test, discipline, category, search, file_name, title.", ExportExcel);
            yield return Cmd("clash_saving_status", "Whether KH Clash Manager can save to this model: saving switch, model identity, stored records.", SavingStatus);
            yield return Cmd("clash_update", "Change saved clashes (source model): status Active|Reviewed|Approved|Resolved, assigned_to, priority none|low|medium|high, comment (appended). Args: ids[].", Update, DescribeUpdate);
            yield return Cmd("clash_save_preview", "What saving the last clash_run to the model would do (creates, updates, decisions). Args: rebaseline, resolve_deleted. Returns preview_hash.", PreviewSave);
            yield return Cmd("clash_save_run", "Save the last clash_run to the model exactly as previewed. Args: preview_hash (from clash_save_preview).", SaveRun, DescribeSaveRun);
        }

        static ClashCommand Cmd(string name, string description, Action<UIApplication, IDictionary<string, object>, Action<object>, Action<string>> handler,
                                Func<IDictionary<string, object>, string> describe = null)
            => new ClashCommand
            {
                Name = name,
                Description = description,
                Modifies = describe != null,
                Describe = describe == null ? null : (Func<IDictionary<string, object>, string>)(args =>
                {
                    var text = describe(args ?? new Dictionary<string, object>());
                    return SaveSvc().SavingEnabled ? text : text + "\n(Saving is OFF in KH Clash Manager, so this will be refused. Enable saving in its window first.)";
                }),
                Handler = (app, args, done, fail) =>
                {
                    try { handler(app, args ?? new Dictionary<string, object>(), done, fail); }
                    catch (ArgumentException ex) { fail(ex.Message); }
                    catch (InvalidOperationException ex) { fail(ex.Message); }
                },
            };

        // ================================================================ state

        /// <summary>Last lists per document and source. Imports finish on a worker thread, so access is locked.</summary>
        static readonly object Lock = new object();
        static readonly Dictionary<string, Dictionary<string, List<ClashItem>>> Lists = new Dictionary<string, Dictionary<string, List<ClashItem>>>();
        static readonly Dictionary<string, string> Prefix = new Dictionary<string, string> { ["model"] = "M-", ["run"] = "R-", ["navisworks"] = "N-" };

        /// <summary>Shared by detection and saving: SaveService saves runs it finds here (only runs with a trusted model key are kept).</summary>
        static readonly DetectionRunStore Runs = new DetectionRunStore();
        static readonly Dictionary<string, (string RunId, string Test)> LastRun = new Dictionary<string, (string, string)>();
        static readonly Dictionary<string, DetectionRequest> LastRequest = new Dictionary<string, DetectionRequest>();
        static DetectionRequest _lastRequestAnyModel;   // for the confirmation text only
        static readonly Dictionary<string, (string RunId, string Hash, string Summary, bool Rebaseline, bool ResolveDeleted)> LastPreview =
            new Dictionary<string, (string, string, string, bool, bool)>();

        static DetectionService _detection;
        static SaveService _save;
        static ElementNavigatorService _navigator;
        static Document _navigatorDoc;

        static Document ActiveDocument(UIApplication app)
        {
            var doc = app.ActiveUIDocument?.Document;
            if (doc == null || doc.IsFamilyDocument) throw new InvalidOperationException("Open a project model in Revit first.");
            return doc;
        }

        static string DocKey(Document doc) => string.IsNullOrEmpty(doc.PathName) ? "unsaved:" + doc.Title : doc.PathName;

        static void Store(string docKey, string source, List<ClashItem> items)
        {
            lock (Lock)
            {
                if (!Lists.TryGetValue(docKey, out var bySource)) Lists[docKey] = bySource = new Dictionary<string, List<ClashItem>>();
                bySource[source] = items;
            }
        }

        static List<ClashItem> Stored(string docKey, string source)
        {
            lock (Lock) return Lists.TryGetValue(docKey, out var s) && s.TryGetValue(source, out var l) ? l : null;
        }

        static string SourceOf(IDictionary<string, object> args)
        {
            var s = (Str(args, "source") ?? "model").Trim().ToLowerInvariant();
            if (s == "detection" || s == "detect") s = "run";
            if (s == "nwd" || s == "nw" || s == "xml") s = "navisworks";
            if (!Prefix.ContainsKey(s)) throw new ArgumentException("source must be 'model', 'run' or 'navisworks'.");
            return s;
        }

        /// <summary>The list for a source; 'model' is read from the model the first time (or on refresh).</summary>
        static List<ClashItem> Items(UIApplication app, IDictionary<string, object> args, out string source)
        {
            var doc = ActiveDocument(app);
            source = SourceOf(args);
            var key = DocKey(doc);
            var items = Stored(key, source);
            if (source == "model" && (items == null || Bool(args, "refresh")))
            {
                var mapped = ProductionRecordMapper.Map(ProductionSnapshotService.Capture(new DocumentTarget(app, doc), doc, CancellationToken.None, TimeSpan.FromSeconds(60)));
                if (mapped.ModelErrors.Count > 0 && mapped.Clashes.Count == 0)
                    throw new InvalidOperationException("KH Clash Manager could not read the clash records: " + string.Join("; ", mapped.ModelErrors));
                items = mapped.Clashes.Select(c => c.Item).ToList();
                Store(key, source, items);
            }
            if (items == null)
                throw new InvalidOperationException(source == "run" ? "No detection run yet in this session. Use clash_run first." : "No Navisworks report imported yet. Use clash_import_navisworks first.");
            return items;
        }

        static string Handle(string source, int index) => Prefix[source] + (index + 1).ToString("0000", CultureInfo.InvariantCulture);

        static ClashItem Find(List<ClashItem> items, string source, string id, out int index)
        {
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("id is required (the id from clash_list, e.g. " + Handle(source, 0) + ").");
            id = id.Trim();
            for (index = 0; index < items.Count; index++)
            {
                var c = items[index];
                if (string.Equals(Handle(source, index), id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(c.ClashKey, id, StringComparison.Ordinal)
                    || string.Equals(c.Id, id, StringComparison.Ordinal)) return c;
            }
            throw new ArgumentException("No clash '" + id + "' in the " + source + " list. Use clash_list to see the ids.");
        }

        // ============================================================== sources

        static DetectionService DetectionSvc() => _detection ?? (_detection = DetectionService.Create(Runs));

        static SaveService SaveSvc() => _save ?? (_save = SaveService.Create(Runs));

        /// <summary>After a write the stored list is out of date: the next read re-reads the model.</summary>
        static void Invalidate(string docKey)
        {
            lock (Lock) if (Lists.TryGetValue(docKey, out var s)) s.Remove("model");
        }

        static void Sources(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            ActiveDocument(app);
            DetectionSvc().RequestSources(cat =>
            {
                if (cat.HasError) { fail(cat.Error); return; }
                done(new
                {
                    document = cat.DocumentTitle,
                    sources = cat.Sources.Select(s => new
                    {
                        id = s.Id,
                        name = s.Name,
                        host = s.IsHost,
                        loaded = s.IsLoaded,
                        categories = s.Categories.Select(DetectionCategories.Label).ToList(),
                        note = s.Note.Length > 0 ? s.Note : null,
                    }).ToList(),
                    notes = cat.Notes,
                    all_categories = DetectionCategories.Curated.Select(p => p.Value).ToList(),
                });
            });
        }

        // ================================================================== run

        static void RunDetection(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var key = DocKey(doc);
            var service = DetectionSvc();

            var savedName = Str(args, "test");
            if (savedName != null)
            {
                SaveSvc().ListTests(saved =>
                {
                    try
                    {
                        if (saved.Error.Length > 0) { fail("Saved tests could not be read: " + saved.Error); return; }
                        var def = saved.Tests.FirstOrDefault(t => t.Id == savedName)
                                  ?? saved.Tests.FirstOrDefault(t => t.Name.Equals(savedName.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (def == null)
                        {
                            fail("No saved test '" + savedName + "'. Saved tests: " + (saved.Tests.Count == 0 ? "none" : string.Join(", ", saved.Tests.Select(t => t.Name))));
                            return;
                        }
                        StartRun(service, def.ToRequest(), key, done, fail);
                    }
                    catch (Exception ex) { fail(ex.Message); }
                });
                return;
            }

            var name = Str(args, "name") ?? "AI clash test";
            var typeText = (Str(args, "type") ?? "hard").Trim().ToLowerInvariant();
            if (typeText != "hard" && typeText != "clearance") throw new ArgumentException("type must be 'hard' or 'clearance'.");
            var type = typeText == "clearance" ? ClashType.Clearance : ClashType.Hard;
            var clearance = type == ClashType.Clearance ? Dbl(args, "clearance_mm", 0) : 0;
            if (type == ClashType.Clearance && (clearance <= 0 || clearance > DetectionRunInfo.MaxClearanceMm))
                throw new ArgumentException("clearance_mm must be more than 0 and at most " + DetectionRunInfo.MaxClearanceMm + " mm.");
            var a = Obj(args, "a") ?? throw new ArgumentException("a is required: {sources: [...], categories: [...]}, or give test (a saved test name).");
            var b = Obj(args, "b") ?? throw new ArgumentException("b is required: {sources: [...], categories: [...]}, or give test (a saved test name).");

            service.RequestSources(cat =>
            {
                try
                {
                    if (cat.HasError) { fail(cat.Error); return; }
                    StartRun(service, new DetectionRequest(name, type, clearance, Set(cat, a, "a"), Set(cat, b, "b")), key, done, fail);
                }
                catch (Exception ex) { fail(ex.Message); }
            });
        }

        static void StartRun(DetectionService service, DetectionRequest request, string key, Action<object> done, Action<string> fail)
        {
            service.Run(request, null, outcome =>
            {
                try
                {
                    if (outcome.Status != DetectionRunStatus.Completed) { fail("Clash run " + outcome.Status.ToString().ToLowerInvariant() + ": " + outcome.Message); return; }
                    var items = DetectionSessionAdapter.Build(outcome, DateTime.UtcNow);
                    Store(key, "run", items);
                    lock (Lock)
                    {
                        LastRun[key] = (outcome.RunId, request.TestName);
                        LastRequest[key] = request;
                        _lastRequestAnyModel = request;
                        LastPreview.Remove(key);
                    }
                    done(new
                    {
                        test = request.TestName,
                        type = request.TypeText,
                        complete = outcome.IsComplete,
                        verification = outcome.Verification,
                        verification_reasons = outcome.VerificationReasons,
                        elements_a = outcome.ElementsA,
                        elements_b = outcome.ElementsB,
                        clashes = items.Count,
                        seconds = Math.Round(outcome.Elapsed.TotalSeconds, 1),
                        notes = outcome.Notes,
                        warning = outcome.IsComplete ? null : "The run is incomplete: pairs that were not checked are NOT clash-free.",
                        saved = false,
                        can_be_saved = outcome.HostKeyTrusted,
                        next = outcome.HostKeyTrusted
                            ? "Use clash_summary / clash_list with source 'run'. To keep the clashes: clash_save_preview, then clash_save_run. To reuse the setup: clash_save_test."
                            : "Use clash_summary / clash_list with source 'run'. This model is not set up in KH Clash Manager, so the run cannot be saved until it is (Set up model in its window).",
                    });
                }
                catch (Exception ex) { fail(ex.Message); }
            });
        }

        // ========================================================= saved tests

        static void Tests(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            ActiveDocument(app);
            SaveSvc().ListTests(saved =>
            {
                if (saved.Error.Length > 0) { fail("Saved tests could not be read: " + saved.Error); return; }
                // Show link names instead of instance ids where the link is still in the model.
                DetectionSvc().RequestSources(cat =>
                {
                    string SourceName(string id) => cat.HasError ? id : cat.Sources.FirstOrDefault(x => x.Id == id)?.Name ?? (id + " (not in the model now)");
                    object SetOf(DetectionSetSpec set) => set == null ? null : new
                    {
                        sources = set.SourceIds.Select(SourceName).ToList(),
                        categories = set.Categories.Select(DetectionCategories.Label).ToList(),
                    };
                    done(new
                    {
                        tests = saved.Tests.Select(t => new
                        {
                            name = t.Name,
                            type = t.Type == ClashType.Clearance ? "Clearance " + t.ClearanceMm.ToString("0.###", CultureInfo.InvariantCulture) + " mm" : "Hard",
                            a = SetOf(t.SetA),
                            b = SetOf(t.SetB),
                            created = NullIfEmpty(t.CreatedUtc),
                            created_by = NullIfEmpty(t.CreatedBy),
                        }).ToList(),
                        problems = saved.Problems,
                        next = "Run one with clash_run {test: name}.",
                    });
                });
            });
        }

        static string SetText(DetectionSetSpec set) =>
            set == null ? "?" : string.Join(", ", set.Categories.Select(DetectionCategories.Label)) + " (" + set.SourceIds.Count + " source(s))";

        static string DescribeSaveTest(IDictionary<string, object> args)
        {
            DetectionRequest r;
            lock (Lock) r = _lastRequestAnyModel;
            if (r == null) return "Save a clash test in the model (there is no clash run yet: it will be refused).";
            var name = Str(args, "name") ?? r.TestName;
            return "Save clash test '" + name + "' in the model (" + r.TypeText + "; A: " + SetText(r.SetA) + "; B: " + SetText(r.SetB) + "). A saved test with the same name is replaced.";
        }

        static void SaveTest(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var key = DocKey(doc);
            DetectionRequest last;
            lock (Lock) if (!LastRequest.TryGetValue(key, out last)) throw new InvalidOperationException("No clash_run in this session for this model yet: run the test first, then save it.");
            var name = (Str(args, "name") ?? last.TestName).Trim();
            if (name.Length == 0 || name.Length > 100) throw new ArgumentException("name must be 1–100 characters.");
            var request = new DetectionRequest(name, last.Type, last.ClearanceMm, last.SetA, last.SetB);
            var user = doc.Application.Username ?? "";
            var svc = SaveSvc();
            if (!svc.SavingEnabled) throw new InvalidOperationException(SaveMessages.SavingOff);

            svc.ListTests(saved =>
            {
                try
                {
                    if (saved.Error.Length > 0) { fail("Saved tests could not be read: " + saved.Error); return; }
                    var existing = saved.Tests.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    var id = existing != null && Guid.TryParse(existing.Id, out var g) ? g : Guid.NewGuid();
                    var def = TestDefinition.FromRequest(request, id, DateTime.UtcNow, user);
                    var problems = TestDefinitionCodec.Validate(def);
                    if (problems.Count > 0) { fail("The test cannot be saved: " + string.Join("; ", problems)); return; }
                    svc.SaveTest(def, o =>
                    {
                        if (o.Status != SaveStatus.Saved && o.Status != SaveStatus.NothingToSave) { fail(o.Message + (o.Details.Count > 0 ? " " + string.Join("; ", o.Details.Take(5)) : "")); return; }
                        done(new { test = name, replaced = existing != null, message = o.Message, next = "Run it any time with clash_run {test: '" + name + "'}." });
                    });
                }
                catch (Exception ex) { fail(ex.Message); }
            });
        }

        /// <summary>Resolve a set {sources, categories} against the model's sources, by id or name (case-insensitive).</summary>
        static DetectionSetSpec Set(DetectionSourceCatalog cat, IDictionary<string, object> spec, string label)
        {
            var sourceNames = StrList(spec, "sources");
            if (sourceNames.Count == 0) sourceNames.Add(DetectionRunInfo.HostSourceId);
            var ids = new List<string>();
            foreach (var n in sourceNames)
            {
                var s = cat.Sources.FirstOrDefault(x => x.Id == n)
                        ?? (n.Equals("host", StringComparison.OrdinalIgnoreCase) ? cat.Sources.FirstOrDefault(x => x.IsHost) : null)
                        ?? cat.Sources.FirstOrDefault(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase))
                        ?? OneMatch(cat.Sources.Where(x => x.Name.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0).ToList(), n, label);
                if (s == null) throw new ArgumentException(label + ": no source '" + n + "'. Use clash_sources to see the names.");
                if (!s.IsLoaded) throw new ArgumentException(label + ": the link '" + s.Name + "' is not loaded.");
                ids.Add(s.Id);
            }

            var cats = new List<string>();
            foreach (var c in StrList(spec, "categories"))
            {
                var hit = DetectionCategories.Curated.FirstOrDefault(p => p.Key.Equals(c, StringComparison.OrdinalIgnoreCase)
                                                                       || p.Value.Equals(c, StringComparison.OrdinalIgnoreCase)
                                                                       || ("OST_" + c).Equals(p.Key, StringComparison.OrdinalIgnoreCase));
                if (hit.Key == null) throw new ArgumentException(label + ": category '" + c + "' is not supported. Supported: " + string.Join(", ", DetectionCategories.Curated.Select(p => p.Value)));
                cats.Add(hit.Key);
            }
            if (cats.Count == 0) throw new ArgumentException(label + ": give at least one category, e.g. 'Ducts' or 'Structural Framing'.");
            return new DetectionSetSpec(ids, cats);
        }

        static DetectionSource OneMatch(List<DetectionSource> matches, string n, string label)
        {
            if (matches.Count > 1) throw new ArgumentException(label + ": '" + n + "' matches " + string.Join(", ", matches.Select(m => m.Name)) + ". Be more specific.");
            return matches.FirstOrDefault();
        }

        // ============================================================ navisworks

        static void ImportNavisworks(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var key = DocKey(doc);
            var path = Str(args, "path");
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path is required (the Navisworks clash report .xml).");
            path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
            if (!File.Exists(path)) throw new ArgumentException("File not found: " + path);

            // Reading can take a while for big reports: keep Revit free.
            Task.Run(() =>
            {
                try
                {
                    var report = NavisworksReportReader.Read(path);
                    if (report.Status != ReportStatus.Ok) { fail("The report could not be read (" + report.Status + "): " + report.StatusMessage); return; }
                    var items = NavisworksSessionAdapter.Build(report);
                    Store(key, "navisworks", items);
                    done(new
                    {
                        file = Path.GetFileName(path),
                        tests = report.Tests.Count,
                        clashes = items.Count,
                        warnings = report.Diagnostics.Count(d => d.Severity != DiagnosticSeverity.Info),
                        first_warnings = report.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Info).Take(5).Select(d => d.Message).ToList(),
                        note = "Navisworks elements are matched to Revit by element id and source file when you show them.",
                    });
                }
                catch (Exception ex) { fail("Reading the report failed: " + ex.Message); }
            });
        }

        // ============================================================== summary

        static void Summary(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var items = Items(app, args, out var source);
            object Top(Func<ClashItem, string> by) => items.GroupBy(c => by(c) ?? "")
                .Select(g => new { name = g.Key.Length > 0 ? g.Key : "(none)", count = g.Count() })
                .OrderByDescending(g => g.count).Take(25).ToList();
            done(new
            {
                source,
                total = items.Count,
                by_status = Top(c => c.StatusText),
                by_test = Top(c => c.TestName),
                by_type = Top(c => c.ClashType),
                by_discipline = Top(c => Pair(c.ElementA?.Discipline, c.ElementB?.Discipline)),
                by_category = Top(c => Pair(c.ElementA?.Category, c.ElementB?.Category)),
            });
        }

        static string Pair(string a, string b)
        {
            a = string.IsNullOrEmpty(a) ? "?" : a; b = string.IsNullOrEmpty(b) ? "?" : b;
            return string.CompareOrdinal(a, b) <= 0 ? a + " × " + b : b + " × " + a;
        }

        // ================================================================= list

        static void ListClashes(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var items = Items(app, args, out var source);
            var limit = Math.Max(1, Math.Min(500, Int(args, "limit", 50)));
            var offset = Math.Max(0, Int(args, "offset", 0));
            var hits = Filter(items, args);

            done(new
            {
                source,
                total = items.Count,
                matching = hits.Count,
                offset,
                returned = Math.Max(0, Math.Min(limit, hits.Count - offset)),
                clashes = hits.Skip(offset).Take(limit).Select(x => Row(x.c, source, x.i)).ToList(),
            });
        }

        /// <summary>Clashes matching status / test / discipline / category / search (any may be missing), with their list index.</summary>
        static List<(ClashItem c, int i)> Filter(List<ClashItem> items, IDictionary<string, object> args)
        {
            var status = Str(args, "status");
            var test = Str(args, "test");
            var discipline = Str(args, "discipline");
            var category = Str(args, "category");
            var search = Str(args, "search");
            bool Has(string value, string part) => part == null || (value ?? "").IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
            return items.Select((c, i) => (c, i)).Where(x =>
                    (status == null || string.Equals(x.c.StatusText, status, StringComparison.OrdinalIgnoreCase))
                    && Has(x.c.TestName, test)
                    && (discipline == null || Has(x.c.ElementA?.Discipline, discipline) || Has(x.c.ElementB?.Discipline, discipline))
                    && (category == null || Has(x.c.ElementA?.Category, category) || Has(x.c.ElementB?.Category, category))
                    && (search == null || Has(x.c.Description, search) || Has(x.c.Comments, search) || Has(x.c.AssignedTo, search)
                        || Has(x.c.ElementA?.Name, search) || Has(x.c.ElementB?.Name, search)))
                .ToList();
        }

        // ================================================================ excel

        /// <summary>KH Elec.'s Excel writer (set at registration when available): file name, title, columns, rows → path.</summary>
        internal static Func<string, string, IList<string>, IEnumerable<IList<object>>, string> WriteExcel;

        static readonly string[] ExcelColumns =
        {
            "ID", "Status", "Test", "Type", "Distance",
            "A Category", "A Element", "A ID", "A Discipline", "A Source",
            "B Category", "B Element", "B ID", "B Discipline", "B Source",
            "Assigned to", "Priority", "Description", "Comments", "Clash key",
        };

        static void ExportExcel(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var items = Items(app, args, out var source);
            var hits = Filter(items, args);
            var title = Str(args, "title") ?? "KH Clash Manager - " + source + " clashes";
            var fileName = Str(args, "file_name") ?? "clash-report-" + source + "-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
            var rows = hits.Select(x => (IList<object>)new object[]
            {
                Handle(source, x.i), x.c.StatusText, NullIfEmpty(x.c.TestName), x.c.ClashType, NullIfEmpty(x.c.DistanceText),
                x.c.ElementA?.Category, x.c.ElementA?.Name, x.c.ElementA != null && x.c.ElementA.HasElementId ? (object)x.c.ElementA.ElementId : null, x.c.ElementA?.Discipline, x.c.ElementA?.SourceText,
                x.c.ElementB?.Category, x.c.ElementB?.Name, x.c.ElementB != null && x.c.ElementB.HasElementId ? (object)x.c.ElementB.ElementId : null, x.c.ElementB?.Discipline, x.c.ElementB?.SourceText,
                NullIfEmpty(x.c.AssignedTo), x.c.Priority > 0 ? PriorityNames[Math.Min(3, x.c.Priority)] : null,
                NullIfEmpty(x.c.Description), NullIfEmpty(x.c.Comments), x.c.SessionOnlyKey ? null : NullIfEmpty(x.c.ClashKey),
            }).ToList();
            var path = WriteExcel(fileName, title + " (" + hits.Count + " of " + items.Count + ")", ExcelColumns, rows);
            done(new { path, clashes = hits.Count, total = items.Count, source });
        }

        static object Row(ClashItem c, string source, int index) => new
        {
            id = Handle(source, index),
            clash_key = c.SessionOnlyKey ? null : NullIfEmpty(c.ClashKey),
            status = c.StatusText,
            test = NullIfEmpty(c.TestName),
            type = c.ClashType,
            clearance_mm = c.ClearanceMm > 0 ? (double?)c.ClearanceMm : null,
            distance = NullIfEmpty(c.DistanceText),
            a = Part(c.ElementA),
            b = Part(c.ElementB),
            assigned_to = NullIfEmpty(c.AssignedTo),
            priority = c.Priority > 0 ? new[] { "", "Low", "Medium", "High" }[Math.Min(3, c.Priority)] : null,
            description = NullIfEmpty(c.Description),
            comments = Trim(c.Comments, 300),
        };

        static object Part(ElementInfo e) => e == null ? null : new
        {
            name = e.Name,
            category = e.Category,
            discipline = e.Discipline,
            element_id = e.HasElementId ? (long?)e.ElementId : null,
            source = e.SourceText,
        };

        // ========================================================== show / snap

        static ElementNavigatorService Navigator(UIApplication app, Document doc)
        {
            if (_navigator == null || _navigatorDoc == null || !_navigatorDoc.IsValidObject || !_navigatorDoc.Equals(doc))
            {
                _navigator = ElementNavigatorService.Create(new DocumentTarget(app, doc));
                _navigatorDoc = doc;
            }
            return _navigator;
        }

        static void Show(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var actionText = (Str(args, "action") ?? "zoom").Trim().ToLowerInvariant();
            NavigationOperation op;
            switch (actionText)
            {
                case "select": op = NavigationOperation.Select; break;
                case "zoom": case "show": op = NavigationOperation.Zoom; break;
                case "isolate": op = NavigationOperation.Isolate; break;
                case "hide": op = NavigationOperation.Hide; break;
                case "reset": op = NavigationOperation.Reset; break;
                default: throw new ArgumentException("action must be select, zoom, isolate, hide or reset.");
            }

            NavigationRequest request;
            string id = null;
            if (op == NavigationOperation.Reset) request = new NavigationRequest(op, new ElementTarget[0]);
            else
            {
                var items = Items(app, args, out var source);
                var clash = Find(items, source, Str(args, "id"), out var index);
                id = Handle(source, index);
                request = new NavigationRequest(op, ClashManagerViewModel.Targets(clash));   // ArgumentException when nothing can be found
            }

            Navigator(app, doc).Request(request, r =>
            {
                if (r == null) { fail("Revit did not report a result."); return; }
                if (!r.Succeeded) { fail(r.Message); return; }
                done(new { id, action = actionText, found = r.Resolved, not_found = r.Unresolved, message = r.Message });
            });
        }

        static void Snapshot(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var items = Items(app, args, out var source);
            var clash = Find(items, source, Str(args, "id"), out var index);
            if (string.IsNullOrEmpty(clash.ClashKey) || clash.SessionOnlyKey)
                throw new ArgumentException("Snapshots need a clash saved in the model (source 'model'). Save the run from the KH Clash Manager window first.");
            var navigator = Navigator(app, doc);
            if (!navigator.Available) throw new InvalidOperationException(navigator.UnavailableReason);

            navigator.Capture(new SnapshotRequest(clash.ClashKey, ClashManagerViewModel.Targets(clash)), r =>
            {
                if (r == null) { fail("Revit did not report a result."); return; }
                if (!r.Succeeded) { fail(r.Message); return; }
                done(new { id = Handle(source, index), clash_key = clash.ClashKey, path = r.Path });
            });
        }

        // =============================================================== saving

        static void SavingStatus(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            ActiveDocument(app);
            var svc = SaveSvc();
            svc.ModelStatus(m => done(new
            {
                document = m.DocumentTitle,
                saving_enabled = svc.SavingEnabled,
                model_identity = m.State,
                model_set_up = m.Trusted,
                detail = NullIfEmpty(m.Detail),
                stored_clashes = m.ClashRecords,
                note = svc.SavingEnabled ? null : SaveMessages.SavingOff,
            }));
        }

        static readonly string[] PriorityNames = { "none", "low", "medium", "high" };

        static string StatusArg(IDictionary<string, object> args)
        {
            var s = Str(args, "status");
            if (s == null) return null;
            var canonical = ClashStatus.All.FirstOrDefault(v => v.Equals(s.Trim(), StringComparison.OrdinalIgnoreCase));
            if (canonical == null || !ClashStatus.CanUserSet(canonical))
                throw new ArgumentException("status must be Active, Reviewed, Approved or Resolved (New is only set when a clash is created).");
            return canonical;
        }

        static int? PriorityArg(IDictionary<string, object> args)
        {
            var p = Str(args, "priority");
            if (p == null) return null;
            p = p.Trim().ToLowerInvariant();
            var i = Array.IndexOf(PriorityNames, p);
            if (i < 0 && int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= 0 && n <= 3) i = n;
            if (i < 0) throw new ArgumentException("priority must be none, low, medium or high.");
            return i;
        }

        static List<string> IdsArg(IDictionary<string, object> args)
        {
            var ids = StrList(args, "ids");
            var one = Str(args, "id");
            if (one != null) ids.Add(one);
            ids = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.Count == 0) throw new ArgumentException("ids is required (from clash_list with source 'model').");
            if (ids.Count > 500) throw new ArgumentException("At most 500 clashes per update.");
            return ids;
        }

        static string DescribeUpdate(IDictionary<string, object> args)
        {
            var changes = new List<string>();
            var status = Str(args, "status"); if (status != null) changes.Add("status → " + status);
            var who = Str(args, "assigned_to"); if (who != null) changes.Add("assign to " + who);
            var pr = Str(args, "priority"); if (pr != null) changes.Add("priority → " + pr);
            var comment = Str(args, "comment"); if (comment != null) changes.Add("add comment \"" + Trim(comment, 120) + "\"");
            var ids = StrList(args, "ids"); var one = Str(args, "id"); if (one != null) ids.Add(one);
            var shown = string.Join(", ", ids.Take(8)) + (ids.Count > 8 ? " … (+" + (ids.Count - 8) + ")" : "");
            return "Change " + ids.Count + " saved clash(es) " + shown + ": " + (changes.Count == 0 ? "nothing" : string.Join(", ", changes));
        }

        static void Update(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var key = DocKey(doc);
            var status = StatusArg(args);
            var priority = PriorityArg(args);
            var assigned = Str(args, "assigned_to");
            var comment = Str(args, "comment");
            if (status == null && priority == null && assigned == null && comment == null)
                throw new ArgumentException("Nothing to change: give status, assigned_to, priority or comment.");
            var svc = SaveSvc();
            if (!svc.SavingEnabled) throw new InvalidOperationException(SaveMessages.SavingOff);

            // Always edit the records as they are now, never a stale copy.
            var refresh = new Dictionary<string, object>(args, StringComparer.OrdinalIgnoreCase) { ["source"] = "model", ["refresh"] = true };
            var items = Items(app, refresh, out _);
            var edits = new List<EditItem>();
            var refused = new List<string>();
            foreach (var id in IdsArg(args))
            {
                var c = Find(items, "model", id, out var index);
                var handle = Handle("model", index);
                if (!c.IsModelRecord || !c.IsEditable) { refused.Add(handle + " (read-only: historical, duplicate or not readable)"); continue; }
                if (status != null && c.Status == status && priority == null && assigned == null && comment == null) { refused.Add(handle + " (already " + status + ")"); continue; }
                edits.Add(new EditItem
                {
                    StorageUniqueId = c.StorageUniqueId,
                    ClashKey = c.ClashKey,
                    BaseUpdatedUtc = c.UpdatedRaw,
                    NewStatus = status != null && c.Status != status ? status : null,
                    NewAssignedTo = assigned,
                    NewPriority = priority,
                    NewComments = comment == null ? null : (string.IsNullOrEmpty(c.Comments) ? comment : c.Comments + Environment.NewLine + comment),
                });
            }
            if (edits.Count == 0) throw new InvalidOperationException("Nothing was changed: " + string.Join("; ", refused));

            svc.SaveEdits(new EditBatch { Items = edits }, o =>
            {
                Invalidate(key);
                if (o.Status != SaveStatus.Saved) { fail(o.Message + (o.Details.Count > 0 ? " " + string.Join("; ", o.Details.Take(5)) : "")); return; }
                done(new { changed = edits.Count, skipped = refused, verified = o.Verified, message = o.Message });
            });
        }

        static void PreviewSave(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var key = DocKey(doc);
            (string RunId, string Test) run;
            lock (Lock) if (!LastRun.TryGetValue(key, out run)) throw new InvalidOperationException("No clash_run in this session for this model yet.");
            var rebaseline = Bool(args, "rebaseline");
            var resolveDeleted = Bool(args, "resolve_deleted");
            SaveSvc().Preview(run.RunId, rebaseline, resolveDeleted, p =>
            {
                if (!p.CanSave) { lock (Lock) LastPreview.Remove(key); fail(p.BlockReason.Length > 0 ? p.BlockReason : "This run cannot be saved."); return; }
                lock (Lock) LastPreview[key] = (run.RunId, p.PreviewHash, p.SummaryText, rebaseline, resolveDeleted);
                done(new
                {
                    test = run.Test,
                    summary = p.SummaryText,
                    creates = p.Creates, updates = p.Updates, to_active = p.ToActive, to_resolved = p.ToResolved,
                    need_your_decision = p.NeedDecision, unchanged = p.Unchanged, skipped = p.Skipped,
                    can_rebaseline = p.Rebaselinable, can_resolve_deleted = p.ResolvableDeleted,
                    notes = p.Notes,
                    changes = p.Items.Where(i => i.Kind != SavePreviewKind.Unchanged).Take(30)
                        .Select(i => new { kind = i.Kind.ToString(), clash_key = i.ClashKey, from = NullIfEmpty(i.FromStatus), to = NullIfEmpty(i.ToStatus), reason = NullIfEmpty(i.Reason) }).ToList(),
                    preview_hash = p.PreviewHash,
                    next = "Tell the user the summary; if they agree call clash_save_run with this preview_hash (Revit asks them to confirm too).",
                });
            });
        }

        static string DescribeSaveRun(IDictionary<string, object> args)
        {
            var hash = Str(args, "preview_hash");
            lock (Lock)
            {
                var p = LastPreview.Values.FirstOrDefault(x => x.Hash == hash);
                var test = LastRun.Values.FirstOrDefault(x => x.RunId == p.RunId).Test;
                return p.Hash == null ? "Save a clash run to the model (no matching preview: it will be refused)."
                                      : "Save clash test '" + test + "' to the model: " + p.Summary;
            }
        }

        static void SaveRun(UIApplication app, IDictionary<string, object> args, Action<object> done, Action<string> fail)
        {
            var doc = ActiveDocument(app);
            var key = DocKey(doc);
            var hash = Str(args, "preview_hash") ?? throw new ArgumentException("preview_hash is required (from clash_save_preview).");
            (string RunId, string Hash, string Summary, bool Rebaseline, bool ResolveDeleted) p;
            lock (Lock)
                if (!LastPreview.TryGetValue(key, out p) || p.Hash != hash)
                    throw new InvalidOperationException("That preview is not the latest one for this model. Call clash_save_preview again.");
            var svc = SaveSvc();
            if (!svc.SavingEnabled) throw new InvalidOperationException(SaveMessages.SavingOff);
            svc.Save(p.RunId, p.Hash, p.Rebaseline, p.ResolveDeleted, o =>
            {
                Invalidate(key);
                lock (Lock) LastPreview.Remove(key);
                if (o.Status != SaveStatus.Saved && o.Status != SaveStatus.NothingToSave) { fail(o.Message + (o.Details.Count > 0 ? " " + string.Join("; ", o.Details.Take(5)) : "")); return; }
                done(new { status = o.Status.ToString(), created = o.Created, updated = o.Updated, verified = o.Verified, message = o.Message });
            });
        }

        // ================================================================= args

        static string Str(IDictionary<string, object> a, string k) =>
            a.TryGetValue(k, out var v) && v != null && !(v is string s && s.Trim().Length == 0) ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

        static bool Bool(IDictionary<string, object> a, string k) => a.TryGetValue(k, out var v) && v is bool b && b;

        static int Int(IDictionary<string, object> a, string k, int fallback)
        {
            if (!a.TryGetValue(k, out var v) || v == null) return fallback;
            try { return Convert.ToInt32(v, CultureInfo.InvariantCulture); }
            catch (Exception) { throw new ArgumentException(k + " must be a whole number."); }
        }

        static double Dbl(IDictionary<string, object> a, string k, double fallback)
        {
            if (!a.TryGetValue(k, out var v) || v == null) return fallback;
            try { return Convert.ToDouble(v, CultureInfo.InvariantCulture); }
            catch (Exception) { throw new ArgumentException(k + " must be a number."); }
        }

        static IDictionary<string, object> Obj(IDictionary<string, object> a, string k) =>
            a.TryGetValue(k, out var v) ? v as IDictionary<string, object> : null;

        static List<string> StrList(IDictionary<string, object> a, string k)
        {
            if (!a.TryGetValue(k, out var v) || v == null) return new List<string>();
            if (v is string s) return s.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            if (v is IEnumerable<object> list) return list.Where(x => x != null).Select(x => Convert.ToString(x, CultureInfo.InvariantCulture).Trim()).Where(x => x.Length > 0).ToList();
            throw new ArgumentException(k + " must be a list of names.");
        }

        static string NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

        static string Trim(string s, int max) => string.IsNullOrEmpty(s) ? null : s.Length <= max ? s : s.Substring(0, max) + "…";
    }
}
