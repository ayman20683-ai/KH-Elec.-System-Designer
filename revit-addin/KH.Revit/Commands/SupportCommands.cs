using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using KH.Revit.Supports;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    /// <summary>MEP supports (hangers) for ducts, pipes, cable trays and conduits.</summary>
    public static class SupportCommands
    {
        const string ArgsHelp = "args: element_ids? | view? (active view) | all? (model) | else the selection; systems? [duct, pipe, tray, conduit]; " +
                                "include_links? (look for slabs / beams in linked models, default true); max_rod_m? (default 6); project?; " +
                                "rules? {system: [{max_size_mm?, match?, spacing_m, end_m?}]} to override the saved spacing for this call";

        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "preview_supports",
                Description = "Where MEP supports would go (count per run, spacing rule, rod lengths, runs with no slab / beam above). Changes nothing. " + ArgsHelp,
                Run = ctx => Summary(PlanFor(ctx), ctx, placed: null),
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "place_supports",
                Description = "Place MEP supports along ducts, pipes, cable trays and conduits. " + ArgsHelp +
                              "; family_type? ('Family : Type' of your hanger family; omit = simple Generic Model supports); " +
                              "width_parameter? (default Width); rod_parameter? (default Rod Length); replace? (remove this tool's earlier supports on these runs, default true)",
                Modifies = true,
                Describe = ctx =>
                {
                    var plans = PlanFor(ctx);
                    return $"Place {plans.Sum(p => p.Points.Count)} MEP support(s) on {plans.Count(p => p.Points.Count > 0)} run(s)" +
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
                Name = "export_supports",
                Description = "Excel list of the KH supports in the model (host run, system, size, rod length, level, position), with totals per system. args: file_name?",
                Run = Export,
            });
        }

        internal static List<HostPlan> PlanFor(CommandContext ctx) =>
            SupportPlanner.WithStructureView(ctx.Doc, view => PlanIn(ctx, view));

        static List<HostPlan> PlanIn(CommandContext ctx, View3D view) =>
            SupportPlanner.Plan(ctx.Doc, SupportPlanner.Targets(ctx), RulesFor(ctx), view,
                                ctx.Bool("include_links", true), ctx.Double("max_rod_m") ?? 6);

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

        static object Summary(List<HostPlan> plans, CommandContext ctx, object placed)
        {
            var bySystem = plans.GroupBy(p => p.System).ToDictionary(g => g.Key, g => new
            {
                runs = g.Count(),
                supports = g.Sum(p => p.Points.Count),
                length_m = Math.Round(g.Sum(p => p.LengthM), 1),
                no_structure = g.Sum(p => p.Points.Count(x => x.RodMm == null)),
                skipped_runs = g.Count(p => p.Status == "skipped"),
                rules = g.Where(p => p.Rule != null).Select(p => p.Rule.Describe + " [" + p.Rule.Source + "]").Distinct().ToList(),
            });
            return new
            {
                supports = plans.Sum(p => p.Points.Count),
                runs = plans.Count,
                by_system = bySystem,
                placed,
                rows = plans.Take(300).Select(p => p.ToJson()).ToList(),
                more_rows = Math.Max(0, plans.Count - 300),
                note = "Rod = from the slab / beam above to the underside of the run. Conduit spacing is NEC 2017; " +
                       "tray, duct and pipe spacing are project defaults unless you saved your own rules.",
            };
        }

        static object Place(CommandContext ctx)
        {
            var doc = ctx.Doc;
            FamilySymbol symbol = null;
            var familyType = ctx.Str("family_type");
            if (!string.IsNullOrWhiteSpace(familyType))
            {
                symbol = FindSymbol(doc, familyType)
                         ?? throw new CommandException($"Family type '{familyType}' is not loaded. Use 'Family : Type' as shown in the Project Browser.");
            }
            var widthParam = ctx.Str("width_parameter", "Width");
            var rodParam = ctx.Str("rod_parameter", "Rod Length");
            var missing = new HashSet<string>();
            var failed = new List<string>();
            var removed = 0;
            List<HostPlan> plans = null;
            var created = EditCommands.InTransaction(doc, "Place MEP supports", () =>
            {
                plans = SupportPlanner.WithStructureView(doc, view => PlanIn(ctx, view));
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
                        try
                        {
                            ids.Add(symbol == null
                                ? SupportPlanner.PlaceShape(doc, plan, p)
                                : SupportPlanner.PlaceFamily(doc, plan, p, symbol, widthParam, rodParam, missing));
                        }
                        catch (Exception ex) when (!(ex is CommandException))
                        {
                            if (failed.Count < 20) failed.Add($"run {plan.Id} at {p.PositionM:0.0} m: {ex.Message}");
                        }
                    }
                return ids;
            });
            return Summary(plans, ctx, new
            {
                created = created.Count,
                removed_old = removed,
                as_family = symbol == null ? null : symbol.FamilyName + " : " + symbol.Name,
                parameters_not_found = missing.Count > 0 ? missing.ToList() : null,
                failed = failed.Count > 0 ? failed : null,
                ids = created.Take(500).Select(id => id.Id()).ToList(),
            });
        }

        internal static FamilySymbol FindSymbol(Document doc, string name)
        {
            var parts = name.Split(new[] { ':' }, 2);
            var fam = parts.Length == 2 ? parts[0].Trim() : null;
            var type = parts[parts.Length - 1].Trim();
            return new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>()
                .FirstOrDefault(s => string.Equals(s.Name, type, StringComparison.OrdinalIgnoreCase) &&
                                     (fam == null || string.Equals(s.FamilyName, fam, StringComparison.OrdinalIgnoreCase)));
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
                rows.Add(new List<object>
                {
                    e.Id.Id(), SupportPlanner.Field(comment, "system"), host,
                    run == null ? "(run deleted)" : RevitUtil.TypeName(doc, run),
                    SupportPlanner.Field(comment, "size"), rod > 0 ? (object)rod : "no structure found",
                    (run as MEPCurve)?.ReferenceLevel?.Name,
                    e is FamilyInstance fi ? fi.Symbol.FamilyName + " : " + fi.Symbol.Name : "KH simple support",
                    pt == null ? null : (object)Math.Round(pt.X * 304.8), pt == null ? null : (object)Math.Round(pt.Y * 304.8),
                    pt == null ? null : (object)Math.Round(pt.Z * 304.8),
                });
            }
            if (rows.Count == 0) throw new CommandException("No KH supports in the model yet (place_supports).");
            var file = ctx.Str("file_name", doc.Title + " - MEP supports");
            var path = ExcelWriter.WriteTable(file, doc.Title + " - MEP supports",
                new[] { "Support id", "System", "Run id", "Run type", "Run size (mm)", "Rod (mm)", "Level", "Support type", "X (mm)", "Y (mm)", "Z (mm)" }, rows);
            var totals = rows.GroupBy(r => (string)r[1]).ToDictionary(g => g.Key ?? "?", g => new
            {
                supports = g.Count(),
                rod_total_m = Math.Round(g.Select(r => r[5] is double d ? d : 0).Sum() / 1000, 1),
            });
            return new { file = path, supports = rows.Count, by_system = totals };
        }
    }
}
