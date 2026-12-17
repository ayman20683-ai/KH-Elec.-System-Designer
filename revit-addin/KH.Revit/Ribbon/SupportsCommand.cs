using System.Linq;
using System.Windows.Interop;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using KH.Revit.Commands;
using KH.Revit.Supports;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ribbon
{
    /// <summary>MEP Supports: choose runs, spacing rules and support type; preview; place; export.</summary>
    [Transaction(TransactionMode.Manual)]
    public sealed class SupportsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var uiapp = data.Application;
            var doc = uiapp.ActiveUIDocument?.Document;
            if (doc == null) return Result.Cancelled;
            var selected = uiapp.ActiveUIDocument.Selection.GetElementIds().Count(id => SupportPlanner.SystemOf(doc.GetElement(id)) != null);
            var window = new SupportsWindow(uiapp, doc.Title, selected, () => SupportCommands.FamilyOptions(doc));
            new WindowInteropHelper(window) { Owner = uiapp.MainWindowHandle };
            if (window.ShowDialog() != true) return Result.Cancelled;
            try
            {
                var result = JObject.FromObject(CommandRegistry.Run(uiapp, "place_supports", window.Args, Origin.User, alreadyConfirmed: true));
                var placed = result["placed"];
                var text = $"{placed?["created"]} support(s) placed" +
                           ((int?)placed?["removed_old"] > 0 ? $", {placed["removed_old"]} old KH support(s) replaced" : "") + ".";
                if (placed?["parameters_not_found"] is JArray miss && miss.Count > 0)
                    text += "\n\nParameters not found in the family (left as they are): " + string.Join(", ", miss);
                if (placed?["failed"] is JArray failed && failed.Count > 0)
                    text += "\n\nNot placed:\n" + string.Join("\n", failed.Take(8));
                if ((int?)placed?["sizes_not_kept"] > 0)
                    text += $"\n\n{placed["sizes_not_kept"]} support size(s) (KH Width, KH Leg Height ...) were not kept by Revit after setting them twice.";
                if (placed?["od_trace"] is JArray trace && trace.Count > 0)
                    text += "\n\nClamp OD (KH Service OD):\n" + string.Join("\n", trace.Select(t => "  " + (string)t));
                if ((int?)result["warnings"] > 0)
                {
                    // how many of each rule, and the first of each (so one rule with many rows does not hide the others)
                    var byRule = result["issues"].Children<JObject>().GroupBy(i => (string)i["rule"]).OrderBy(g => g.Key).ToList();
                    text += $"\n\nReport: {result["warnings"]} Warning(s): " + string.Join(", ", byRule.Select(g => $"{g.Key} x {g.Count()}")) + "\n" +
                            string.Join("\n", byRule.Take(8).Select(g => g.First()).Select(i => $"  {i["rule"]} | {string.Join(", ", i["ids"].Select(t => (string)t))} | {i["message"]}"));
                }
                var none = result["by_system"]?.Children<JProperty>().Sum(p => (int)p.Value["no_structure"]) ?? 0;
                if (none > 0) text += $"\n\n{none} support(s) found no slab or beam above: they have a 300 mm stub rod. Check them (Comments: rod=none).";
                TaskDialog.Show("KH MEP Supports", text);
                return Result.Succeeded;
            }
            catch (CommandException ex)
            {
                TaskDialog.Show("KH MEP Supports", ex.Message);
                return Result.Cancelled;
            }
        }
    }

}
