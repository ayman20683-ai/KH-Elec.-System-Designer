using System;
using System.IO;
using System.Linq;
using System.Text;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Sizing
{
    /// <summary>
    /// The user's sizing defaults, saved by the AI tools (set_default) in
    /// %LOCALAPPDATA%\KH-Elec\library\library.json: standard values, then the global ones,
    /// then the project's (project = the model name, case and ".rvt" ignored).
    /// </summary>
    public sealed class UserDefaults
    {
        public double TrayFill = 0.40;
        public double TraySpare = 0.25;
        public string TrayFormation = "touching";
        public string TrayMethod = "fill_ratio";
        public double TrunkingFill = 0.40;
        public double TrunkingSpare = 0.0;

        public static string LibraryFile => Path.Combine(Paths.Root, "library", "library.json");

        public static string ProjectKey(string name)
        {
            var n = (name ?? "").Trim();
            if (n.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return n.ToLowerInvariant();
        }

        public static UserDefaults For(string project)
        {
            var d = new UserDefaults();
            try
            {
                var file = LibraryFile;
                if (!File.Exists(file)) return d;
                var defaults = JObject.Parse(File.ReadAllText(file, Encoding.UTF8))["defaults"] as JObject;
                if (defaults == null) return d;
                d.Apply(defaults["global"] as JObject);
                var key = ProjectKey(project);
                if (key.Length > 0 && defaults["projects"] is JObject projects)
                    foreach (var p in projects.Properties().Where(p => ProjectKey(p.Name) == key))
                        d.Apply(p.Value as JObject);
            }
            catch (Exception) { /* unreadable library: standard values */ }
            return d;
        }

        void Apply(JObject o)
        {
            if (o == null) return;
            double Num(string k, double v) => o[k] != null && o[k].Type != JTokenType.Null &&
                                              (o[k].Type == JTokenType.Float || o[k].Type == JTokenType.Integer) ? o[k].Value<double>() : v;
            string Text(string k, string v, params string[] allowed) =>
                o[k]?.Type == JTokenType.String && allowed.Contains(o[k].ToString()) ? o[k].ToString() : v;
            TrayFill = Num("tray_fill_limit", TrayFill);
            TraySpare = Num("tray_spare", TraySpare);
            TrunkingFill = Num("trunking_fill_limit", TrunkingFill);
            TrunkingSpare = Num("trunking_spare", TrunkingSpare);
            TrayFormation = Text("tray_formation", TrayFormation, "touching", "spaced");
            TrayMethod = Text("tray_method", TrayMethod, "fill_ratio", "single_layer");
        }
    }
}
