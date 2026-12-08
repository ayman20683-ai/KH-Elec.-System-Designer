using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    /// <summary>Where a command call came from.</summary>
    public enum Origin
    {
        /// <summary>An AI client through the MCP server. Model changes ask the user first.</summary>
        Ai,
        /// <summary>A ribbon button or a My Tools button the user clicked.</summary>
        User
    }

    /// <summary>An anticipated failure: its message is shown to the user / the AI as-is.</summary>
    public sealed class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }

    public sealed class CommandContext
    {
        public UIApplication UiApp { get; set; }
        public JObject Args { get; set; }
        public Origin Origin { get; set; }

        public UIDocument UiDoc => UiApp.ActiveUIDocument
            ?? throw new CommandException("No model is open in Revit.");

        public Document Doc => UiDoc.Document;

        public string Str(string name, string fallback = null)
        {
            var t = Args?[name];
            return t == null || t.Type == JTokenType.Null ? fallback : t.ToString();
        }

        public string RequireStr(string name) =>
            Str(name) ?? throw new CommandException("'" + name + "' is required.");

        public bool Bool(string name, bool fallback = false)
        {
            var t = Args?[name];
            return t == null || t.Type == JTokenType.Null ? fallback : t.Value<bool>();
        }

        public int Int(string name, int fallback)
        {
            var t = Args?[name];
            return t == null || t.Type == JTokenType.Null ? fallback : t.Value<int>();
        }

        public double? Double(string name)
        {
            var t = Args?[name];
            return t == null || t.Type == JTokenType.Null ? (double?)null : t.Value<double>();
        }

        public List<long> Ids(string name = "element_ids")
        {
            var arr = Args?[name] as JArray;
            if (arr == null || arr.Count == 0) throw new CommandException("'" + name + "' must be a non-empty list of element ids.");
            return arr.Select(t => t.Value<long>()).ToList();
        }

        public List<string> StrList(string name)
        {
            var arr = Args?[name] as JArray;
            return arr == null ? new List<string>() : arr.Select(t => t.ToString()).ToList();
        }
    }

    public sealed class BridgeCommand
    {
        public string Name { get; set; }
        public string Description { get; set; }

        /// <summary>True when the command changes the model. The user confirms before it runs.</summary>
        public bool Modifies { get; set; }

        /// <summary>One line for the confirmation dialog, e.g. "Set 'Comments' on 12 elements".</summary>
        public Func<CommandContext, string> Describe { get; set; }

        /// <summary>
        /// Returns the result, or a Task&lt;object&gt; for work that finishes later (e.g. an extension
        /// that runs its own ExternalEvent). The AI bridge awaits such tasks off the main thread.
        /// </summary>
        public Func<CommandContext, object> Run { get; set; }

        /// <summary>Registered by another add-in through KH.Revit.Extensions.ExternalCommands.</summary>
        public bool IsExternal { get; set; }
    }
}
