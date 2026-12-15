using System;
using System.Collections.Generic;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>R-09 sway bracing: when a support needs lateral / longitudinal braces (SB-01 / SB-02).</summary>
    public static class Bracing
    {
        /// <summary>
        /// Why a support needs bracing (empty = none): rod longer than brace_rod_mm, a multi-tier support, a pipe of DN
        /// brace_pipe_dn or more, a duct brace_duct_width_mm wide or more, or the project's seismic flag.
        /// </summary>
        public static List<string> Reasons(double? rodMm, int tiers, string system, double? dnMm, double widthMm, SupportLimits l)
        {
            var why = new List<string>();
            if (rodMm.HasValue && rodMm.Value > l["brace_rod_mm"] + 1e-6) why.Add($"rod {rodMm:0} mm > brace_rod {l["brace_rod_mm"]:0}");
            if (tiers > 1) why.Add($"{tiers}-tier support");
            if (system == "pipe" && dnMm.HasValue && dnMm.Value >= l["brace_pipe_dn"] - 1e-6) why.Add($"pipe DN {dnMm:0} >= {l["brace_pipe_dn"]:0}");
            if (system == "duct" && widthMm >= l["brace_duct_width_mm"] - 1e-6) why.Add($"duct {widthMm:0} mm >= {l["brace_duct_width_mm"]:0}");
            if (l["seismic"] >= 0.5) why.Add("seismic project");
            return why;
        }

        /// <summary>Lateral at every braced support; longitudinal at the 1st, (1 + every)-th ... braced support of a run.</summary>
        public static bool Longitudinal(int bracedIndex, int every) => bracedIndex % Math.Max(1, every) == 0;
    }

    /// <summary>R-10: the fixing to the structure, and how many a support needs.</summary>
    public static class Fixings
    {
        /// <summary>The fixing code for a structure kind (concrete, steel, metal_deck, wall); null = not known (a Warning).</summary>
        public static SupportConfig.FixingRow For(string structure, bool seismic, SupportConfig config)
        {
            if (string.IsNullOrEmpty(structure)) return null;
            var rule = config.FixingRules.FirstOrDefault(r =>
                (r.Structure == null || r.Structure == structure) && (!r.Seismic.HasValue || r.Seismic.Value == seismic));
            if (rule != null) return rule;
            return config.FixingByStructure.TryGetValue(structure, out var row) ? row : null;
        }

        /// <summary>Fixings of one support: hangers one per rod, floor stands per post, wall brackets per plate.</summary>
        public static int Count(string hold, int rodsOrPosts, SupportConfig config)
        {
            switch (hold)
            {
                case "floor": return (int)Math.Round(config.AnchorsPerFloorPost * Math.Max(1, rodsOrPosts));
                case "wall": return (int)Math.Round(config.AnchorsPerWallBracket);
                default: return (int)Math.Round(config.AnchorsPerRod * Math.Max(1, rodsOrPosts));
            }
        }
    }

    /// <summary>R-11: a support within end_distance_mm of every run end / fitting; short runs without supports.</summary>
    public static class Ends
    {
        /// <summary>The end distance the spacing uses: the system rule's, but never more than end_distance_mm.</summary>
        public static double EndM(double ruleEndM, SupportLimits l) => Math.Min(ruleEndM, l.EndDistanceMm / 1000);

        /// <summary>Warnings for a run whose first / last support is further than end_distance_mm from its end (or none at all).</summary>
        public static void Check(long id, double lengthM, IList<double> positionsM, SupportLimits l, IssueList issues)
        {
            var end = l.EndDistanceMm / 1000;
            if (positionsM.Count == 0)
            {
                issues.Warning("R-11", new[] { id }, $"Run of {lengthM * 1000:0} mm has no support: support it from the next run or by hand.");
                return;
            }
            var first = positionsM.Min();
            var last = lengthM - positionsM.Max();
            if (first > end + 1e-6 || last > end + 1e-6)
                issues.Warning("R-11", new[] { id },
                    $"End support {Math.Max(first, last) * 1000:0} mm from the run end / fitting > end_distance {l.EndDistanceMm:0} mm.");
        }
    }

    /// <summary>A KH support as found in the model, for the R-15 check.</summary>
    public sealed class AuditSupport
    {
        public long Id, Host;
        public Vec Origin;
        public string On;              // ceiling, floor, wall, frame, channel, soffit, slab, riser_wall
        public bool Clamp;             // a clamp on a shared channel / frame (checked against other clamps)
        public double? LegMm;
        public bool HangerKey;         // its comment has hanger= (a hanger under a floor frame)
        public bool UpperTier;         // a separate instance for an upper tier
        public double? ClampOdMm;      // KH Service OD (+ 2 x KH Insulation) the family holds; null = not a clamp
        public double? RunOdMm;        // the host's design OD (OD + 2 x insulation)
        public bool ProductMissing;    // the family has a product table but KH_Product is empty
        public bool HostHydronic, HostInsulated, InsulatedSupport;
    }

    /// <summary>R-15: the checks of a model's KH supports; the counts must all be zero.</summary>
    public static class Audit
    {
        public static readonly string[] Checks =
        {
            "identical_xyz", "legs_over_max_leg", "clamp_range_not_od", "hangers_under_floor_frames",
            "separate_upper_tier_instances", "hydronic_on_non_insulated_supports",
        };

        public static Dictionary<string, int> Run(IList<AuditSupport> supports, SupportLimits l, IssueList issues)
        {
            var counts = Checks.ToDictionary(c => c, c => 0);
            foreach (var kind in new[] { false, true })
            {
                var planned = supports.Where(s => s.Clamp == kind).Select(s => new PlannedSupport
                {
                    Origin = s.Origin, Ids = { s.Id, s.Host }, What = $"KH support {s.Id}",
                }).ToList();
                counts["identical_xyz"] += Validation.Duplicates(planned, l.DuplicateToleranceMm, issues);
            }
            foreach (var s in supports)
            {
                if (s.LegMm.HasValue && s.LegMm.Value > l.MaxLegMm + 1e-6)
                {
                    counts["legs_over_max_leg"]++;
                    issues.Error("R-03", new[] { s.Id, s.Host }, $"Leg {s.LegMm:0} mm > max_leg {l.MaxLegMm:0} mm.");
                }
                if (s.ClampOdMm.HasValue && s.RunOdMm.HasValue && Math.Abs(s.ClampOdMm.Value - s.RunOdMm.Value) > 0.5 || s.ProductMissing)
                {
                    counts["clamp_range_not_od"]++;
                    issues.Error("R-12", new[] { s.Id, s.Host }, s.ProductMissing
                        ? "No catalogue product (KH_Product empty)."
                        : $"Clamp holds OD {s.ClampOdMm:0.#} mm, the run is {s.RunOdMm:0.#} mm.");
                }
                if (s.On == "frame" && s.HangerKey)
                {
                    counts["hangers_under_floor_frames"]++;
                    issues.Error("R-06", new[] { s.Id, s.Host }, "A hanger under a floor frame: the pipe must be clamped on top of it.");
                }
                if (s.UpperTier)
                {
                    counts["separate_upper_tier_instances"]++;
                    issues.Error("R-05", new[] { s.Id, s.Host }, "A separate instance for an upper tier: one multi-tier support per station.");
                }
                if (s.HostHydronic && s.HostInsulated && !s.InsulatedSupport)
                {
                    counts["hydronic_on_non_insulated_supports"]++;
                    issues.Error("R-02", new[] { s.Id, s.Host }, "Insulated hydronic pipe on a support that does not take the insulation.");
                }
            }
            return counts;
        }
    }
}
