using System;
using System.Collections.Generic;
using System.Linq;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Commands
{
    /// <summary>Exports. They write files but never change the model.</summary>
    public static class DataCommands
    {
        public static void Register()
        {
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "export_takeoff",
                Description = "Quantity takeoff to Excel (args: category?, include_links, view_only, file_name?). Returns the file path.",
                Run = ExportTakeoff,
            });
            CommandRegistry.Add(new BridgeCommand
            {
                Name = "export_elements",
                Description = "Elements with chosen parameters to Excel (args: category, parameters[], include_links, view_only, file_name?).",
                Run = ExportElements,
            });
        }

        static string Stamp() => DateTime.Now.ToString("yyyyMMdd-HHmm");

        internal static object ExportTakeoff(CommandContext ctx)
        {
            var rows = ModelCommands.TakeoffRows(ctx);
            var scope = ctx.Bool("view_only") ? ctx.UiDoc.ActiveView.Name : ctx.Doc.Title;
            var title = "Quantity Takeoff - " + scope;
            var file = ctx.Str("file_name") ?? "Takeoff " + scope + " " + Stamp();
            var path = ExcelWriter.WriteTable(file, title,
                new[] { "Source", "Category", "Family", "Type", "Count", "Length (m)", "Area (m²)", "Volume (m³)" },
                rows.Select(r => (IList<object>)new object[] { r.Source, r.Category, r.Family, r.Type, r.Count, r.LengthM, r.AreaM2, r.VolumeM3 }));
            return new { path, rows = rows.Count, elements = rows.Sum(r => r.Count) };
        }

        static object ExportElements(CommandContext ctx)
        {
            var parameters = ctx.StrList("parameters");
            ctx.Args["limit"] = ctx.Args["limit"] ?? (JToken)1000000;
            var listCmd = CommandRegistry.Get("list_elements");
            var listed = JObject.FromObject(listCmd.Run(ctx));
            var columns = new List<string> { "id", "source", "family", "type", "level" };
            columns.AddRange(parameters);
            var data = ((JArray)listed["elements"]).Cast<JObject>()
                .Select(o => (IList<object>)columns.Select(c => (object)o[c]?.ToString()).ToList());
            var category = ctx.RequireStr("category");
            var path = ExcelWriter.WriteTable(ctx.Str("file_name") ?? category + " " + Stamp(), category, columns, data);
            return new { path, rows = listed["returned"] };
        }
    }
}
