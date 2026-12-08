using System.Linq;
using KH.Revit.MyTools;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    public static class MyToolsCommands
    {
        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "list_my_tools",
                Description = "The user's own buttons on the My Tools panel.",
                Run = _ => MyToolsManager.Active.Select(t => new
                {
                    id = t.Id, name = t.Name, description = t.Description,
                    steps = t.Steps.Select(s => new { s.Command, s.Args }),
                }).ToList(),
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "add_my_tool",
                Description = "Save a repeated job as a permanent My Tools button (args: name, description, icon_text?, color?, steps[{command,args}]). Same name replaces the old one.",
                Modifies = false, // changes the ribbon, not the model; the user still confirms below
                Run = Add,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "remove_my_tool",
                Description = "Remove a My Tools button (args: name or id).",
                Run = ctx =>
                {
                    var key = ctx.Str("id") ?? ctx.RequireStr("name");
                    return new { removed = MyToolsManager.Remove(key) };
                },
            });
        }

        static object Add(CommandContext ctx)
        {
            var def = ctx.Args.ToObject<MyToolDefinition>();
            if (ctx.Origin == Origin.Ai)
            {
                var dialog = new Autodesk.Revit.UI.TaskDialog("KH Elec. - My Tools")
                {
                    MainInstruction = "Add \"" + def?.Name + "\" to My Tools?",
                    MainContent = (def?.Description ?? "") + "\n\nSteps: " +
                                  string.Join(" → ", (def?.Steps ?? new System.Collections.Generic.List<MyToolStep>()).Select(s => s.Command)),
                    CommonButtons = Autodesk.Revit.UI.TaskDialogCommonButtons.Yes | Autodesk.Revit.UI.TaskDialogCommonButtons.No,
                };
                if (dialog.Show() != Autodesk.Revit.UI.TaskDialogResult.Yes)
                    throw new CommandException("The user declined to add the button.");
            }
            var saved = MyToolsManager.Add(def ?? new MyToolDefinition());
            return new { added = saved.Name, id = saved.Id, panel = App.TabName + " > My Tools" };
        }
    }
}
