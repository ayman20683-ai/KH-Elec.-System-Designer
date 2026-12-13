using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.UI;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    /// <summary>
    /// Every action the add-in can do, by name. The same commands serve the AI
    /// bridge, the ribbon and the user's My Tools buttons, so a job that works
    /// in a chat works the same as a button.
    /// </summary>
    public static class CommandRegistry
    {
        static readonly Dictionary<string, BridgeCommand> Commands =
            new Dictionary<string, BridgeCommand>(StringComparer.OrdinalIgnoreCase);

        static CommandRegistry()
        {
            ModelCommands.Register();
            DataCommands.Register();
            EditCommands.Register();
            MyToolsCommands.Register();
            SizingCommands.Register();
            SupportCommands.Register();
        }

        public static void Add(BridgeCommand command) => Commands[command.Name] = command;

        public static IEnumerable<BridgeCommand> All => Commands.Values.OrderBy(c => c.Name);

        public static BridgeCommand Get(string name) =>
            name != null && Commands.TryGetValue(name, out var c)
                ? c
                : throw new CommandException("Unknown command '" + name + "'. Call list_commands to see what is available.");

        /// <summary>Run one command on Revit's main thread (caller guarantees the thread).</summary>
        public static object Run(UIApplication uiapp, string name, JObject args, Origin origin, bool alreadyConfirmed = false)
        {
            var command = Get(name);
            var ctx = new CommandContext { UiApp = uiapp, Args = args ?? new JObject(), Origin = origin };

            if (command.Modifies && !alreadyConfirmed && !Confirm(ctx, new[] { command }))
                throw new CommandException("The user declined the change in Revit. Nothing was modified.");

            Log.Info((origin == Origin.Ai ? "AI " : "USER ") + command.Name + " " + ctx.Args.ToString(Newtonsoft.Json.Formatting.None));
            return command.Run(ctx);
        }

        /// <summary>Ask the user in Revit before anything changes the model.</summary>
        public static bool Confirm(CommandContext ctx, IEnumerable<BridgeCommand> commands)
        {
            var lines = commands.Where(c => c.Modifies)
                .Select(c => "• " + (c.Describe != null ? SafeDescribe(c, ctx) : c.Description))
                .ToList();
            if (lines.Count == 0) return true;

            var dialog = new TaskDialog("KH Elec.")
            {
                MainIcon = TaskDialogIcon.TaskDialogIconWarning,
                MainInstruction = ctx.Origin == Origin.Ai
                    ? "Claude wants to change the model"
                    : "This will change the model",
                MainContent = string.Join("\n", lines) + "\n\nYou can undo it afterwards with Ctrl+Z.",
                CommonButtons = TaskDialogCommonButtons.Yes | TaskDialogCommonButtons.No,
                DefaultButton = TaskDialogResult.No,
            };
            return dialog.Show() == TaskDialogResult.Yes;
        }

        static string SafeDescribe(BridgeCommand c, CommandContext ctx)
        {
            try { return c.Describe(ctx); }
            catch { return c.Description; }
        }
    }
}
