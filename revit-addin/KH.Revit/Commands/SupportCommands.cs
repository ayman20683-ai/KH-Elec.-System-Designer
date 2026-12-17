using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using KH.Revit.Supports;
using KH.Revit.Supports.Core;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    /// <summary>MEP supports (hangers) for ducts, pipes, cable trays and conduits.</summary>
    public static class SupportCommands
    {
        const string ArgsHelp = "args: element_ids? | view? (active view) | all? (model) | else the selection; systems? [duct, pipe, tray, conduit]; " +
                                "include_links? (look for slabs / beams / walls in linked models, default true); max_rod_m? (default 6); " +
                                "wall_brackets? (default true: a run whose side is within wall_gap_m of a wall gets a wall bracket, not a hanger); " +
                                "wall_gap_m? (default 0.3); mount? (auto = default: wall bracket beside a wall, floor stand where nothing is above " +
                                "or the floor is closer than the slab above, else hanger; ceiling = always hangers; wall = always wall brackets on the " +
                                "nearest wall within 3 m; floor = always stands / frames on the floor or roof below); stack_tiers? (default true: trays / " +
                                "rectangular ducts stacked right above each other share one multi-tier support); group_pipes? (default true: parallel pipes " +
                                "at the same level, side gap up to group_gap_m (default 0.3), share one trapeze with a clamp per pipe - insulated clamp on " +
                                "insulated pipes; on the floor a two-post frame with the pipes hung under it); stand_off_mm? (bare pipe clamp height on " +
                                "the shared channel, default 50); risers? (default true: vertical runs get a support resting on every slab they pass " +
                                "through and wall brackets between floors at the rule's spacing, on the nearest wall within 1 m); project?; " +
                                "rules? {system: [{max_size_mm?, match?, spacing_m, end_m?}]} to override the saved spacing for this call; " +
                                "group_conduits? (default true: conduits side by side within group_gap_mm, or stacked, share one CN-04 trapeze per station " +
                                "with a channel per tier and a CN-08 strut clamp per conduit; coincident conduits are reported, not supported twice); " +
                                "limits? {key: value} this call's engineering limits (group_gap_mm, max_tiers, max_rod_mm, duplicate_tolerance_mm, ...; " +
                                "saved per project with set_support_limit); excel? (write the report and the station BOQ to Excel). " +
                                "The result has the report: issues [{severity Error|Warning, rule, ids, message}]; any Error blocks place_supports " +
                                "(allow_unassigned? = true lets 'no catalogue product' errors through, KH_Product left empty)";

        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "preview_supports",
                Description = "Where MEP supports would go (count per run, spacing rule, rod lengths, runs with no slab / beam above). Changes nothing. " + ArgsHelp,
                Run = Preview,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "place_supports",
                Description = "Place MEP supports along ducts, pipes, cable trays and conduits. " + ArgsHelp +
                              "; kh_families? (default true = the KH support families, built and loaded automatically when missing or older than " +
                              "this version (build_families? default true); false = simple Generic Model supports; defaults in list_support_families: CT-01 trays, DT-01 / DT-05 ducts, " +
                              "PP-02 pipes, CN-03 conduits, CN-07 conduits right under the slab; near walls CT-02, DT-06, PP-17 pipes, PP-18 pipes up to 50 mm " +
                              "and conduits; pipe groups PP-04 with PP-13 / PP-15 clamps; on the floor CT-05, DT-07, PP-09, PP-16 for pipe groups; " +
                              "built automatically); family_types? {" + KeyList + ": KH code like 'PP-02', 'Family : Type', or 'simple'}; " +
                              "family_type? (one 'Family : Type' for the duct, pipe, tray and conduit hangers); " +
                              "width_parameter? / rod_parameter? (for your own families: default Width / Rod Length); replace? (remove this tool's earlier supports on these runs, default true)",
                Modifies = true,
                Describe = ctx =>
                {
                    var plans = PlanFor(ctx).Plans;
                    var build = ToBuild(ctx, KhCodesWanted(ctx)).Count;
                    return (build > 0 ? $"Build and load {build} KH support families (new or updated), then place " : "Place ") +
                           $"{plans.Sum(p => p.Points.Count(x => !x.RiserNoWall && !x.OnFloor && x.Blocked == null))} MEP support(s) on {plans.Count(p => p.Points.Count > 0)} run(s)" +
                           (ctx.Bool("replace", true) ? ", replacing the KH supports already on them" : "");
                },
                Run = Place,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "delete_supports",
                Description = "Remove the supports this tool placed (Comments start with KH-SUPPORT) on the given runs, or every one with all = true.",
                Modifies = true,
                Describe = ctx => $"Delete {ToDelete(ctx).Count} KH support(s)",
                Run = ctx =>
                {
                    var doomed = ToDelete(ctx);
                    EditCommands.InTransaction(ctx.Doc, "Delete MEP supports", () => ctx.Doc.Delete(doomed.Select(e => e.Id).ToList()));
                    return new { deleted = doomed.Count };
                },
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "create_support_families",
                Description = "Build the KH MEP support families (71 types: CT, PP, DT, CN, MS, EQ, SB, FX) as parametric Generic Model " +
                              ".rfa files from the Revit Generic Model template, and load them into the model. Takes about a minute for all. " +
                              "args: codes? (e.g. ['CT-01','PP-02']; omit = all); folder? (default %LOCALAPPDATA%\\KH-Elec\\families\\Revit <version>); " +
                              "template_path? (Metric Generic Model.rft, found automatically); load? (default true)",
                Modifies = true,
                Describe = ctx => $"Build {Recipes(ctx).Count} KH support families" + (ctx.Bool("load", true) ? " and load them into the model" : ""),
                Run = CreateFamilies,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "list_support_families",
                Description = "The KH support families loaded in the model (code, family, type, mount) and the ones not loaded yet.",
                Run = ctx =>
                {
                    var loaded = FamilyBuilder.Loaded(ctx.Doc);
                    var all = FamilyBuilder.Library()["families"].Children<JObject>().ToList();
                    return new
                    {
                        loaded = loaded.Select(kv => new { code = kv.Key, family = kv.Value.FamilyName, type = kv.Value.Name, mount = SupportPlanner.KhMount(kv.Value) })
                                       .OrderBy(x => x.code).ToList(),
                        not_loaded = all.Select(f => (string)f["code"]).Where(c => !loaded.ContainsKey(c)).ToList(),
                        defaults = FamilyBuilder.Library()["defaults"],
                    };
                },
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "export_supports",
                Description = "Excel list of the KH supports in the model (host run, system, size, rod length, level, position), with totals per system. args: file_name?",
                Run = Export,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "check_supports",
                Description = "R-15 model check of the KH supports already placed (changes nothing): counts that must all be 0 - identical_xyz " +
                              "(two supports / two clamps within duplicate_tolerance_mm), legs_over_max_leg, clamp_range_not_od (KH Service OD " +
                              "+ insulation is not the run's OD, or no product), hangers_under_floor_frames, separate_upper_tier_instances, " +
                              "hydronic_on_non_insulated_supports; with the report rows. args: project?, limits?, excel?",
                Run = Check,
            });
        }

        /// <summary>R-15: the checks on the KH supports in the model.</summary>
        static object Check(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var limits = LimitsFor(ctx);
            var config = SupportRules.Config();
            var issues = new IssueList();
            var list = new List<AuditSupport>();
            var plans = new Dictionary<long, (double Od, double Ins, bool Hydronic)>();
            (double Od, double Ins, bool Hydronic) Run(long host)
            {
                if (plans.TryGetValue(host, out var r)) return r;
                var e = doc.GetElement(RevitUtil.ToId(host));
                if (e == null) return plans[host] = (0, 0, false);
                var plan = SupportPlanner.Describe(doc, e);
                return plans[host] = (plan.BareOdMm + 2 * plan.InsulationMm, plan.InsulationMm, config.IsHydronic(plan.SystemClass, plan.SystemType));
            }
            double? Num(string v) => double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : (double?)null;
            foreach (var (e, host, comment) in SupportPlanner.Existing(doc))
            {
                if (SupportPlanner.Field(comment, "brace") != null) continue;   // bracing is not a support
                var at = (e.Location as LocationPoint)?.Point ?? e.get_BoundingBox(null)?.Min;
                if (at == null) continue;
                var fi = e as FamilyInstance;
                var on = SupportPlanner.Field(comment, "on");
                var system = SupportPlanner.Field(comment, "system");
                var a = new AuditSupport
                {
                    Id = e.Id.Id(), Host = host, On = on, Origin = new Vec(at.X * 304.8, at.Y * 304.8, at.Z * 304.8),
                    Clamp = on == "channel" || on == "frame",
                    LegMm = Num(SupportPlanner.Field(comment, "leg")),
                    HangerKey = SupportPlanner.Field(comment, "hanger") != null,
                    UpperTier = fi != null && SupportPlanner.Field(comment, "tier") == "upper",
                };
                var odPrm = fi?.LookupParameter("KH Service OD");
                if (system == "pipe" && odPrm != null && odPrm.StorageType == StorageType.Double)
                {
                    var run = Run(host);
                    var ins = fi.LookupParameter("KH Insulation");
                    a.ClampOdMm = odPrm.AsDouble() * 304.8 + (ins != null ? 2 * ins.AsDouble() * 304.8 : 0);
                    a.RunOdMm = run.Od > 0 ? run.Od : (double?)null;
                    a.HostHydronic = run.Hydronic;
                    a.HostInsulated = run.Ins > 0;
                    a.InsulatedSupport = ins != null || (fi.Symbol.LookupParameter("KH Code")?.AsString() is string code &&
                                                         (code == "PP-10" || code == "PP-15"));
                    var lib = FamilyBuilder.CachedLibrary();
                    var kh = fi.Symbol.LookupParameter("KH Code")?.AsString();
                    if (kh != null && Products.For(lib, kh, a.ClampOdMm.Value).HasTable)
                        a.ProductMissing = string.IsNullOrEmpty(fi.LookupParameter(FamilyBuilder.ProductParam)?.AsString());
                }
                list.Add(a);
            }
            var counts = Audit.Run(list, limits, issues);
            var title = doc.Title + " - MEP support check";
            return new
            {
                supports = list.Count,
                pass = counts.Values.All(v => v == 0),
                counts,
                errors = issues.Errors,
                issues = issues.Sorted().Take(500).Select(i => (object)new { severity = i.Severity.ToString(), rule = i.Rule, ids = i.Ids, message = i.Message }).ToList(),
                excel = ctx.Bool("excel") ? ExcelWriter.WriteTable(ctx.Str("file_name", title), title, IssueList.Columns, issues.Rows()) : null,
            };
        }

        /// <summary>A plan with its validation report (R-14) and the limits / tables it was made with.</summary>
        internal sealed class Planned
        {
            public List<HostPlan> Plans;
            public IssueList Issues = new IssueList();
            public SupportLimits Limits;
            public SupportConfig Config;
        }

        /// <summary>The project's limits (support_config.json, your saved values, the project's), then args.limits {key: value}.</summary>
        internal static SupportLimits LimitsFor(CommandContext ctx)
        {
            try { return SupportRules.Limits(ctx.Str("project") ?? ctx.Doc.Title).With(ctx.Args?["limits"] as JObject); }
            catch (ArgumentException ex) { throw new CommandException(ex.Message); }
        }

        internal static Planned PlanFor(CommandContext ctx, double? standOffMm = null) =>
            SupportPlanner.WithStructureView(ctx.Doc, view => PlanIn(ctx, view, standOffMm));

        static Planned PlanIn(CommandContext ctx, View3D view, double? standOffMm = null)
        {
            var planned = new Planned { Limits = LimitsFor(ctx), Config = SupportRules.Config() };
            var l = planned.Limits;
            planned.Plans = SupportPlanner.Plan(ctx.Doc, SupportPlanner.Targets(ctx), RulesFor(ctx), view,
                                ctx.Bool("include_links", true), ctx.Double("max_rod_m") ?? l.MaxRodMm / 1000,
                                ctx.Bool("wall_brackets", true) ? Math.Max(0, ctx.Double("wall_gap_m") ?? 0.3) : (double?)null,
                                ctx.Bool("stack_tiers", true), ctx.Str("mount", "auto"),
                                ctx.Bool("group_pipes", true), ctx.Double("group_gap_m") ?? l.PipeGroupGapMm / 1000,
                                ctx.Double("stand_off_mm") ?? standOffMm ?? 50, ctx.Bool("risers", true),
                                l, planned.Config, planned.Issues, ctx.Bool("group_conduits", true));
            return planned;
        }

        /// <summary>The saved rules, with any system replaced by args.rules {system: [{max_size_mm?, match?, spacing_m, end_m?}]}.</summary>
        static Dictionary<string, List<SupportRule>> RulesFor(CommandContext ctx)
        {
            var rules = SupportRules.For(ctx.Str("project") ?? ctx.Doc.Title);
            if (ctx.Args?["rules"] is JObject given)
                foreach (var kv in given)
                {
                    var key = kv.Key.ToLowerInvariant().TrimEnd('s');
                    if (!rules.ContainsKey(key) || !(kv.Value is JArray list) || list.Count == 0) continue;
                    var parsed = list.Select(t => SupportRule.From(t, "this call")).ToList();
                    if (parsed.Any(r => r.SpacingM < 0.1 || r.SpacingM > 20 || r.EndM < 0 || r.EndM > r.SpacingM))
                        throw new CommandException($"rules.{kv.Key}: spacing 0.1-20 m and end_m between 0 and the spacing.");
                    rules[key] = parsed;
                }
            return rules;
        }

        // ------------------------------------------------------------ validation (R-14)

        /// <summary>
        /// The family each key will use, as a KH code ("" = your own family, null = a simple support), from kh_families,
        /// family_type and family_types: the same choice as Symbols, without needing the families loaded.
        /// </summary>
        internal static Dictionary<string, string> Codes(CommandContext ctx)
        {
            var lib = FamilyBuilder.CachedLibrary();
            var defaults = (JObject)lib["defaults"];
            var result = Keys.ToDictionary(k => k, k => ctx.Bool("kh_families", true) ? (string)defaults[k] : null);
            string Value(string what) =>
                string.IsNullOrWhiteSpace(what) || string.Equals(what.Trim(), SimpleValue, StringComparison.OrdinalIgnoreCase) ? null
                : IsKhCode(what) ? what.Trim().ToUpperInvariant() : "";
            var one = ctx.Str("family_type");
            if (!string.IsNullOrWhiteSpace(one)) foreach (var k in BaseKeys) result[k] = Value(one);
            if (ctx.Args?["family_types"] is JObject given)
                foreach (var kv in given)
                {
                    var key = kv.Key.ToLowerInvariant();
                    if (!result.ContainsKey(key) && key.EndsWith("s")) key = key.Substring(0, key.Length - 1);
                    if (result.ContainsKey(key)) result[key] = Value((string)kv.Value);
                }
            return result;
        }

        static string MountOfCode(string code)
        {
            if (code == null) return null;
            if (code == "") return "";
            var f = FamilyBuilder.CachedLibrary()["families"].Children<JObject>()
                .FirstOrDefault(x => string.Equals((string)x["code"], code, StringComparison.OrdinalIgnoreCase));
            return (string)f?["mount"] ?? "";
        }

        /// <summary>
        /// R-12, R-01 checks before anything is placed: a catalogue product for every KH family that has a product table,
        /// no two supports (or two clamps) within duplicate_tolerance_mm, including KH supports already in the model that
        /// stay. Adds to planned.Issues.
        /// </summary>
        internal static void Validate(CommandContext ctx, Planned planned, Dictionary<string, string> codes)
        {
            var issues = planned.Issues;
            var lib = FamilyBuilder.CachedLibrary();
            string MountOf(string k) => codes.TryGetValue(k, out var c) ? MountOfCode(c) : null;
            string CodeOf(string k) => codes.TryGetValue(k, out var c) ? c : null;
            var supports = new List<PlannedSupport>();
            var clamps = new List<PlannedSupport>();
            var productReported = new HashSet<(long, string)>();
            Vec Mm(XYZ x) => new Vec(x.X * 304.8, x.Y * 304.8, x.Z * 304.8);
            void Check(HostPlan plan, SupportPoint p, string key)
            {
                if (key == null || !codes.TryGetValue(key, out var code) || string.IsNullOrEmpty(code)) return;
                var od = SupportPoint.Mm(p.WidthFt);
                var m = Products.For(lib, code, od);
                if (m.Ok) return;
                if (!productReported.Add((plan.Id, code))) return;   // one report per run and family
                var n = plan.Points.Count(x => !x.RiserNoWall && !x.OnFloor && x.Blocked == null && !x.IsTier);
                issues.Add(Severity.Error, "R-12", new[] { plan.Id },
                    $"No {m.Table} item of {code} holds design OD {od:0.#} mm" +
                    (plan.InsulationMm > 0 ? $" (OD {plan.BareOdMm:0.#} + 2 x insulation {plan.InsulationMm:0.#})" : "") +
                    $" ({n} support(s) of this run): KH_Product would be left empty. Fix the pipe size, choose another family " +
                    $"(family_types {key}), or allow_unassigned.", unassigned: true);
            }
            foreach (var plan in planned.Plans)
                foreach (var p in plan.Points.Where(x => !x.RiserNoWall && !x.OnFloor && x.Blocked == null))
                {
                    var what = $"run {plan.Id} at {p.PositionM:0.00} m";
                    if (p.InGroup)
                    {
                        if (p.IsGroupRoot)
                            supports.Add(new PlannedSupport { Origin = Mm(p.Base), Ids = { plan.Id }, What = (p.Station?.Id ?? "group support") + " (" + what + ")" });
                        clamps.Add(new PlannedSupport { Origin = Mm(p.Bottom), Ids = { plan.Id }, What = "clamp on " + what });
                        Check(plan, p, ClampKey(plan, p, MountOf, planned.Config, CodeOf));
                        continue;
                    }
                    if (CarriedByRoot(p, MountOf, planned.Config)) continue;   // R-05: on the root's one support
                    if (p.Stack != null && p.Stack.Mixed && !CombinedKeys.Contains(KeyFor(plan, p, MountOf, planned.Config) ?? ""))
                        issues.Warning("R-07", new[] { plan.Id }.Concat(p.Tiers.Select(t => t.Plan.Id)).Distinct(),
                            $"Runs of different services share one support at {p.PositionM:0.00} m but its family is not a multi-service " +
                            "one: set family_types stack / mixed_trapeze (MS-02 / MS-01), or turn stacking off.");
                    var at = p.Riser != null ? p.Center : p.Wall ? p.WallPoint : p.Base ?? p.Bottom;
                    supports.Add(new PlannedSupport { Origin = Mm(at), Ids = { plan.Id }, What = (p.IsTier ? "upper tier of " : "support of ") + what });
                    Check(plan, p, KeyFor(plan, p, MountOf, planned.Config, CodeOf));
                }
            // KH supports already in the model that stay
            var hosts = new HashSet<long>(planned.Plans.Select(p => p.Id));
            foreach (var (e, host, comment) in SupportPlanner.Existing(ctx.Doc))
            {
                if (ctx.Bool("replace", true) && hosts.Contains(host)) continue;
                if (!(e.Location is LocationPoint lp)) continue;
                if (SupportPlanner.Field(comment, "brace") != null) continue;   // bracing is not a support
                var target = SupportPlanner.Field(comment, "on") == "channel" || SupportPlanner.Field(comment, "on") == "frame" && SupportPlanner.Field(comment, "group") == null ? clamps : supports;
                target.Add(new PlannedSupport { Origin = Mm(lp.Point), Ids = { e.Id.Id(), host }, What = $"existing KH support {e.Id.Id()}" });
            }
            Validation.Duplicates(supports, planned.Limits.DuplicateToleranceMm, issues);
            Validation.Duplicates(clamps, planned.Limits.DuplicateToleranceMm, issues);
        }

        static List<object> IssueRows(Planned planned, int max) =>
            planned.Issues.Sorted().Take(max).Select(i => (object)new { severity = i.Severity.ToString(), rule = i.Rule, ids = i.Ids, message = i.Message }).ToList();

        static List<Boq> Quantities(Planned planned) =>
            planned.Plans.SelectMany(p => p.Points).Where(p => p.Station != null).Select(p => Stations.Quantities(p.Station)).ToList();

        /// <summary>The supports that are placed with a fixing of their own (not tiers / clamps on a shared support).</summary>
        static IEnumerable<SupportPoint> Fixed(Planned planned) =>
            planned.Plans.SelectMany(p => p.Points).Where(x => !x.IsTier && !x.IsMember && x.Blocked == null && !x.OnFloor && !x.RiserNoWall);

        /// <summary>R-10 BOQ: fixings by code (with why), R-09 braces.</summary>
        static List<(string Code, string Why, int Count)> FixingTotals(Planned planned) =>
            Fixed(planned).GroupBy(x => x.Fixing ?? "not known").Select(g => (g.Key, g.Select(x => x.FixingWhy).FirstOrDefault(w => w != null) ?? "see R-10 warnings", g.Sum(x => x.FixingCount)))
                          .OrderBy(t => t.Item1).ToList();

        static readonly string[] BoqColumns = { "Station", "Rods", "Rod size", "Rod length (mm)", "Channels (tiers)", "Channel", "Channel length (mm)", "Clamps", "Clamps by OD (mm)", "Anchors" };

        static IList<object> BoqRow(Boq b) => new List<object>
        {
            b.Station, b.Rods, b.RodSize ?? "none fits", b.RodLengthMm.HasValue ? (object)b.RodLengthMm.Value : "no structure", b.Channels,
            b.ChannelName ?? "none fits", Math.Round(b.ChannelLengthMm), b.ClampCount,
            string.Join("; ", b.Clamps.Select(kv => $"{kv.Value} x {kv.Key:0.#}")), b.Anchors,
        };

        /// <summary>args.excel: the report (Severity | Rule | Element IDs | Message) and the station BOQ as Excel files.</summary>
        static object ExcelReport(CommandContext ctx, Planned planned)
        {
            var title = ctx.Doc.Title + " - MEP support report";
            var report = ExcelWriter.WriteTable(ctx.Str("file_name", title), title, IssueList.Columns, planned.Issues.Rows());
            var boq = Quantities(planned);
            var boqFile = boq.Count == 0 ? null : ExcelWriter.WriteTable(ctx.Str("file_name", title) + " - BOQ", ctx.Doc.Title + " - support stations BOQ",
                                                                        BoqColumns, boq.Select(BoqRow));
            var fixings = FixingTotals(planned);
            var braced = Fixed(planned).Where(x => x.Brace.Count > 0).ToList();
            var rows = fixings.Select(t => (IList<object>)new List<object> { t.Code, t.Why, t.Count }).ToList();
            rows.Add(new List<object> { "SB-01", "R-09 lateral brace", braced.Count });
            rows.Add(new List<object> { "SB-02", "R-09 longitudinal brace", braced.Count(x => x.BraceLongitudinal) });
            var fixFile = ExcelWriter.WriteTable(ctx.Str("file_name", title) + " - fixings", ctx.Doc.Title + " - fixings and bracing",
                                                 new[] { "Item", "Why", "Count" }, rows);
            return new { report, boq = boqFile, fixings = fixFile };
        }

        static object Summary(Planned planned, CommandContext ctx, object placed)
        {
            var plans = planned.Plans;
            var bySystem = plans.GroupBy(p => p.System).ToDictionary(g => g.Key, g => new
            {
                runs = g.Count(),
                supports = g.Sum(p => p.Points.Count(x => !x.RiserNoWall && !x.OnFloor && x.Blocked == null)),
                length_m = Math.Round(g.Sum(p => p.LengthM), 1),
                no_structure = g.Sum(p => p.Points.Count(x => x.NoStructure)),
                wall_brackets = g.Sum(p => p.Points.Count(x => x.Wall)),
                upper_tiers = g.Sum(p => p.Points.Count(x => x.IsTier)),
                floor = g.Sum(p => p.Points.Count(x => x.Floor || (x.IsMember && x.Group.Floor))),
                no_floor = g.Sum(p => p.Points.Count(x => x.FloorMissing)),
                on_floor = g.Sum(p => p.Points.Count(x => x.OnFloor)),
                not_supported = g.Sum(p => p.Points.Count(x => x.Blocked != null && x.Root == null && !x.IsMember)),
                soffit_straps = g.Sum(p => p.Points.Count(x => x.Soffit)),
                group_supports = g.Sum(p => p.Points.Count(x => x.IsGroupRoot)),
                riser_on_slabs = g.Sum(p => p.Points.Count(x => x.Riser == "slab")),
                riser_wall_brackets = g.Sum(p => p.Points.Count(x => x.Riser == "wall" && !x.RiserNoWall)),
                riser_no_wall = g.Sum(p => p.Points.Count(x => x.RiserNoWall)),
                on_group_supports = g.Sum(p => p.Points.Count(x => x.InGroup)),
                no_wall = g.Sum(p => p.Points.Count(x => x.WallMissing)),
                coincident_runs = g.Count(p => p.Status == "coincident"),
                skipped_runs = g.Count(p => p.Status == "skipped"),
                rules = g.Where(p => p.Rule != null).Select(p => p.Rule.Describe + " [" + p.Rule.Source + "]").Distinct().ToList(),
            });
            var boq = Quantities(planned);
            var stations = plans.SelectMany(p => p.Points).Where(p => p.Station != null).Select(p => p.Station).ToList();
            return new
            {
                supports = plans.Sum(p => p.Points.Count(x => !x.RiserNoWall && !x.OnFloor && x.Blocked == null)),
                runs = plans.Count,
                errors = planned.Issues.Errors,
                warnings = planned.Issues.Warnings,
                can_place = planned.Issues.Blocking(ctx.Bool("allow_unassigned")).Count == 0,
                issues = IssueRows(planned, 500),
                more_issues = Math.Max(0, planned.Issues.Items.Count - 500),
                rule_version = planned.Config.RuleVersion,
                limits = planned.Limits.Entries.ToDictionary(e => e.Key, e => (object)new { value = e.Value, origin = e.Origin }),
                by_system = bySystem,
                placed,
                conduit_groups = new
                {
                    stations = stations.Count,
                    tiers = stations.Sum(s => s.TierCount),
                    channels = boq.Sum(b => b.Channels),
                    clamps = boq.Sum(b => b.ClampCount),
                    rods = boq.Sum(b => b.Rods),
                    anchors = boq.Sum(b => b.Anchors),
                    boq = boq.Take(200).Select(b => new
                    {
                        station = b.Station, rods = b.Rods, rod_size = b.RodSize, rod_length_mm = b.RodLengthMm, channels = b.Channels,
                        channel = b.ChannelName, channel_length_mm = Math.Round(b.ChannelLengthMm), clamps = b.ClampCount,
                        clamps_by_od = b.Clamps.ToDictionary(kv => kv.Key.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), kv => kv.Value),
                        anchors = b.Anchors,
                    }).ToList(),
                },
                fixings = FixingTotals(planned).ToDictionary(t => t.Code, t => (object)new { count = t.Count, why = t.Why }),
                bracing = new
                {
                    braced_supports = Fixed(planned).Count(x => x.Brace.Count > 0),
                    lateral = Fixed(planned).Count(x => x.Brace.Count > 0),
                    longitudinal = Fixed(planned).Count(x => x.Brace.Count > 0 && x.BraceLongitudinal),
                    why = Fixed(planned).SelectMany(x => x.Brace).GroupBy(w => w.Split(' ')[0]).ToDictionary(g => g.Key, g => g.Count()),
                },
                excel = ctx.Bool("excel") ? ExcelReport(ctx, planned) : null,
                rows = plans.Take(300).Select(p => p.ToJson()).ToList(),
                more_rows = Math.Max(0, plans.Count - 300),
                wall_brackets = plans.Sum(p => p.Points.Count(x => x.Wall)),
                multi_tier_supports = plans.Sum(p => p.Points.Count(x => x.Tiers.Count > 0 || (x.Station?.TierCount ?? 0) > 1)),
                pipe_group_supports = plans.Sum(p => p.Points.Count(x => x.IsGroupRoot && x.Station == null)),
                conduit_group_supports = stations.Count,
                floor_supports = plans.Sum(p => p.Points.Count(x => x.Floor)),
                soffit_straps = plans.Sum(p => p.Points.Count(x => x.Soffit)),
                note = "Errors block place_supports (allow_unassigned = true lets product errors through). Rod = from the slab / beam above to the underside of the run. Wall bracket = a wall within wall_gap_m of the side of the run " +
                       "(arm = gap + run width + 50 mm). Conduits side by side (clear gap up to group_gap_mm) or stacked share one support per station: a " +
                       "CN-04 trapeze with a channel per tier (KH Tiers) and a CN-08 strut clamp per conduit; coincident conduits are reported and get none. " +
                       "Trays / rectangular ducts stacked right above each other share one multi-tier support " +
                       "(common rods to the lowest tier, a channel per tier; stack_tiers = false to turn off). Pipes side by side at the same " +
                       "level share one trapeze (spacing of the smallest pipe) with a clamp per pipe. Floor = stand / frame on the floor or roof " +
                       "below, decided per run (one kind of support along a run); stacked runs on the floor stand as one multi-tier frame; a run " +
                       "lying on the floor (under 55 mm) gets none. Conduits within 50 mm of the slab get a strap on the soffit. Risers: a support resting on each slab they pass " +
                       "through, wall brackets between floors at the same spacing rule (nearest wall within 1 m; none placed where there is no wall). Conduit spacing is NEC 2017; tray, duct and pipe " +
                       "spacing are project defaults unless you saved your own rules. Limits (group gap, max rod, ...), rod and channel tables and loads are project defaults " +
                       "(support_config.json; set_support_limit per project), not code values. Clamp products are fischer catalogue sizes; frames, " +
                       "posts and plates are schematic: check the real hardware.",
            };
        }

        static object Preview(CommandContext ctx)
        {
            var planned = PlanFor(ctx, StandOffFor(Codes(ctx)));
            Validate(ctx, planned, Codes(ctx));
            return Summary(planned, ctx, placed: null);
        }

        /// <summary>A U-bolt over the pipe (PP-14) sits right on the channel: no stand-off.</summary>
        static double? StandOffFor(Dictionary<string, string> codes) =>
            codes.TryGetValue("pipe_clamp", out var c) && string.Equals(c, "PP-14", StringComparison.OrdinalIgnoreCase) ? 0 : (double?)null;

        static object Place(CommandContext ctx)
        {
            var doc = ctx.Doc;
            // plan and check first: nothing is built or placed while the report has an Error (R-14)
            var codes = Codes(ctx);
            var planned = PlanFor(ctx, StandOffFor(codes));
            Validate(ctx, planned, codes);
            var blocking = planned.Issues.Blocking(ctx.Bool("allow_unassigned"));
            if (blocking.Count > 0)
                throw new CommandException($"Nothing placed: the support report has {blocking.Count} Error(s)" +
                    (blocking.All(i => i.Unassigned) ? " (products only: allow_unassigned = true places them with KH_Product empty)" : "") + ":\n" +
                    string.Join("\n", blocking.Take(12).Select(i => "  " + i)) +
                    (blocking.Count > 12 ? $"\n  ... and {blocking.Count - 12} more" : "") +
                    "\nPreview shows the whole report (Export report to Excel).");
            var plans = planned.Plans;
            // the KH families these supports use: built (or rebuilt from the current recipes) and loaded first
            var built = EnsureFamilies(ctx, KhCodesWanted(ctx));
            var symbols = Symbols(ctx);
            var widthParam = ctx.Str("width_parameter", "Width");
            var rodParam = ctx.Str("rod_parameter", "Rod Length");
            var missing = new HashSet<string>();
            var failed = new List<string>();
            var check = new List<SupportPlanner.OdCheck>();
            var removed = 0;
            var odNotKept = 0;
            // R-09: braces are always computed and reported; drawn only when asked (bracing.draw in the config, or braces)
            var drawBraces = ctx.Bool("braces", planned.Config.DrawBraces);
            var lateral = drawBraces ? Get(symbols, "brace_lateral") : null;
            var longitudinal = drawBraces ? Get(symbols, "brace_longitudinal") : null;
            SupportPlanner.Wanted = new Dictionary<(ElementId, string), double>();
            var notKept = 0;
            using (var group = new TransactionGroup(doc, "KH Elec. - Place MEP supports"))
            {
            group.Start();
            List<ElementId> created;
            try
            {
            created = EditCommands.InTransaction(doc, "Place MEP supports", () =>
            {
                if (ctx.Bool("replace", true))
                {
                    var hosts = new HashSet<long>(plans.Select(p => p.Id));
                    var old = SupportPlanner.Existing(doc).Where(x => hosts.Contains(x.Host)).Select(x => x.Element.Id).ToList();
                    if (old.Count > 0) doc.Delete(old);
                    removed = old.Count;
                }
                var ids = new List<ElementId>();
                foreach (var plan in plans)
                    foreach (var p in plan.Points)
                    {
                        if (p.RiserNoWall || p.OnFloor || p.Blocked != null) continue;   // no wall between floors / lying on the floor: reported, not placed
                        try
                        {
                            if (p.InGroup)
                            {
                                PlaceGroup(doc, symbols, plan, p, ids, widthParam, rodParam, missing, check);
                                if (p.IsGroupRoot) SupportPlanner.PlaceBraces(doc, plan, p, lateral, longitudinal, ids);
                                continue;
                            }
                            if (CarriedByRoot(p, MountsOf(symbols))) continue;   // R-05: on the root's one support
                            var symbol = SymbolFor(symbols, plan, p);
                            if (p.IsTier)
                            {
                                // an upper tier: the lowest tier's simple support already drew its channel;
                                // with families, a channel on the same rods (rod length 0)
                                var rootSymbol = SymbolFor(symbols, p.Root.Plan, p.Root);
                                if (rootSymbol == null) continue;
                                symbol = symbol ?? rootSymbol;
                            }
                            ids.Add(symbol == null
                                ? SupportPlanner.PlaceShape(doc, plan, p)
                                : SupportPlanner.PlaceFamily(doc, plan, p, symbol, widthParam, rodParam, missing, check));
                            if (!p.IsTier) SupportPlanner.PlaceBraces(doc, plan, p, lateral, longitudinal, ids);
                        }
                        catch (Exception ex) when (!(ex is CommandException))
                        {
                            if (failed.Count < 20) failed.Add($"run {plan.Id} at {p.PositionM:0.0} m: {ex.Message}");
                        }
                    }
                return ids;
            });
                // R-12: the clamp sizes again, in a transaction of their own (as when KH Service OD is typed in by hand),
                // once the supports exist; a support that still does not keep the run's OD is placed but reported with
                // the value set, the value read back and Revit's own messages.
                var messages = new List<string>();
                odNotKept = InTransaction(doc, "KH clamp sizes", messages, () =>
                {
                    var refused = new HashSet<ElementId>();
                    // every size set when placing (KH Width, KH Leg Height, KH Tier n Height ...), set again here
                    foreach (var kv in SupportPlanner.Wanted)
                    {
                        var w = doc.GetElement(kv.Key.Item1)?.LookupParameter(kv.Key.Item2);
                        if (w != null && !w.IsReadOnly && w.StorageType == StorageType.Double && Math.Abs(w.AsDouble() - kv.Value) > 1e-6) w.Set(kv.Value);
                    }
                    foreach (var c in check)
                    {
                        var prm = doc.GetElement(c.Id)?.LookupParameter("KH Service OD");
                        if (prm != null && !prm.IsReadOnly && !prm.Set(c.OdFt)) refused.Add(c.Id);
                    }
                    doc.Regenerate();
                    notKept = SupportPlanner.Wanted.Count(kv => doc.GetElement(kv.Key.Item1)?.LookupParameter(kv.Key.Item2) is Parameter w &&
                                                                 Math.Abs(w.AsDouble() - kv.Value) * 304.8 > 0.5);
                    var bad = OdOff(doc, check);
                    foreach (var g in bad.GroupBy(x => x.Host))
                    {
                        var b = g.First();
                        var e = doc.GetElement(b.Id) as FamilyInstance;
                        var code = e?.Symbol.LookupParameter("KH Code")?.AsString() ?? e?.Symbol.FamilyName ?? "?";
                        var now = (e?.LookupParameter("KH Service OD")?.AsDouble() ?? b.OdFt) * 304.8;
                        planned.Issues.Warning("R-12", new[] { b.Host },
                            $"{g.Count()} support(s) of {code} did not keep KH Service OD: set {b.OdFt * 304.8:0.#} mm, " +
                            $"read back {now:0.#} mm (e.g. support {b.Id.Id()}" + (g.Any(x => refused.Contains(x.Id)) ? ", Revit refused the value" : "") + ")");
                    }
                    return bad.Count;
                });
                foreach (var m in messages.Distinct().Take(5))
                    planned.Issues.Warning("R-12", new long[0], "Revit, setting the clamp sizes: " + m);
                group.Assimilate();
                SupportPlanner.Wanted = null;
            }
            catch
            {
                SupportPlanner.Wanted = null;
                if (group.HasStarted() && !group.HasEnded()) group.RollBack();
                throw;
            }
            // R-12: read back once everything is committed (an add-in's updater, or Revit, can still change it at commit)
            var afterCommit = OdOff(doc, check);
            foreach (var g in afterCommit.GroupBy(x => x.Host))
            {
                var b = g.First();
                var e = doc.GetElement(b.Id) as FamilyInstance;
                var code = e?.Symbol.LookupParameter("KH Code")?.AsString() ?? e?.Symbol.FamilyName ?? "?";
                planned.Issues.Warning("R-12", new[] { b.Host },
                    $"{g.Count()} support(s) of {code}: KH Service OD {b.OdFt * 304.8:0.#} mm was set and kept in the transaction, but is " +
                    $"{(e?.LookupParameter("KH Service OD")?.AsDouble() ?? 0) * 304.8:0.#} mm after the commit (support {b.Id.Id()}): " +
                    "something outside KH Elec. (another add-in's updater?) changed it");
            }
            var notTaken = check.Count(c => Math.Abs(c.ReadFt - c.OdFt) * 304.8 > 0.5);
            return Summary(planned, ctx, new
            {
                created = created.Count,
                od_not_taken_when_placed = notTaken > 0 ? (int?)notTaken : null,
                od_changed_after_commit = afterCommit.Count > 0 ? (int?)afterCommit.Count : null,
                sizes_not_kept = notKept > 0 ? (int?)notKept : null,
                // a few clamps: the OD wanted, read right after setting it, and now (to trace a clamp that is the wrong size)
                od_trace = check.Where(c => c.OdFt * 304.8 > 120).Take(3).Concat(check.Take(2)).Distinct().Select(c =>
                    $"support {c.Id.Id()} (run {c.Host}): wanted {c.OdFt * 304.8:0.#}, read when placed {c.ReadFt * 304.8:0.#}, now " +
                    $"{(doc.GetElement(c.Id)?.LookupParameter("KH Service OD")?.AsDouble() ?? 0) * 304.8:0.#} mm").ToList(),
                removed_old = removed,
                kh_families_built = built,
                families = symbols.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value.FamilyName + " : " + kv.Value.Name),
                parameters_not_found = missing.Count > 0 ? missing.ToList() : null,
                failed = failed.Count > 0 ? failed : null,
                od_not_kept = odNotKept > 0 ? (int?)odNotKept : null,
                ids = created.Take(500).Select(id => id.Id()).ToList(),
            });
            }
        }

        /// <summary>A transaction that keeps Revit's failure messages (warnings and errors) of its commit.</summary>
        static T InTransaction<T>(Document doc, string name, List<string> messages, Func<T> work)
        {
            using (var t = new Transaction(doc, "KH Elec. - " + name))
            {
                var opts = t.GetFailureHandlingOptions();
                opts.SetFailuresPreprocessor(new Messages(messages));
                t.SetFailureHandlingOptions(opts);
                t.Start();
                try
                {
                    var result = work();
                    t.Commit();
                    return result;
                }
                catch
                {
                    if (t.HasStarted() && !t.HasEnded()) t.RollBack();
                    throw;
                }
            }
        }

        sealed class Messages : IFailuresPreprocessor
        {
            readonly List<string> _into;
            public Messages(List<string> into) { _into = into; }
            public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
            {
                foreach (var m in fa.GetFailureMessages()) _into.Add(m.GetSeverity() + ": " + m.GetDescriptionText());
                return FailureProcessingResult.Continue;
            }
        }

        /// <summary>The supports whose KH Service OD is not the value set (more than 0.5 mm off) after regenerating.</summary>
        static List<SupportPlanner.OdCheck> OdOff(Document doc, IEnumerable<SupportPlanner.OdCheck> check) =>
            check.Where(c => doc.GetElement(c.Id) is Element e && e.LookupParameter("KH Service OD") is Parameter prm &&
                             Math.Abs(prm.AsDouble() - c.OdFt) * 304.8 > 0.5).ToList();

        /// <summary>The kinds of support point a family is chosen for (family_types keys).</summary>
        internal static readonly string[] Keys =
        {
            "tray", "duct", "duct_round", "pipe", "conduit", "pipe_large", "pipe_insulated",
            "tray_wall", "duct_wall", "pipe_wall", "pipe_wall_small", "conduit_wall",
            "conduit_soffit", "conduit_group", "conduit_clamp", "pipe_group", "pipe_clamp", "pipe_clamp_insulated",
            "tray_floor", "duct_floor", "duct_round_floor", "pipe_floor", "conduit_floor", "pipe_floor_group",
            "tray_stack", "stack", "floor_stack", "mixed_trapeze", "mixed_floor", "brace_lateral", "brace_longitudinal",
            "tray_riser_slab", "tray_riser_wall", "duct_riser_slab", "duct_riser_wall", "duct_round_riser_slab", "duct_round_riser_wall",
            "pipe_riser_slab", "pipe_riser_wall", "conduit_riser_slab", "conduit_riser_wall",
        };

        static readonly string[] BaseKeys = { "tray", "duct", "duct_round", "pipe", "pipe_large", "pipe_insulated", "conduit" };

        const string KeyList = "tray|duct|duct_round|pipe|conduit|pipe_large|pipe_insulated|tray_wall|duct_wall|pipe_wall|pipe_wall_small|conduit_wall|" +
                               "conduit_soffit|conduit_group|conduit_clamp|pipe_group|pipe_clamp|pipe_clamp_insulated|tray_floor|duct_floor|duct_round_floor|pipe_floor|conduit_floor|pipe_floor_group|" +
                               "<tray|duct|duct_round|pipe|conduit>_riser_slab|<...>_riser_wall";

        /// <summary>Pipes up to this outside diameter by a wall get a stand-off clamp (pipe_wall_small), mm.</summary>
        const double SmallPipeMm = 50;

        static FamilySymbol Get(Dictionary<string, FamilySymbol> symbols, string key) =>
            key != null && symbols.TryGetValue(key, out var s) ? s : null;

        /// <summary>
        /// The family_types key a support point uses; null = a simple Generic Model support. mountOf(key): null when no
        /// family is set for the key, else its KH mount ("" for your own family).
        /// </summary>
        internal static string KeyFor(HostPlan plan, SupportPoint p, Func<string, string> mountOf, SupportConfig config = null,
                                      Func<string, string> codeOf = null)
        {
            string Has(string key) => key != null && mountOf(key) != null ? key : null;
            var baseKey = plan.System == "duct" && plan.Round ? "duct_round" : plan.System;
            if (p.Riser != null) return Has(baseKey + "_riser_" + p.Riser);   // none: a simple riser support
            if (p.Wall)
            {
                // none: a simple wall bracket
                if (plan.System == "pipe" && SupportPoint.Mm(p.WidthFt) <= SmallPipeMm)
                    return Has("pipe_wall_small") ?? Has("pipe_wall");
                return Has(plan.System + "_wall");
            }
            var own = Has(baseKey) ?? (baseKey == "duct_round" ? Has("duct") : null);
            if (p.Stack?.Key is string stackKey && Has(stackKey) != null)
            {
                // R-05: the one support of a stack / of mixed services side by side
                p.Reason = p.Stack.Reason;
                return stackKey;
            }
            if (p.Floor)
            {
                // none: a simple floor stand (a ceiling hanger would be wrong here) - unless the run's own family is a floor type
                var floorKey = plan.System == "duct" ? (plan.Round && Has("duct_round_floor") != null ? "duct_round_floor" : "duct_floor") : plan.System + "_floor";
                return Has(floorKey) ?? (own != null && mountOf(own) == "floor" ? own : null);
            }
            if (p.Soffit && Has("conduit_soffit") != null) return "conduit_soffit";
            if (plan.System == "pipe")
            {
                // R-04: the hanger by DN and insulation, from support_config.json pipe_selection (editable)
                // (the first family of the row whose catalogue holds the run's design OD: R-12)
                var pick = (config ?? SupportRules.Config()).PipeKeyFor("hanger", plan.InsulationMm > 0, plan.SizeMm,
                                                                        k => Has(k) != null, k => Fits(k, p, codeOf));
                if (pick is (string key, string why))
                {
                    p.Reason = why;
                    return key;
                }
            }
            return own;
        }

        /// <summary>The key of a group's shared support (trapeze / floor frame) and of the clamp of a run of a group.</summary>
        internal static string FrameKey(HostPlan plan, SupportPoint p) =>
            plan.System == "conduit" ? "conduit_group" : p.Group.Floor ? "pipe_floor_group" : "pipe_group";

        internal static string ClampKey(HostPlan plan, SupportPoint p, Func<string, string> mountOf, SupportConfig config = null,
                                        Func<string, string> codeOf = null)
        {
            string Has(string key) => mountOf(key) != null ? key : null;
            if (plan.System == "conduit") return Has("conduit_clamp");
            // R-04 / R-06: on a shared channel or a floor frame, a clamp (never a hanger) from pipe_selection group_clamp
            var pick = (config ?? SupportRules.Config()).PipeKeyFor("group_clamp", p.InsFt > 0, plan.SizeMm,
                                                                    k => Has(k) != null, k => Fits(k, p, codeOf));
            if (pick is (string key, string why))
            {
                p.Reason = why;
                return key;
            }
            return p.InsFt > 0 ? Has("pipe_clamp_insulated") ?? Has("pipe_clamp") : Has("pipe_clamp");
        }

        /// <summary>The keys whose one family carries every run of a stack / combined trapeze (R-05).</summary>
        internal static readonly HashSet<string> CombinedKeys = new HashSet<string> { "tray_stack", "stack", "floor_stack", "mixed_trapeze", "mixed_floor" };

        /// <summary>A tier / run beside of a stack whose root is one combined family: no instance of its own (R-05).</summary>
        internal static bool CarriedByRoot(SupportPoint p, Func<string, string> mountOf, SupportConfig config = null) =>
            p.IsTier && KeyFor(p.Root.Plan, p.Root, mountOf, config) is string k && CombinedKeys.Contains(k);

        /// <summary>R-12: does the KH family of this key have a catalogue item for the support's design OD (no table: yes)?</summary>
        static bool Fits(string key, SupportPoint p, Func<string, string> codeOf)
        {
            var code = codeOf?.Invoke(key);
            if (string.IsNullOrEmpty(code)) return true;
            var m = Products.For(FamilyBuilder.CachedLibrary(), code, SupportPoint.Mm(p.WidthFt));
            return !m.HasTable || m.Ok;
        }

        static Func<string, string> CodesOf(Dictionary<string, FamilySymbol> symbols) =>
            k => symbols.TryGetValue(k, out var s) && s != null ? s.LookupParameter("KH Code")?.AsString() : null;

        static Func<string, string> MountsOf(Dictionary<string, FamilySymbol> symbols) =>
            k => symbols.TryGetValue(k, out var s) && s != null ? SupportPlanner.KhMount(s) ?? "" : null;

        /// <summary>The family for a support point; null = a simple Generic Model support.</summary>
        static FamilySymbol SymbolFor(Dictionary<string, FamilySymbol> symbols, HostPlan plan, SupportPoint p) =>
            Get(symbols, KeyFor(plan, p, MountsOf(symbols), null, CodesOf(symbols)));

        /// <summary>
        /// A run of a group: the root places the shared support (trapeze with a channel per tier, or floor frame) and every
        /// run its clamp (strut clamp on a conduit; insulated / bare clamp on a pipe; a hanger under a floor frame).
        /// </summary>
        static void PlaceGroup(Document doc, Dictionary<string, FamilySymbol> symbols, HostPlan plan, SupportPoint p,
                               List<ElementId> ids, string widthParam, string rodParam, ICollection<string> missing,
                               ICollection<SupportPlanner.OdCheck> check)
        {
            var frame = Get(symbols, FrameKey(plan, p));
            if (frame == null)
            {
                ids.Add(SupportPlanner.PlaceShape(doc, plan, p));
                return;
            }
            if (p.IsGroupRoot) ids.Add(SupportPlanner.PlaceFamily(doc, plan, p, frame, widthParam, rodParam, missing, check));
            var clamp = Get(symbols, ClampKey(plan, p, MountsOf(symbols), null, CodesOf(symbols)));
            ids.Add(clamp == null
                ? SupportPlanner.PlaceShape(doc, plan, p, clampOnly: true)
                : SupportPlanner.PlaceClamp(doc, plan, p, clamp, check));
        }

        /// <summary>The family type per system (null = simple Generic Model support), from kh_families / family_types / family_type.</summary>
        internal static Dictionary<string, FamilySymbol> Symbols(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var result = Keys.ToDictionary(k => k, k => (FamilySymbol)null);
            var loaded = FamilyBuilder.Loaded(doc);

            FamilySymbol Resolve(string what)
            {
                if (string.IsNullOrWhiteSpace(what)) return null;
                if (loaded.TryGetValue(what.Trim(), out var kh)) return kh;
                var s = FindSymbol(doc, what);
                if (s != null) return s;
                if (Regex.IsMatch(what.Trim(), @"^[A-Za-z]{2}-\d{2}$"))
                    throw new CommandException($"KH support family {what} is not loaded: run create_support_families (MEP Supports > Create KH families) first.");
                throw new CommandException($"Family type '{what}' is not loaded. Use 'Family : Type' as shown in the Project Browser, or a KH code like PP-02.");
            }

            // KH families by default (kh_families = false: simple Generic Model supports unless a family is given);
            // a default family that is not loaded (could not be built): a simple support there
            if (ctx.Bool("kh_families", true))
            {
                var defaults = (JObject)FamilyBuilder.Library()["defaults"];
                foreach (var k in Keys)
                    result[k] = defaults[k] != null && loaded.TryGetValue((string)defaults[k], out var kh) ? kh : null;
            }
            var one = ctx.Str("family_type");
            if (!string.IsNullOrWhiteSpace(one))
            {
                var s = Resolve(one);
                foreach (var k in BaseKeys) result[k] = s;
            }
            if (ctx.Args?["family_types"] is JObject given)
                foreach (var kv in given)
                {
                    var key = kv.Key.ToLowerInvariant();
                    if (!result.ContainsKey(key) && key.EndsWith("s")) key = key.Substring(0, key.Length - 1);
                    if (!result.ContainsKey(key)) throw new CommandException("family_types keys: " + string.Join(", ", Keys));
                    var what = (string)kv.Value;
                    result[key] = string.Equals(what?.Trim(), SimpleValue, StringComparison.OrdinalIgnoreCase) ? null : Resolve(what);
                }
            // each key takes KH families of the mounts it is for (key_mounts); your own families are not checked
            var lib = FamilyBuilder.Library();
            var keyMounts = (JObject)lib["key_mounts"];
            var khDefaults = (JObject)lib["defaults"];
            foreach (var kv in result.Where(kv => kv.Value != null))
            {
                var mount = SupportPlanner.KhMount(kv.Value);
                var allowed = (keyMounts?[kv.Key] as JArray)?.Select(t => (string)t).ToList();
                if (mount == null || allowed == null || allowed.Contains(mount)) continue;
                throw new CommandException($"{kv.Key}: {kv.Value.FamilyName} is a {mount} support; {kv.Key} takes " +
                                           string.Join(" / ", allowed) + $" supports (KH default {khDefaults?[kv.Key]}). " +
                                           (mount == "wall" ? "Wall brackets go in the *_wall keys." :
                                            mount == "riser" ? "Two-bracket riser assemblies are placed by hand; along risers use the riser_slab / riser_wall types. " :
                                            mount == "rack" || mount == "surface" ? "This one is placed by hand, not along runs." : ""));
            }
            return result;
        }

        /// <summary>family_types value for a simple Generic Model support (no family).</summary>
        internal const string SimpleValue = "simple";

        static bool IsKhCode(string s) => s != null && Regex.IsMatch(s.Trim(), @"^[A-Za-z]{2}-\d{2}$");

        /// <summary>The KH codes place_supports will use: the defaults (unless kh_families = false) and the codes in family_types.</summary>
        static List<string> KhCodesWanted(CommandContext ctx)
        {
            var codes = new List<string>();
            if (ctx.Bool("kh_families", true))
                codes.AddRange(((JObject)FamilyBuilder.Library()["defaults"]).Properties().Select(p => (string)p.Value));
            if (ctx.Args?["family_types"] is JObject given)
                codes.AddRange(given.Properties().Select(p => (string)p.Value).Where(IsKhCode).Select(c => c.Trim().ToUpperInvariant()));
            if (IsKhCode(ctx.Str("family_type"))) codes.Add(ctx.Str("family_type").Trim().ToUpperInvariant());
            return codes.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The recipes of the KH families to build: not loaded, or loaded from an older recipe.</summary>
        static List<JObject> ToBuild(CommandContext ctx, List<string> codes)
        {
            if (codes.Count == 0 || !ctx.Bool("build_families", true)) return new List<JObject>();
            var lib = FamilyBuilder.Library();
            var recipes = lib["families"].Children<JObject>().ToDictionary(f => (string)f["code"], StringComparer.OrdinalIgnoreCase);
            var loaded = FamilyBuilder.Loaded(ctx.Doc);
            return codes.Where(recipes.ContainsKey)
                .Where(c => !loaded.TryGetValue(c, out var s) ||
                            s.LookupParameter(FamilyBuilder.RecipeParam)?.AsString() != FamilyBuilder.RecipeHash(recipes[c], lib))
                .Select(c => recipes[c]).ToList();
        }

        /// <summary>
        /// Build and load the KH families that are not loaded, or were built from an older recipe (their KH Recipe differs),
        /// so supports always use the current families. Outside any transaction. Null when nothing was needed.
        /// </summary>
        static object EnsureFamilies(CommandContext ctx, List<string> codes)
        {
            var doc = ctx.Doc;
            var need = ToBuild(ctx, codes);
            if (need.Count == 0) return null;
            var app = ctx.UiApp.Application;
            string template;
            try { template = FamilyBuilder.FindTemplate(app, ctx.Str("template_path")); }
            catch (CommandException ex)
            {
                return new { built = 0, error = ex.Message + " Simple Generic Model supports are used where a KH family is missing." };
            }
            var results = FamilyBuilder.BuildAll(app, need, template, FamilyBuilder.DefaultFolder(app));
            if (results.Any(r => r.Status != "failed"))
                EditCommands.InTransaction(doc, "Load KH support families", () => { FamilyBuilder.Load(doc, results); return 0; });
            var bad = results.Where(r => r.Status == "failed" || r.Status == "built, not loaded").Select(r => $"{r.Code}: {r.Message}").ToList();
            return new
            {
                built = results.Count(r => r.Status != "failed"),
                codes = results.Where(r => r.Status != "failed").Select(r => r.Code).ToList(),
                failed = bad.Count > 0 ? bad : null,
            };
        }

        static List<JObject> Recipes(CommandContext ctx)
        {
            var all = FamilyBuilder.Library()["families"].Children<JObject>().ToList();
            var codes = ctx.StrList("codes");
            if (codes.Count == 0) return all;
            var wanted = new HashSet<string>(codes.Select(c => c.Trim()), StringComparer.OrdinalIgnoreCase);
            var chosen = all.Where(f => wanted.Contains((string)f["code"]) || wanted.Contains((string)f["name"])).ToList();
            var unknown = wanted.Where(c => !all.Any(f => string.Equals((string)f["code"], c, StringComparison.OrdinalIgnoreCase) ||
                                                          string.Equals((string)f["name"], c, StringComparison.OrdinalIgnoreCase))).ToList();
            if (unknown.Count > 0) throw new CommandException("Unknown support family: " + string.Join(", ", unknown) + ". Codes look like CT-01, PP-03, FX-04.");
            return chosen;
        }

        static object CreateFamilies(CommandContext ctx)
        {
            var app = ctx.UiApp.Application;
            var recipes = Recipes(ctx);
            var template = FamilyBuilder.FindTemplate(app, ctx.Str("template_path"));
            var folder = ctx.Str("folder") ?? FamilyBuilder.DefaultFolder(app);
            var results = FamilyBuilder.BuildAll(app, recipes, template, folder);
            if (ctx.Bool("load", true) && results.Any(r => r.Status != "failed"))
                EditCommands.InTransaction(ctx.Doc, "Load KH support families", () => { FamilyBuilder.Load(ctx.Doc, results); return 0; });
            return new
            {
                built = results.Count(r => r.Status != "failed"),
                failed = results.Count(r => r.Status == "failed"),
                with_warnings = results.Count(r => r.Warnings.Count > 0),
                folder,
                template,
                shared_parameter_file = FamilyBuilder.SharedParameterFile,
                families = results.Select(r => r.ToJson()).ToList(),
                note = "Schematic geometry at typical hardware sizes (41x41 channel, M10 rod). KH parameters are shared parameters " +
                       "(file above) and can be scheduled. Families in the folder open only in this Revit version or later.",
            };
        }

        internal static FamilySymbol FindSymbol(Document doc, string name)
        {
            var parts = name.Split(new[] { ':' }, 2);
            var fam = parts.Length == 2 ? parts[0].Trim() : null;
            var type = parts[parts.Length - 1].Trim();
            var symbols = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().ToList();
            return symbols.FirstOrDefault(s => string.Equals(s.Name, type, StringComparison.OrdinalIgnoreCase) &&
                                               (fam == null || string.Equals(s.FamilyName, fam, StringComparison.OrdinalIgnoreCase)))
                   // a family name alone: its first type
                   ?? (fam == null ? symbols.FirstOrDefault(s => string.Equals(s.FamilyName, type, StringComparison.OrdinalIgnoreCase)) : null);
        }

        /// <summary>
        /// Choices for the window: the KH families loaded (value = code; mount ceiling / floor / wall), then other family
        /// types (value = 'Family : Type', mount null).
        /// </summary>
        static readonly HashSet<string> AlongRuns = new HashSet<string> { "ceiling", "floor", "wall", "soffit", "channel", "floor_frame", "riser_slab", "riser_wall" };

        internal static List<(string Label, string Value, string Mount)> FamilyOptions(Document doc)
        {
            var kh = FamilyBuilder.Loaded(doc);
            var list = kh.Select(kv => (Symbol: kv.Value, Code: kv.Key, Mount: SupportPlanner.KhMount(kv.Value)))
                .Where(x => AlongRuns.Contains(x.Mount))
                .OrderBy(x => x.Code)
                .Select(x => ($"{x.Code}  {x.Symbol.FamilyName.Replace('_', ' ')}  [{x.Mount}]", x.Code, x.Mount)).ToList();
            var khNames = new HashSet<string>(kh.Values.Select(s => s.FamilyName));
            list.AddRange(SupportFamilyTypes(doc).Where(t => !khNames.Contains(t.Split(new[] { " : " }, StringSplitOptions.None)[0]))
                                                 .Select(t => (t, t, (string)null)));
            return list;
        }

        /// <summary>Family types offered for supports: Generic Models, Pipe / Duct Accessories, Mechanical and Specialty Equipment.</summary>
        internal static List<string> SupportFamilyTypes(Document doc)
        {
            var cats = new List<BuiltInCategory>
            {
                BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_PipeAccessory, BuiltInCategory.OST_DuctAccessory,
                BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_SpecialityEquipment,
            };
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).WherePasses(new ElementMulticategoryFilter(cats))
                .Cast<FamilySymbol>().Select(s => s.FamilyName + " : " + s.Name).OrderBy(s => s).ToList();
        }

        static List<Element> ToDelete(CommandContext ctx)
        {
            var existing = SupportPlanner.Existing(ctx.Doc);
            if (ctx.Bool("all")) return existing.Select(x => x.Element).ToList();
            var hosts = new HashSet<long>(SupportPlanner.Targets(ctx).Select(e => e.Id.Id()));
            return existing.Where(x => hosts.Contains(x.Host)).Select(x => x.Element).ToList();
        }

        static object Export(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var rows = new List<IList<object>>();
            foreach (var (e, host, comment) in SupportPlanner.Existing(doc))
            {
                var run = doc.GetElement(RevitUtil.ToId(host));
                var pt = (e.Location as LocationPoint)?.Point ?? e.get_BoundingBox(null)?.Min;
                double.TryParse(SupportPlanner.Field(comment, "rod"), System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out var rod);
                var arm = SupportPlanner.Field(comment, "arm");
                var leg = SupportPlanner.Field(comment, "leg");
                var on = SupportPlanner.Field(comment, "on");
                object rodCell = SupportPlanner.Field(comment, "brace") is string brace ? $"R-09 {brace} brace"
                    : SupportPlanner.Field(comment, "tier") != null ? "upper tier (on the rods of the tier below)"
                    : on == "channel" ? "clamp on a shared trapeze, stand-off " + SupportPlanner.Field(comment, "standoff") + " mm"
                    : on == "frame" ? "clamp on a floor frame, stand-off " + (SupportPlanner.Field(comment, "standoff") ?? SupportPlanner.Field(comment, "hanger")) + " mm"
                    : on == "slab" ? "riser support on the slab"
                    : on == "riser_wall" ? "riser wall bracket, wall to axis " + SupportPlanner.Field(comment, "wd") + " mm"
                    : on == "soffit" ? "strap on the soffit, gap " + SupportPlanner.Field(comment, "gap") + " mm"
                    : rod > 0 ? (object)rod
                    : arm != null ? "wall bracket, arm " + arm + " mm"
                    : leg != null ? (SupportPlanner.Field(comment, "group") != null ? "floor frame" : "floor stand") + ", leg " + leg + " mm"
                    : "no structure found";
                rows.Add(new List<object>
                {
                    e.Id.Id(), SupportPlanner.Field(comment, "system"), host,
                    run == null ? "(run deleted)" : RevitUtil.TypeName(doc, run),
                    SupportPlanner.Field(comment, "size"), rodCell,
                    (run as MEPCurve)?.ReferenceLevel?.Name,
                    e is FamilyInstance fi ? fi.Symbol.FamilyName + " : " + fi.Symbol.Name : "KH simple support",
                    (e as FamilyInstance)?.LookupParameter(FamilyBuilder.ProductParam)?.AsString(),
                    pt == null ? null : (object)Math.Round(pt.X * 304.8), pt == null ? null : (object)Math.Round(pt.Y * 304.8),
                    pt == null ? null : (object)Math.Round(pt.Z * 304.8),
                });
            }
            if (rows.Count == 0) throw new CommandException("No KH supports in the model yet (place_supports).");
            var file = ctx.Str("file_name", doc.Title + " - MEP supports");
            var path = ExcelWriter.WriteTable(file, doc.Title + " - MEP supports",
                new[] { "Support id", "System", "Run id", "Run type", "Run size (mm)", "Rod (mm)", "Level", "Support type", "Product", "X (mm)", "Y (mm)", "Z (mm)" }, rows);
            var totals = rows.GroupBy(r => (string)r[1]).ToDictionary(g => g.Key ?? "?", g => new
            {
                supports = g.Count(),
                rod_total_m = Math.Round(g.Select(r => r[5] is double d ? d : 0).Sum() / 1000, 1),
            });
            return new { file = path, supports = rows.Count, by_system = totals };
        }
    }
}
