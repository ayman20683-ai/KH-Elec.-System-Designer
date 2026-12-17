using System;
using System.Collections.Generic;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>A run carried by a shared tray / duct support: its system (tray, duct), its service and its underside (mm).</summary>
    public sealed class StackRun
    {
        public long Id;
        public string System;    // tray, duct
        public string Service;   // tray service type / duct system type ("" = unknown)
        public double BottomMm;  // underside of the run = top of its channel
    }

    /// <summary>The one support of a station for trays / ducts stacked above or beside each other (R-05).</summary>
    public sealed class StackPlan
    {
        public List<double> LevelsMm = new List<double>();   // channel tops, lowest first
        public bool Mixed;           // runs of more than one system / service
        public string Key;           // family_types key: tray_stack, stack, floor_stack, mixed_trapeze, mixed_floor; null = a plain trapeze
        public string Reason;        // for KH_Support_Reason
        public int Tiers => LevelsMm.Count;

        /// <summary>KH Tier n Height (n = 2..4): the n-th channel top above the lowest one; past the last tier, 200 mm steps.</summary>
        public double TierHeightMm(int n)
        {
            if (n <= Tiers) return LevelsMm[n - 1] - LevelsMm[0];
            var last = Tiers > 1 ? LevelsMm[Tiers - 1] - LevelsMm[0] : 0;
            return last + 200 * (n - Tiers);
        }
    }

    /// <summary>
    /// R-05: stacked trays / ducts get ONE support per station with a tier count (CT-04 one service, MS-02 mixed
    /// services, MS-04 on the floor), never a separate instance per tier; runs of different services side by side on
    /// one level share one combined trapeze (MS-01, MS-03 on the floor).
    /// </summary>
    public static class Stacks
    {
        public static string ServiceOf(string system, string service) => system + "|" + (service ?? "").Trim().ToLowerInvariant();

        /// <summary>Channel tops of the runs, merged within toleranceMm (one level per tier), lowest first.</summary>
        public static List<double> Levels(IEnumerable<double> bottomsMm, double toleranceMm)
        {
            var levels = new List<double>();
            foreach (var z in bottomsMm.OrderBy(z => z))
                if (levels.Count == 0 || z - levels[levels.Count - 1] > toleranceMm) levels.Add(z);
            return levels;
        }

        /// <summary>
        /// R-05: would a run with this underside add a level past max_tiers (at most 4, the families' limit)? Then it gets
        /// its own supports instead of joining the stack (the stack is split, not refused).
        /// </summary>
        public static bool WouldExceed(IEnumerable<double> stackBottomsMm, double bottomMm, SupportLimits limits)
        {
            var levels = Levels(stackBottomsMm, limits.TierToleranceMm);
            if (levels.Any(z => Math.Abs(z - bottomMm) <= limits.TierToleranceMm)) return false;
            return levels.Count + 1 > Math.Min(4, limits.MaxTiers);
        }

        /// <summary>The support of runs that share one station (the first one is the lowest, the one with the rods).</summary>
        public static StackPlan Plan(IList<StackRun> runs, bool floor, SupportLimits limits, IssueList issues = null)
        {
            var plan = new StackPlan { LevelsMm = Levels(runs.Select(r => r.BottomMm), limits.TierToleranceMm) };
            var services = runs.Select(r => ServiceOf(r.System, r.Service)).Distinct().ToList();
            plan.Mixed = services.Count > 1;
            var oneService = !plan.Mixed;
            if (plan.Tiers > 1)
            {
                plan.Key = floor ? "floor_stack" : oneService && runs.All(r => r.System == "tray") ? "tray_stack" : "stack";
                plan.Reason = $"R-05: {plan.Tiers} tiers of " + (oneService ? "one service" : "mixed services") +
                              " on one support" + (floor ? " (floor rack)" : "");
                if (plan.Tiers > limits.MaxTiers)
                    issues?.Error("R-05", runs.Select(r => r.Id).Distinct(),
                        $"Stack of {plan.Tiers} tiers > max_tiers {limits.MaxTiers}: split the stack or raise max_tiers.");
            }
            else if (plan.Mixed)
            {
                plan.Key = floor ? "mixed_floor" : "mixed_trapeze";
                plan.Reason = "R-05: mixed services side by side on one " + (floor ? "floor frame" : "trapeze");
            }
            return plan;
        }

        /// <summary>
        /// May a run lie beside a support's run on its channel (R-05, mixed services only): same level (undersides within
        /// tier_tolerance_mm), clear gap between them from 0 to group_gap_mm, different service.
        /// </summary>
        public static bool Beside(double bottomMm, double rootBottomMm, double gapMm, string service, string rootService, SupportLimits limits) =>
            Math.Abs(bottomMm - rootBottomMm) <= limits.TierToleranceMm && gapMm >= -1e-6 && gapMm <= limits.GroupGapMm + 1e-6 &&
            !string.Equals(service, rootService, StringComparison.Ordinal);
    }

    /// <summary>R-08: wall brackets.</summary>
    public static class Arms
    {
        /// <summary>Arm length: wall to the run + its width + wall_clearance_mm past its far side.</summary>
        public static double ArmMm(double wallGapMm, double widthMm, SupportLimits limits) => wallGapMm + widthMm + limits.WallClearanceMm;

        /// <summary>An arm over max_arm_mm: a Warning, structural review required (the bracket is still placed).</summary>
        public static bool Check(long id, double armMm, double positionM, SupportLimits limits, IssueList issues)
        {
            if (armMm <= limits.MaxArmMm + 1e-6) return true;
            issues.Warning("R-08", new[] { id },
                $"Wall bracket at {positionM:0.00} m: arm {armMm:0} mm > max_arm {limits.MaxArmMm:0} mm: structural review required.");
            return false;
        }
    }
}

namespace KH.Revit.Supports.Core
{
    using System.Collections.Generic;

    /// <summary>A floor frame over other runs: its posts must stand outside every run below it.</summary>
    public static class FloorFrames
    {
        /// <summary>
        /// The frame's span (lo..hi across, from its centre) widened over the runs below it (a..b across, clearance
        /// included) that lie under the span or in the band of postBand outside it, where the posts stand.
        /// </summary>
        public static (double Lo, double Hi, bool Widened) Widen(double lo, double hi, IList<(double A, double B)> below, double postBand)
        {
            var widened = false;
            for (var pass = 0; pass < 3; pass++)
            {
                var changed = false;
                foreach (var (a, b) in below)
                {
                    if (b <= lo - postBand || a >= hi + postBand) continue;
                    if (a < lo) { lo = a; changed = true; }
                    if (b > hi) { hi = b; changed = true; }
                }
                if (!changed) break;
                widened = true;
            }
            return (lo, hi, widened);
        }
    }
}
