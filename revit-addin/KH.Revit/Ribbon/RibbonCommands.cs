using System;
using System.Diagnostics;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using KH.Revit.Commands;
using KH.Revit.MyTools;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ribbon
{
    /// <summary>Base for ribbon buttons that run one registry command.</summary>
    public abstract class RegistryButton : IExternalCommand
    {
        protected abstract string Title { get; }
        protected abstract string Command { get; }
        protected virtual JObject Args => new JObject();

        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            try
            {
                var result = CommandRegistry.Run(data.Application, Command, Args, Origin.User);
                Present(result);
                return Result.Succeeded;
            }
            catch (CommandException e)
            {
                TaskDialog.Show(Title, e.Message);
                return Result.Cancelled;
            }
            catch (Exception e)
            {
                Log.Error(Title + " failed", e);
                TaskDialog.Show(Title, "Revit reported an error:\n" + e.Message);
                return Result.Failed;
            }
        }

        protected virtual void Present(object result) => ResultDialog.Show(Title, result);
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class QuickSyncCommand : RegistryButton
    {
        protected override string Title => "Quick Sync";
        protected override string Command => "sync_with_central";
        protected override JObject Args => new JObject { ["compact"] = false };
        protected override void Present(object result) =>
            TaskDialog.Show(Title, "Synchronized with Central.\n" + JObject.FromObject(result)["comment"]);
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ModelHealthCommand : RegistryButton
    {
        protected override string Title => "Model Health";
        protected override string Command => "model_health";

        protected override void Present(object result)
        {
            var r = JObject.FromObject(result);
            var top = string.Join("\n", ((JArray)r["top_warnings"]).Take(5)
                .Select(w => "  " + w["count"] + " × " + Trim(w["warning"]?.ToString())));
            var dialog = new TaskDialog(Title)
            {
                MainInstruction = r["document"] + (r["file_size_mb"]?.Type == JTokenType.Null ? "" : "  (" + r["file_size_mb"] + " MB)"),
                MainContent =
                    "Warnings: " + r["warnings_total"] + (top.Length > 0 ? "\n" + top : "") +
                    "\n\nIn-place families: " + r["in_place_families"] + " of " + r["families_total"] +
                    "\nCAD imports: " + r["cad_imports"] + "   CAD links: " + r["cad_links"] +
                    "\nRevit links unloaded: " + r["revit_links_unloaded"] + " of " + r["revit_links_total"] +
                    "\nViews not on sheets: " + r["views_not_on_sheets"] + " of " + r["views_total"] +
                    "\nModel groups: " + r["groups"] + "   Elements: " + r["element_count"],
            };
            dialog.Show();
        }

        static string Trim(string s) => s == null ? "" : s.Length > 90 ? s.Substring(0, 90) + "…" : s;
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ViewTakeoffCommand : RegistryButton
    {
        protected override string Title => "View Takeoff";
        protected override string Command => "export_takeoff";
        protected override JObject Args => new JObject { ["view_only"] = true };
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ModelTakeoffCommand : RegistryButton
    {
        protected override string Title => "Model Takeoff";
        protected override string Command => "export_takeoff";
        protected override JObject Args => new JObject { ["include_links"] = true };
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ConnectionCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var bridge = App.Bridge;
            var dialog = new TaskDialog("Claude Connection");
            if (bridge?.IsRunning == true)
            {
                dialog.MainIcon = TaskDialogIcon.TaskDialogIconInformation;
                dialog.MainInstruction = "Ready: AI assistants can reach this Revit";
                dialog.MainContent =
                    "Listening on localhost port " + bridge.Port + " (this computer only).\n\n" +
                    "Ask Claude something like:\n  \"Count the walls in the model and every link.\"\n\n" +
                    "If Claude says it can't reach Revit, restart Claude once after installing.";
            }
            else
            {
                dialog.MainIcon = TaskDialogIcon.TaskDialogIconWarning;
                dialog.MainInstruction = "The AI connection is not running";
                dialog.MainContent = "See the log folder for the reason:\n" + Paths.Logs;
            }
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open the log folder");
            if (dialog.Show() == TaskDialogResult.CommandLink1)
                Process.Start(new ProcessStartInfo(Paths.Logs) { UseShellExecute = true });
            return Result.Succeeded;
        }
    }

    [Transaction(TransactionMode.ReadOnly)]
    public sealed class ManageMyToolsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData data, ref string message, ElementSet elements)
        {
            var tools = MyToolsManager.Active.ToList();
            var dialog = new TaskDialog("My Tools")
            {
                MainInstruction = tools.Count == 0 ? "No buttons yet" : tools.Count + " button(s)",
                MainContent = tools.Count == 0
                    ? "When you ask Claude for the same job more than once, ask it to \"save this as a My Tools button\"."
                    : string.Join("\n", tools.Select(t => "• " + t.Name + "  —  " + string.Join(" → ", t.Steps.Select(s => s.Command)))),
            };
            if (tools.Count > 0)
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Remove a button…");
            dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Open the My Tools folder");

            switch (dialog.Show())
            {
                case TaskDialogResult.CommandLink1:
                    RemoveOne(tools);
                    break;
                case TaskDialogResult.CommandLink2:
                    Process.Start(new ProcessStartInfo(Paths.MyTools) { UseShellExecute = true });
                    break;
            }
            return Result.Succeeded;
        }

        static void RemoveOne(System.Collections.Generic.List<MyToolDefinition> tools)
        {
            // TaskDialog has four command links, so page through the tools four at a time.
            var ids = new[] { TaskDialogCommandLinkId.CommandLink1, TaskDialogCommandLinkId.CommandLink2,
                              TaskDialogCommandLinkId.CommandLink3, TaskDialogCommandLinkId.CommandLink4 };
            var results = new[] { TaskDialogResult.CommandLink1, TaskDialogResult.CommandLink2,
                                  TaskDialogResult.CommandLink3, TaskDialogResult.CommandLink4 };
            for (var start = 0; start < tools.Count; start += 3)
            {
                var page = tools.Skip(start).Take(3).ToList();
                var d = new TaskDialog("Remove a My Tools button") { MainInstruction = "Which button?" };
                for (var i = 0; i < page.Count; i++) d.AddCommandLink(ids[i], page[i].Name);
                if (start + 3 < tools.Count) d.AddCommandLink(ids[3], "More…");
                var pick = d.Show();
                var index = Array.IndexOf(results, pick);
                if (index >= 0 && index < page.Count)
                {
                    MyToolsManager.Remove(page[index].Id);
                    TaskDialog.Show("My Tools", "Removed \"" + page[index].Name + "\".");
                    return;
                }
                if (index != 3) return; // cancelled
            }
        }
    }
}
