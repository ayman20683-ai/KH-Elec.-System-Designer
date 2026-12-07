using System.Diagnostics;
using System.IO;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ribbon
{
    /// <summary>Shows a command result; for exports, offers to open the file or its folder.</summary>
    public static class ResultDialog
    {
        public static void Show(string title, object result)
        {
            var json = result == null ? null : JToken.FromObject(result);
            var path = (json as JObject)?["path"]?.ToString();

            var dialog = new TaskDialog(title) { MainInstruction = "Done" };
            if (path != null && File.Exists(path))
            {
                dialog.MainContent = "Saved to:\n" + path;
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1, "Open file");
                dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink2, "Open folder");
            }
            else if (json != null)
            {
                var text = json.ToString(Formatting.Indented);
                dialog.MainContent = text.Length > 1500 ? text.Substring(0, 1500) + "\n…" : text;
            }

            switch (dialog.Show())
            {
                case TaskDialogResult.CommandLink1:
                    Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                    break;
                case TaskDialogResult.CommandLink2:
                    Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
                    break;
            }
        }
    }
}
