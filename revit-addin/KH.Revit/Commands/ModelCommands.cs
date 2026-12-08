using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using KH.Revit.Util;

namespace KH.Revit.Commands
{
    /// <summary>Read-only commands: they never change the model.</summary>
    public static class ModelCommands
    {
        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "status",
                Description = "Revit version, the open model, and whether it is workshared.",
                Run = Status,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "list_commands",
                Description = "All commands this add-in understands.",
                Run = _ => CommandRegistry.All.Select(c => new { name = c.Name, description = c.Description, modifies_model = c.Modifies, extension = c.IsExternal }).ToList(),
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "list_links",
                Description = "Revit links in the model: name, loaded or not, and instance count.",
                Run = ListLinks,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "count_elements",
                Description = "Count elements of a category (args: category, include_links, view_only).",
                Run = Count,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "list_elements",
                Description = "List elements with chosen parameters (args: category, parameters[], include_links, view_only, limit).",
                Run = List,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "takeoff",
                Description = "Quantity takeoff grouped by category/family/type: count, length m, area m², volume m³ (args: category?, include_links, view_only).",
                Run = ctx => TakeoffRows(ctx),
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "model_health",
                Description = "Model health check: warnings, file size, in-place families, CAD imports, unloaded links, views not on sheets.",
                Run = Health,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "select_elements",
                Description = "Select elements in Revit and zoom to them (args: element_ids). Changes the selection only.",
                Run = Select,
            });
        }

        // ------------------------------------------------------------- status

        static object Status(CommandContext ctx)
        {
            var app = ctx.UiApp.Application;
            var uidoc = ctx.UiApp.ActiveUIDocument;
            if (uidoc == null)
                return new { revit_version = app.VersionNumber, document = (string)null, note = "No model is open." };
            var doc = uidoc.Document;
            return new
            {
                revit_version = app.VersionNumber,
                document = doc.Title,
                path = doc.PathName,
                is_workshared = doc.IsWorkshared,
                is_family = doc.IsFamilyDocument,
                active_view = uidoc.ActiveView?.Name,
                units = "length m, area m², volume m³ unless a parameter says otherwise",
            };
        }

        // -------------------------------------------------------------- links

        static object ListLinks(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var instances = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToList();
            return new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)).Cast<RevitLinkType>()
                .Select(t => new
                {
                    name = t.Name,
                    type_id = t.Id.Id(),
                    loaded = RevitLinkType.IsLoaded(doc, t.Id),
                    instances = instances.Count(i => i.GetTypeId() == t.Id),
                })
                .ToList();
        }

        // ----------------------------------------------------------- elements

        /// <summary>(source name, document, elements) for the host and, optionally, every loaded link.</summary>
        internal static IEnumerable<(string Source, Document Doc, List<Element> Elements)> Collect(CommandContext ctx)
        {
            var host = ctx.Doc;
            var categoryName = ctx.Str("category");
            var viewOnly = ctx.Bool("view_only");

            var hostCat = categoryName == null ? null : RevitUtil.ResolveCategory(host, categoryName)
                ?? throw new CommandException("Unknown category '" + categoryName + "'. Use the Revit name, e.g. 'Walls', 'Cable Trays', 'Pipes'.");

            FilteredElementCollector HostCollector() =>
                viewOnly ? new FilteredElementCollector(host, ctx.UiDoc.ActiveView.Id) : new FilteredElementCollector(host);

            yield return ("host: " + host.Title, host, Filter(HostCollector(), hostCat));

            if (!ctx.Bool("include_links")) yield break;
            foreach (var (instance, linkDoc) in RevitUtil.Links(host))
            {
                Category linkCat = null;
                if (categoryName != null)
                {
                    linkCat = RevitUtil.ResolveCategory(linkDoc, categoryName);
                    if (linkCat == null) { yield return ("link: " + instance.Name, linkDoc, new List<Element>()); continue; }
                }
                yield return ("link: " + instance.Name, linkDoc, Filter(new FilteredElementCollector(linkDoc), linkCat));
            }
        }

        static List<Element> Filter(FilteredElementCollector collector, Category category)
        {
            if (category != null)
                return collector.OfCategoryId(category.Id).WhereElementIsNotElementType().ToElements().ToList();

            return collector.WhereElementIsNotElementType().ToElements()
                .Where(e => e.Category != null
                            && e.Category.CategoryType == CategoryType.Model
                            && !(e is RevitLinkInstance)
                            && e.Category.AllowsBoundParameters)
                .ToList();
        }

        static object Count(CommandContext ctx)
        {
            ctx.RequireStr("category");
            var sources = Collect(ctx).Select(s => new { source = s.Source, count = s.Elements.Count }).ToList();
            return new { category = ctx.Str("category"), total = sources.Sum(s => s.count), by_source = sources };
        }

        static object List(CommandContext ctx)
        {
            ctx.RequireStr("category");
            var limit = Math.Max(1, ctx.Int("limit", 500));
            var parameters = ctx.StrList("parameters");
            var rows = new List<Dictionary<string, object>>();
            var total = 0;
            foreach (var (source, doc, elements) in Collect(ctx))
            {
                total += elements.Count;
                foreach (var e in elements)
                {
                    if (rows.Count >= limit) break;
                    var row = new Dictionary<string, object>
                    {
                        ["id"] = e.Id.Id(),
                        ["source"] = source,
                        ["family"] = RevitUtil.FamilyName(doc, e),
                        ["type"] = RevitUtil.TypeName(doc, e),
                        ["level"] = e.LevelId == ElementId.InvalidElementId ? null : doc.GetElement(e.LevelId)?.Name,
                    };
                    foreach (var name in parameters)
                        row[name] = RevitUtil.ParameterValue(RevitUtil.FindParameter(doc, e, name));
                    rows.Add(row);
                }
            }
            return new { total, returned = rows.Count, truncated = total > rows.Count, elements = rows };
        }

        // ------------------------------------------------------------ takeoff

        internal sealed class TakeoffRow
        {
            public string Source;
            public string Category;
            public string Family;
            public string Type;
            public int Count;
            public double LengthM;
            public double AreaM2;
            public double VolumeM3;
        }

        internal static List<TakeoffRow> TakeoffRows(CommandContext ctx)
        {
            var rows = new Dictionary<string, TakeoffRow>();
            foreach (var (source, doc, elements) in Collect(ctx))
            {
                foreach (var e in elements)
                {
                    var family = RevitUtil.FamilyName(doc, e) ?? "";
                    var type = RevitUtil.TypeName(doc, e) ?? "";
                    var key = source + "|" + e.Category.Name + "|" + family + "|" + type;
                    if (!rows.TryGetValue(key, out var row))
                        rows[key] = row = new TakeoffRow { Source = source, Category = e.Category.Name, Family = family, Type = type };
                    row.Count++;
                    row.LengthM += RevitUtil.Metric(e, BuiltInParameter.CURVE_ELEM_LENGTH, UnitTypeId.Meters) ?? 0;
                    row.AreaM2 += RevitUtil.Metric(e, BuiltInParameter.HOST_AREA_COMPUTED, UnitTypeId.SquareMeters) ?? 0;
                    row.VolumeM3 += RevitUtil.Metric(e, BuiltInParameter.HOST_VOLUME_COMPUTED, UnitTypeId.CubicMeters) ?? 0;
                }
            }
            foreach (var r in rows.Values)
            {
                r.LengthM = Math.Round(r.LengthM, 2);
                r.AreaM2 = Math.Round(r.AreaM2, 2);
                r.VolumeM3 = Math.Round(r.VolumeM3, 3);
            }
            return rows.Values.OrderBy(r => r.Source).ThenBy(r => r.Category).ThenBy(r => r.Family).ThenBy(r => r.Type).ToList();
        }

        // ------------------------------------------------------------- health

        static object Health(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var warnings = doc.GetWarnings();
            var warningGroups = warnings
                .GroupBy(w => w.GetDescriptionText())
                .Select(g => new { warning = g.Key, count = g.Count() })
                .OrderByDescending(g => g.count)
                .Take(15)
                .ToList();

            var families = new FilteredElementCollector(doc).OfClass(typeof(Family)).Cast<Family>().ToList();
            var imports = new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).Cast<ImportInstance>().ToList();
            var linkTypes = new FilteredElementCollector(doc).OfClass(typeof(RevitLinkType)).ToElementIds();

            var views = new FilteredElementCollector(doc).OfClass(typeof(View)).Cast<View>()
                .Where(v => !v.IsTemplate && v.CanBePrinted && v.ViewType != ViewType.DrawingSheet)
                .ToList();
            var onSheets = new HashSet<long>(new FilteredElementCollector(doc).OfClass(typeof(Viewport))
                .Cast<Viewport>().Select(vp => vp.ViewId.Id()));
            foreach (ScheduleSheetInstance s in new FilteredElementCollector(doc).OfClass(typeof(ScheduleSheetInstance)))
                onSheets.Add(s.ScheduleId.Id());

            long? sizeMb = null;
            if (!string.IsNullOrEmpty(doc.PathName) && File.Exists(doc.PathName))
                sizeMb = new FileInfo(doc.PathName).Length / (1024 * 1024);

            return new
            {
                document = doc.Title,
                file_size_mb = sizeMb,
                is_workshared = doc.IsWorkshared,
                element_count = new FilteredElementCollector(doc).WhereElementIsNotElementType().GetElementCount(),
                warnings_total = warnings.Count,
                top_warnings = warningGroups,
                families_total = families.Count,
                in_place_families = families.Count(f => f.IsInPlace),
                cad_imports = imports.Count(i => !i.IsLinked),
                cad_links = imports.Count(i => i.IsLinked),
                revit_links_total = linkTypes.Count,
                revit_links_unloaded = linkTypes.Count(id => !RevitLinkType.IsLoaded(doc, id)),
                views_total = views.Count,
                views_not_on_sheets = views.Count(v => !onSheets.Contains(v.Id.Id())),
                groups = new FilteredElementCollector(doc).OfClass(typeof(Group)).GetElementCount(),
            };
        }

        // ------------------------------------------------------------- select

        static object Select(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var ids = ctx.Ids().Select(RevitUtil.ToId).Where(id => doc.GetElement(id) != null).ToList();
            if (ids.Count == 0) throw new CommandException("None of those ids exist in the host model (elements in links cannot be selected).");
            ctx.UiDoc.Selection.SetElementIds(ids);
            ctx.UiDoc.ShowElements(ids);
            return new { selected = ids.Count };
        }
    }
}
