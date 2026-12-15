using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>
    /// The engineering limits of the support tool (group gap, max rod, max leg, ...): no limit is hard-coded. The
    /// defaults come from support_config.json "limits"; the user's global values, then the project's, replace them
    /// (library.json "support_limits": {"global": {key: value}, "projects": {project: {key: value}}}), the same way
    /// as the spacing rules. The MCP server (set_support_limit) and the add-in read and write the same file.
    /// </summary>
    public sealed class SupportLimits
    {
        public sealed class Entry
        {
            public string Key { get; set; }
            public double Value { get; set; }
            public double Default { get; set; }
            public string Help { get; set; }
            public string Origin { get; set; }   // default | yours | project
        }

        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        public string RuleVersion { get; private set; } = "";

        public IEnumerable<Entry> Entries => _entries.Values;

        public bool Has(string key) => _entries.ContainsKey(key);

        public double this[string key] =>
            _entries.TryGetValue(key, out var e) ? e.Value : throw new KeyNotFoundException("unknown support limit " + key);

        public double GroupGapMm => this["group_gap_mm"];
        public double GroupParallelDeg => this["group_parallel_deg"];
        public double GroupOverlapMin => this["group_overlap_min"];
        public double TierToleranceMm => this["tier_tolerance_mm"];
        public double TierMaxGapMm => this["tier_max_gap_mm"];
        public double CoincidentToleranceMm => this["coincident_tolerance_mm"];
        public double EdgeMarginMm => this["edge_margin_mm"];
        public double TierClearanceMm => this["tier_clearance_mm"];
        public double RodTailMm => this["rod_tail_mm"];
        public int MaxTiers => (int)Math.Round(this["max_tiers"]);
        public double MaxLegMm => this["max_leg_mm"];
        public double MaxRodMm => this["max_rod_mm"];
        public double MaxArmMm => this["max_arm_mm"];
        public double WallClearanceMm => this["wall_clearance_mm"];
        public double DuplicateToleranceMm => this["duplicate_tolerance_mm"];
        public double PipeGroupGapMm => this["pipe_group_gap_mm"];
        public double EndDistanceMm => this["end_distance_mm"];

        /// <summary>config: support_config.json; saved: library.json "support_limits" (may be null).</summary>
        public static SupportLimits From(JObject config, JObject saved, string project, Func<string, string> projectKey = null)
        {
            projectKey = projectKey ?? (p => (p ?? "").Trim().ToLowerInvariant());
            var l = new SupportLimits { RuleVersion = (string)config?["rule_version"] ?? "" };
            foreach (var p in ((config?["limits"] as JObject) ?? new JObject()).Properties())
            {
                var v = p.Value is JObject o ? (double)o["value"] : (double)p.Value;
                l._entries[p.Name] = new Entry { Key = p.Name, Value = v, Default = v, Help = (string)(p.Value as JObject)?["help"], Origin = "default" };
            }
            void Apply(JObject values, string origin)
            {
                if (values == null) return;
                foreach (var p in values.Properties())
                    if (l._entries.TryGetValue(p.Name, out var e) && (p.Value.Type == JTokenType.Float || p.Value.Type == JTokenType.Integer))
                    {
                        e.Value = (double)p.Value;
                        e.Origin = origin;
                    }
            }
            Apply(saved?["global"] as JObject, "yours");
            if (!string.IsNullOrWhiteSpace(project) && saved?["projects"] is JObject projects)
                foreach (var p in projects.Properties())
                    if (projectKey(p.Name) == projectKey(project)) Apply(p.Value as JObject, "project");
            return l;
        }

        /// <summary>This call's values (args.limits) on top: {key: value}. Unknown keys are an error.</summary>
        public SupportLimits With(JObject given)
        {
            if (given == null) return this;
            foreach (var p in given.Properties())
            {
                if (!_entries.TryGetValue(p.Name, out var e))
                    throw new ArgumentException("unknown support limit " + p.Name + "; limits: " + string.Join(", ", _entries.Keys));
                e.Value = Check(p.Name, (double)p.Value);
                e.Origin = "this call";
            }
            return this;
        }

        public void Set(string key, double value, string origin)
        {
            if (!_entries.TryGetValue(key, out var e)) throw new ArgumentException("unknown support limit " + key);
            e.Value = Check(key, value);
            e.Origin = origin;
        }

        /// <summary>A value that makes sense for the limit (no negative distances, a share 0-1, ...).</summary>
        public static double Check(string key, double v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v) || v < 0) throw new ArgumentException($"{key}: a number of 0 or more");
            if (key == "group_overlap_min" && v > 1) throw new ArgumentException($"{key}: a share between 0 and 1");
            if (key == "seismic" && v != 0 && v != 1) throw new ArgumentException($"{key}: 0 or 1");
            if (key == "max_tiers" && (v < 1 || v > 4 || Math.Abs(v - Math.Round(v)) > 1e-9)) throw new ArgumentException($"{key}: a whole number 1-4 (the KH trapeze families hold 4 tiers)");
            if (key == "group_parallel_deg" && v > 45) throw new ArgumentException($"{key}: 0-45 degrees");
            return v;
        }

        public string Describe() => string.Join(", ", _entries.Values.Select(e =>
            e.Key + "=" + e.Value.ToString("0.###", CultureInfo.InvariantCulture) + (e.Origin == "default" ? "" : " (" + e.Origin + ")")));
    }
}
