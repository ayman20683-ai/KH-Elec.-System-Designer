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
using KH.ClashManager.Import.Navisworks;
using KH.ClashManager.Revit2022;
using KH.ClashManager.Revit2022.Detection;
using KH.ClashManager.Revit2022.Navigation;
using KH.ClashManager.Revit2022.Persistence.Production;
using KH.ClashManager.Revit2022.UI;
using KH.ClashManager.UI.Models;
using KH.ClashManager.UI.ViewModels;

namespace KH.ClashManager.AiConnector
{
    /// <summary>
    /// The clash commands the AI can call. Everything goes through KH Clash Manager's own public services, so results are exactly
    /// what its window shows. Nothing here writes clash records or model data: the stored records are only read, detection runs
    /// are in memory, Navisworks reports are only read, and show/isolate only change the active view (temporary view mode).
    /// Every handler is called on Revit's main thread (API context); answers may come later, from Clash Manager's own events.
    /// </summary>
    internal static class ClashCommands
    {
        const string SourceArg = "source: 'model' (records saved in the model, default), 'run' (last detection run) or 'navisworks' (last imported report)";

        public static IEnumerable<ClashCommand> All()
        {
            yield return Cmd("clash_sources", "Host model and links that can be checked, with the clash categories present in each.", Sources);
            yield return Cmd("clash_run", "Run a clash detection test (in memory, nothing saved). Args: name, type hard|clearance, clearance_mm, a {sources[], categories[]}, b {sources[], categories[]}. Sources and categories by name or id.", RunDetection);
            yield return Cmd("clash_import_navisworks", "Read a Navisworks clash report (XML) for review. Args: path.", ImportNavisworks);
            yield return Cmd("clash_summary", "Clash counts by status, test, type and discipline pair. Args: " + SourceArg + ", refresh.", Summary);
            yield return Cmd("clash_list", "List clashes with filters. Args: " + SourceArg + ", status, test, discipline, category, search, limit (50), offset.", ListClashes);
            yield return Cmd("clash_show", "Show a clash in the active view. Args: id, source, action select|zoom|isolate|hide|reset (isolate/hide are temporary view modes).", Show);
            yield return Cmd("clash_snapshot", "Save a PNG of the active view framed on a clash (needs a clash saved in the model). Args: id, source.", Snapshot);
        }

        static ClashCommand Cmd(string name, string description, Action<UIApplication, IDictionary<string, object>, Action<object>, Action<string>> handler)
            => new ClashCommand
            {
                Name = name,
                Description = description,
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

        static DetectionService _detection;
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

        static DetectionService DetectionSvc() => _detection ?? (_detection = DetectionService.Create(new DetectionRunStore()));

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
            var name = Str(args, "name") ?? "AI clash test";
            var typeText = (Str(args, "type") ?? "hard").Trim().ToLowerInvariant();
            if (typeText != "hard" && typeText != "clearance") throw new ArgumentException("type must be 'hard' or 'clearance'.");
            var type = typeText == "clearance" ? ClashType.Clearance : ClashType.Hard;
            var clearance = type == ClashType.Clearance ? Dbl(args, "clearance_mm", 0) : 0;
            if (type == ClashType.Clearance && (clearance <= 0 || clearance > DetectionRunInfo.MaxClearanceMm))
                throw new ArgumentException("clearance_mm must be more than 0 and at most " + DetectionRunInfo.MaxClearanceMm + " mm.");
            var a = Obj(args, "a") ?? throw new ArgumentException("a is required: {sources: [...], categories: [...]}.");
            var b = Obj(args, "b") ?? throw new ArgumentException("b is required: {sources: [...], categories: [...]}.");

            var service = DetectionSvc();
            service.RequestSources(cat =>
            {
                try
                {
                    if (cat.HasError) { fail(cat.Error); return; }
                    var request = new DetectionRequest(name, type, clearance, Set(cat, a, "a"), Set(cat, b, "b"));
                    service.Run(request, null, outcome =>
                    {
                        try
                        {
                            if (outcome.Status != DetectionRunStatus.Completed) { fail("Clash run " + outcome.Status.ToString().ToLowerInvariant() + ": " + outcome.Message); return; }
                            var items = DetectionSessionAdapter.Build(outcome, DateTime.UtcNow);
                            Store(key, "run", items);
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
                                next = "Use clash_summary / clash_list with source 'run'. To keep these clashes, save them from the KH Clash Manager window.",
                            });
                        }
                        catch (Exception ex) { fail(ex.Message); }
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
            var status = Str(args, "status");
            var test = Str(args, "test");
            var discipline = Str(args, "discipline");
            var category = Str(args, "category");
            var search = Str(args, "search");
            var limit = Math.Max(1, Math.Min(500, Int(args, "limit", 50)));
            var offset = Math.Max(0, Int(args, "offset", 0));

            bool Has(string value, string part) => part == null || (value ?? "").IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
            var hits = items.Select((c, i) => (c, i)).Where(x =>
                    (status == null || string.Equals(x.c.StatusText, status, StringComparison.OrdinalIgnoreCase))
                    && Has(x.c.TestName, test)
                    && (discipline == null || Has(x.c.ElementA?.Discipline, discipline) || Has(x.c.ElementB?.Discipline, discipline))
                    && (category == null || Has(x.c.ElementA?.Category, category) || Has(x.c.ElementB?.Category, category))
                    && (search == null || Has(x.c.Description, search) || Has(x.c.Comments, search) || Has(x.c.AssignedTo, search)
                        || Has(x.c.ElementA?.Name, search) || Has(x.c.ElementB?.Name, search)))
                .ToList();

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
