using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using KH.Revit.Sizing;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    /// <summary>
    /// KH Containment Sizer inside Revit: cable trays, trunking and conduits.
    ///
    /// The cables of each element are written in its KH_Cables parameter, e.g.
    /// "CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3", or passed in the call.
    /// KH_Fill receives the result.
    ///
    /// Revit has no trunking category: trunking is modelled as a cable tray
    /// whose family or type name contains "trunk" (change with trunking_keyword).
    /// </summary>
    public static class SizingCommands
    {
        public const string CablesParam = "KH_Cables";
        public const string FillParam = "KH_Fill";
        const string ArgsHelp = "args: element_ids? | all?, system? (auto|tray|trunking|conduit), cables? (text or list; " +
                                "omit to use each element's KH_Cables), formation, method, fill_limit, spare, trunking_keyword?";

        // Fixed GUIDs: every project gets the very same shared parameters.
        static readonly Guid CablesGuid = new Guid("5B2C6E1A-7D44-4E0B-9C1F-0A6E2F3B8D11");
        static readonly Guid FillGuid = new Guid("5B2C6E1A-7D44-4E0B-9C1F-0A6E2F3B8D12");

        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "ensure_kh_parameters",
                Description = "Add the KH_Cables and KH_Fill text parameters to Cable Trays and Conduits (once per project).",
                Modifies = true,
                Describe = _ => "Add the shared parameters KH_Cables and KH_Fill to Cable Trays and Conduits",
                Run = EnsureParameters,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "size_containment",
                Description = "Preview sizes of cable trays, trunking and conduits. Changes nothing. " + ArgsHelp,
                Run = ctx => new { catalog = Catalog.Source, rows = Evaluate(ctx).Select(r => r.ToJson()).ToList() },
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "apply_containment_sizes",
                Description = "Size and apply: width/height (trays, trunking) or diameter (conduits), KH_Fill, and KH_Cables when cables are given. " +
                              ArgsHelp + ", only_too_small?",
                Modifies = true,
                Describe = c =>
                {
                    var rows = Evaluate(c);
                    return "Resize " + rows.Count(r => ShouldResize(r, c.Bool("only_too_small"))) + " of " + rows.Count +
                           " element(s) with the KH Containment Sizer";
                },
                Run = Apply,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "export_containment_sizes",
                Description = "Containment sizing report to Excel. " + ArgsHelp + ", file_name?",
                Run = Export,
            });
        }

        // --------------------------------------------------------------- model

        internal sealed class Row
        {
            public long Id;
            public string System;
            public string TypeName;
            public string Level;
            public double? CurrentW, CurrentH, CurrentD;
            public string Cables;
            public SizeResult Result;
            public string Status;   // ok | too small | larger than needed | no cables | error
            public string Message;

            public bool NeedsChange => Result != null && Status != "ok";

            public string CurrentText => System == Systems.Conduit
                ? (CurrentD == null ? null : "Ø" + CurrentD)
                : (CurrentW == null ? null : CurrentW + " x " + CurrentH);

            public object ToJson() => new
            {
                id = Id,
                system = System,
                type = TypeName,
                level = Level,
                current = CurrentText,
                cables = Cables,
                recommended = Result?.SizeText,
                fill_pct = Result?.FillPct,
                fill_limit_pct = Result?.FillLimitPct,
                width_utilisation_pct = Result?.WidthUtilisationPct,
                cable_count = Result?.CableCount,
                status = Status,
                message = Message,
            };
        }

        static (ElementId Tray, ElementId Conduit) Categories(Document doc) =>
            (Category.GetCategory(doc, BuiltInCategory.OST_CableTray)?.Id,
             Category.GetCategory(doc, BuiltInCategory.OST_Conduit)?.Id);

        /// <summary>tray, trunking, conduit, or null when the element is none of them.</summary>
        internal static string SystemOf(Document doc, Element e, string keyword = "trunk")
        {
            if (e?.Category == null) return null;
            var (tray, conduit) = Categories(doc);
            if (conduit != null && e.Category.Id == conduit) return Systems.Conduit;
            if (tray == null || e.Category.Id != tray) return null;
            var names = (RevitUtil.FamilyName(doc, e) + " " + RevitUtil.TypeName(doc, e)).ToLowerInvariant();
            return names.Contains((keyword ?? "trunk").ToLowerInvariant()) ? Systems.Trunking : Systems.Tray;
        }

        static List<(Element Element, string System)> Targets(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var wanted = (ctx.Str("system", "auto") ?? "auto").ToLowerInvariant();
            if (wanted != "auto" && wanted != Systems.Tray && wanted != Systems.Trunking && wanted != Systems.Conduit)
                throw new CommandException("system must be auto, tray, trunking or conduit.");
            var keyword = ctx.Str("trunking_keyword", "trunk");

            IEnumerable<Element> candidates;
            if (ctx.Args["element_ids"] is JArray)
                candidates = ctx.Ids().Select(id => doc.GetElement(RevitUtil.ToId(id)));
            else if (ctx.Bool("all"))
                candidates = new FilteredElementCollector(doc)
                    .WherePasses(new ElementMulticategoryFilter(new List<BuiltInCategory> { BuiltInCategory.OST_CableTray, BuiltInCategory.OST_Conduit }))
                    .WhereElementIsNotElementType();
            else
                candidates = ctx.UiDoc.Selection.GetElementIds().Select(id => doc.GetElement(id));

            var targets = new List<(Element, string)>();
            foreach (var e in candidates)
            {
                var detected = SystemOf(doc, e, keyword);
                if (detected == null) continue;               // fittings, other categories
                if (wanted == "auto") targets.Add((e, detected));
                else if (wanted == Systems.Conduit) { if (detected == Systems.Conduit) targets.Add((e, detected)); }
                else if (detected != Systems.Conduit) targets.Add((e, wanted)); // tray/trunking override
            }
            if (targets.Count == 0)
                throw new CommandException("No cable trays or conduits: select some first (fittings are skipped), or use all = true.");
            return targets;
        }

        /// <summary>Cables from the call (text or list), or null to read each element's KH_Cables.</summary>
        static List<CableEntry> CablesFromArgs(CommandContext ctx)
        {
            var token = ctx.Args["cables"];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.String) return ContainmentSizer.Parse(token.ToString());
            return ((JArray)token).Select(t => new CableEntry
            {
                Code = t["code"]?.Type == JTokenType.String ? t["code"].ToString() : null,
                OdMm = t["od_mm"] == null || t["od_mm"].Type == JTokenType.Null ? (double?)null : t["od_mm"].Value<double>(),
                Qty = t["qty"]?.Value<int>() ?? 1,
            }).ToList();
        }

        internal static List<Row> Evaluate(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var given = CablesFromArgs(ctx);
            // values not given: the user's saved defaults (KH library), else the standard ones
            var defaults = UserDefaults.For(doc.Title);
            var formation = ctx.Str("formation", defaults.TrayFormation);
            var method = ctx.Str("method", defaults.TrayMethod);
            var fill = ctx.Double("fill_limit");
            var spare = ctx.Double("spare");

            var rows = new List<Row>();
            foreach (var (e, system) in Targets(ctx))
            {
                var row = new Row
                {
                    Id = e.Id.Id(),
                    System = system,
                    TypeName = RevitUtil.TypeName(doc, e),
                    Level = (e as MEPCurve)?.ReferenceLevel?.Name,
                };
                if (system == Systems.Conduit)
                    row.CurrentD = RevitUtil.Metric(e, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, UnitTypeId.Millimeters);
                else
                {
                    row.CurrentW = RevitUtil.Metric(e, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, UnitTypeId.Millimeters);
                    row.CurrentH = RevitUtil.Metric(e, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, UnitTypeId.Millimeters);
                }
                rows.Add(row);
                try
                {
                    var cables = given;
                    if (cables == null)
                    {
                        row.Cables = e.LookupParameter(CablesParam)?.AsString();
                        if (string.IsNullOrWhiteSpace(row.Cables))
                        {
                            row.Status = "no cables";
                            row.Message = "KH_Cables is empty";
                            continue;
                        }
                        cables = ContainmentSizer.Parse(row.Cables);
                    }
                    else row.Cables = ContainmentSizer.Format(cables);

                    switch (system)
                    {
                        case Systems.Conduit: row.Result = ContainmentSizer.SizeConduit(cables); break;
                        case Systems.Trunking: row.Result = ContainmentSizer.SizeTrunking(cables, fill ?? defaults.TrunkingFill, spare ?? defaults.TrunkingSpare); break;
                        default: row.Result = ContainmentSizer.SizeTray(cables, formation, method, fill ?? defaults.TrayFill, spare ?? defaults.TraySpare); break;
                    }
                    row.Status = StatusOf(row);
                }
                catch (CommandException ex)
                {
                    row.Status = "error";
                    row.Message = ex.Message;
                }
            }
            return rows;
        }

        static string StatusOf(Row row)
        {
            var r = row.Result;
            if (row.System == Systems.Conduit)
            {
                if (row.CurrentD == null) return "too small";
                var d = row.CurrentD.Value;
                if (Math.Abs(d - r.SizeMm) < 0.5) return "ok";
                return d < r.SizeMm ? "too small" : "larger than needed";
            }

            if (row.CurrentW == null || row.CurrentH == null) return "too small";
            var w = row.CurrentW.Value; var h = row.CurrentH.Value;
            if (Math.Abs(w - r.WidthMm) < 0.5 && Math.Abs(h - r.DepthMm) < 0.5) return "ok";
            bool tooSmall;
            if (row.System == Systems.Trunking)
                tooSmall = Math.Min(w, h) < r.MaxOdMm - 0.01 || w * h < r.WidthMm * r.DepthMm;
            else
                tooSmall = h < r.MaxOdMm - 0.01 || (r.Method == "single_layer" ? w < r.WidthMm : w * h < r.WidthMm * r.DepthMm);
            return tooSmall ? "too small" : "larger than needed";
        }

        internal static bool ShouldResize(Row r, bool onlyTooSmall) =>
            onlyTooSmall ? r.Result != null && r.Status == "too small" : r.NeedsChange;

        // --------------------------------------------------------------- apply

        static object Apply(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var rows = Evaluate(ctx);
            var writeCables = CablesFromArgs(ctx) != null;
            var onlyTooSmall = ctx.Bool("only_too_small");
            double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

            var resized = 0;
            var missingParams = false;
            var failed = new List<object>();
            EditCommands.InTransaction(doc, "KH Containment Sizer", () =>
            {
                foreach (var row in rows.Where(r => r.Result != null))
                {
                    var e = doc.GetElement(RevitUtil.ToId(row.Id));
                    try
                    {
                        if (ShouldResize(row, onlyTooSmall))
                        {
                            if (row.System == Systems.Conduit)
                            {
                                var p = e.get_Parameter(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM);
                                p.Set(Ft(row.Result.SizeMm));
                                var now = UnitUtils.ConvertFromInternalUnits(p.AsDouble(), UnitTypeId.Millimeters);
                                if (Math.Abs(now - row.Result.SizeMm) > 0.5)
                                    throw new InvalidOperationException("Ø" + row.Result.SizeMm + " is not in this conduit type's size list (Revit kept Ø" + Math.Round(now, 1) + ")");
                            }
                            else
                            {
                                e.get_Parameter(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM).Set(Ft(row.Result.WidthMm));
                                e.get_Parameter(BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM).Set(Ft(row.Result.DepthMm));
                            }
                            resized++;
                        }
                        var fillParam = e.LookupParameter(FillParam);
                        if (fillParam != null && !fillParam.IsReadOnly) fillParam.Set(FillText(row.Result));
                        else missingParams = true;
                        if (writeCables)
                        {
                            var cablesParam = e.LookupParameter(CablesParam);
                            if (cablesParam != null && !cablesParam.IsReadOnly) cablesParam.Set(row.Cables);
                            else missingParams = true;
                        }
                    }
                    catch (Exception ex)
                    {
                        failed.Add(new { id = row.Id, reason = ex.Message });
                    }
                }
                return 0;
            });
            return new
            {
                resized,
                already_ok = rows.Count(r => r.Status == "ok"),
                skipped = rows.Where(r => r.Result == null).Select(r => new { id = r.Id, status = r.Status, message = r.Message }).ToList(),
                failed,
                note = missingParams ? "Some elements have no KH_Fill / KH_Cables parameter: run ensure_kh_parameters to add them." : null,
            };
        }

        public static string FillText(SizeResult r) =>
            (r.FillPct != null
                ? r.FillPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "% / " + r.FillLimitPct + "%"
                : "width " + r.WidthUtilisationPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%")
            + " (" + r.SizeText.Replace(" ", "") + ", " + r.CableCount + " cables)";

        // -------------------------------------------------------------- export

        internal static object Export(CommandContext ctx)
        {
            var rows = Evaluate(ctx);
            var title = "KH Containment Sizer - " + ctx.Doc.Title;
            var path = ExcelWriter.WriteTable(
                ctx.Str("file_name") ?? "Containment sizes " + ctx.Doc.Title + " " + DateTime.Now.ToString("yyyyMMdd-HHmm"),
                title,
                new[] { "Element Id", "System", "Type", "Level", "Current (mm)", "Cables", "Recommended (mm)",
                        "Fill %", "Limit %", "Width used %", "Cables count", "Status", "Note" },
                rows.Select(r => (IList<object>)new object[]
                {
                    r.Id, r.System, r.TypeName, r.Level, r.CurrentText, r.Cables, r.Result?.SizeText,
                    r.Result?.FillPct, r.Result?.FillLimitPct, r.Result?.WidthUtilisationPct, r.Result?.CableCount, r.Status, r.Message,
                }));
            return new { path, elements = rows.Count, catalog = Catalog.Source };
        }

        // ---------------------------------------------------------- parameters

        static object EnsureParameters(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var app = doc.Application;
            var wanted = new[] { (CablesParam, CablesGuid, "Cables in this tray, e.g. CU-XLPE-4C-95 x6; OD26.5 x3"),
                                 (FillParam, FillGuid, "Result of the KH Tray Sizer") };

            var bound = new HashSet<string>();
            var it = doc.ParameterBindings.ForwardIterator();
            while (it.MoveNext()) bound.Add(it.Key.Name);
            var todo = wanted.Where(w => !bound.Contains(w.Item1)).ToList();
            if (todo.Count == 0) return new { added = new string[0], note = "Already in this project." };

            var original = app.SharedParametersFilename;
            var temp = Path.Combine(Path.GetTempPath(), "KH-Elec-shared-parameters.txt");
            File.WriteAllText(temp, "");
            try
            {
                app.SharedParametersFilename = temp;
                var file = app.OpenSharedParameterFile();
                var group = file.Groups.get_Item("KH Elec") ?? file.Groups.Create("KH Elec");

                var categories = app.Create.NewCategorySet();
                categories.Insert(Category.GetCategory(doc, BuiltInCategory.OST_CableTray));
                categories.Insert(Category.GetCategory(doc, BuiltInCategory.OST_Conduit));
                var binding = app.Create.NewInstanceBinding(categories);

                EditCommands.InTransaction(doc, "Add KH parameters", () =>
                {
                    foreach (var (name, guid, description) in todo)
                    {
                        var def = group.Definitions.get_Item(name) ?? group.Definitions.Create(
                            new ExternalDefinitionCreationOptions(name, SpecTypeId.String.Text) { GUID = guid, Description = description });
                        doc.ParameterBindings.Insert(def, binding, GroupTypeId.Data);
                    }
                    return 0;
                });
            }
            finally
            {
                try { app.SharedParametersFilename = original ?? ""; } catch { /* keep going */ }
                try { File.Delete(temp); } catch { /* temp file */ }
            }
            return new { added = todo.Select(t => t.Item1).ToList(), categories = new[] { "Cable Trays", "Conduits" } };
        }
    }
}
