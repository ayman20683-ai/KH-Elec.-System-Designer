using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>A run at a station: where it crosses the station, its tier, the channel under it.</summary>
    public sealed class StationMember
    {
        public RunGeo Run;
        public Vec Point;             // on the centre line
        public double PositionMm;     // along the run's own line from its start
        public int Tier;              // 1 = highest
        public double OffsetMm;       // across, from the station's centre
        public double StandOffMm;     // tier channel top to the underside of the run
        public double BottomZ => Point.Z - Run.HeightMm / 2;
    }

    /// <summary>One shared support of a group: one trapeze (CN-04 style) with a channel per tier and a clamp per run.</summary>
    public sealed class Station
    {
        public RunGroup Group;
        public int Index;                       // 1-based along the group
        public double S;                        // along the group's axis from its origin (mm)
        public Vec Along, Across;
        public Vec Centre;                      // centre of the top of the lowest channel
        public List<StationMember> Members = new List<StationMember>();
        public List<double> TierTopZ = new List<double>();   // channel top per tier, tier 1 (highest) first
        public double SpanMm;                   // outside of the outer runs
        public double ChannelLengthMm;          // span + 2 x edge margin
        public double TributaryMm;              // run length this station carries
        public double LoadKg;
        public SupportConfig.Channel Channel;
        public SupportConfig.Rod Rod;
        public double? RodLengthMm;             // set when the structure above is known
        public double EdgeMarginMm, RodTailMm, ChannelHeightMm;   // the limits / channel this station was sized with
        public int TierCount => TierTopZ.Count;
        public double LowestTopZ => TierTopZ.Count == 0 ? Centre.Z : TierTopZ.Min();
        /// <summary>Tier k's channel top above the lowest channel top (k = 1..n, tier 1 highest).</summary>
        public double TierHeightMm(int k) => TierTopZ[k - 1] - LowestTopZ;
        public string Id => Group.Id + "-S" + Index.ToString(CultureInfo.InvariantCulture);
        public IEnumerable<long> Ids => Members.Select(m => m.Run.Id);
    }

    /// <summary>The stand-alone support of a run of a group where no other run of the group is beside it.</summary>
    public sealed class SingleSupport
    {
        public RunGeo Run;
        public double PositionMm;
        public Vec Point;
    }

    public sealed class GroupPlan
    {
        public List<Station> Stations = new List<Station>();
        public List<SingleSupport> Singles = new List<SingleSupport>();
    }

    /// <summary>
    /// R-01 stations of a group: along the whole group at the strictest spacing (and end distance) of its runs; where two
    /// or more runs are present, one shared support; where only one is (a run leaving the group), its own support.
    /// </summary>
    public static class Stations
    {
        /// <summary>A run carries a clamp at a station no closer than this to its end (mm).</summary>
        public const double MinFromEndMm = 50;

        public static GroupPlan Plan(RunGroup group, SupportLimits limits, SupportConfig config, IssueList issues)
        {
            var plan = new GroupPlan();
            var main = group.Runs.OrderByDescending(r => r.LengthMm).First();
            var o = main.A;
            var axis = main.Along;
            var across = main.Across;
            var spans = group.Runs.ToDictionary(r => r, r => r.Span(o, axis));
            var lo = spans.Values.Min(x => x.Lo);
            var hi = spans.Values.Max(x => x.Hi);
            var spacing = group.Runs.Min(r => r.SpacingMm);
            var end = group.Runs.Min(r => r.EndMm);
            var positions = Spacing.Fill(hi - lo, spacing, end, Enumerable.Empty<double>());
            for (var i = 0; i < positions.Count; i++)
            {
                var s = lo + positions[i];
                var here = group.Runs.Where(r => s >= spans[r].Lo + MinFromEndMm && s <= spans[r].Hi - MinFromEndMm).ToList();
                if (here.Count == 0) continue;
                if (here.Count == 1)
                {
                    var r = here[0];
                    plan.Singles.Add(new SingleSupport { Run = r, PositionMm = r.LineAt(o, axis, s), Point = r.At(o, axis, s) });
                    continue;
                }
                var prev = i == 0 ? 0 : positions[i - 1];
                var next = i == positions.Count - 1 ? hi - lo : positions[i + 1];
                var trib = (i == 0 ? positions[i] : (positions[i] - prev) / 2) + (i == positions.Count - 1 ? hi - lo - positions[i] : (next - positions[i]) / 2);
                plan.Stations.Add(Build(group, here, o, axis, across, s, trib, plan.Stations.Count + 1, limits, config, issues));
            }
            return plan;
        }

        static Station Build(RunGroup group, List<RunGeo> here, Vec o, Vec axis, Vec across, double s, double tribMm, int index,
                             SupportLimits limits, SupportConfig config, IssueList issues)
        {
            var st = new Station { Group = group, Index = index, S = s, Along = axis, Across = across, TributaryMm = tribMm };
            var first = here[0].At(o, axis, s);
            foreach (var r in here)
            {
                var p = r.At(o, axis, s);
                st.Members.Add(new StationMember { Run = r, Point = p, PositionMm = r.LineAt(o, axis, s), OffsetMm = (p - first).Flat.Dot(across) });
            }
            // tiers present at this station, highest first (renumbered: tier 1 = highest here)
            var tiers = st.Members.GroupBy(m => group.TierOf(m.Run)).OrderBy(g => g.Key).ToList();
            for (var k = 0; k < tiers.Count; k++)
            {
                foreach (var m in tiers[k]) m.Tier = k + 1;
                st.TierTopZ.Add(tiers[k].Min(m => m.BottomZ));
            }
            foreach (var m in st.Members) m.StandOffMm = Math.Max(0, m.BottomZ - st.TierTopZ[m.Tier - 1]);
            var left = st.Members.Min(m => m.OffsetMm - m.Run.WidthMm / 2);
            var right = st.Members.Max(m => m.OffsetMm + m.Run.WidthMm / 2);
            st.SpanMm = right - left;
            st.ChannelLengthMm = st.SpanMm + 2 * limits.EdgeMarginMm;
            var mid = (left + right) / 2;
            foreach (var m in st.Members) m.OffsetMm -= mid;
            var c = first + across * mid;
            st.Centre = new Vec(c.X, c.Y, st.LowestTopZ);

            // loads: each run's kg/m over the length this station carries
            st.LoadKg = st.Members.Sum(m => m.Run.KgPerM * tribMm / 1000);
            var maxTierKg = st.Members.GroupBy(m => m.Tier).Max(g => g.Sum(m => m.Run.KgPerM * tribMm / 1000));
            st.Channel = config.ChannelFor(st.ChannelLengthMm, maxTierKg);
            var ids = st.Ids.ToList();
            if (st.Channel == null)
                issues.Error("R-01", ids, $"{st.Id}: no channel in the table holds a {st.ChannelLengthMm:0} mm span with {maxTierKg:0.#} kg on a tier");
            var chH = st.Channel?.HeightMm ?? config.Channels.Select(x => x.HeightMm).DefaultIfEmpty(41).Max();
            st.ChannelHeightMm = chH;
            st.EdgeMarginMm = limits.EdgeMarginMm;
            st.RodTailMm = limits.RodTailMm;

            if (st.TierCount > limits.MaxTiers)
                issues.Error("R-01", ids, $"{st.Id}: {st.TierCount} tiers, more than max_tiers = {limits.MaxTiers}");

            // tier spacing: at least the largest OD of the tier below + the channel + the clearance
            for (var k = 1; k < st.TierCount; k++)
            {
                var below = st.Members.Where(m => m.Tier == k + 1).ToList();
                var need = below.Max(m => m.Run.HeightMm) + chH + limits.TierClearanceMm;
                var have = st.TierTopZ[k - 1] - st.TierTopZ[k];
                if (have < need - 0.5)
                    issues.Error("R-01", ids, $"{st.Id}: tier {k} channel only {have:0} mm above tier {k + 1} channel; needs {need:0} mm " +
                                              $"(largest OD {below.Max(m => m.Run.HeightMm):0} + channel {chH:0} + clearance {limits.TierClearanceMm:0}). Move the runs: the tool does not.");
            }

            st.Rod = config.RodFor(st.LoadKg / 2);
            if (st.Rod == null)
                issues.Error("R-01", ids, $"{st.Id}: {st.LoadKg / 2:0.#} kg per rod is more than the largest rod in the table " +
                                          $"({config.Rods.Select(r => r.Size + " " + r.MaxKg.ToString("0", CultureInfo.InvariantCulture) + " kg").DefaultIfEmpty("none").Last()})");
            return st;
        }

        /// <summary>Rod length (mm): soffit to the bottom of the lowest channel + the rod tail.</summary>
        public static double RodLength(double soffitZ, double lowestTopZ, double channelHeightMm, double rodTailMm) =>
            soffitZ - (lowestTopZ - channelHeightMm) + rodTailMm;

        /// <summary>Bill of quantities of one station.</summary>
        public static Boq Quantities(Station st, double channelHeightFallback = 41)
        {
            var b = new Boq { Station = st.Id };
            b.Rods = 2;
            b.RodSize = st.Rod?.Size;
            b.RodLengthMm = st.RodLengthMm;
            b.Channels = st.TierCount;
            b.ChannelName = st.Channel?.Name;
            b.ChannelLengthMm = st.ChannelLengthMm;
            b.Anchors = 2;
            foreach (var g in st.Members.GroupBy(m => Math.Round(m.Run.WidthMm, 1)).OrderBy(g => g.Key))
                b.Clamps[g.Key] = g.Count();
            return b;
        }
    }

    public sealed class Boq
    {
        public string Station;
        public int Rods, Channels, Anchors;
        public string RodSize, ChannelName;
        public double? RodLengthMm;
        public double ChannelLengthMm;
        /// <summary>Clamps per run size (outside diameter, mm).</summary>
        public SortedDictionary<double, int> Clamps = new SortedDictionary<double, int>();
        public int ClampCount => Clamps.Values.Sum();
    }
}
