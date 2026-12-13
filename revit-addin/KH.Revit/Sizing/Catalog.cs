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
        public string Construction;  // e.g. Cu/XLPE/SWA/PVC (catalogue cables)
        public string Voltage;       // e.g. 0.6/1 kV
        public string ProductCode;   // supplier code, e.g. CX1-T104-U16
        public string CatalogName;   // e.g. Elsewedy Power / Elsewedy Fire ("Other" when the file does not say)

        /// <summary>LV, MV, ELV or FIRE, for the Containment Sizer filters.</summary>
        public string Group
        {
            get
            {
                var construction = Construction ?? "";
                if (Code.StartsWith("FR-", StringComparison.OrdinalIgnoreCase) || Code.StartsWith("FA-", StringComparison.OrdinalIgnoreCase) ||
                    construction.IndexOf("MICA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    construction.IndexOf("fire", StringComparison.OrdinalIgnoreCase) >= 0)
                    return Groups.Fire;
                if (Type == "signal" || Type == "lc") return Groups.Elv;
                return RatedKv(Voltage) > 1.0 ? Groups.Mv : Groups.Lv;
            }
        }

        /// <summary>"6/10 kV" -> 10, "450/750 V" -> 0.75, unknown -> 0.</summary>
        static double RatedKv(string voltage)
        {
            if (string.IsNullOrWhiteSpace(voltage)) return 0;
            var v = voltage.Trim();
            var kv = v.EndsWith("kV", StringComparison.OrdinalIgnoreCase);
            var number = v.Split(' ')[0].Split('/').Last();
            return double.TryParse(number, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
                ? (kv ? x : x / 1000) : 0;
        }
    }

    public static class Groups
    {
        public const string Lv = "LV", Mv = "MV", Elv = "ELV", Fire = "FIRE";
        public static readonly string[] All = { Lv, Mv, Elv, Fire };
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
        static List<string> _codes;
        static List<(double W, double D)> _traySizes;
        static List<(double W, double H)> _trunkingSizes;
        static List<(double Size, double Id)> _conduitSizes;
        static string _source;

        public static string UserDataFolder => Path.Combine(Paths.Root, "data");

        public static IReadOnlyDictionary<string, CatalogCable> Cables { get { Load(); return _cables; } }

        /// <summary>Cable codes in catalog order (0.6/1 kV copper first), for pick lists.</summary>
        public static IReadOnlyList<string> Codes { get { Load(); return _codes; } }
        public static IReadOnlyList<(double W, double D)> TraySizes { get { Load(); return _traySizes; } }
        public static IReadOnlyList<(double W, double H)> TrunkingSizes { get { Load(); return _trunkingSizes; } }

        /// <summary>Conduit trade sizes, smallest first: nominal size and inside diameter (mm).</summary>
        public static IReadOnlyList<(double Size, double Id)> ConduitSizes { get { Load(); return _conduitSizes; } }

        /// <summary>"sample" means the approximate placeholder catalog.</summary>
        public static string Source { get { Load(); return _source; } }

        public static void Reload() => _cables = null;

        // The user catalog can be replaced while Revit runs (import_cable_catalog in the AI tools):
        // re-read when either user file changes.
        static string _stamp;
        static string Stamp()
        {
            string One(string name)
            {
                var f = Path.Combine(UserDataFolder, name);
                return File.Exists(f) ? File.GetLastWriteTimeUtc(f).Ticks.ToString() : "-";
            }
            return One("cables.json") + "|" + One("containment.json");
        }

        static void Load()
        {
            var stamp = Stamp();
            if (_cables != null && stamp == _stamp) return;

            var cables = Read("cables.json");
            _source = cables["source"]?.ToString() ?? "user";
            var byCode = new Dictionary<string, CatalogCable>(StringComparer.OrdinalIgnoreCase);
            var codes = new List<string>();
            foreach (var c in (JArray)cables["cables"])
            {
                var cable = new CatalogCable
                {
                    Code = c["code"].ToString(),
                    Cores = c["cores"]?.Value<int>() ?? 0,
                    SizeMm2 = c["size_mm2"]?.Value<double>() ?? 0,
                    OdMm = c["od_mm"].Value<double>(),
                    Type = c["type"]?.ToString(),
                    Construction = c["construction"]?.ToString(),
                    Voltage = c["voltage"]?.ToString(),
                    ProductCode = c["product_code"]?.ToString(),
                    CatalogName = c["catalog"]?.ToString() ?? "Other",
                };
                if (!byCode.ContainsKey(cable.Code)) codes.Add(cable.Code);
                byCode[cable.Code] = cable;
            }

            var containment = Read("containment.json");
            var tray = containment["tray"];
            var widths = tray["widths_mm"].Values<double>().ToList();
            var depths = tray["depths_mm"].Values<double>().ToList();
            _traySizes = widths.SelectMany(w => depths.Select(d => (w, d))).ToList();
            _trunkingSizes = ((JArray)containment["trunking"]["sizes_mm"])
                .Select(p => (p[0].Value<double>(), p[1].Value<double>())).ToList();
            _conduitSizes = ((JArray)containment["conduit"]["trade_sizes"])
                .Select(t => (t["size_mm"].Value<double>(), t["id_mm"].Value<double>()))
                .OrderBy(t => t.Item1).ToList();
            _codes = codes;
            _cables = byCode;
            _stamp = stamp;  // only after everything loaded: a bad file is tried again next time
        }

        internal static JObject Read(string name)
        {
            var user = Path.Combine(UserDataFolder, name);
            var bundled = Path.Combine(Path.GetDirectoryName(typeof(Catalog).Assembly.Location), "Data", name);
            var path = File.Exists(user) ? user : bundled;
            if (!File.Exists(path)) throw new FileNotFoundException("KH Elec. data file is missing: " + name, path);
            return JObject.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
    }
}
