using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using KH.Revit.Commands;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Extensions
{
    /// <summary>
    /// Public extension point: other add-ins (e.g. KH Clash Manager) add their own commands to the AI
    /// bridge without a compile-time reference to KH.Revit. They find this type by reflection after
    /// ApplicationInitialized and call <see cref="Register"/>. Only BCL and Revit types cross the
    /// boundary, so the two add-ins never share JSON libraries or each other's types.
    ///
    /// The handler runs on Revit's main thread (API context). It must call exactly one of the two
    /// callbacks, now or later (e.g. from its own ExternalEvent): onResult with plain data
    /// (strings, numbers, bools, lists, dictionaries, or simple objects), or onError with a message
    /// for the user.
    /// </summary>
    public static class ExternalCommands
    {
        public const int ApiVersion = 1;

        static readonly HashSet<string> External = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static bool Register(string name, string description, bool modifiesModel, string source,
                                    Action<UIApplication, IDictionary<string, object>, Action<object>, Action<string>> handler)
            => Register(name, description, modifiesModel, source, null, handler);

        /// <summary>
        /// Same, plus <paramref name="describe"/>: for commands that change the model, the exact change in one or two
        /// lines (from the call's arguments), shown in the Revit confirmation dialog. Called on Revit's main thread.
        /// </summary>
        public static bool Register(string name, string description, bool modifiesModel, string source,
                                    Func<IDictionary<string, object>, string> describe,
                                    Action<UIApplication, IDictionary<string, object>, Action<object>, Action<string>> handler)
        {
            if (string.IsNullOrWhiteSpace(name) || handler == null) return false;
            if (CommandRegistry.All.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) && !External.Contains(name))
            {
                Log.Error("Extension '" + source + "' tried to replace the built-in command '" + name + "'.");
                return false;
            }
            External.Add(name);
            CommandRegistry.Add(new BridgeCommand
            {
                Name = name,
                Description = description + " [" + source + "]",
                Modifies = modifiesModel,
                IsExternal = true,
                Describe = describe == null ? null : (Func<CommandContext, string>)(ctx =>
                    describe(ToPlain(ctx.Args) as IDictionary<string, object> ?? new Dictionary<string, object>()) + " [" + source + "]"),
                Run = ctx =>
                {
                    var tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                    try
                    {
                        handler(ctx.UiApp, ToPlain(ctx.Args) as IDictionary<string, object> ?? new Dictionary<string, object>(),
                            result => tcs.TrySetResult(result),
                            error => tcs.TrySetException(new CommandException(error ?? "The command failed.")));
                    }
                    catch (Exception e)
                    {
                        Log.Error("Extension command " + name + " failed", e);
                        tcs.TrySetException(new CommandException(source + ": " + e.Message));
                    }
                    return tcs.Task;
                },
            });
            Log.Info("Extension command registered: " + name + " (" + source + ")");
            return true;
        }

        /// <summary>
        /// Writes one table to a new Excel workbook in the user's KH-Elec\Exports folder (Documents) and returns the file
        /// path, the same way the add-in's own takeoffs do. Cells: strings, numbers, bools or null. Any thread.
        /// </summary>
        public static string WriteExcel(string fileName, string title, IList<string> columns, IEnumerable<IList<object>> rows)
        {
            if (columns == null || columns.Count == 0) throw new ArgumentException("columns are required");
            return ExcelWriter.WriteTable(string.IsNullOrWhiteSpace(fileName) ? "export" : fileName, title ?? "", columns, rows ?? new List<IList<object>>());
        }

        /// <summary>JSON → plain .NET values (Dictionary, List, string, long, double, bool, null).</summary>
        static object ToPlain(JToken token)
        {
            switch (token?.Type)
            {
                case null:
                case JTokenType.Null:
                case JTokenType.Undefined: return null;
                case JTokenType.Object:
                    return ((JObject)token).Properties().ToDictionary(p => p.Name, p => ToPlain(p.Value), StringComparer.OrdinalIgnoreCase);
                case JTokenType.Array: return ((JArray)token).Select(ToPlain).ToList();
                case JTokenType.Integer: return token.Value<long>();
                case JTokenType.Float: return token.Value<double>();
                case JTokenType.Boolean: return token.Value<bool>();
                default: return token.ToString();
            }
        }
    }
}
