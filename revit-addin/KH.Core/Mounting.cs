using System.Collections.Generic;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>How a support holds its run.</summary>
    public enum Hold
    {
        Hanger,   // rods from the structure above
        Floor,    // a stand / frame on the floor or roof below
        OnFloor,  // the run lies on the floor: no support (reported)
        None,     // neither is possible within the limits: an Error, nothing placed (R-03)
    }

    /// <summary>
    /// R-03 floor or ceiling, for the supports of one run (one kind along a run where the limits allow it). Each support
    /// has the rod it would need (null = no structure above) and the leg (null = no floor below). A hanger is possible
    /// when the rod is at most max_rod_mm; a floor stand when the leg is at most max_leg_mm, or when nothing at all is
    /// above. auto: the run stands on the floor when most of its supports prefer the floor (possible, and the leg
    /// shorter than the rod or no hanger possible); ceiling: hangers only; floor: stands wherever possible.
    /// </summary>
    public static class Mounting
    {
        public static List<Hold> Decide(IList<(double? RodMm, double? LegMm)> points, string mount, double maxRodMm, double maxLegMm, double minLegMm)
        {
            bool HangerOk((double? RodMm, double? LegMm) p) => p.RodMm.HasValue && p.RodMm.Value <= maxRodMm + 1e-6;
            bool FloorOk((double? RodMm, double? LegMm) p) => p.LegMm.HasValue && (p.LegMm.Value <= maxLegMm + 1e-6 || !p.RodMm.HasValue);
            bool Prefer((double? RodMm, double? LegMm) p) => FloorOk(p) && (!HangerOk(p) || p.LegMm.Value < p.RodMm.Value);

            var result = new List<Hold>();
            mount = (mount ?? "auto").ToLowerInvariant();
            var runFloor = mount == "floor" || (mount == "auto" && points.Count(Prefer) * 2 >= points.Count && points.Any(Prefer));
            foreach (var p in points)
            {
                if (mount == "ceiling" || mount == "wall")
                {
                    result.Add(HangerOk(p) ? Hold.Hanger : Hold.None);
                    continue;
                }
                var floor = runFloor ? FloorOk(p) : !HangerOk(p) && FloorOk(p);
                if (floor) result.Add(p.LegMm.Value < minLegMm ? Hold.OnFloor : Hold.Floor);
                else if (HangerOk(p)) result.Add(Hold.Hanger);
                else result.Add(Hold.None);
            }
            return result;
        }
    }
}
