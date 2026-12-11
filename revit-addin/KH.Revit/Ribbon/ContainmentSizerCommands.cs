using System;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using KH.Revit.Commands;
using KH.Revit.Sizing;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ribbon
{
    /// <summary>Lets the user pick straight cable trays and conduits only (no fittings).</summary>
    sealed class ContainmentFilter : ISelectionFilter
    {
        readonly Document _doc;
        public ContainmentFilter(Document doc) { _doc = doc; }
        public bool AllowElement(Element e) => SizingCommands.SystemOf(_doc, e) != null;
        public bool AllowReference(Reference r, XYZ p) => false;
    }

    /// <summary>Select trays, trunking or conduits → enter cables → calculate → apply.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class ContainmentSizerCommand : IExternalCommand
    {
        const string Title = "KH Containment Sizer";

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var uiapp = data.Application;
            var uidoc = uiapp.ActiveUIDocument;
            var doc = uidoc.Document;
            var filter = new ContainmentFilter(doc);

            var picked = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).Where(filter.AllowElement).ToList();
            if (picked.Count == 0)
            {
                try
                {
                    picked = uidoc.Selection.PickObjects(ObjectType.Element, filter,
                            "Select cable trays, trunking or conduits to size, then click Finish")
                        .Select(r => doc.GetElement(r)).ToList();
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return Result.Cancelled;
                }
                if (picked.Count == 0) return Result.Cancelled;
            }

            var systems = picked.Select(e => SizingCommands.SystemOf(doc, e)).ToList();
            var conduits = systems.Count(s => s == Systems.Conduit);
            if (conduits > 0 && conduits < picked.Count)
            {
                TaskDialog.Show(Title, "Select either conduits or cable trays/trunking, not both: they share one cable list here.\n\n" +
                                       "To check everything at once, use \"Size All\".");
                return Result.Cancelled;
            }
            var system = conduits > 0 ? Systems.Conduit
                : systems.Count(s => s == Systems.Trunking) * 2 > picked.Count ? Systems.Trunking : Systems.Tray;

            var sizes = picked.Select(e => system == Systems.Conduit
                    ? "Ø" + RevitUtil.Metric(e, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, UnitTypeId.Millimeters)
                    : RevitUtil.Metric(e, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, UnitTypeId.Millimeters) + "x" +
                      RevitUtil.Metric(e, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, UnitTypeId.Millimeters))
                .Distinct().Take(4).ToList();
            var prefill = picked.Select(e => e.LookupParameter(SizingCommands.CablesParam)?.AsString())
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

            var window = new ContainmentSizerWindow(picked.Count, system, string.Join(", ", sizes), prefill, doc.Title);
            new WindowInteropHelper(window) { Owner = uiapp.MainWindowHandle };
            if (window.ShowDialog() != true) return Result.Cancelled;

            var args = new JObject
            {
                ["element_ids"] = new JArray(picked.Select(e => e.Id.Id())),
                ["system"] = window.SelectedSystem,
                ["cables"] = JArray.FromObject(window.Entries.Select(c => new { code = c.Code, od_mm = c.OdMm, qty = c.Qty })),
                ["formation"] = window.Formation,
                ["method"] = window.Method,
                ["fill_limit"] = window.FillLimit / 100,
                ["spare"] = window.Spare / 100,
            };
            try
            {
                // Clicking "Apply" in the window is the user's confirmation.
                ShowApplied(CommandRegistry.Run(uiapp, "apply_containment_sizes", args, Origin.User, alreadyConfirmed: true));
                return Result.Succeeded;
            }
            catch (CommandException e)
            {
                TaskDialog.Show(Title, e.Message);
                return Result.Failed;
            }
            catch (Exception e)
            {
                Log.Error("Containment sizer failed", e);
                TaskDialog.Show(Title, "Revit reported an error, nothing was changed:\n" + e.Message);
                return Result.Failed;
            }
        }

        internal static void ShowApplied(object result)
        {
            var r = JObject.FromObject(result);
            var failed = (JArray)r["failed"];
            var text = "Resized: " + r["resized"] + "   Already right: " + r["already_ok"] + "\nOne Ctrl+Z undoes it.";
            if (failed != null && failed.Count > 0)
                text += "\n\nNot changed (" + failed.Count + "):\n" + string.Join("\n", failed.Take(5).Select(f => "  " + f["id"] + ": " + f["reason"]));
            if (r["note"]?.Type == JTokenType.String) text += "\n\n" + r["note"];
            TaskDialog.Show(Title, text);
        }
    }

    /// <summary>Check every tray, trunking and conduit that has KH_Cables, then fix them in one go.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class SizeAllCommand : IExternalCommand
    {
        const string Title = "KH Containment Sizer - all";

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var uiapp = data.Application;
            try
            {
                var ctx = new CommandContext { UiApp = uiapp, Args = new JObject { ["all"] = true }, Origin = Origin.User };
                var rows = SizingCommands.Evaluate(ctx);
                var tooSmall = rows.Count(r => r.Status == "too small");
                var larger = rows.Count(r => r.Status == "larger than needed");
                var errors = rows.Where(r => r.Status == "error").ToList();
                var hasParam = ctx.Doc.GetElement(RevitUtil.ToId(rows[0].Id)).LookupParameter(SizingCommands.CablesParam) != null;

                string Line(string system, string label)
                {
                    var g = rows.Where(r => r.System == system).ToList();
                    if (g.Count == 0) return null;
                    return label + ": " + g.Count + "  —  too small " + g.Count(r => r.Status == "too small") +
                           ", larger " + g.Count(r => r.Status == "larger than needed") +
                           ", right " + g.Count(r => r.Status == "ok") +
                           ", no cables " + g.Count(r => r.Status == "no cables");
                }

                var dialog = new TaskDialog(Title)
                {
                    MainInstruction = rows.Count + " element(s) checked",
                    MainContent = string.Join("\n", new[]
                                  {
                                      Line(Systems.Tray, "Cable trays"), Line(Systems.Trunking, "Trunking"), Line(Systems.Conduit, "Conduits"),
                                  }.Where(l => l != null)) +
                                  (errors.Count > 0 ? "\nErrors: " + errors.Count + "  (e.g. " + errors[0].Message + ")" : "") +
                                  (hasParam ? "" : "\n\nThis project has no KH_Cables parameter yet."),
                };
                if (tooSmall > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Enlarge the " + tooSmall + " element(s) that are too small");
                if (tooSmall + larger > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Resize all " + (tooSmall + larger) + " element(s) to the recommended size");
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Export the report to Excel");
                if (!hasParam) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, "Add the KH_Cables / KH_Fill parameters to this project");

                switch (dialog.Show())
                {
                    case TaskDialogResult.CommandLink1:
                        ContainmentSizerCommand.ShowApplied(CommandRegistry.Run(uiapp, "apply_containment_sizes",
                            new JObject { ["all"] = true, ["only_too_small"] = true }, Origin.User, alreadyConfirmed: true));
                        break;
                    case TaskDialogResult.CommandLink2:
                        ContainmentSizerCommand.ShowApplied(CommandRegistry.Run(uiapp, "apply_containment_sizes",
                            new JObject { ["all"] = true }, Origin.User, alreadyConfirmed: true));
                        break;
                    case TaskDialogResult.CommandLink3:
                        ResultDialog.Show(Title, CommandRegistry.Run(uiapp, "export_containment_sizes", new JObject { ["all"] = true }, Origin.User));
                        break;
                    case TaskDialogResult.CommandLink4:
                        CommandRegistry.Run(uiapp, "ensure_kh_parameters", new JObject(), Origin.User, alreadyConfirmed: true);
                        TaskDialog.Show(Title,
                            "KH_Cables and KH_Fill were added to Cable Trays and Conduits.\n\n" +
                            "Write the cables of each element in KH_Cables, for example:\n  CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3\nthen run this button again.");
                        break;
                    default:
                        return Result.Cancelled;
                }
                return Result.Succeeded;
            }
            catch (CommandException e)
            {
                TaskDialog.Show(Title, e.Message);
                return Result.Cancelled;
            }
            catch (Exception e)
            {
                Log.Error("Size all failed", e);
                TaskDialog.Show(Title, "Revit reported an error, nothing was changed:\n" + e.Message);
                return Result.Failed;
            }
        }
    }
}
