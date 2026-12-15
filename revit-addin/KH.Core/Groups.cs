using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>Runs that share supports, the tiers in it (tier 1 = highest, nearest the soffit).</summary>
    public sealed class RunGroup
    {
        public int Number { get; set; }
        public List<RunGeo> Runs { get; } = new List<RunGeo>();
        /// <summary>Tiers, highest first; each holds its runs.</summary>
        public List<List<RunGeo>> Tiers { get; } = new List<List<RunGeo>>();
        public int TierOf(RunGeo r) => Tiers.FindIndex(t => t.Contains(r)) + 1;
        public string Id => "G" + Number.ToString(CultureInfo.InvariantCulture);
    }

    public sealed class GroupResult
    {
        public List<RunGroup> Groups { get; } = new List<RunGroup>();
        /// <summary>Coincident pairs (same centre line and elevation): the first keeps its supports, the second gets none.</summary>
        public List<(RunGeo Keep, RunGeo Duplicate)> Coincident { get; } = new List<(RunGeo, RunGeo)>();
        public HashSet<long> Duplicates { get; } = new HashSet<long>();
    }

    /// <summary>
    /// R-01 grouping: runs parallel within group_parallel_deg, overlapping along their length by group_overlap_min of the
    /// shorter one, side by side with a clear gap up to gapMm; with tiers, also stacked (clear height up to tier_max_gap_mm).
    /// Centre elevations within tier_tolerance_mm make one tier. Coincident runs (same centre line and elevation within
    /// coincident_tolerance_mm) are reported, not grouped and not supported twice.
    /// </summary>
    public static class Grouping
    {
        public static GroupResult Find(IList<RunGeo> runs, SupportLimits limits, double gapMm, bool tiers)
        {
            var result = new GroupResult();
            var cosMax = Math.Cos(limits.GroupParallelDeg * Math.PI / 180);
            var ordered = runs.OrderBy(r => r.Id).ToList();

            // coincident runs first: the later id is the duplicate
            for (var i = 0; i < ordered.Count; i++)
                for (var j = i + 1; j < ordered.Count; j++)
                {
                    var a = ordered[i];
                    var b = ordered[j];
                    if (result.Duplicates.Contains(a.Id) || result.Duplicates.Contains(b.Id)) continue;
                    if (Coincident(a, b, cosMax, limits.CoincidentToleranceMm))
                    {
                        result.Coincident.Add((a, b));
                        result.Duplicates.Add(b.Id);
                    }
                }

            var live = ordered.Where(r => !result.Duplicates.Contains(r.Id)).ToList();
            var parent = Enumerable.Range(0, live.Count).ToArray();
            int Find(int i)
            {
                while (parent[i] != i) i = parent[i] = parent[parent[i]];
                return i;
            }
            for (var i = 0; i < live.Count; i++)
                for (var j = i + 1; j < live.Count; j++)
                    if (Find(i) != Find(j) && Neighbours(live[i], live[j], limits, cosMax, gapMm, tiers)) parent[Find(i)] = Find(j);

            var n = 0;
            foreach (var g in Enumerable.Range(0, live.Count).GroupBy(Find).Where(g => g.Count() > 1)
                                        .OrderBy(g => g.Min(i => live[i].Id)))
            {
                var group = new RunGroup { Number = ++n };
                group.Runs.AddRange(g.Select(i => live[i]).OrderBy(r => r.Id));
                foreach (var r in group.Runs.OrderByDescending(r => r.CentreZ))
                {
                    var last = group.Tiers.LastOrDefault();
                    if (last != null && last.Max(x => x.CentreZ) - r.CentreZ <= limits.TierToleranceMm + 1e-6) last.Add(r);
                    else group.Tiers.Add(new List<RunGeo> { r });
                }
                result.Groups.Add(group);
            }
            return result;
        }

        /// <summary>Common length of a and b along a's axis, and the shorter length (mm).</summary>
        static (double Lo, double Hi) Overlap(RunGeo a, RunGeo b)
        {
            var o = a.A;
            var ax = a.Along;
            var (alo, ahi) = a.Span(o, ax);
            var (blo, bhi) = b.Span(o, ax);
            return (Math.Max(alo, blo), Math.Min(ahi, bhi));
        }

        /// <summary>Side offset (across a, mm) and height difference (b - a, mm) at the middle of the common length.</summary>
        static (double Side, double Dz) Offset(RunGeo a, RunGeo b, double s)
        {
            var o = a.A;
            var ax = a.Along;
            var pa = a.At(o, ax, s);
            var pb = b.At(o, ax, s);
            return ((pb - pa).Flat.Dot(a.Across), pb.Z - pa.Z);
        }

        public static bool Coincident(RunGeo a, RunGeo b, double cosMax, double tol)
        {
            if (Math.Abs(a.Along.Dot(b.Along)) < cosMax) return false;
            var (lo, hi) = Overlap(a, b);
            if (hi - lo < Math.Max(tol, 1)) return false;
            var (side, dz) = Offset(a, b, (lo + hi) / 2);
            return Math.Abs(side) <= tol && Math.Abs(dz) <= tol;
        }

        public static bool Neighbours(RunGeo a, RunGeo b, SupportLimits limits, double cosMax, double gapMm, bool tiers)
        {
            if (Math.Abs(a.Along.Dot(b.Along)) < cosMax) return false;
            var (lo, hi) = Overlap(a, b);
            var shorter = Math.Min(a.LengthMm, b.LengthMm);
            if (hi - lo <= 0 || hi - lo < limits.GroupOverlapMin * shorter - 1e-6) return false;
            var (side, dz) = Offset(a, b, (lo + hi) / 2);
            var gap = Math.Abs(side) - (a.WidthMm + b.WidthMm) / 2;   // clear gap in plan (negative: one above the other)
            if (gap > gapMm + 1e-6) return false;
            if (Math.Abs(dz) <= limits.TierToleranceMm + 1e-6) return true;   // the same tier
            if (!tiers) return false;
            var clear = Math.Abs(dz) - (a.HeightMm + b.HeightMm) / 2;
            return clear <= limits.TierMaxGapMm + 1e-6;
        }
    }
}
