using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Selection;
using KH.Revit.Commands;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ribbon
{
    sealed class CableTrayFilter : ISelectionFilter
    {
        readonly ElementId _trayCat;
        public CableTrayFilter(Document doc) { _trayCat = Category.GetCategory(doc, BuiltInCategory.OST_CableTray).Id; }
        public bool AllowElement(Element e) => e.Category != null && e.Category.Id == _trayCat;
        public bool AllowReference(Reference r, XYZ p) => false;
    }

    /// <summary>Select trays → enter cables → calculate → apply.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class TraySizerCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var uiapp = data.Application;
            var uidoc = uiapp.ActiveUIDocument;
            var doc = uidoc.Document;
            var filter = new CableTrayFilter(doc);

            var trays = uidoc.Selection.GetElementIds().Select(id => doc.GetElement(id)).Where(filter.AllowElement).ToList();
            if (trays.Count == 0)
            {
                try
                {
                    trays = uidoc.Selection.PickObjects(ObjectType.Element, filter, "Select the cable trays to size, then click Finish")
                        .Select(r => doc.GetElement(r)).ToList();
                }
                catch (Autodesk.Revit.Exceptions.OperationCanceledException)
                {
                    return Result.Cancelled;
                }
                if (trays.Count == 0) return Result.Cancelled;
            }

            var sizes = trays
                .Select(t => RevitUtil.Metric(t, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, UnitTypeId.Millimeters) + "x" +
                             RevitUtil.Metric(t, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, UnitTypeId.Millimeters))
                .Distinct().Take(4).ToList();
            var prefill = trays.Select(t => t.LookupParameter(SizingCommands.CablesParam)?.AsString())
                .FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));

            var window = new TraySizerWindow(trays.Count, string.Join(", ", sizes), prefill);
            new WindowInteropHelper(window) { Owner = uiapp.MainWindowHandle };
            if (window.ShowDialog() != true) return Result.Cancelled;

            var args = new JObject
            {
                ["element_ids"] = new JArray(trays.Select(t => t.Id.Id())),
                ["cables"] = JArray.FromObject(window.Entries.Select(c => new { code = c.Code, od_mm = c.OdMm, qty = c.Qty })),
                ["formation"] = window.Formation,
                ["method"] = window.Method,
                ["fill_limit"] = window.FillLimit / 100,
                ["spare"] = window.Spare / 100,
            };
            try
            {
                // Clicking "Apply" in the window is the user's confirmation.
                var result = CommandRegistry.Run(uiapp, "apply_tray_sizes", args, Origin.User, alreadyConfirmed: true);
                var r = JObject.FromObject(result);
                TaskDialog.Show("KH Tray Sizer",
                    "Resized: " + r["resized"] + "   Already right: " + r["already_ok"] +
                    (r["note"]?.Type == JTokenType.String ? "\n\n" + r["note"] : ""));
                return Result.Succeeded;
            }
            catch (CommandException e)
            {
                TaskDialog.Show("KH Tray Sizer", e.Message);
                return Result.Failed;
            }
            catch (Exception e)
            {
                Log.Error("Tray sizer failed", e);
                TaskDialog.Show("KH Tray Sizer", "Revit reported an error, nothing was changed:\n" + e.Message);
                return Result.Failed;
            }
        }
    }

    /// <summary>Check every tray that has KH_Cables, then fix them in one go.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class SizeAllTraysCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var uiapp = data.Application;
            try
            {
                var ctx = new CommandContext { UiApp = uiapp, Args = new JObject { ["all"] = true }, Origin = Origin.User };
                var rows = SizingCommands.Evaluate(ctx);
                var tooSmall = rows.Count(r => r.Status == "too small");
                var larger = rows.Count(r => r.Status == "larger than needed");
                var ok = rows.Count(r => r.Status == "ok");
                var noCables = rows.Count(r => r.Status == "no cables");
                var errors = rows.Where(r => r.Status == "error").ToList();
                var hasParam = rows.Count > 0 && ctx.Doc.GetElement(RevitUtil.ToId(rows[0].Id)).LookupParameter(SizingCommands.CablesParam) != null;

                var dialog = new TaskDialog("KH Tray Sizer - all trays")
                {
                    MainInstruction = rows.Count + " cable trays checked",
                    MainContent =
                        "Too small: " + tooSmall + "\nLarger than needed: " + larger + "\nRight size: " + ok +
                        "\nNo cables entered (KH_Cables empty): " + noCables +
                        (errors.Count > 0 ? "\nErrors: " + errors.Count + "  (e.g. " + errors[0].Message + ")" : "") +
                        (hasParam ? "" : "\n\nThis project has no KH_Cables parameter yet."),
                };
                if (tooSmall > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Enlarge the " + tooSmall + " tray(s) that are too small");
                if (tooSmall + larger > 0) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Resize all " + (tooSmall + larger) + " tray(s) to the recommended size");
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink3, "Export the report to Excel");
                if (!hasParam) dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink4, "Add the KH_Cables / KH_Fill parameters to this project");

                switch (dialog.Show())
                {
                    case TaskDialogResult.CommandLink1:
                        ShowApplied(CommandRegistry.Run(uiapp, "apply_tray_sizes", new JObject { ["all"] = true, ["only_too_small"] = true }, Origin.User, alreadyConfirmed: true));
                        break;
                    case TaskDialogResult.CommandLink2:
                        ShowApplied(CommandRegistry.Run(uiapp, "apply_tray_sizes", new JObject { ["all"] = true }, Origin.User, alreadyConfirmed: true));
                        break;
                    case TaskDialogResult.CommandLink3:
                        ResultDialog.Show("KH Tray Sizer", CommandRegistry.Run(uiapp, "export_tray_sizes", new JObject { ["all"] = true }, Origin.User));
                        break;
                    case TaskDialogResult.CommandLink4:
                        CommandRegistry.Run(uiapp, "ensure_kh_parameters", new JObject(), Origin.User, alreadyConfirmed: true);
                        TaskDialog.Show("KH Tray Sizer",
                            "KH_Cables and KH_Fill were added to Cable Trays and Conduits.\n\n" +
                            "Write the cables of each tray in KH_Cables, for example:\n  CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3\nthen run this button again.");
                        break;
                    default:
                        return Result.Cancelled;
                }
                return Result.Succeeded;
            }
            catch (CommandException e)
            {
                TaskDialog.Show("KH Tray Sizer", e.Message);
                return Result.Cancelled;
            }
            catch (Exception e)
            {
                Log.Error("Size all trays failed", e);
                TaskDialog.Show("KH Tray Sizer", "Revit reported an error, nothing was changed:\n" + e.Message);
                return Result.Failed;
            }
        }

        static void ShowApplied(object result)
        {
            var r = JObject.FromObject(result);
            TaskDialog.Show("KH Tray Sizer", "Resized: " + r["resized"] + " tray(s). One Ctrl+Z undoes it." +
                                             (r["note"]?.Type == JTokenType.String ? "\n\n" + r["note"] : ""));
        }
    }
}
