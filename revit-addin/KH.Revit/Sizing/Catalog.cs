using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Sizing
{
    public sealed class CatalogCable
    {
        public string Code;
        public int Cores;
        public double SizeMm2;
        public double OdMm;
        public string Type;
    }

    /// <summary>
    /// Cable catalog and standard containment sizes. These are the same JSON
    /// files the MCP server uses (mcp-server/src/kh_elec_mcp/data). To use your
    /// own (e.g. the official Elsewedy catalog), put cables.json and/or
    /// containment.json in %LOCALAPPDATA%\KH-Elec\data - they take priority.
    /// </summary>
    public static class Catalog
    {
        static Dictionary<string, CatalogCable> _cables;
        static List<(double W, double D)> _traySizes;
        static string _source;

        public static string UserDataFolder => Path.Combine(Paths.Root, "data");

        public static IReadOnlyDictionary<string, CatalogCable> Cables { get { Load(); return _cables; } }
        public static IReadOnlyList<(double W, double D)> TraySizes { get { Load(); return _traySizes; } }

        /// <summary>"sample" means the approximate placeholder catalog.</summary>
        public static string Source { get { Load(); return _source; } }

        public static void Reload() => _cables = null;

        static void Load()
        {
            if (_cables != null) return;

            var cables = Read("cables.json");
            _source = cables["source"]?.ToString() ?? "user";
            _cables = new Dictionary<string, CatalogCable>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in (JArray)cables["cables"])
            {
                var cable = new CatalogCable
                {
                    Code = c["code"].ToString(),
                    Cores = c["cores"]?.Value<int>() ?? 0,
                    SizeMm2 = c["size_mm2"]?.Value<double>() ?? 0,
                    OdMm = c["od_mm"].Value<double>(),
                    Type = c["type"]?.ToString(),
                };
                _cables[cable.Code] = cable;
            }

            var tray = Read("containment.json")["tray"];
            var widths = tray["widths_mm"].Values<double>().ToList();
            var depths = tray["depths_mm"].Values<double>().ToList();
            _traySizes = widths.SelectMany(w => depths.Select(d => (w, d))).ToList();
        }

        static JObject Read(string name)
        {
            var user = Path.Combine(UserDataFolder, name);
            var bundled = Path.Combine(Path.GetDirectoryName(typeof(Catalog).Assembly.Location), "Data", name);
            var path = File.Exists(user) ? user : bundled;
            if (!File.Exists(path)) throw new FileNotFoundException("KH Elec. data file is missing: " + name, path);
            return JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
    }
}
