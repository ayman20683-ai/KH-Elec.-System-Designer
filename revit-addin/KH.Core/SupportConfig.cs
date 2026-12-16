using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>The selection tables of support_config.json (channel per tier, rod per load, loads per metre, hydronic systems).</summary>
    public sealed class SupportConfig
    {
        public sealed class Channel
        {
            public string Name;
            public double HeightMm, MaxSpanMm, MaxKgPerTier;
        }

        public sealed class Rod
        {
            public string Size;
            public double MaxKg;
        }

        public string RuleVersion = "";
        public List<Channel> Channels = new List<Channel>();
        public List<Rod> Rods = new List<Rod>();
        public double SteelKgM3 = 7850, WaterKgM3 = 1000, InsulationKgM3 = 60, PipeWallFraction = 0.06;
        public double ConduitKgPerMPerMm = 0.05, TrayKgPerMPerMm = 0.1, DuctKgPerM2 = 8;
        public List<string> HydronicClasses = new List<string>();
        public List<string> HydronicWords = new List<string>();

        /// <summary>R-04 selection row: conditions (null = any) and the family_types key it gives.</summary>
        public sealed class PipeRow
        {
            public bool? Insulated;
            public double? MinDn, MaxDn;
            public string Key, Why;
            public List<string> Else = new List<string>();   // keys tried in turn when Key's family has no catalogue item for the OD
        }

        /// <summary>
        /// R-04 + R-12: the key for a pipe from a table: the row's key, else its "else" keys in turn, the first whose family
        /// is set (has) and whose catalogue holds the design OD (fits); when none fits, the first that is set (R-12 then
        /// reports it). Null = no row / nothing set: the caller's default.
        /// </summary>
        public (string Key, string Why)? PipeKeyFor(string table, bool insulated, double? dnMm, Func<string, bool> has, Func<string, bool> fits)
        {
            var row = PipeRowFor(table, insulated, dnMm);
            if (row == null) return null;
            var keys = new[] { row.Key }.Concat(row.Else).Where(k => k != null && has(k)).ToList();
            if (keys.Count == 0) return null;
            var ok = keys.FirstOrDefault(fits);
            if (ok == null) return (keys[0], row.Why);
            return (ok, ok == keys[0] ? row.Why : row.Why + $"; {keys[0]} has no catalogue item for this OD: {ok} instead");
        }

        public Dictionary<string, List<PipeRow>> PipeSelection = new Dictionary<string, List<PipeRow>>();

        /// <summary>R-10: a fixing row (null conditions = any).</summary>
        public sealed class FixingRow
        {
            public string Structure;
            public bool? Seismic;
            public string Code, Why;
        }

        public List<FixingRow> FixingRules = new List<FixingRow>();
        public Dictionary<string, FixingRow> FixingByStructure = new Dictionary<string, FixingRow>();
        public double AnchorsPerRod = 1, AnchorsPerFloorPost = 4, AnchorsPerWallBracket = 2;

        /// <summary>R-09: every n-th braced support of a run also gets a longitudinal brace.</summary>
        public int LongitudinalEvery = 2;
        /// <summary>R-09: draw the sway braces as families (false: computed and reported only).</summary>
        public bool DrawBraces;

        /// <summary>The key of the first row of the table that holds (null = no row: the caller's default).</summary>
        public PipeRow PipeRowFor(string table, bool insulated, double? dnMm)
        {
            if (!PipeSelection.TryGetValue(table, out var rows)) return null;
            return rows.FirstOrDefault(r =>
                (!r.Insulated.HasValue || r.Insulated.Value == insulated) &&
                (!r.MinDn.HasValue || (dnMm.HasValue && dnMm.Value >= r.MinDn.Value - 1e-6)) &&
                (!r.MaxDn.HasValue || (dnMm.HasValue && dnMm.Value <= r.MaxDn.Value + 1e-6)));
        }

        public static SupportConfig From(JObject j)
        {
            var c = new SupportConfig { RuleVersion = (string)j?["rule_version"] ?? "" };
            foreach (var r in (j?["channels"]?["rows"] as JArray) ?? new JArray())
                c.Channels.Add(new Channel
                {
                    Name = (string)r["name"], HeightMm = (double)r["height_mm"],
                    MaxSpanMm = (double?)r["max_span_mm"] ?? double.MaxValue, MaxKgPerTier = (double?)r["max_kg_per_tier"] ?? double.MaxValue,
                });
            foreach (var r in (j?["rods"]?["rows"] as JArray) ?? new JArray())
                c.Rods.Add(new Rod { Size = (string)r["size"], MaxKg = (double)r["max_kg"] });
            if (j?["loads"] is JObject l)
            {
                c.SteelKgM3 = (double?)l["steel_kg_m3"] ?? c.SteelKgM3;
                c.WaterKgM3 = (double?)l["water_kg_m3"] ?? c.WaterKgM3;
                c.InsulationKgM3 = (double?)l["insulation_kg_m3"] ?? c.InsulationKgM3;
                c.PipeWallFraction = (double?)l["pipe_wall_fraction_of_od"] ?? c.PipeWallFraction;
                c.ConduitKgPerMPerMm = (double?)l["conduit_kg_per_m_per_mm_od"] ?? c.ConduitKgPerMPerMm;
                c.TrayKgPerMPerMm = (double?)l["tray_kg_per_m_per_mm_width"] ?? c.TrayKgPerMPerMm;
                c.DuctKgPerM2 = (double?)l["duct_kg_per_m2_surface"] ?? c.DuctKgPerM2;
            }
            c.HydronicClasses = ((j?["hydronic"]?["classifications"] as JArray) ?? new JArray()).Select(t => (string)t).ToList();
            if (j?["pipe_selection"] is JObject sel)
                foreach (var t in sel.Properties().Where(p => p.Value is JArray))
                    c.PipeSelection[t.Name] = ((JArray)t.Value).Select(r => new PipeRow
                    {
                        Insulated = (bool?)r["insulated"], MinDn = (double?)r["min_dn"], MaxDn = (double?)r["max_dn"],
                        Key = (string)r["key"], Why = (string)r["why"],
                        Else = ((r["else"] as JArray) ?? new JArray()).Select(x => (string)x).ToList(),
                    }).ToList();
            c.HydronicWords = ((j?["hydronic"]?["name_words"] as JArray) ?? new JArray()).Select(t => (string)t).ToList();
            var fx = j?["fixings"];
            foreach (var r in (fx?["rules"] as JArray) ?? new JArray())
                c.FixingRules.Add(new FixingRow { Structure = (string)r["structure"], Seismic = (bool?)r["seismic"], Code = (string)r["code"], Why = (string)r["why"] });
            foreach (var p in (fx?["by_structure"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>())
                c.FixingByStructure[p.Name] = new FixingRow { Structure = p.Name, Code = (string)p.Value["code"], Why = (string)p.Value["why"] };
            c.AnchorsPerRod = (double?)fx?["anchors"]?["per_rod"] ?? c.AnchorsPerRod;
            c.AnchorsPerFloorPost = (double?)fx?["anchors"]?["per_floor_post"] ?? c.AnchorsPerFloorPost;
            c.AnchorsPerWallBracket = (double?)fx?["anchors"]?["per_wall_bracket"] ?? c.AnchorsPerWallBracket;
            c.LongitudinalEvery = Math.Max(1, (int?)j?["bracing"]?["longitudinal_every"] ?? c.LongitudinalEvery);
            c.DrawBraces = (bool?)j?["bracing"]?["draw"] ?? c.DrawBraces;
            return c;
        }

        /// <summary>The first channel whose span and tier load hold; null = none (an Error).</summary>
        public Channel ChannelFor(double spanMm, double maxTierKg) =>
            Channels.FirstOrDefault(c => spanMm <= c.MaxSpanMm + 1e-6 && maxTierKg <= c.MaxKgPerTier + 1e-6);

        /// <summary>The smallest rod for the load on one rod; null = more than the largest (an Error).</summary>
        public Rod RodFor(double kgPerRod) => Rods.OrderBy(r => r.MaxKg).FirstOrDefault(r => kgPerRod <= r.MaxKg + 1e-6);

        /// <summary>
        /// R-02: a hydronic / chilled / heating pipe (by its system classification, or a word in its system type name).
        /// </summary>
        public bool IsHydronic(string classification, string systemTypeName)
        {
            var cls = (classification ?? "").Replace(" ", "");
            if (HydronicClasses.Any(h => string.Equals(h.Replace(" ", ""), cls, StringComparison.OrdinalIgnoreCase))) return true;
            var name = (systemTypeName ?? "").ToUpperInvariant();
            return HydronicWords.Any(w => name.Contains(w.ToUpperInvariant()));
        }

        /// <summary>
        /// R-12 load per metre (kg/m), project defaults: pipe = steel wall + water inside (water-filled) + insulation;
        /// conduit / tray by size; duct by its surface.
        /// </summary>
        public double KgPerM(string system, double odMm, double? innerMm, double insulationMm, double widthMm, double heightMm, bool round)
        {
            double Area(double dMm) => Math.PI * dMm * dMm / 4 / 1e6;   // m2
            switch (system)
            {
                case "pipe":
                    var inner = innerMm ?? odMm * (1 - 2 * PipeWallFraction);
                    var steel = (Area(odMm) - Area(inner)) * SteelKgM3;
                    var water = Area(inner) * WaterKgM3;
                    var ins = (Area(odMm + 2 * insulationMm) - Area(odMm)) * InsulationKgM3;
                    return steel + water + ins;
                case "conduit": return odMm * ConduitKgPerMPerMm;
                case "tray": return widthMm * TrayKgPerMPerMm;
                case "duct":
                    var perimeterM = round ? Math.PI * widthMm / 1000 : 2 * (widthMm + heightMm) / 1000;
                    return perimeterM * DuctKgPerM2;
                default: return 0;
            }
        }
    }
}
