using System;
using System.Collections.Generic;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>A support about to be placed, as the checks see it.</summary>
    public sealed class PlannedSupport
    {
        public Vec Origin;                 // mm
        public List<long> Ids = new List<long>();
        public string What;                // for the message
    }

    public static class Validation
    {
        /// <summary>R-01 duplicate guard: two supports closer than duplicate_tolerance_mm is an Error.</summary>
        public static int Duplicates(IList<PlannedSupport> supports, double tolMm, IssueList issues)
        {
            var cell = Math.Max(tolMm, 1);
            var grid = new Dictionary<(long, long, long), List<int>>();
            (long, long, long) Key(Vec v) => ((long)Math.Floor(v.X / cell), (long)Math.Floor(v.Y / cell), (long)Math.Floor(v.Z / cell));
            var found = 0;
            for (var i = 0; i < supports.Count; i++)
            {
                var (kx, ky, kz) = Key(supports[i].Origin);
                for (var dx = -1; dx <= 1; dx++)
                    for (var dy = -1; dy <= 1; dy++)
                        for (var dz = -1; dz <= 1; dz++)
                            if (grid.TryGetValue((kx + dx, ky + dy, kz + dz), out var list))
                                foreach (var j in list)
                                {
                                    var d = supports[i].Origin.DistanceTo(supports[j].Origin);
                                    if (d > tolMm) continue;
                                    found++;
                                    issues.Error("R-01", supports[j].Ids.Concat(supports[i].Ids),
                                        $"Duplicate: {supports[j].What} and {supports[i].What} are {d:0.#} mm apart (duplicate_tolerance_mm = {tolMm:0.#})");
                                }
                var key = (kx, ky, kz);
                if (!grid.TryGetValue(key, out var mine)) grid[key] = mine = new List<int>();
                mine.Add(i);
            }
            return found;
        }

        /// <summary>R-01 coincident runs: a Warning with both ids; the second gets no supports.</summary>
        public static void Coincident(GroupResult groups, IssueList issues)
        {
            foreach (var (keep, dup) in groups.Coincident)
                issues.Warning("R-01", new[] { keep.Id, dup.Id },
                    $"Coincident: run {dup.Id} has the same centre line and elevation as run {keep.Id} (within the coincident tolerance): " +
                    $"modelling error. Run {dup.Id} gets no supports and no tier; move or delete it, then run again.");
        }

        /// <summary>R-02: a hydronic / chilled / heating pipe with no insulation.</summary>
        public static void Insulation(long id, string system, string classification, string systemType, double insulationMm, SupportConfig config, IssueList issues)
        {
            if (system != "pipe" || insulationMm > 0) return;
            if (!config.IsHydronic(classification, systemType)) return;
            issues.Warning("R-02", new[] { id },
                $"Pipe of system '{systemType ?? classification}' ({classification}) has no insulation: supports are sized on the bare OD. Check the insulation.");
        }
    }
}
