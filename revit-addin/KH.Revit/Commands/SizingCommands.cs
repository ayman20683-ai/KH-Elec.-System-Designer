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
    /// KH Tray Sizer inside Revit. The cables of each tray are written in its
    /// KH_Cables parameter, e.g. "CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3",
    /// or passed in the call. KH_Fill receives the result.
    /// </summary>
    public static class SizingCommands
    {
        public const string CablesParam = "KH_Cables";
        public const string FillParam = "KH_Fill";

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
                Name = "size_trays",
                Description = "Preview tray sizes (args: element_ids? | all?, cables? text or list, formation, method, fill_limit, spare). Uses each tray's KH_Cables when cables is omitted. Changes nothing.",
                Run = ctx => new { catalog = Catalog.Source, rows = Evaluate(ctx).Select(r => r.ToJson()).ToList() },
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "apply_tray_sizes",
                Description = "Size the trays and apply the result (same args as size_trays, plus only_too_small?). Writes width/height, KH_Fill, and KH_Cables when cables are given.",
                Modifies = true,
                Describe = c =>
                {
                    var rows = Evaluate(c);
                    return "Resize " + rows.Count(r => ShouldResize(r, c.Bool("only_too_small"))) + " of " + rows.Count + " cable tray(s) with the KH Tray Sizer";
                },
                Run = Apply,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "export_tray_sizes",
                Description = "Tray sizing report to Excel (same args as size_trays, plus file_name?).",
                Run = Export,
            });
        }

        // --------------------------------------------------------------- model

        internal sealed class Row
        {
            public long Id;
            public string Level;
            public double? CurrentW, CurrentH;
            public string Cables;
            public TrayResult Result;
            public string Status;   // ok | too small | larger than needed | no cables | error
            public string Message;

            public bool NeedsChange => Result != null && Status != "ok";

            public object ToJson() => new
            {
                id = Id,
                level = Level,
                current = CurrentW == null ? null : CurrentW + " x " + CurrentH,
                cables = Cables,
                recommended = Result == null ? null : Result.WidthMm + " x " + Result.DepthMm,
                fill_pct = Result?.FillPct,
                width_utilisation_pct = Result?.WidthUtilisationPct,
                cable_count = Result?.CableCount,
                status = Status,
                message = Message,
            };
        }

        static List<Element> Trays(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var trayCat = Category.GetCategory(doc, BuiltInCategory.OST_CableTray)?.Id;
            IEnumerable<Element> candidates;
            if (ctx.Args["element_ids"] is JArray)
                candidates = ctx.Ids().Select(id => doc.GetElement(RevitUtil.ToId(id)));
            else if (ctx.Bool("all"))
                candidates = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_CableTray).WhereElementIsNotElementType();
            else
                candidates = ctx.UiDoc.Selection.GetElementIds().Select(id => doc.GetElement(id));

            var trays = candidates.Where(e => e?.Category != null && e.Category.Id == trayCat).ToList();
            if (trays.Count == 0)
                throw new CommandException("No cable trays: select some trays first (fittings are skipped), or use all = true.");
            return trays;
        }

        /// <summary>Cables from the call (text or list), or null to read each tray's KH_Cables.</summary>
        static List<CableEntry> CablesFromArgs(CommandContext ctx)
        {
            var token = ctx.Args["cables"];
            if (token == null || token.Type == JTokenType.Null) return null;
            if (token.Type == JTokenType.String) return TraySizer.Parse(token.ToString());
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
            var formation = ctx.Str("formation", "touching");
            var method = ctx.Str("method", "fill_ratio");
            var fill = ctx.Double("fill_limit") ?? 0.40;
            var spare = ctx.Double("spare") ?? 0.25;

            var rows = new List<Row>();
            foreach (var tray in Trays(ctx))
            {
                var row = new Row
                {
                    Id = tray.Id.Id(),
                    Level = (tray as MEPCurve)?.ReferenceLevel?.Name,
                    CurrentW = RevitUtil.Metric(tray, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, UnitTypeId.Millimeters),
                    CurrentH = RevitUtil.Metric(tray, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, UnitTypeId.Millimeters),
                };
                rows.Add(row);
                try
                {
                    List<CableEntry> cables = given;
                    if (cables == null)
                    {
                        row.Cables = tray.LookupParameter(CablesParam)?.AsString();
                        if (string.IsNullOrWhiteSpace(row.Cables))
                        {
                            row.Status = "no cables";
                            row.Message = "KH_Cables is empty";
                            continue;
                        }
                        cables = TraySizer.Parse(row.Cables);
                    }
                    else row.Cables = TraySizer.Format(cables);

                    row.Result = TraySizer.Size(cables, formation, method, fill, spare);
                    row.Status = StatusOf(row);
                }
                catch (CommandException e)
                {
                    row.Status = "error";
                    row.Message = e.Message;
                }
            }
            return rows;
        }

        static string StatusOf(Row row)
        {
            if (row.CurrentW == null || row.CurrentH == null) return "too small";
            var w = row.CurrentW.Value; var h = row.CurrentH.Value;
            var r = row.Result;
            if (Math.Abs(w - r.WidthMm) < 0.5 && Math.Abs(h - r.DepthMm) < 0.5) return "ok";
            var tooSmall = h < r.MaxOdMm - 0.01 || (r.Method == "single_layer" ? w < r.WidthMm : w * h < r.WidthMm * r.DepthMm);
            return tooSmall ? "too small" : "larger than needed";
        }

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
            EditCommands.InTransaction(doc, "KH Tray Sizer", () =>
            {
                foreach (var row in rows.Where(r => r.Result != null))
                {
                    var tray = doc.GetElement(RevitUtil.ToId(row.Id));
                    try
                    {
                        if (ShouldResize(row, onlyTooSmall))
                        {
                            tray.get_Parameter(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM).Set(Ft(row.Result.WidthMm));
                            tray.get_Parameter(BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM).Set(Ft(row.Result.DepthMm));
                            resized++;
                        }
                        var fillParam = tray.LookupParameter(FillParam);
                        if (fillParam != null && !fillParam.IsReadOnly) fillParam.Set(FillText(row.Result));
                        else missingParams = true;
                        if (writeCables)
                        {
                            var cablesParam = tray.LookupParameter(CablesParam);
                            if (cablesParam != null && !cablesParam.IsReadOnly) cablesParam.Set(row.Cables);
                            else missingParams = true;
                        }
                    }
                    catch (Exception e)
                    {
                        failed.Add(new { id = row.Id, reason = e.Message });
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
                note = missingParams ? "Some trays have no KH_Fill / KH_Cables parameter: run ensure_kh_parameters to add them." : null,
            };
        }

        internal static bool ShouldResize(Row r, bool onlyTooSmall) =>
            onlyTooSmall ? r.Result != null && r.Status == "too small" : r.NeedsChange;

        public static string FillText(TrayResult r) =>
            (r.FillPct != null
                ? r.FillPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "% / " + r.FillLimitPct + "%"
                : "width " + r.WidthUtilisationPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%")
            + " (" + r.WidthMm + "x" + r.DepthMm + ", " + r.CableCount + " cables)";

        // -------------------------------------------------------------- export

        internal static object Export(CommandContext ctx)
        {
            var rows = Evaluate(ctx);
            var title = "KH Tray Sizer - " + ctx.Doc.Title;
            var path = ExcelWriter.WriteTable(
                ctx.Str("file_name") ?? "Tray sizes " + ctx.Doc.Title + " " + DateTime.Now.ToString("yyyyMMdd-HHmm"),
                title,
                new[] { "Element Id", "Level", "Current (mm)", "Cables", "Recommended (mm)", "Fill %", "Width used %", "Cables count", "Status", "Note" },
                rows.Select(r => (IList<object>)new object[]
                {
                    r.Id, r.Level, r.CurrentW == null ? null : r.CurrentW + " x " + r.CurrentH, r.Cables,
                    r.Result == null ? null : r.Result.WidthMm + " x " + r.Result.DepthMm,
                    r.Result?.FillPct, r.Result?.WidthUtilisationPct, r.Result?.CableCount, r.Status, r.Message,
                }));
            return new { path, trays = rows.Count, catalog = Catalog.Source };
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
