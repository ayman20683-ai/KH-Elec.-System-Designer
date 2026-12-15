using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using KH.Revit.Sizing;
using KH.Revit.Supports.Core;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Supports
{
    /// <summary>One spacing rule: applies to sizes up to MaxSizeMm (null = any) and, when Match is set,
    /// only to types whose name contains it (e.g. "PVC").</summary>
    public sealed class SupportRule
    {
        public string Match { get; set; }
        public double? MaxSizeMm { get; set; }
        public double SpacingM { get; set; }
        public double EndM { get; set; }
        public string Source { get; set; }
        public string Origin { get; set; }

        public string Describe =>
            (Match != null ? Match + " " : "") + (MaxSizeMm.HasValue ? "up to " + MaxSizeMm + " mm" : "any size") +
            $": every {SpacingM:0.##} m, {EndM:0.##} m from ends";

        internal JObject ToJson()
        {
            var o = new JObject { ["spacing_m"] = SpacingM, ["end_m"] = EndM, ["source"] = Source ?? "your project specification" };
            if (MaxSizeMm.HasValue) o["max_size_mm"] = MaxSizeMm.Value;
            if (!string.IsNullOrEmpty(Match)) o["match"] = Match;
            return o;
        }

        internal static SupportRule From(JToken t, string origin) => new SupportRule
        {
            Match = t["match"]?.Type == JTokenType.String ? (string)t["match"] : null,
            MaxSizeMm = t["max_size_mm"] == null || t["max_size_mm"].Type == JTokenType.Null ? (double?)null : (double)t["max_size_mm"],
            SpacingM = (double)t["spacing_m"],
            EndM = t["end_m"] == null ? 0.6 : (double)t["end_m"],
            Source = (string)t["source"],
            Origin = origin,
        };
    }

    /// <summary>
    /// Support spacing per MEP system (conduit, tray, duct, pipe): the bundled support_rules.json
    /// (conduit = NEC 2017; tray, duct, pipe = project defaults), replaced per system by the user's
    /// rules in the KH library (library.json "support_rules": global, then the project's). The MCP
    /// server (set_support_rule) and this add-in read and write the same file.
    /// </summary>
    public static class SupportRules
    {
        public static readonly string[] Systems = { "conduit", "tray", "duct", "pipe" };

        public static Dictionary<string, List<SupportRule>> For(string project)
        {
            var standard = Catalog.Read("support_rules.json")["rules"] as JObject;
            var rules = Systems.ToDictionary(s => s, s => ((standard?[s] as JArray) ?? new JArray())
                .Select(t => SupportRule.From(t, "standard")).ToList());
            var lib = Library();
            if (lib?["global"] is JObject global)
                foreach (var kv in global)
                    if (rules.ContainsKey(kv.Key)) rules[kv.Key] = ((JArray)kv.Value).Select(t => SupportRule.From(t, "yours")).ToList();
            if (lib?["projects"] is JObject projects)
                foreach (var p in projects)
                    if (UserDefaults.ProjectKey(p.Key) == UserDefaults.ProjectKey(project) && p.Value is JObject systems)
                        foreach (var kv in systems)
                            if (rules.ContainsKey(kv.Key)) rules[kv.Key] = ((JArray)kv.Value).Select(t => SupportRule.From(t, "project")).ToList();
            return rules;
        }

        /// <summary>Same choice as library.support_rule_for in the MCP server.</summary>
        public static SupportRule RuleFor(Dictionary<string, List<SupportRule>> rules, string system, double? sizeMm, string typeName)
        {
            var name = (typeName ?? "").ToUpperInvariant();
            foreach (var r in rules.TryGetValue(system, out var list) ? list : new List<SupportRule>())
            {
                if (!string.IsNullOrEmpty(r.Match) && !name.Contains(r.Match.ToUpperInvariant())) continue;
                if (r.MaxSizeMm.HasValue && sizeMm.HasValue && sizeMm.Value > r.MaxSizeMm.Value + 1e-6) continue;
                return r;
            }
            return null;
        }

        /// <summary>Positions (m from the start) along a straight run; same as library.support_positions.</summary>
        public static List<double> Positions(double lengthM, double spacingM, double endM)
        {
            var list = new List<double>();
            if (lengthM <= 0) return list;
            if (lengthM <= 2 * endM) { list.Add(lengthM / 2); return list; }
            var inner = lengthM - 2 * endM;
            var n = Math.Max(1, (int)Math.Ceiling(inner / spacingM - 1e-9));
            for (var i = 0; i <= n; i++) list.Add(endM + inner * i / n);
            return list;
        }

        /// <summary>
        /// Positions that include the fixed ones (tiers of a multi-tier support shared with the run below), plus the
        /// fewest evenly spaced ones so no gap exceeds the spacing and the ends are covered; same as
        /// library.support_positions_with.
        /// </summary>
        public static List<double> Fill(double lengthM, double spacingM, double endM, IEnumerable<double> fixedM)
        {
            var fixedList = fixedM.Where(f => f >= 0 && f <= lengthM).OrderBy(f => f).ToList();
            if (fixedList.Count == 0) return Positions(lengthM, spacingM, endM);
            var end = Math.Min(endM, lengthM / 2);
            IEnumerable<double> Between(double a, double b)
            {
                var n = Math.Max(1, (int)Math.Ceiling((b - a) / spacingM - 1e-9));
                for (var i = 1; i < n; i++) yield return a + (b - a) * i / n;
            }
            var list = new List<double>();
            if (fixedList[0] > end + 1e-6) { list.Add(end); list.AddRange(Between(end, fixedList[0])); }
            for (var i = 0; i < fixedList.Count; i++)
            {
                list.Add(fixedList[i]);
                if (i + 1 < fixedList.Count) list.AddRange(Between(fixedList[i], fixedList[i + 1]));
            }
            var stop = lengthM - end;
            if (fixedList[fixedList.Count - 1] < stop - 1e-6) { list.AddRange(Between(fixedList[fixedList.Count - 1], stop)); list.Add(stop); }
            return list;
        }

        // ------------------------------------------------------------ the user's rules in library.json

        static JObject Library()
        {
            try
            {
                var file = UserDefaults.LibraryFile;
                return File.Exists(file) ? JObject.Parse(File.ReadAllText(file, Encoding.UTF8))["support_rules"] as JObject : null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Save the rules of one system (globally or for the project); null/empty = back to standard.</summary>
        public static void Save(string system, IList<SupportRule> rules, string project)
        {
            var file = UserDefaults.LibraryFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var root = File.Exists(file) ? JObject.Parse(File.ReadAllText(file, Encoding.UTF8)) : new JObject { ["version"] = 1 };
            var sr = root["support_rules"] as JObject ?? new JObject();
            root["support_rules"] = sr;
            var global = sr["global"] as JObject ?? new JObject();
            var projects = sr["projects"] as JObject ?? new JObject();
            sr["global"] = global;
            sr["projects"] = projects;
            JObject target = global;
            if (!string.IsNullOrEmpty(project))
            {
                var key = projects.Properties().FirstOrDefault(p => UserDefaults.ProjectKey(p.Name) == UserDefaults.ProjectKey(project))?.Name ?? project;
                target = projects[key] as JObject ?? new JObject();
                projects[key] = target;
            }
            if (rules == null || rules.Count == 0) target.Remove(system);
            else target[system] = new JArray(rules.Select(r => r.ToJson()));
            if (File.Exists(file)) File.Copy(file, Path.ChangeExtension(file, ".json.bak"), true);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, root.ToString(), new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }

        // ------------------------------------------------------------ engineering limits (per project, like the rules)

        /// <summary>The selection tables (support_config.json; a copy in the user data folder replaces the bundled one).</summary>
        public static SupportConfig Config()
        {
            // read at most once a minute: the planner asks for it per support
            if (_config == null || (DateTime.UtcNow - _configAt).TotalSeconds > 60)
            {
                _config = SupportConfig.From(Catalog.Read("support_config.json"));
                _configAt = DateTime.UtcNow;
            }
            return _config;
        }

        static SupportConfig _config;
        static DateTime _configAt;

        /// <summary>The limits: support_config.json defaults, then the user's global values, then the project's.</summary>
        public static SupportLimits Limits(string project)
        {
            JObject saved = null;
            try
            {
                var file = UserDefaults.LibraryFile;
                if (File.Exists(file)) saved = JObject.Parse(File.ReadAllText(file, Encoding.UTF8))["support_limits"] as JObject;
            }
            catch (Exception) { /* unreadable library: the defaults */ }
            return SupportLimits.From(Catalog.Read("support_config.json"), saved, project, UserDefaults.ProjectKey);
        }

        /// <summary>Save one limit globally or for the project; null = back to the default.</summary>
        public static void SaveLimit(string key, double? value, string project)
        {
            var known = Limits(project);
            if (!known.Has(key)) throw new ArgumentException("unknown support limit " + key);
            if (value.HasValue) SupportLimits.Check(key, value.Value);
            var file = UserDefaults.LibraryFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var root = File.Exists(file) ? JObject.Parse(File.ReadAllText(file, Encoding.UTF8)) : new JObject { ["version"] = 1 };
            var sl = root["support_limits"] as JObject ?? new JObject();
            root["support_limits"] = sl;
            var global = sl["global"] as JObject ?? new JObject();
            var projects = sl["projects"] as JObject ?? new JObject();
            sl["global"] = global;
            sl["projects"] = projects;
            var target = global;
            if (!string.IsNullOrEmpty(project))
            {
                var name = projects.Properties().FirstOrDefault(p => UserDefaults.ProjectKey(p.Name) == UserDefaults.ProjectKey(project))?.Name ?? project;
                target = projects[name] as JObject ?? new JObject();
                projects[name] = target;
            }
            if (value.HasValue) target[key] = value.Value;
            else target.Remove(key);
            if (File.Exists(file)) File.Copy(file, Path.ChangeExtension(file, ".json.bak"), true);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, root.ToString(), new UTF8Encoding(false));
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }
    }
}
