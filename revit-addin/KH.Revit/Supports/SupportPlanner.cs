using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using KH.Revit.Commands;
using KH.Revit.Supports.Core;
using KH.Revit.Util;

namespace KH.Revit.Supports
{
    /// <summary>One support on a run.</summary>
    public sealed class SupportPoint
    {
        public XYZ Center;           // on the run's centre line
        public XYZ Bottom;           // underside of the run (insulation included)
        public XYZ Along, Across;    // horizontal unit vectors
        public double WidthFt, HeightFt;
        public bool Trapeze;         // ducts and trays: two rods and a channel; pipes and conduits: one rod
        public double[] RodX;        // rod offsets across the run (ft)
        public double?[] StructureZ; // underside of the slab / beam above each rod, null = nothing found
        public double? FloorZ;       // top of the floor / beam below, for floor-standing supports
        public double PositionM;
        public bool Wall;            // a wall close beside the run: a wall bracket instead of a hanger
        public XYZ WallPoint;        // on the wall face, at the underside of the run
        public XYZ WallOut;          // horizontal unit vector from the wall towards the run
        public double WallGapFt;     // wall face to the side of the run
        public HostPlan Plan;
        public XYZ Base;             // support origin: centre of the top of the support bar (the run, or the stack's common centre)
        public double SpanFt;        // width the support spans: the run, or every tier of a stack
        public SupportPoint Root;    // a tier of a multi-tier support: the lowest tier, which carries the rods
        public List<SupportPoint> Tiers = new List<SupportPoint>();   // on the lowest tier: the tiers above it
        public bool IsTier => Root != null;
        public bool WallMissing;     // mount = wall, but no wall found near enough: a hanger instead
        public bool Floor;           // stands on the floor / roof below (a stand, a frame)
        public bool FloorMissing;    // mount = floor, but no floor found below: a hanger instead
        public bool OnFloor;         // the run lies on the floor (less than MinLegMm above it): no support, reported
        public bool Beside;          // R-05: a run of another service beside the root's run, on the root's channel (a tier at its level)
        public StackPlan Stack;      // R-05: on the root of a stack / combined trapeze: its one support
        public double ClearMm = 50;  // R-08: wall_clearance_mm past the far side of the run (wall brackets)
        public string Structure;     // R-10: what the rods are fixed to (concrete, steel, metal_deck; null = not known)
        public string FloorStructure;// R-10: what a floor stand stands on
        public List<string> Brace = new List<string>();   // R-09: why it is braced (empty = not braced)
        public bool BraceLongitudinal;                     // R-09: also a longitudinal brace here
        public string Fixing, FixingWhy;                   // R-10: fixing code (FX-..) and why
        public int FixingCount;                            // R-10: fixings of this support (BOQ)
        public string MountReason;   // R-07: why a hanger / floor stand / wall bracket
        public string Reason;        // why this support type (R-04 table row), for KH_Support_Reason
        public string Blocked;       // R-03: neither a hanger nor a floor stand within the limits (why): an Error, not placed
        public bool Soffit;          // a conduit right under the slab: a strap fixed to the soffit, no rod
        public double InsFt, OdFt;   // insulation thickness and bare outside diameter (pipes)
        public SupportPoint Group;   // a pipe of a group on one shared support: the group's root (the root points to itself)
        public List<SupportPoint> Members = new List<SupportPoint>();   // on a group root: every pipe of the group, itself included
        public double GroupZ;        // group root: top of the shared channel (ceiling) or underside of the frame beam (floor)
        public string Riser;         // a vertical run: "slab" (resting on a slab it passes through) or "wall" (bracket between floors)
        public bool RiserNoWall;     // a riser support between floors with no wall near enough: not placed
        public double AlongWallFt, OutFt;   // riser wall bracket: size of the run along the wall and out from it
        public Station Station;      // a conduit group's shared support (R-01): the station it is, on the root
        public double StandOffFt;    // a run of a station: its tier channel top to its underside
        public bool InGroup => Group != null;
        /// <summary>The tier (1 = highest) of a run of a station.</summary>
        public int StandOffTier() => Group?.Station?.Members.FirstOrDefault(m => m.Run.Id == Plan.Id)?.Tier ?? 1;
        public bool IsGroupRoot => Group == this;
        public bool IsMember => Group != null && Group != this;

        /// <summary>Wall bracket arm (R-08): from the wall, under the run, wall_clearance_mm past its far side (mm).</summary>
        public double ArmMm => Mm(WallGapFt + WidthFt + UnitUtils.ConvertToInternalUnits(ClearMm, UnitTypeId.Millimeters));

        /// <summary>A hanger that found no structure above (wall brackets need none).</summary>
        public bool NoStructure => !Wall && !IsTier && !Floor && !OnFloor && !IsMember && Riser == null && RodMm == null && Blocked == null;

        /// <summary>From the structure to the support bar (the longest rod), mm; 0 on an upper tier (the rods are the lowest tier's).</summary>
        public double? RodMm => IsTier || IsMember ? 0
            : Riser != null ? (double?)null
            : StructureZ != null && StructureZ.Length > 0 && StructureZ.All(z => z.HasValue)
                ? Mm(StructureZ.Max(z => z.Value) - (Base ?? Bottom).Z)
                : (double?)null;

        /// <summary>From the floor / beam below to the underside of the run, mm.</summary>
        public double? LegMm => FloorZ.HasValue ? Mm((IsGroupRoot && Floor ? GroupZ : Bottom.Z) - FloorZ.Value) : (double?)null;

        /// <summary>A conduit strap: top of the conduit to the soffit, mm.</summary>
        public double? SoffitGapMm => Soffit && RodMm.HasValue ? RodMm.Value - Mm(HeightFt) : (double?)null;

        internal static double Mm(double ft) => Math.Round(UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters));
    }

    /// <summary>The plan for one duct / pipe / tray / conduit run.</summary>
    public sealed class HostPlan
    {
        public Element Element;
        public long Id;
        public string System, Type, Level;
        public double? SizeMm;
        public double EndM;          // R-11: first / last support from the run end (the rule's, capped at end_distance_mm)
        public string RuleVersion;   // R-13 KH_Rule_Version
        public bool Round;              // pipes, conduits, round ducts
        public double LengthM;
        public SupportRule Rule;
        public List<SupportPoint> Points = new List<SupportPoint>();
        public string Status = "ok";   // ok | no structure | skipped | coincident
        public string SystemType, SystemClass;   // R-02: the run's system type and classification (service for conduits / trays)
        public double InsulationMm, BareOdMm;
        public string Message;

        public object ToJson() => new
        {
            id = Id,
            system = System,
            service = SystemType,
            classification = SystemClass,
            insulation_mm = InsulationMm,
            type = Type,
            level = Level,
            size_mm = SizeMm,
            length_m = Math.Round(LengthM, 2),
            rule = Rule?.Describe,
            rule_source = Rule?.Source,
            supports = Points.Count,
            rod_mm_min = Points.Where(p => !p.IsTier && !p.IsMember).Select(p => p.RodMm).Where(r => r.HasValue).Select(r => r.Value).DefaultIfEmpty().Min(),
            rod_mm_max = Points.Where(p => !p.IsTier && !p.IsMember).Select(p => p.RodMm).Where(r => r.HasValue).Select(r => r.Value).DefaultIfEmpty().Max(),
            upper_tiers = Points.Count(p => p.IsTier),
            no_structure = Points.Count(p => p.NoStructure),
            wall_brackets = Points.Count(p => p.Wall),
            floor = Points.Count(p => p.Floor),
            on_floor = Points.Count(p => p.OnFloor),
            soffit_straps = Points.Count(p => p.Soffit),
            on_group_supports = Points.Count(p => p.InGroup),
            riser_on_slabs = Points.Count(p => p.Riser == "slab"),
            riser_wall_brackets = Points.Count(p => p.Riser == "wall" && !p.RiserNoWall),
            riser_no_wall = Points.Count(p => p.RiserNoWall),
            status = Status,
            message = Message,
        };
    }

    /// <summary>
    /// Where supports go on ducts, pipes, cable trays and conduits: along each straight run between
    /// fittings, first and last at the rule's end distance, evenly in between at no more than the
    /// rule's spacing; rods up to the first floor / roof / structural framing above (links included).
    /// </summary>
    public static class SupportPlanner
    {
        public const string Tag = "KH-SUPPORT";
        static readonly double ChannelFt = Ft(41), RodFt = Ft(10), ClearFt = Ft(50);

        static readonly Dictionary<BuiltInCategory, string> HostCategories = new Dictionary<BuiltInCategory, string>
        {
            { BuiltInCategory.OST_DuctCurves, "duct" },
            { BuiltInCategory.OST_PipeCurves, "pipe" },
            { BuiltInCategory.OST_CableTray, "tray" },
            { BuiltInCategory.OST_Conduit, "conduit" },
        };

        // what a rod can hang from: slabs, roofs, beams, and ceilings modelled as the soffit
        static readonly BuiltInCategory[] StructureCategories =
        {
            BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_Ceilings,
        };

        // what a floor stand can stand on
        static readonly BuiltInCategory[] FloorCategories =
        {
            BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFoundation,
        };

        static readonly BuiltInCategory[] WallCategories = { BuiltInCategory.OST_Walls };

        // what a riser rests on where it passes through
        static readonly BuiltInCategory[] SlabCategories = { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs };

        /// <summary>
        /// Rays against the solids of some categories, in this model and (links = true) in every loaded Revit link,
        /// straight from the geometry: no view, so view templates, hidden worksets, phases or section boxes cannot
        /// hide a slab from it.
        /// </summary>
        sealed class Ray
        {
            sealed class Item
            {
                public XYZ Min, Max;
                public Element Element;
                public Transform Transform;   // link to host, null in this model
                public List<Solid> Solids;
            }

            readonly List<Item> _items = new List<Item>();
            static readonly Options Geo = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false };

            public Ray(Document doc, BuiltInCategory[] cats, bool links)
            {
                Collect(doc, null, cats);
                if (!links) return;
                foreach (var link in new FilteredElementCollector(doc).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>())
                {
                    Document linkDoc;
                    try { linkDoc = link.GetLinkDocument(); }
                    catch (Exception) { continue; }
                    if (linkDoc != null) Collect(linkDoc, link.GetTotalTransform(), cats);
                }
            }

            public int Count => _items.Count;

            void Collect(Document doc, Transform t, BuiltInCategory[] cats)
            {
                foreach (var e in new FilteredElementCollector(doc).WherePasses(new ElementMulticategoryFilter(cats.ToList())).WhereElementIsNotElementType())
                {
                    var bb = e.get_BoundingBox(null);
                    if (bb == null) continue;
                    XYZ min = bb.Min, max = bb.Max;
                    if (t != null)
                    {
                        var corners = new[]
                        {
                            new XYZ(min.X, min.Y, min.Z), new XYZ(max.X, min.Y, min.Z), new XYZ(min.X, max.Y, min.Z), new XYZ(max.X, max.Y, min.Z),
                            new XYZ(min.X, min.Y, max.Z), new XYZ(max.X, min.Y, max.Z), new XYZ(min.X, max.Y, max.Z), new XYZ(max.X, max.Y, max.Z),
                        }.Select(t.OfPoint).ToList();
                        min = new XYZ(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z));
                        max = new XYZ(corners.Max(c => c.X), corners.Max(c => c.Y), corners.Max(c => c.Z));
                    }
                    _items.Add(new Item { Min = min, Max = max, Element = e, Transform = t });
                }
            }

            static void AddSolids(GeometryElement geo, List<Solid> into)
            {
                if (geo == null) return;
                foreach (var o in geo)
                {
                    if (o is Solid s && s.Volume > 1e-9) into.Add(s);
                    else if (o is GeometryInstance gi) AddSolids(gi.GetInstanceGeometry(), into);
                }
            }

            List<Solid> Solids(Item item)
            {
                if (item.Solids != null) return item.Solids;
                var list = new List<Solid>();
                try { AddSolids(item.Element.get_Geometry(Geo), list); }
                catch (Exception) { /* no geometry */ }
                if (item.Transform != null)
                    list = list.Select(s => { try { return SolidUtils.CreateTransformed(s, item.Transform); } catch (Exception) { return null; } })
                               .Where(s => s != null).ToList();
                return item.Solids = list;
            }

            /// <summary>The stretches of the segment from - to inside solids, as distances from 'from'.</summary>
            public List<(double A, double B)> Inside(XYZ from, XYZ to)
            {
                var result = new List<(double A, double B)>();
                var lo = new XYZ(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Min(from.Z, to.Z));
                var hi = new XYZ(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y), Math.Max(from.Z, to.Z));
                Line line;
                try { line = Line.CreateBound(from, to); }
                catch (Exception) { return result; }
                var options = new SolidCurveIntersectionOptions { ResultType = SolidCurveIntersectionMode.CurveSegmentsInside };
                foreach (var item in _items)
                {
                    if (item.Max.X < lo.X || item.Min.X > hi.X || item.Max.Y < lo.Y || item.Min.Y > hi.Y || item.Max.Z < lo.Z || item.Min.Z > hi.Z) continue;
                    foreach (var solid in Solids(item))
                    {
                        SolidCurveIntersection hits;
                        try { hits = solid.IntersectWithCurve(line, options); }
                        catch (Exception) { continue; }
                        for (var i = 0; i < hits.SegmentCount; i++)
                        {
                            var seg = hits.GetCurveSegment(i);
                            double a = seg.GetEndPoint(0).DistanceTo(from), b = seg.GetEndPoint(1).DistanceTo(from);
                            result.Add((Math.Min(a, b), Math.Max(a, b)));
                        }
                    }
                }
                return result;
            }

            /// <summary>Distance from 'from' along 'dir' to the first solid within max, or null.</summary>
            public double? Nearest(XYZ from, XYZ dir, double max) => Hit(from, dir, max)?.D;

            /// <summary>The first solid along 'dir' within max: its distance and element (R-10: what it is made of).</summary>
            public (double D, Element E)? Hit(XYZ from, XYZ dir, double max)
            {
                var to = from + dir * max;
                var lo = new XYZ(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Min(from.Z, to.Z));
                var hi = new XYZ(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y), Math.Max(from.Z, to.Z));
                Line line;
                try { line = Line.CreateBound(from, to); }
                catch (Exception) { return null; }
                double? best = null;
                Element bestE = null;
                var options = new SolidCurveIntersectionOptions { ResultType = SolidCurveIntersectionMode.CurveSegmentsInside };
                foreach (var item in _items)
                {
                    if (item.Max.X < lo.X || item.Min.X > hi.X || item.Max.Y < lo.Y || item.Min.Y > hi.Y || item.Max.Z < lo.Z || item.Min.Z > hi.Z) continue;
                    foreach (var solid in Solids(item))
                    {
                        SolidCurveIntersection hits;
                        try { hits = solid.IntersectWithCurve(line, options); }
                        catch (Exception) { continue; }
                        for (var i = 0; i < hits.SegmentCount; i++)
                        {
                            var seg = hits.GetCurveSegment(i);
                            var d = Math.Min(seg.GetEndPoint(0).DistanceTo(from), seg.GetEndPoint(1).DistanceTo(from));
                            if (best == null || d < best.Value) { best = d; bestE = item.Element; }
                        }
                    }
                }
                return best.HasValue ? (best.Value, bestE) : ((double, Element)?)null;
            }
        }

        internal static double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

        public static string SystemOf(Element e)
        {
            if (e?.Category == null || !(e is MEPCurve)) return null;
            foreach (var kv in HostCategories)
                if (e.Category.Id.Id() == (long)kv.Key) return kv.Value;
            return null;
        }

        /// <summary>element_ids | all (model) | view (active view) | the current selection; systems filter.</summary>
        public static List<Element> Targets(CommandContext ctx)
        {
            var doc = ctx.Doc;
            var systems = ctx.StrList("systems").Select(s => s.ToLowerInvariant().TrimEnd('s')).ToList();
            if (systems.Any(s => !SupportRules.Systems.Contains(s)))
                throw new CommandException("systems: duct, pipe, tray, conduit.");

            IEnumerable<Element> candidates;
            var cats = new ElementMulticategoryFilter(HostCategories.Keys.ToList());
            if (ctx.Args["element_ids"] is Newtonsoft.Json.Linq.JArray)
                candidates = ctx.Ids().Select(id => doc.GetElement(RevitUtil.ToId(id)));
            else if (ctx.Bool("all"))
                candidates = new FilteredElementCollector(doc).WherePasses(cats).WhereElementIsNotElementType();
            else if (ctx.Bool("view"))
                candidates = new FilteredElementCollector(doc, ctx.UiDoc.ActiveView.Id).WherePasses(cats).WhereElementIsNotElementType();
            else
                candidates = ctx.UiDoc.Selection.GetElementIds().Select(id => doc.GetElement(id));

            var list = candidates.Where(e => SystemOf(e) is string s && (systems.Count == 0 || systems.Contains(s))).ToList();
            if (list.Count == 0)
                throw new CommandException("No ducts, pipes, cable trays or conduits: select some (fittings are skipped), or use view = true / all = true.");
            return list;
        }

        static double? P(Element e, BuiltInParameter bip)
        {
            var p = e.get_Parameter(bip);
            return p != null && p.HasValue && p.StorageType == StorageType.Double && p.AsDouble() > 0 ? p.AsDouble() : (double?)null;
        }

        /// <summary>Outside width and height (ft, insulation included) and the size the rules use (mm).</summary>
        /// <summary>A run's data without planning it (R-15 check): system, its type and class, OD and insulation.</summary>
        public static HostPlan Describe(Document doc, Element e)
        {
            var plan = new HostPlan { Element = e, Id = e.Id.Id(), System = SystemOf(e) };
            ReadSystem(doc, e, plan);
            var (w, _, size, round, ins) = Dimensions(e, plan.System);
            plan.SizeMm = size;
            plan.Round = round;
            plan.InsulationMm = SupportPoint.Mm(ins);
            plan.BareOdMm = SupportPoint.Mm(w - 2 * ins);
            return plan;
        }

        static (double W, double H, double? SizeMm, bool Round, double Ins) Dimensions(Element e, string system)
        {
            double? w, h, size;
            var round = system != "tray";
            switch (system)
            {
                case "duct":
                    var dw = P(e, BuiltInParameter.RBS_CURVE_WIDTH_PARAM);
                    var dh = P(e, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM);
                    var dd = P(e, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM);
                    if (dw.HasValue && dh.HasValue) { w = dw; h = dh; size = dw; round = false; }
                    else { w = h = size = dd; }
                    break;
                case "pipe":
                    w = h = P(e, BuiltInParameter.RBS_PIPE_OUTER_DIAMETER) ?? P(e, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM);
                    size = P(e, BuiltInParameter.RBS_PIPE_DIAMETER_PARAM) ?? w;
                    break;
                case "tray":
                    w = P(e, BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM);
                    h = P(e, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM);
                    size = w;
                    break;
                default:
                    w = h = P(e, BuiltInParameter.RBS_CONDUIT_OUTER_DIAM_PARAM) ?? P(e, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM);
                    size = P(e, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM) ?? w;
                    break;
            }
            var ins = (system == "duct" || system == "pipe") ? P(e, BuiltInParameter.RBS_REFERENCE_INSULATION_THICKNESS) ?? 0 : 0;
            return ((w ?? Ft(50)) + 2 * ins, (h ?? Ft(50)) + 2 * ins,
                    size.HasValue ? SupportPoint.Mm(size.Value) : (double?)null, round, ins);
        }

        /// <summary>A straight run to support.</summary>
        sealed class Run
        {
            public HostPlan Plan;
            public Line Line;
            public XYZ Along, Across;
            public double W, H, Ins;
            public bool Trapeze;
        }

        /// <summary>Forced wall brackets: the nearest wall within this distance of the side of the run (m).</summary>
        public const double ForcedWallSearchM = 3.0;

        /// <summary>
        /// The supports of each run. mount: auto (wall bracket where a wall is within wallGapM, else hanger), ceiling
        /// (always hangers), wall (always wall brackets on the nearest wall within ForcedWallSearchM). stack = true: a tray / rectangular duct run directly above another one shares its
        /// supports (one multi-tier support: common rods from the structure to the lowest tier, a channel under each
        /// tier), and the upper run gets more supports only where its own spacing needs them.
        /// </summary>
        public static List<HostPlan> Plan(Document doc, IEnumerable<Element> hosts, Dictionary<string, List<SupportRule>> rules,
                                          View3D view, bool links, double maxRodM, double? wallGapM = null, bool stack = true,
                                          string mount = "auto", bool groupPipes = true, double groupGapM = 0.3, double standOffMm = 50,
                                          bool risers = true, SupportLimits limits = null, SupportConfig config = null,
                                          IssueList issues = null, bool groupConduits = true)
        {
            limits = limits ?? SupportRules.Limits(null);
            config = config ?? SupportRules.Config();
            issues = issues ?? new IssueList();
            var up = new Ray(doc, StructureCategories, links);
            var down = new Ray(doc, FloorCategories, links);
            var ceilings = new Ray(doc, new[] { BuiltInCategory.OST_Ceilings }, links);
            mount = (mount ?? "auto").Trim().ToLowerInvariant();
            if (mount != "auto" && mount != "ceiling" && mount != "wall" && mount != "floor")
                throw new CommandException("mount: auto (default), ceiling, wall or floor.");
            if (mount == "ceiling" || mount == "floor") wallGapM = null;   // no wall brackets
            if (mount == "wall") wallGapM = ForcedWallSearchM;        // a wall bracket wherever a wall can be reached
            if (mount == "wall") groupPipes = groupConduits = false;  // a bracket per pipe / conduit
            var side = wallGapM.HasValue ? new Ray(doc, WallCategories, links) : null;
            var maxRod = Ft(SearchMm);   // the rays look far; the limits decide (R-03)
            var wallGap = Ft((wallGapM ?? 0) * 1000);
            var plans = new List<HostPlan>();
            var runs = new List<Run>();
            var riserRuns = new List<Run>();
            foreach (var e in hosts)
            {
                var system = SystemOf(e);
                var plan = new HostPlan
                {
                    Element = e, Id = e.Id.Id(), System = system, Type = RevitUtil.TypeName(doc, e),
                    Level = (e as MEPCurve)?.ReferenceLevel?.Name,
                };
                plans.Add(plan);
                ReadSystem(doc, e, plan);
                var line = (e.Location as LocationCurve)?.Curve as Line;
                if (line == null) { Skip(plan, "not a straight run"); continue; }
                plan.LengthM = line.Length * 0.3048;
                var (w, h, size, round, ins) = Dimensions(e, system);
                plan.SizeMm = size;
                plan.InsulationMm = SupportPoint.Mm(ins);
                plan.BareOdMm = SupportPoint.Mm(w - 2 * ins);
                Validation.Insulation(plan.Id, system, plan.SystemClass, plan.SystemType, plan.InsulationMm, config, issues);
                plan.Round = round;
                var dir = line.Direction;
                var horizontal = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
                var vertical = horizontal < 0.3;
                if (vertical && !risers) { Skip(plan, "vertical run (riser supports turned off)"); continue; }
                plan.Rule = SupportRules.RuleFor(rules, system, size, plan.Type + " " + RevitUtil.FamilyName(doc, e));
                if (plan.Rule == null) { Skip(plan, "no support rule for this size"); continue; }
                plan.EndM = Ends.EndM(plan.Rule.EndM, limits);   // R-11: never further than end_distance_mm
                if (plan.LengthM < 0.15)
                {
                    Skip(plan, "shorter than 150 mm");
                    Ends.Check(plan.Id, plan.LengthM, new double[0], limits, issues);   // R-11: a short run without supports
                    continue;
                }
                if (vertical)
                {
                    // a riser: width direction from its connector, the other horizontal axis across it
                    var hx = WidthDir(e);
                    riserRuns.Add(new Run
                    {
                        Plan = plan, Line = line, Across = hx, Along = XYZ.BasisZ.CrossProduct(hx).Normalize(), W = w, H = h, Ins = ins,
                    });
                    continue;
                }
                var along = new XYZ(dir.X, dir.Y, 0).Normalize();
                runs.Add(new Run
                {
                    Plan = plan, Line = line, Along = along, Across = new XYZ(-along.Y, along.X, 0), W = w, H = h, Ins = ins,
                    Trapeze = system == "tray" || (system == "duct" && !round),
                });
            }

            var allRuns = new List<Run>(runs);   // every horizontal run (the floor frames keep their posts clear of them)

            // pipes side by side at the same level: one shared support per position, a clamp per pipe
            if (groupPipes)
                foreach (var group in PipeGroups(runs, Ft(Math.Max(0, groupGapM) * 1000)))
                {
                    GroupPoints(group);
                    foreach (var run in group) runs.Remove(run);
                }

            // conduits side by side / stacked (R-01): one shared support per station, a channel per tier, a clamp per conduit
            if (groupConduits) ConduitGroups(runs, limits, config, issues, side, wallGap);

            // lowest runs first: a stack is built from its bottom tier up
            var roots = new List<SupportPoint>();
            foreach (var run in runs.OrderBy(r => Math.Min(r.Line.GetEndPoint(0).Z, r.Line.GetEndPoint(1).Z)))
            {
                var plan = run.Plan;
                var anchors = new List<(double M, SupportPoint Root)>();
                var beside = new HashSet<SupportPoint>();
                var offsets = new List<double>();
                var splitFrom = new HashSet<long>();
                if (stack && run.Trapeze)
                    foreach (var root in roots)
                    {
                        if (TierPosition(run, root, up) is double m && !anchors.Any(a => Math.Abs(a.M - m) < 0.05))
                        {
                            if (StackFull(run, root, m, limits))
                            {
                                // R-05: the stack has max_tiers tiers: this run gets its own supports, 300 mm along from the
                                // stack's (its rods clear the stack's channels), and the stack stays within max_tiers
                                splitFrom.Add(root.Plan.Id);
                                var o = m + StackSplitOffsetM <= plan.LengthM - 0.05 ? m + StackSplitOffsetM : m - StackSplitOffsetM;
                                if (o >= 0.05 && !offsets.Any(x => Math.Abs(x - o) < 0.05)) offsets.Add(o);
                                continue;
                            }
                            anchors.Add((m, root));
                        }
                        else if (BesidePosition(run, root, limits) is double b && !anchors.Any(a => Math.Abs(a.M - b) < 0.05))
                        {
                            anchors.Add((b, root));   // R-05: another service beside it: one combined trapeze
                            beside.Add(root);
                        }
                    }
                if (splitFrom.Count > 0)
                    issues.Warning("R-05", new[] { plan.Id }.Concat(splitFrom),
                        $"Run {plan.Id} would be tier {limits.MaxTiers + 1}+ of the stack on run(s) {string.Join(", ", splitFrom)} " +
                        $"(max_tiers {limits.MaxTiers}): it gets its own supports, {StackSplitOffsetM * 1000:0} mm along from the stack's.");
                foreach (var m in SupportRules.Fill(plan.LengthM, plan.Rule.SpacingM, plan.EndM, anchors.Select(a => a.M).Concat(offsets)))
                {
                    var pt = MakePoint(run, m, side, wallGap);
                    pt.ClearMm = limits.WallClearanceMm;
                    pt.WallMissing = mount == "wall" && !pt.Wall;
                    var root = anchors.FirstOrDefault(a => Math.Abs(a.M - m) < 1e-9).Root;
                    if (root != null && !pt.Wall) { pt.Root = root; pt.Beside = beside.Contains(root); root.Tiers.Add(pt); }
                    else if (run.Trapeze && !pt.Wall) roots.Add(pt);
                    plan.Points.Add(pt);
                }
            }

            var all = plans.SelectMany(x => x.Points).ToList();
            foreach (var p in all.Where(p => !p.IsTier && !p.InGroup)) Frame(p, up, maxRod);
            foreach (var p in all.Where(p => p.IsGroupRoot && p.Station == null)) FrameGroup(p, up, maxRod, Ft(Math.Max(0, standOffMm)));
            foreach (var p in all.Where(p => p.Station != null)) FrameStation(p, up, maxRod);
            foreach (var p in all.Where(p => !p.IsTier && !p.IsMember && p.Station == null))
            {
                var low = p.IsGroupRoot ? p.Members.Min(m => m.Bottom.Z) : p.Bottom.Z;
                var at = p.IsGroupRoot ? p.Base : p.Center;
                var below = new XYZ(at.X, at.Y, low - Ft(5));
                var hit = down.Hit(below, -XYZ.BasisZ, maxRod);
                // a floor stand never goes through a ceiling (or a slab / beam: the ray stops at the first one)
                if (hit.HasValue && ceilings.Nearest(below, -XYZ.BasisZ, hit.Value.D) != null) hit = null;
                if (hit.HasValue)
                {
                    p.FloorZ = below.Z - hit.Value.D;
                    p.FloorStructure = StructureKind(hit.Value.E);
                }
            }
            Standing(all.Where(p => !p.IsTier && !p.IsMember && !p.Wall && p.Riser == null && p.Station == null).ToList(), mount,
                     maxRodM * 1000, limits.MaxLegMm, limits.TierToleranceMm);
            // a floor frame's posts never go through a run below it: the frame is widened over that run
            foreach (var p in all.Where(p => p.Floor && !p.IsTier && !p.IsMember && p.Base != null && p.Station == null && (p.Trapeze || p.IsGroupRoot)))
                ClearRunsBelow(p, allRuns);
            // R-05: one support per stack / combined trapeze
            var reported = new HashSet<string>();
            foreach (var p in all.Where(p => p.Tiers.Count > 0 && p.Blocked == null && !p.OnFloor))
            {
                var stackRuns = new[] { p }.Concat(p.Tiers).Select(t => new StackRun
                {
                    Id = t.Plan.Id, System = t.Plan.System, Service = t.Plan.SystemType, BottomMm = t.Bottom.Z * 304.8,
                }).ToList();
                var once = reported.Add(string.Join(",", stackRuns.Select(r => r.Id).Distinct().OrderBy(x => x)));   // one report per stack
                p.Stack = Stacks.Plan(stackRuns, p.Floor, limits, once ? issues : null);
            }
            // R-08: wall bracket arms
            foreach (var p in all.Where(p => p.Wall && p.Riser == null && !p.InGroup))
                Arms.Check(p.Plan.Id, p.ArmMm, p.PositionM, limits, issues);
            // stations hang (R-01); a rod over max_rod, or no structure: R-03
            foreach (var p in all.Where(p => p.Station != null && !p.Wall))
                if (!(p.RodMm is double r) || r > maxRodM * 1000 + 1e-6)
                {
                    p.Blocked = Blocked(p.RodMm, null, maxRodM * 1000, limits.MaxLegMm).Replace(" and no floor below", "") + " (a conduit station hangs)";
                    foreach (var m in p.Members.Where(m => m != p)) m.Blocked = p.Blocked;
                }
            foreach (var p in all.Where(p => p.Blocked != null && p.Root == null && (p.Group == null || p.IsGroupRoot)))
                issues.Error("R-03", new[] { p.Plan.Id }.Concat(p.Members.Select(m => m.Plan.Id)).Concat(p.Tiers.Select(t => t.Plan.Id)).Distinct(),
                             $"Support at {p.PositionM:0.00} m: " + p.Blocked);
            // a conduit right under the slab: a strap on the soffit, no rod
            foreach (var p in all.Where(p => p.Plan.System == "conduit" && !p.Wall && !p.Floor && !p.IsTier && !p.InGroup && !p.Trapeze))
                if (p.RodMm is double rod && rod - SupportPoint.Mm(p.HeightFt) <= SoffitStrapMm) p.Soffit = true;
            if (riserRuns.Count > 0)
            {
                var slabs = new Ray(doc, SlabCategories, links);
                var walls = side ?? new Ray(doc, WallCategories, links);
                foreach (var run in riserRuns) RiserPoints(run, slabs, walls);
            }
            Priority4(plans, plans.SelectMany(x => x.Points).ToList(), limits, config, issues);
            foreach (var plan in plans.Where(x => x.Points.Any(p => p.RiserNoWall)))
            {
                plan.Status = "riser: no wall";
                plan.Message = $"{plan.Points.Count(p => p.RiserNoWall)} riser support(s) between floors found no wall within " +
                               $"{RiserWallSearchMm / 1000:0.#} m: not placed" +
                               (plan.Points.Any(p => p.Riser == "slab") ? "" : "; and no slab found around the riser");
            }
            foreach (var plan in plans.Where(x => x.Points.Any(p => p.OnFloor)))
            {
                plan.Status = "on the floor";
                plan.Message = $"{plan.Points.Count(p => p.OnFloor)} support(s) not placed: the run lies on the floor " +
                               $"(less than {MinLegMm:0} mm above it)";
            }
            foreach (var plan in plans.Where(x => x.Points.Any(p => p.FloorMissing)))
            {
                plan.Status = "no floor";
                plan.Message = $"{plan.Points.Count(p => p.FloorMissing)} support(s) found no floor, roof or beam below within max_leg " +
                               $"{limits.MaxLegMm:0} mm: hangers from the ceiling there";
            }
            foreach (var plan in plans.Where(x => x.Points.Any(p => p.Blocked != null)))
            {
                plan.Status = "not supported";
                plan.Message = $"{plan.Points.Count(p => p.Blocked != null && p.Root == null && !p.IsMember)} support(s) (R-03): " +
                               plan.Points.First(p => p.Blocked != null).Blocked;
            }
            foreach (var plan in plans.Where(x => x.Points.Any(p => p.WallMissing)))
            {
                plan.Status = "no wall";
                plan.Message = $"{plan.Points.Count(p => p.WallMissing)} support(s) found no wall within {ForcedWallSearchM:0.#} m of the side " +
                               "of the run: hangers from the ceiling there";
            }
            foreach (var plan in plans.Where(x => x.Points.Any(p => p.NoStructure)))
            {
                plan.Status = "no structure";
                plan.Message = $"{plan.Points.Count(p => p.NoStructure)} support(s) found no slab, roof, beam or ceiling above" +
                               (links ? "" : " (linked models were not searched)") +
                               (up.Count == 0 ? "; the model" + (links ? " and its loaded links have" : " has") + " no floors, roofs, beams or ceilings" : "");
            }
            // every run left without (some of) its supports is in the report, with the reason, so none is missed silently
            foreach (var plan in plans)
            {
                // shorter than 150 mm: R-11 already reports it
                var why = plan.Status == "skipped" && plan.Message != "shorter than 150 mm" ? plan.Message
                        : plan.Status == "no structure" || plan.Status == "riser: no wall" || plan.Status == "on the floor" ? plan.Message
                        : null;
                if (why == null) continue;
                var what = plan.System + (string.IsNullOrEmpty(plan.Type) ? "" : " '" + plan.Type + "'") +
                           (plan.SizeMm > 0 ? $" {plan.SizeMm:0} mm" : "");
                issues.Warning("R-01", new[] { plan.Id }, $"{what}: no support placed: {why}");
            }
            return plans;
        }

        /// <summary>R-09 bracing, R-10 fixings, R-11 end supports, R-13 run data of every support.</summary>
        static void Priority4(List<HostPlan> plans, List<SupportPoint> all, SupportLimits limits, SupportConfig config, IssueList issues)
        {
            var seismic = limits["seismic"] >= 0.5;
            foreach (var plan in plans) plan.RuleVersion = limits.RuleVersion;
            var supports = all.Where(p => !p.IsTier && !p.IsMember && p.Blocked == null && !p.OnFloor && !p.RiserNoWall).ToList();
            // R-09: hangers (and conduit stations, pipe groups, stacks) that need sway bracing
            foreach (var run in supports.Where(p => !p.Floor && !p.Wall && p.Riser == null && !p.Soffit).GroupBy(p => p.Plan))
            {
                var k = 0;
                foreach (var p in run.OrderBy(p => p.PositionM))
                {
                    var tiers = p.Station?.TierCount ?? p.Stack?.Tiers ?? 1;
                    var widest = p.IsGroupRoot ? p.Members.Max(m => SupportPoint.Mm(m.WidthFt)) : SupportPoint.Mm(p.WidthFt);
                    var dn = p.IsGroupRoot ? p.Members.Max(m => m.Plan.SizeMm ?? 0) : p.Plan.SizeMm;
                    var systems = p.IsGroupRoot ? p.Members.Select(m => m.Plan.System) : new[] { p.Plan.System }.Concat(p.Tiers.Select(t => t.Plan.System));
                    p.Brace = systems.Distinct()
                        .SelectMany(sys => Bracing.Reasons(p.RodMm, tiers, sys, dn, widest, limits)).Distinct().ToList();
                    if (p.Brace.Count == 0) continue;
                    p.BraceLongitudinal = Bracing.Longitudinal(k++, config.LongitudinalEvery);
                }
            }
            // R-10: the fixing by what the support is fixed to
            foreach (var p in supports)
            {
                string hold, structure;
                int n;
                if (p.Wall || p.Riser == "wall") { hold = "wall"; structure = "wall"; n = 1; }
                else if (p.Riser == "slab") { hold = "floor"; structure = "concrete"; n = 2; }
                else if (p.Floor) { hold = "floor"; structure = p.FloorStructure; n = p.Trapeze || p.IsGroupRoot || p.Stack != null ? 2 : 1; }
                else { hold = "hanger"; structure = p.Structure; n = Math.Max(1, p.RodX?.Length ?? 1); }
                var row = Fixings.For(structure, seismic, config);
                p.Fixing = row?.Code;
                p.FixingWhy = row?.Why;
                p.FixingCount = Fixings.Count(hold, n, config);
            }
            foreach (var plan in plans)
            {
                var unknown = plan.Points.Where(p => supports.Contains(p) && p.Fixing == null).ToList();
                if (unknown.Count > 0)
                    issues.Warning("R-10", new[] { plan.Id },
                        $"{unknown.Count} support(s): the fixing is not known (the structure hit is not a concrete / steel / metal deck " +
                        "slab or beam, e.g. a ceiling or a beam without a structural material): KH_Fixing left empty, not in the BOQ.");
            }
            // R-11: first / last support within end_distance_mm of every end (fittings end the runs)
            foreach (var plan in plans.Where(x => x.Rule != null && x.Status == "ok" && x.Points.Count > 0 && x.Points.All(p => p.Riser == null)))
                Ends.Check(plan.Id, plan.LengthM, plan.Points.Where(p => p.Blocked == null && !p.OnFloor).Select(p => p.PositionM).ToList(), limits, issues);
        }

        /// <summary>The structure above a support's rod: its distance, and (first rod) what it is made of (R-10).</summary>
        static double? UpHit(Ray up, SupportPoint root, XYZ from, double max)
        {
            var hit = up.Hit(from, XYZ.BasisZ, max);
            if (hit == null) return null;
            if (root.Structure == null) root.Structure = StructureKind(hit.Value.E);
            return hit.Value.D;
        }

        /// <summary>
        /// R-10: concrete, steel or metal_deck from the element a ray hit: beams / columns by their structural material;
        /// floors / roofs with a structural deck layer, or a metal structural layer, are metal deck, else concrete;
        /// ceilings and anything else: null (fixing not known, a Warning).
        /// </summary>
        public static string StructureKind(Element e)
        {
            if (e == null) return null;
            try
            {
                if (e is FamilyInstance fi)
                {
                    switch (fi.StructuralMaterialType)
                    {
                        case StructuralMaterialType.Steel: return "steel";
                        case StructuralMaterialType.Concrete:
                        case StructuralMaterialType.PrecastConcrete: return "concrete";
                        default: return null;
                    }
                }
                CompoundStructure cs = null;
                if (e is Floor f) cs = f.FloorType?.GetCompoundStructure();
                else if (e is RoofBase r) cs = r.RoofType?.GetCompoundStructure();
                else return null;
                if (cs == null) return "concrete";
                var layers = cs.GetLayers();
                if (layers.Any(l => l.Function == MaterialFunctionAssignment.StructuralDeck)) return "metal_deck";
                var structural = layers.Where(l => l.Function == MaterialFunctionAssignment.Structure).OrderByDescending(l => l.Width).FirstOrDefault();
                var mat = structural == null ? null : e.Document.GetElement(structural.MaterialId) as Material;
                var cls = (mat?.MaterialClass ?? "").ToLowerInvariant();
                return cls.Contains("metal") || cls.Contains("steel") ? "metal_deck" : "concrete";
            }
            catch (Exception) { return null; }
        }

        static Vec V(XYZ p) => new Vec(p.X * 304.8, p.Y * 304.8, p.Z * 304.8);
        static XYZ X(Vec v) => new XYZ(v.X / 304.8, v.Y / 304.8, v.Z / 304.8);

        /// <summary>R-02: system type and classification (pipes, ducts), service type (conduits, trays).</summary>
        static void ReadSystem(Document doc, Element e, HostPlan plan)
        {
            string Text(BuiltInParameter bip)
            {
                var p = e.get_Parameter(bip);
                if (p == null || !p.HasValue) return null;
                return p.StorageType == StorageType.ElementId ? doc.GetElement(p.AsElementId())?.Name : p.AsString() ?? p.AsValueString();
            }
            switch (plan.System)
            {
                case "pipe":
                    plan.SystemType = Text(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM);
                    plan.SystemClass = Text(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);
                    break;
                case "duct":
                    plan.SystemType = Text(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM);
                    plan.SystemClass = Text(BuiltInParameter.RBS_SYSTEM_CLASSIFICATION_PARAM);
                    break;
                default:
                    plan.SystemType = Text(BuiltInParameter.RBS_CTC_SERVICE_TYPE);
                    plan.SystemClass = plan.System;
                    break;
            }
        }

        /// <summary>
        /// R-01: conduits side by side (clear gap up to group_gap_mm) or stacked share one support per station (a channel
        /// per tier, a strut clamp per conduit); coincident conduits are reported and get no supports; a conduit where no
        /// other one of its group is beside it gets its own support.
        /// </summary>
        static void ConduitGroups(List<Run> runs, SupportLimits limits, SupportConfig config, IssueList issues, Ray side, double wallGap)
        {
            var geos = runs.Where(r => r.Plan.System == "conduit").Select(r => new RunGeo
            {
                Id = r.Plan.Id, System = "conduit", A = V(r.Line.GetEndPoint(0)), B = V(r.Line.GetEndPoint(1)),
                WidthMm = r.W * 304.8, HeightMm = r.H * 304.8,
                SpacingMm = r.Plan.Rule.SpacingM * 1000, EndMm = r.Plan.EndM * 1000,
                KgPerM = config.KgPerM("conduit", r.W * 304.8, null, 0, r.W * 304.8, r.H * 304.8, true), Tag = r,
            }).ToList();
            if (geos.Count < 2) return;
            var found = Grouping.Find(geos, limits, limits.GroupGapMm, tiers: true);
            Validation.Coincident(found, issues);
            foreach (var (keep, dup) in found.Coincident)
            {
                var r = (Run)dup.Tag;
                r.Plan.Status = "coincident";
                r.Plan.Message = $"same centre line and elevation as run {keep.Id} (modelling error): no supports";
                runs.Remove(r);
            }
            foreach (var g in found.Groups)
            {
                var gp = Stations.Plan(g, limits, config, issues);
                foreach (var st in gp.Stations)
                {
                    var pts = st.Members.Select(m =>
                    {
                        var r = (Run)m.Run.Tag;
                        var pt = MakePoint(r, m.PositionMm / 1000, null, 0);
                        pt.StandOffFt = Ft(m.StandOffMm);
                        r.Plan.Points.Add(pt);
                        return pt;
                    }).ToList();
                    var root = pts[0];
                    root.Trapeze = true;
                    root.Station = st;
                    foreach (var pt in pts)
                    {
                        pt.Group = root;
                        root.Members.Add(pt);
                    }
                }
                foreach (var one in gp.Singles)
                {
                    var r = (Run)one.Run.Tag;
                    r.Plan.Points.Add(MakePoint(r, one.PositionMm / 1000, side, wallGap));
                }
                foreach (var rg in g.Runs) runs.Remove((Run)rg.Tag);
            }
        }

        /// <summary>
        /// A station's support: origin at the centre of the top of the lowest channel, KH Width = channel length, two rods
        /// edge margin / 2 inside the channel ends up to the structure above the highest conduit.
        /// </summary>
        static void FrameStation(SupportPoint root, Ray up, double maxRod)
        {
            var st = root.Station;
            root.Base = X(st.Centre);
            root.GroupZ = root.Base.Z;
            root.SpanFt = Ft(st.ChannelLengthMm);
            var rx = Ft(Math.Max(30, st.ChannelLengthMm / 2 - st.EdgeMarginMm / 2));
            root.RodX = new[] { -rx, rx };
            foreach (var m in root.Members)
            {
                m.Base = m.Bottom;
                m.SpanFt = m.WidthFt;
                m.RodX = new[] { 0.0 };
                m.StructureZ = new double?[0];
            }
            var across = new XYZ(st.Across.X, st.Across.Y, 0);
            var top = root.Members.Max(m => m.Bottom.Z + m.HeightFt);
            root.StructureZ = root.RodX.Select(x =>
            {
                var from = new XYZ(root.Base.X, root.Base.Y, top + Ft(5)) + across * x;
                var d = UpHit(up, root, from, maxRod);
                return d.HasValue ? from.Z + d.Value : (double?)null;
            }).ToArray();
            if (root.StructureZ.All(z => z.HasValue))
                st.RodLengthMm = Math.Round(Stations.RodLength(root.StructureZ.Max(z => z.Value) * 304.8, st.LowestTopZ, st.ChannelHeightMm, st.RodTailMm));
        }

        static SupportPoint MakePoint(Run run, double m, Ray side, double wallGap)
        {
            var c = run.Line.GetEndPoint(0) + run.Line.Direction * (m / 0.3048);
            var w = run.W;
            var pt = new SupportPoint
            {
                Plan = run.Plan, Center = c, Bottom = new XYZ(c.X, c.Y, c.Z - run.H / 2), Along = run.Along, Across = run.Across,
                WidthFt = w, HeightFt = run.H, Trapeze = run.Trapeze, PositionM = m,
                InsFt = run.Ins, OdFt = Math.Max(w - 2 * run.Ins, Ft(5)),
            };
            if (side != null)
            {
                // a wall beside the run, its face no more than wallGap from the side of the run: a wall bracket
                double? best = null;
                XYZ toWall = null;
                foreach (var s in new[] { run.Across, -run.Across })
                {
                    var d = side.Nearest(c, s, w / 2 + wallGap + Ft(5));
                    if (d.HasValue && d.Value > w / 2 - Ft(5) && (best == null || d.Value < best.Value)) { best = d; toWall = s; }
                }
                if (best.HasValue)
                {
                    pt.Wall = true;
                    pt.WallOut = -toWall;
                    pt.WallGapFt = Math.Max(0, best.Value - w / 2);
                    pt.WallPoint = new XYZ(c.X, c.Y, pt.Bottom.Z) + toWall * best.Value;
                }
            }
            return pt;
        }

        /// <summary>Riser wall brackets: the wall face at most this far from the side of the riser (mm).</summary>
        public const double RiserWallSearchMm = 1000;

        /// <summary>The horizontal width direction of a vertical run (its end connector's X axis), else X.</summary>
        static XYZ WidthDir(Element e)
        {
            try
            {
                var cm = (e as MEPCurve)?.ConnectorManager;
                if (cm != null)
                    foreach (Connector c in cm.Connectors)
                    {
                        if (c.ConnectorType != ConnectorType.End) continue;
                        var bx = c.CoordinateSystem.BasisX;
                        var h = new XYZ(bx.X, bx.Y, 0);
                        if (h.GetLength() > 0.5) return h.Normalize();
                    }
            }
            catch (Exception) { /* no connector geometry */ }
            return XYZ.BasisX;
        }

        /// <summary>
        /// The supports of a riser: one resting on every slab it passes through (found by vertical rays beside it, the
        /// slab having an opening for it), and between them, at the rule's spacing, a bracket on the nearest wall.
        /// </summary>
        static void RiserPoints(Run run, Ray slabs, Ray walls)
        {
            var plan = run.Plan;
            var a = run.Line.GetEndPoint(0);
            var b = run.Line.GetEndPoint(1);
            if (a.Z > b.Z) { var t = a; a = b; b = t; }
            double zlo = a.Z, zhi = b.Z;
            XYZ At(double z) => zhi - zlo < 1e-9 ? a : a + (b - a) * ((z - zlo) / (zhi - zlo));
            var hx = run.Across;
            var hy = run.Along;
            var half = Math.Max(run.W, run.H) / 2;

            var ranges = new List<(double Lo, double Hi)>();
            foreach (var off in new[] { Ft(75), Ft(300), Ft(600) })
                foreach (var d in new[] { hx, -hx, hy, -hy })
                {
                    var p0 = a + d * (half + off);
                    var from = new XYZ(p0.X, p0.Y, zlo);
                    var to = new XYZ(p0.X, p0.Y, zhi);
                    foreach (var (s0, s1) in slabs.Inside(from, to)) ranges.Add((zlo + s0, zlo + s1));
                }
            var tops = new List<double>();
            foreach (var g in ranges.OrderBy(x => x.Lo))
            {
                // overlapping stretches are one slab
                if (tops.Count > 0 && g.Lo <= tops[tops.Count - 1] + Ft(50)) tops[tops.Count - 1] = Math.Max(tops[tops.Count - 1], g.Hi);
                else tops.Add(g.Hi);
            }
            var lengthM = (zhi - zlo) * 0.3048;
            var fixedM = tops.Where(z => z > zlo + Ft(50) && z < zhi - Ft(50)).Select(z => (z - zlo) * 0.3048).ToList();
            foreach (var m in SupportRules.Fill(lengthM, plan.Rule.SpacingM, plan.EndM, fixedM))
            {
                var c = At(zlo + m / 0.3048);
                var pt = new SupportPoint
                {
                    Plan = plan, Center = c, Bottom = c, Base = c, Along = hy, Across = hx, WidthFt = run.W, HeightFt = run.H,
                    PositionM = m, InsFt = run.Ins, OdFt = Math.Max(run.W - 2 * run.Ins, Ft(5)),
                    StructureZ = new double?[0], RodX = new double[0],
                };
                if (fixedM.Any(f => Math.Abs(f - m) < 1e-6)) pt.Riser = "slab";
                else
                {
                    pt.Riser = "wall";
                    double? best = null;
                    foreach (var d in new[] { hx, -hx, hy, -hy })
                    {
                        var across = Math.Abs(d.DotProduct(hx)) > 0.5;
                        var ext = (across ? run.W : run.H) / 2;
                        var hit = walls.Nearest(c, d, ext + Ft(RiserWallSearchMm) + Ft(5));
                        if (!hit.HasValue || hit.Value < ext - Ft(5)) continue;
                        if (best != null && hit.Value - ext >= best.Value) continue;
                        best = hit.Value - ext;
                        pt.WallOut = -d;
                        pt.WallGapFt = Math.Max(0, hit.Value - ext);
                        pt.WallPoint = c + d * hit.Value;
                        pt.OutFt = across ? run.W : run.H;
                        pt.AlongWallFt = across ? run.H : run.W;
                    }
                    pt.RiserNoWall = best == null;
                }
                plan.Points.Add(pt);
            }
        }

        /// <summary>A conduit whose top is this close to the slab gets a strap fixed to the soffit (mm).</summary>
        public const double SoffitStrapMm = 50;

        /// <summary>A floor stand / frame needs this much room under the run (channel, base plate), mm.</summary>
        public const double MinLegMm = 55;

        /// <summary>How far up and down the rays look for structure (mm): far enough to tell "too far" from "nothing".</summary>
        public const double SearchMm = 100000;

        /// <summary>
        /// R-03 floor or ceiling, per run (Core.Mounting.Decide): rays up and down from every support; a floor stand only
        /// where its leg is at most max_leg_mm or nothing is above; a hanger only where its rod is at most max_rod. Neither
        /// possible: an R-03 Error on the support (Blocked), nothing placed there. A stack of runs stands as one frame: a
        /// channel under each tier, the posts of each tier on the channel of the tier below.
        /// </summary>
        static void Standing(List<SupportPoint> points, string mount, double maxRodMm, double maxLegMm, double tierToleranceMm)
        {
            double Low(SupportPoint p) => p.IsGroupRoot ? p.Members.Min(m => m.Bottom.Z) : p.Bottom.Z;
            double? Leg(SupportPoint p) => p.FloorZ.HasValue ? SupportPoint.Mm(Low(p) - p.FloorZ.Value) : (double?)null;
            foreach (var run in points.GroupBy(p => p.Plan))
            {
                var pts = run.ToList();
                var holds = Mounting.Decide(pts.Select(p => (p.RodMm, Leg(p))).ToList(), mount, maxRodMm, maxLegMm, MinLegMm);
                for (var i = 0; i < pts.Count; i++)
                {
                    var p = pts[i];
                    switch (holds[i])
                    {
                        case Hold.Hanger:
                            if (mount == "floor") p.FloorMissing = true;
                            p.MountReason = $"R-03: hanger, rod {p.RodMm:0} mm <= max_rod {maxRodMm:0}" +
                                            (Leg(p) is double l ? (l > maxLegMm ? $"; floor leg {l:0} > max_leg {maxLegMm:0}" : $"; floor leg {l:0} not shorter") : "; no floor below");
                            continue;
                        case Hold.None:
                            p.Blocked = Blocked(p.RodMm, Leg(p), maxRodMm, maxLegMm);
                            foreach (var t in p.Tiers) t.Blocked = p.Blocked;
                            foreach (var m in p.Members.Where(m => m != p)) m.Blocked = p.Blocked;
                            continue;
                        case Hold.OnFloor:
                            p.OnFloor = true;
                            foreach (var t in p.Tiers) t.OnFloor = true;
                            continue;
                    }
                    p.Floor = true;
                    p.MountReason = $"R-03: floor, leg {Leg(p):0} mm <= max_leg {maxLegMm:0}" +
                                    (p.RodMm is double rr ? (rr > maxRodMm ? $"; rod {rr:0} > max_rod" : $"; rod {rr:0} longer") : "; no structure above");
                    // a group root keeps FrameGroup's GroupZ: R-06 the frame beam UNDER the pipes (top = the channel top),
                    // each pipe clamped on top of it, never hung from it
                    var tol = Ft(tierToleranceMm);
                    foreach (var t in p.Tiers)
                    {
                        // its posts stand on the channel of the tier below (beside the root: on the root's floor)
                        t.Floor = true;
                        var under = new[] { p }.Concat(p.Tiers).Where(o => o.Bottom.Z < t.Bottom.Z - tol).Select(o => o.Bottom.Z).ToList();
                        t.FloorZ = under.Count > 0 ? under.Max() : p.FloorZ;
                    }
                }
            }
        }

        /// <summary>The R-03 message for a support that can neither hang nor stand.</summary>
        static string Blocked(double? rodMm, double? legMm, double maxRodMm, double maxLegMm) =>
            (rodMm.HasValue ? $"rod {rodMm:0} mm > max_rod {maxRodMm:0} mm" : "no structure above") + " and " +
            (legMm.HasValue ? $"leg {legMm:0} mm > max_leg {maxLegMm:0} mm" : "no floor below") + ": not supported";

        /// <summary>
        /// Pipes that can share supports: parallel, side by side (side gap up to gapFt), bottoms within 50 mm of each
        /// other, overlapping along the run by 300 mm or more. Groups of two or more.
        /// </summary>
        static List<List<Run>> PipeGroups(List<Run> runs, double gapFt)
        {
            var pipes = runs.Where(r => r.Plan.System == "pipe").ToList();
            var parent = Enumerable.Range(0, pipes.Count).ToArray();
            int Find(int i)
            {
                while (parent[i] != i) i = parent[i] = parent[parent[i]];
                return i;
            }
            for (var i = 0; i < pipes.Count; i++)
                for (var j = i + 1; j < pipes.Count; j++)
                    if (Find(i) != Find(j) && Neighbours(pipes[i], pipes[j], gapFt)) parent[Find(i)] = Find(j);
            return Enumerable.Range(0, pipes.Count).GroupBy(Find).Where(g => g.Count() > 1)
                             .Select(g => g.Select(i => pipes[i]).ToList()).ToList();
        }

        /// <summary>Distance along 'along' from 'o' (horizontal).</summary>
        static double Proj(XYZ p, XYZ o, XYZ along) => new XYZ(p.X - o.X, p.Y - o.Y, 0).DotProduct(along);

        /// <summary>The run's extent along an axis (ft).</summary>
        static (double Lo, double Hi) Span(Run r, XYZ o, XYZ along)
        {
            var a = Proj(r.Line.GetEndPoint(0), o, along);
            var b = Proj(r.Line.GetEndPoint(1), o, along);
            return (Math.Min(a, b), Math.Max(a, b));
        }

        /// <summary>Distance along the run's own line (ft) to where it is at s along the axis.</summary>
        static double LineAt(Run r, XYZ o, XYZ along, double s)
        {
            var p0 = r.Line.GetEndPoint(0);
            var dir = r.Line.Direction;
            return (s - Proj(p0, o, along)) / (dir.X * along.X + dir.Y * along.Y);
        }

        static bool Neighbours(Run a, Run b, double gapFt)
        {
            if (Math.Abs(a.Along.DotProduct(b.Along)) < 0.995) return false;
            var o = a.Line.GetEndPoint(0);
            var (alo, ahi) = Span(a, o, a.Along);
            var (blo, bhi) = Span(b, o, a.Along);
            var lo = Math.Max(alo, blo);
            var hi = Math.Min(ahi, bhi);
            if (hi - lo < Ft(300)) return false;
            var s = (lo + hi) / 2;
            var pa = a.Line.GetEndPoint(0) + a.Line.Direction * LineAt(a, o, a.Along, s);
            var pb = b.Line.GetEndPoint(0) + b.Line.Direction * LineAt(b, o, a.Along, s);
            var side = Math.Abs(new XYZ(pb.X - pa.X, pb.Y - pa.Y, 0).DotProduct(a.Across)) - (a.W + b.W) / 2;
            if (side < -Ft(5) || side > gapFt) return false;
            return Math.Abs((pa.Z - a.H / 2) - (pb.Z - b.H / 2)) <= Ft(50);
        }

        /// <summary>
        /// The supports of a pipe group: along the whole group at the closest spacing of its pipes; where two or more
        /// pipes are present, one shared support (the root) and a clamp on each pipe.
        /// </summary>
        static void GroupPoints(List<Run> group)
        {
            var main = group.OrderByDescending(r => r.Line.Length).First();
            var o = main.Line.GetEndPoint(0);
            var along = main.Along;
            var spans = group.ToDictionary(r => r, r => Span(r, o, along));
            var lo = spans.Values.Min(x => x.Lo);
            var hi = spans.Values.Max(x => x.Hi);
            var spacing = group.Min(r => r.Plan.Rule.SpacingM);
            var end = group.Min(r => r.Plan.EndM);
            var edge = Ft(50);
            foreach (var m in SupportRules.Fill((hi - lo) * 0.3048, spacing, end, Enumerable.Empty<double>()))
            {
                var s = lo + m / 0.3048;
                var here = group.Where(r => s >= spans[r].Lo + edge && s <= spans[r].Hi - edge)
                                .OrderBy(r => r == main ? 0 : 1).ToList();
                if (here.Count == 0) continue;
                var pts = here.Select(r =>
                {
                    var pt = MakePoint(r, LineAt(r, o, along, s) * 0.3048, null, 0);
                    r.Plan.Points.Add(pt);
                    return pt;
                }).ToList();
                if (pts.Count < 2) continue;   // one pipe here: its own support
                var root = pts[0];
                root.Trapeze = true;
                foreach (var pt in pts)
                {
                    pt.Group = root;
                    root.Members.Add(pt);
                }
            }
        }

        /// <summary>
        /// A group's shared support: a channel across every pipe (top = the lowest pipe bottom less the clamp stand-off;
        /// insulated pipes sit on it), two rods to the structure above.
        /// </summary>
        static void FrameGroup(SupportPoint root, Ray up, double maxRod, double standOff)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var m in root.Members)
            {
                var off = (m.Center - root.Center).DotProduct(root.Across);
                lo = Math.Min(lo, off - m.WidthFt / 2);
                hi = Math.Max(hi, off + m.WidthFt / 2);
            }
            var span = hi - lo;
            var b = root.Center + root.Across * ((lo + hi) / 2);
            root.GroupZ = root.Members.Min(m => m.Bottom.Z - (m.InsFt > 0 ? 0 : standOff));
            foreach (var m in root.Members)
            {
                m.Base = m.Bottom;
                m.SpanFt = m.WidthFt;
                m.RodX = new[] { 0.0 };
                m.StructureZ = new double?[0];
            }
            root.Base = new XYZ(b.X, b.Y, root.GroupZ);
            root.SpanFt = span;
            root.RodX = new[] { -(span / 2 + ClearFt), span / 2 + ClearFt };
            var top = root.Members.Max(m => m.Bottom.Z + m.HeightFt);
            root.StructureZ = root.RodX.Select(x =>
            {
                var from = new XYZ(root.Base.X, root.Base.Y, top + Ft(5)) + root.Across * x;
                var d = UpHit(up, root, from, maxRod);
                return d.HasValue ? from.Z + d.Value : (double?)null;
            }).ToArray();
        }

        /// <summary>Across the root's run: the extent of every tier, from the root's centre line (ft).</summary>
        static (double Lo, double Hi) Extent(SupportPoint root)
        {
            double lo = -root.WidthFt / 2, hi = root.WidthFt / 2;
            foreach (var t in root.Tiers)
            {
                var off = (t.Center - root.Center).DotProduct(root.Across);
                lo = Math.Min(lo, off - t.WidthFt / 2);
                hi = Math.Max(hi, off + t.WidthFt / 2);
            }
            return (lo, hi);
        }

        /// <summary>
        /// Where this run crosses the vertical through a support below it (m along the run), when the run lies right
        /// above that support's tiers: parallel, footprints overlapping in plan, not more than 1.5 m higher.
        /// </summary>
        static double? TierPosition(Run run, SupportPoint root, Ray between)
        {
            if (root.Plan == run.Plan || root.Tiers.Any(t => t.Plan == run.Plan)) return null;
            if (Math.Abs(run.Along.DotProduct(root.Along)) < 0.98) return null;
            var p0 = run.Line.GetEndPoint(0);
            var dir = run.Line.Direction;
            var h = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
            var m = new XYZ(root.Center.X - p0.X, root.Center.Y - p0.Y, 0).DotProduct(run.Along) / h;
            if (m < Ft(50) || m > run.Line.Length - Ft(50)) return null;
            var c = p0 + dir * m;
            var off = (c - root.Center).DotProduct(root.Across);
            var (lo, hi) = Extent(root);
            if (off + run.W / 2 <= lo || off - run.W / 2 >= hi) return null;
            var highest = root.Tiers.Count == 0 ? root : root.Tiers.OrderBy(t => t.Center.Z).Last();
            var topZ = highest.Center.Z + highest.HeightFt / 2;
            var bottomZ = c.Z - run.H / 2;
            if (bottomZ < topZ - Ft(5) || bottomZ - topZ > Ft(1500)) return null;
            // never across a slab, beam or ceiling: runs on two floors (or above / below a ceiling) are not one stack
            if (bottomZ - topZ > Ft(20) && between?.Nearest(new XYZ(c.X, c.Y, topZ + Ft(5)), XYZ.BasisZ, bottomZ - topZ - Ft(10)) != null) return null;
            return m * 0.3048;
        }

        /// <summary>A run that would be a tier over max_tiers gets its own supports this far along from the stack's (m).</summary>
        public const double StackSplitOffsetM = 0.3;

        /// <summary>R-05: would this run, at m along it, add a level to the stack past max_tiers?</summary>
        static bool StackFull(Run run, SupportPoint root, double m, SupportLimits limits)
        {
            var p0 = run.Line.GetEndPoint(0);
            var dir = run.Line.Direction;
            var bottomMm = ((p0 + dir * (m / 0.3048)).Z - run.H / 2) * 304.8;
            return Stacks.WouldExceed(new[] { root }.Concat(root.Tiers).Select(t => t.Bottom.Z * 304.8), bottomMm, limits);
        }

        /// <summary>
        /// R-05: where this run crosses the support of a run of ANOTHER service right beside it on the same level (m along
        /// the run): parallel within group_parallel_deg, undersides within tier_tolerance_mm, clear gap up to group_gap_mm.
        /// </summary>
        static double? BesidePosition(Run run, SupportPoint root, SupportLimits limits)
        {
            if (root.Plan == run.Plan || root.Tiers.Any(t => t.Plan == run.Plan)) return null;
            if (Math.Abs(run.Along.DotProduct(root.Along)) < Math.Cos(limits.GroupParallelDeg * Math.PI / 180)) return null;
            var p0 = run.Line.GetEndPoint(0);
            var dir = run.Line.Direction;
            var h = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
            var m = new XYZ(root.Center.X - p0.X, root.Center.Y - p0.Y, 0).DotProduct(run.Along) / h;
            if (m < Ft(50) || m > run.Line.Length - Ft(50)) return null;
            var c = p0 + dir * m;
            var off = (c - root.Center).DotProduct(root.Across);
            var (lo, hi) = Extent(root);
            var gap = off >= 0 ? off - run.W / 2 - hi : lo - (off + run.W / 2);
            var service = Stacks.ServiceOf(run.Plan.System, run.Plan.SystemType);
            var rootService = Stacks.ServiceOf(root.Plan.System, root.Plan.SystemType);
            if (root.Tiers.Any(t => Stacks.ServiceOf(t.Plan.System, t.Plan.SystemType) == service)) return null;
            return Stacks.Beside((c.Z - run.H / 2) * 304.8, root.Bottom.Z * 304.8, gap * 304.8, service, rootService, limits) ? m * 0.3048 : (double?)null;
        }

        /// <summary>
        /// The support's origin and span (one run, or every tier of a stack: common centre and width), its rods, and
        /// the structure above each rod, searched from the top of the highest tier.
        /// </summary>
        static void Frame(SupportPoint root, Ray up, double maxRod)
        {
            var (lo, hi) = Extent(root);
            var mid = (lo + hi) / 2;
            var span = hi - lo;
            var rodX = root.Trapeze ? new[] { -(span / 2 + ClearFt), span / 2 + ClearFt } : new[] { 0.0 };
            var top = root.Center.Z + root.HeightFt / 2;
            foreach (var t in new[] { root }.Concat(root.Tiers))
            {
                var b = root.Center + root.Across * mid;
                t.Base = new XYZ(b.X, b.Y, t.Bottom.Z);
                t.SpanFt = span;
                t.RodX = rodX;
                t.StructureZ = new double?[0];
                top = Math.Max(top, t.Center.Z + t.HeightFt / 2);
            }
            root.StructureZ = rodX.Select(x =>
            {
                var from = new XYZ(root.Base.X, root.Base.Y, top + Ft(5)) + root.Across * x;
                var d = UpHit(up, root, from, maxRod);
                return d.HasValue ? from.Z + d.Value : (double?)null;
            }).ToArray();
        }

        /// <summary>
        /// A floor frame (one run, a stack or a pipe group) whose posts would stand in another run below it, between it
        /// and the floor: the frame is widened (and its centre moved) so that both posts stand outside that run.
        /// Runs crossing it at an angle are left alone (a beam cannot clear them).
        /// </summary>
        static void ClearRunsBelow(SupportPoint p, List<Run> runs)
        {
            if (!p.FloorZ.HasValue) return;
            var own = new HashSet<HostPlan>(new[] { p }.Concat(p.Tiers).Concat(p.Members).Select(x => x.Plan));
            var low = p.IsGroupRoot ? p.Members.Min(m => m.Bottom.Z) : p.Bottom.Z;
            var width = p.SpanFt > 0 ? p.SpanFt : p.WidthFt;
            var below = new List<(double A, double B)>();
            foreach (var r in runs)
            {
                if (own.Contains(r.Plan) || Math.Abs(r.Along.DotProduct(p.Along)) < 0.98) continue;
                var p0 = r.Line.GetEndPoint(0);
                var dir = r.Line.Direction;
                var h = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
                if (h < 1e-6) continue;
                var m = new XYZ(p.Base.X - p0.X, p.Base.Y - p0.Y, 0).DotProduct(r.Along) / h;
                if (m < 0 || m > r.Line.Length) continue;
                var c = p0 + dir * m;
                if (c.Z + r.H / 2 > low + Ft(5) || c.Z - r.H / 2 < p.FloorZ.Value - Ft(5)) continue;   // not between the run and the floor
                var off = (c - p.Base).DotProduct(p.Across);
                below.Add((off - r.W / 2 - ClearFt, off + r.W / 2 + ClearFt));
            }
            // the posts stand ClearFt + 50 mm outside the span: a run in that band, or under the span, is in the way
            var (lo, hi, widened) = FloorFrames.Widen(-width / 2, width / 2, below, ClearFt + Ft(80));
            if (!widened) return;
            var mid = (lo + hi) / 2;
            var shift = p.Across * mid;
            foreach (var t in new[] { p }.Concat(p.Tiers))
            {
                t.Base = new XYZ(t.Base.X + shift.X, t.Base.Y + shift.Y, t.Base.Z);
                t.SpanFt = hi - lo;
                if (t.RodX != null && t.RodX.Length > 1) t.RodX = new[] { -((hi - lo) / 2 + ClearFt), (hi - lo) / 2 + ClearFt };
            }
            p.MountReason = (p.MountReason ?? "") + "; frame widened over the run(s) below it";
        }

        static void Skip(HostPlan plan, string why)
        {
            plan.Status = "skipped";
            plan.Message = why;
        }

        /// <summary>
        /// Runs work with a clean temporary 3D view (all categories and links visible, no section box) for the
        /// rays: inside the caller's transaction it is deleted afterwards; otherwise a transaction is rolled back.
        /// </summary>
        public static T WithStructureView<T>(Document doc, Func<View3D, T> work)
        {
            var type = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);
            if (type == null) return work(null);
            if (doc.IsModifiable)
            {
                var view = Clean(View3D.CreateIsometric(doc, type.Id));
                doc.Regenerate();
                try { return work(view); }
                finally { doc.Delete(view.Id); }
            }
            using (var t = new Transaction(doc, "KH supports - temporary 3D view"))
            {
                t.Start();
                try
                {
                    var view = Clean(View3D.CreateIsometric(doc, type.Id));
                    doc.Regenerate();
                    return work(view);
                }
                finally { t.RollBack(); }
            }
        }

        /// <summary>
        /// No view template (the 3D view type may give new views one that hides links or structure), no section box,
        /// and the categories the rays look for visible.
        /// </summary>
        static View3D Clean(View3D view)
        {
            try { view.ViewTemplateId = ElementId.InvalidElementId; } catch (Exception) { /* no template */ }
            try { view.IsSectionBoxActive = false; } catch (Exception) { /* none */ }
            var cats = StructureCategories.Concat(FloorCategories).Concat(WallCategories).Concat(new[] { BuiltInCategory.OST_RvtLinks }).Distinct();
            foreach (var c in cats)
            {
                try
                {
                    var id = new ElementId(c);
                    if (view.CanCategoryBeHidden(id) && view.GetCategoryHidden(id)) view.SetCategoryHidden(id, false);
                }
                catch (Exception) { /* category not in this model */ }
            }
            return view;
        }

        // ------------------------------------------------------------ placing

        /// <summary>
        /// KH-SUPPORT host=.. system=.. size=.. rod= | leg= | arm= | gap= | standoff= .. at=..m
        /// on=ceiling | floor | wall | soffit | channel | frame [tier=upper | tiers=N] [group=N | group_root=host]
        /// </summary>
        public static string Comment(HostPlan plan, SupportPoint p, bool floor = false, bool frame = false)
        {
            floor = floor || p.Floor;
            string on;
            double? value;
            string key;
            if (p.Riser == "slab") { on = "slab"; key = "riser"; value = SupportPoint.Mm(p.WidthFt); }
            else if (p.Riser == "wall") { on = "riser_wall"; key = "wd"; value = SupportPoint.Mm(p.WallGapFt + p.OutFt / 2); }
            else if (p.InGroup && !frame)
            {
                // a clamp on a group's shared channel, or on top of its floor frame beam (R-06)
                var g = p.Group;
                on = g.Floor ? "frame" : "channel";
                key = "standoff";
                value = SupportPoint.Mm(g.Station != null ? p.StandOffFt : p.Bottom.Z - g.GroupZ);
            }
            else if (frame && p.Floor) { on = "floor"; key = "leg"; value = p.LegMm; }
            else if (p.Wall) { on = "wall"; key = "arm"; value = p.ArmMm; }
            else if (floor) { on = "floor"; key = "leg"; value = p.LegMm; }
            else if (p.Soffit) { on = "soffit"; key = "gap"; value = p.SoffitGapMm; }
            else { on = "ceiling"; key = "rod"; value = p.RodMm; }
            var extra = p.IsTier ? (p.Beside ? " beside=" + p.Root.Plan.Id.ToString(CultureInfo.InvariantCulture) : " tier=upper")
                : p.Stack != null ? $" tiers={p.Stack.Tiers}" + (p.Stack.Mixed ? " mixed=1" : "") : "";
            if (p.InGroup)
                extra += frame ? $" group={p.Members.Count}" : " group_root=" + p.Group.Plan.Id.ToString(CultureInfo.InvariantCulture);
            if (p.InGroup && p.Group.Station is Station st)
                extra += (frame ? $" tiers={st.TierCount}" : $" tier={p.StandOffTier()}") + " group_id=" + st.Id;
            return string.Format(CultureInfo.InvariantCulture, "{0} host={1} system={2} size={3} {4}={5} at={6:0.00}m on={7}{8}",
                Tag, plan.Id, plan.System, plan.SizeMm?.ToString(CultureInfo.InvariantCulture) ?? "?", key,
                value?.ToString(CultureInfo.InvariantCulture) ?? "none", p.PositionM, on, extra);
        }

        /// <summary>The KH supports already in the model (Comments starting with KH-SUPPORT), with their host id.</summary>
        public static List<(Element Element, long Host, string Comment)> Existing(Document doc)
        {
            // the two-argument overload exists from Revit 2023 on (case sensitive)
            var rule = ParameterFilterRuleFactory.CreateBeginsWithRule(new ElementId(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS), Tag);
            return new FilteredElementCollector(doc).WhereElementIsNotElementType()
                .WherePasses(new ElementParameterFilter(rule))
                .Select(e =>
                {
                    var c = e.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? "";
                    var host = Field(c, "host");
                    return (e, long.TryParse(host, out var id) ? id : -1L, c);
                }).ToList();
        }

        public static string Field(string comment, string key)
        {
            foreach (var part in (comment ?? "").Split(' '))
                if (part.StartsWith(key + "=", StringComparison.Ordinal)) return part.Substring(key.Length + 1);
            return null;
        }

        /// <summary>
        /// A simple support as a Generic Model (no family needed). frameOnly: a group root's shared support without its
        /// own pipe's clamp (that clamp is a family); clampOnly: the clamp of a pipe of a group (the shared support is a family).
        /// </summary>
        public static ElementId PlaceShape(Document doc, HostPlan plan, SupportPoint p, bool frameOnly = false, bool clampOnly = false)
        {
            var solids = new List<GeometryObject>();
            var fallbackTop = p.Bottom.Z + p.HeightFt + Ft(300);   // nothing found above: a 300 mm stub, flagged
            var frame = false;
            if (p.Riser == "slab") solids.AddRange(RiserSlab(p));
            else if (p.Riser == "wall") solids.AddRange(RiserWall(p));
            else if (p.InGroup)
            {
                if (p.IsGroupRoot && !clampOnly)
                {
                    solids.AddRange(p.Station != null ? StationTrapeze(p, fallbackTop)
                                    : p.Floor ? FloorFrame(p, p.GroupZ - ChannelFt, p.SpanFt) : Trapeze(p, p.GroupZ, fallbackTop));
                    frame = true;
                }
                if (!frameOnly) solids.AddRange(GroupClamp(p));
            }
            else if (p.Wall) solids.AddRange(WallBracket(p));
            else if (p.Floor && p.Trapeze)
            {
                // the whole stack: a frame per tier, each on the channel of the tier below
                foreach (var level in new[] { p }.Concat(p.Tiers.Where(t => !t.Beside).OrderBy(t => t.Bottom.Z)))
                    solids.AddRange(FloorFrame(level, level.Base.Z - ChannelFt, p.SpanFt));
            }
            else if (p.Floor) solids.AddRange(FloorStand(p));
            else if (p.Soffit) solids.AddRange(SoffitStrap(p));
            else if (p.Trapeze)
            {
                // a channel under each tier (one tier unless runs are stacked), rods from the lowest up to the structure
                fallbackTop = p.Tiers.Select(t => t.Bottom.Z + t.HeightFt).DefaultIfEmpty(p.Bottom.Z + p.HeightFt).Max() + Ft(300);
                solids.AddRange(Trapeze(p, p.Base.Z, fallbackTop));
            }
            else
            {
                var strap = Ft(6);
                solids.Add(Box(new XYZ(p.Bottom.X, p.Bottom.Y, p.Bottom.Z - strap), p.Along, p.Across, Ft(25), p.WidthFt + Ft(20), strap));
                var topOfRun = p.Bottom.Z + p.HeightFt;
                var top = (p.StructureZ.Length > 0 ? p.StructureZ[0] : null) ?? fallbackTop;
                if (top - topOfRun > RodFt) solids.Add(Rod(new XYZ(p.Center.X, p.Center.Y, topOfRun), RodFt, top - topOfRun));
            }
            var ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
            ds.ApplicationId = "KH-Elec";
            ds.ApplicationDataId = "MEP support";
            ds.SetShape(solids);
            ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Comment(plan, p, frame: frame));
            return ds.Id;
        }

        /// <summary>A 6 mm collar round a vertical run, 50 mm high from z0.</summary>
        static IEnumerable<Solid> Collar(SupportPoint p, double z0)
        {
            var t = Ft(6);
            var c = new XYZ(p.Center.X, p.Center.Y, z0);
            foreach (var s in new[] { -1, 1 })
            {
                yield return Box(c + p.Across * s * (p.WidthFt / 2 + t / 2), p.Across, p.Along, t, p.HeightFt + 2 * t, Ft(50));
                yield return Box(c + p.Along * s * (p.HeightFt / 2 + t / 2), p.Across, p.Along, p.WidthFt, t, Ft(50));
            }
        }

        /// <summary>A riser at a floor: two 41x41 channels resting on the slab either side of it, a collar on them.</summary>
        static IEnumerable<Solid> RiserSlab(SupportPoint p)
        {
            foreach (var s in new[] { -1, 1 })
            {
                var c = p.Center + p.Along * s * (p.HeightFt / 2 + Ft(6) + ChannelFt / 2);
                yield return Box(new XYZ(c.X, c.Y, p.Center.Z), p.Across, p.Along, p.WidthFt + Ft(300), ChannelFt, ChannelFt);
            }
            foreach (var s in Collar(p, p.Center.Z + ChannelFt)) yield return s;
        }

        /// <summary>A riser between floors: a collar on two 41x41 arms from the wall, a wall plate.</summary>
        static IEnumerable<Solid> RiserWall(SupportPoint p)
        {
            var o = p.WallPoint;
            var reach = p.WallGapFt + p.OutFt + Ft(80);
            var side = p.WallOut.CrossProduct(XYZ.BasisZ).Normalize();
            foreach (var s in new[] { -1, 1 })
            {
                var c = o + p.WallOut * (reach / 2) + side * s * (p.AlongWallFt / 2 + Ft(6) + ChannelFt / 2);
                yield return Box(new XYZ(c.X, c.Y, p.Center.Z - ChannelFt), p.WallOut, side, reach, ChannelFt, ChannelFt);
            }
            yield return Box(new XYZ(o.X, o.Y, p.Center.Z - Ft(120)) + p.WallOut * Ft(5), p.WallOut, side, Ft(10), p.AlongWallFt + Ft(140), Ft(160));
            foreach (var s in Collar(p, p.Center.Z)) yield return s;
        }

        /// <summary>A station of a conduit group: a channel per tier (channel length = SpanFt), two rods with the rod tail.</summary>
        static IEnumerable<Solid> StationTrapeze(SupportPoint p, double fallbackTop)
        {
            var st = p.Station;
            var ch = Ft(st.ChannelHeightMm);
            foreach (var z in st.TierTopZ)
                yield return Box(new XYZ(p.Base.X, p.Base.Y, z / 304.8 - ch), p.Along, p.Across, Ft(41), p.SpanFt, ch);
            var bottom = p.Base.Z - ch - Ft(st.RodTailMm);
            fallbackTop = p.Members.Max(m => m.Bottom.Z + m.HeightFt) + Ft(300);
            for (var i = 0; i < p.RodX.Length; i++)
            {
                var top = (p.StructureZ.Length > i ? p.StructureZ[i] : null) ?? fallbackTop;
                var b = new XYZ(p.Base.X, p.Base.Y, bottom) + p.Across * p.RodX[i];
                if (top - bottom > RodFt) yield return Rod(b, RodFt, top - bottom);
            }
        }

        /// <summary>A channel (top at topZ) under each tier, rods from the lowest channel to the structure above.</summary>
        static IEnumerable<Solid> Trapeze(SupportPoint p, double topZ, double fallbackTop)
        {
            var len = p.SpanFt + 2 * (ClearFt + Ft(50));
            var lift = topZ - p.Base.Z;
            foreach (var t in new[] { p }.Concat(p.Tiers.Where(t => !t.Beside)))
                yield return Box(new XYZ(t.Base.X, t.Base.Y, t.Base.Z + lift - ChannelFt), p.Along, p.Across, ChannelFt, len, ChannelFt);
            var channelZ = topZ - ChannelFt;
            for (var i = 0; i < p.RodX.Length; i++)
            {
                var top = (p.StructureZ.Length > i ? p.StructureZ[i] : null) ?? fallbackTop;
                var b = new XYZ(p.Base.X, p.Base.Y, channelZ) + p.Across * p.RodX[i];
                if (top - channelZ > RodFt) yield return Rod(b, RodFt, top - channelZ);
            }
        }

        /// <summary>
        /// A floor frame: a 41x41 beam with its underside at beamZ (pipes clamped on it, R-06; trays / ducts sit on it),
        /// two channel posts on 150 x 150 base plates.
        /// </summary>
        static IEnumerable<Solid> FloorFrame(SupportPoint p, double beamZ, double span)
        {
            var floor = p.FloorZ ?? beamZ - Ft(300);
            var len = span + 2 * (ClearFt + Ft(50));
            yield return Box(new XYZ(p.Base.X, p.Base.Y, beamZ), p.Along, p.Across, ChannelFt, len, ChannelFt);
            var plate = Ft(10);
            foreach (var x in new[] { -(span / 2 + ClearFt), span / 2 + ClearFt })
            {
                var b = new XYZ(p.Base.X, p.Base.Y, floor) + p.Across * x;
                yield return Box(b, p.Along, p.Across, Ft(150), Ft(150), plate);
                if (beamZ - floor - plate > Ft(5))
                    yield return Box(new XYZ(b.X, b.Y, floor + plate), p.Along, p.Across, ChannelFt, ChannelFt, beamZ - floor - plate);
            }
        }

        /// <summary>One pipe / conduit on the floor: a strap under it on a round post, base plate.</summary>
        static IEnumerable<Solid> FloorStand(SupportPoint p)
        {
            var floor = p.FloorZ ?? p.Bottom.Z - Ft(300);
            var strap = Ft(6);
            var plate = Ft(10);
            yield return Box(new XYZ(p.Bottom.X, p.Bottom.Y, p.Bottom.Z - strap), p.Along, p.Across, Ft(25), p.WidthFt + Ft(20), strap);
            yield return Box(new XYZ(p.Bottom.X, p.Bottom.Y, floor), p.Along, p.Across, Ft(150), Ft(150), plate);
            var post = p.Bottom.Z - strap - floor - plate;
            if (post > Ft(5)) yield return Rod(new XYZ(p.Bottom.X, p.Bottom.Y, floor + plate), Ft(42), post);
        }

        /// <summary>A two-hole strap round a conduit, fixed to the soffit just above it.</summary>
        static IEnumerable<Solid> SoffitStrap(SupportPoint p)
        {
            var t = Ft(2);
            var soffit = p.StructureZ.Length > 0 && p.StructureZ[0].HasValue ? p.StructureZ[0].Value : p.Bottom.Z + p.HeightFt;
            yield return Box(new XYZ(p.Bottom.X, p.Bottom.Y, p.Bottom.Z - t), p.Along, p.Across, Ft(20), p.WidthFt + 2 * t, t);
            foreach (var side in new[] { -1, 1 })
            {
                var c = p.Bottom + p.Across * side * (p.WidthFt / 2 + t / 2);
                yield return Box(new XYZ(c.X, c.Y, p.Bottom.Z - t), p.Along, p.Across, Ft(20), t, soffit - p.Bottom.Z + t);
                var f = p.Bottom + p.Across * side * (p.WidthFt / 2 + t + Ft(15));
                yield return Box(new XYZ(f.X, f.Y, soffit - t), p.Along, p.Across, Ft(20), Ft(30), t);
            }
        }

        /// <summary>The clamp of a pipe of a group: on the shared channel or on top of the floor frame's beam (stud).</summary>
        static IEnumerable<Solid> GroupClamp(SupportPoint p)
        {
            var g = p.Group;
            var strap = Ft(6);
            yield return Box(new XYZ(p.Bottom.X, p.Bottom.Y, p.Bottom.Z - strap), p.Along, p.Across, Ft(25), p.WidthFt + Ft(20), strap);
            // on its own tier's channel (a station), or on the group's one channel / floor frame beam (R-06: on top)
            var channelTop = g.Station != null ? p.Bottom.Z - p.StandOffFt : g.GroupZ;
            if (p.Bottom.Z - strap - channelTop > Ft(5))
                yield return Rod(new XYZ(p.Bottom.X, p.Bottom.Y, channelTop), RodFt, p.Bottom.Z - strap - channelTop);
        }

        /// <summary>A 41x41 channel arm from the wall under the run, a wall plate and a diagonal strut.</summary>
        static IEnumerable<Solid> WallBracket(SupportPoint p)
        {
            var arm = Ft(p.ArmMm);
            var plate = Ft(10);
            var o = p.WallPoint;
            yield return Box(new XYZ(o.X, o.Y, o.Z - ChannelFt) + p.WallOut * (plate + arm / 2), p.WallOut, p.Along, arm, ChannelFt, ChannelFt);
            yield return Box(new XYZ(o.X, o.Y, o.Z - Ft(180)) + p.WallOut * (plate / 2), p.WallOut, p.Along, plate, Ft(100), Ft(210));
            // strut from the plate, 170 mm under the arm, up to the underside of the arm at 60 % of its length
            var reach = Math.Max(arm * 0.6, Ft(150));
            var a = new XYZ(o.X, o.Y, o.Z - Ft(170)) + p.WallOut * plate;
            var b = new XYZ(o.X, o.Y, o.Z - ChannelFt) + p.WallOut * (plate + reach);
            var dir = (b - a).Normalize();
            var n = dir.CrossProduct(p.Along).Normalize() * Ft(15);
            var shift = p.Along * Ft(-15);
            var pts = new[] { a + n + shift, b + n + shift, b - n + shift, a - n + shift };
            var loop = CurveLoop.Create(Enumerable.Range(0, 4).Select(i => (Curve)Line.CreateBound(pts[i], pts[(i + 1) % 4])).ToList());
            Solid strut = null;
            try { strut = GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, p.Along, Ft(30)); }
            catch (Exception) { /* degenerate: bracket without strut */ }
            if (strut != null) yield return strut;
        }

        /// <summary>A round rod (M10 by default) standing on baseCenter.</summary>
        static Solid Rod(XYZ baseCenter, double d, double height)
        {
            var loop = new CurveLoop();
            loop.Append(Arc.Create(baseCenter, d / 2, 0, Math.PI, XYZ.BasisX, XYZ.BasisY));
            loop.Append(Arc.Create(baseCenter, d / 2, Math.PI, 2 * Math.PI, XYZ.BasisX, XYZ.BasisY));
            return GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, XYZ.BasisZ, height);
        }

        static Solid Box(XYZ baseCenter, XYZ ax, XYZ ay, double lx, double ly, double height)
        {
            var p0 = baseCenter - ax * (lx / 2) - ay * (ly / 2);
            var p1 = p0 + ax * lx;
            var p2 = p1 + ay * ly;
            var p3 = p0 + ay * ly;
            var loop = CurveLoop.Create(new List<Curve> { Line.CreateBound(p0, p1), Line.CreateBound(p1, p2), Line.CreateBound(p2, p3), Line.CreateBound(p3, p0) });
            return GeometryCreationUtilities.CreateExtrusionGeometry(new List<CurveLoop> { loop }, XYZ.BasisZ, height);
        }

        static FamilyInstance NewInstance(Document doc, HostPlan plan, FamilySymbol symbol, XYZ at, XYZ xDir)
        {
            if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
            var level = (plan.Element as MEPCurve)?.ReferenceLevel;
            var fi = level != null
                ? doc.Create.NewFamilyInstance(at, symbol, level, StructuralType.NonStructural)
                : doc.Create.NewFamilyInstance(at, symbol, StructuralType.NonStructural);
            doc.Regenerate();
            if (fi.Location is LocationPoint lp && !lp.Point.IsAlmostEqualTo(at))
                ElementTransformUtils.MoveElement(doc, fi.Id, at - lp.Point);
            var x = fi.GetTransform().BasisX;
            var angle = Math.Atan2(x.X * xDir.Y - x.Y * xDir.X, x.X * xDir.X + x.Y * xDir.Y);
            if (Math.Abs(angle) > 1e-6)
                ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateBound(at, at + XYZ.BasisZ), angle);
            return fi;
        }

        /// <summary>
        /// The user's support family. Convention: origin at the centre of the top of the support bar (the underside
        /// of the run), family X axis across the run. Width and rod length go to the named parameters when present.
        /// KH families set their own parameters by name. A group root: its shared support (trapeze / floor frame).
        /// </summary>
        public static ElementId PlaceFamily(Document doc, HostPlan plan, SupportPoint p, FamilySymbol symbol,
                                            string widthParam, string rodParam, ICollection<string> missing,
                                            ICollection<OdCheck> check = null)
        {
            var mount = KhMount(symbol);
            var frame = p.IsGroupRoot;
            // hangers / stands: origin under the run, family X across it; wall brackets: origin on the wall face,
            // family X out of the wall towards the run; a group: the centre of its shared support
            var at = frame ? p.Base : p.Wall ? p.WallPoint : p.Base ?? p.Bottom;
            var xDir = p.Wall && !frame ? p.WallOut : p.Across;
            var fi = NewInstance(doc, plan, symbol, at, xDir);
            if (p.Riser != null && mount != null)
            {
                // origin on the riser's axis (on the slab, or at the bracket); X out of the wall, or across the width on a slab
                if (!p.Center.IsAlmostEqualTo(at)) ElementTransformUtils.MoveElement(doc, fi.Id, p.Center - at);
                var x0 = fi.GetTransform().BasisX;
                var want = p.Riser == "wall" ? p.WallOut : p.Along;
                var turn = Math.Atan2(x0.X * want.Y - x0.Y * want.X, x0.X * want.X + x0.Y * want.Y);
                if (Math.Abs(turn) > 1e-6)
                    ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateBound(p.Center, p.Center + XYZ.BasisZ), turn);
                var wall = p.Riser == "wall";
                SetIf(fi, "KH Width", wall ? p.AlongWallFt : p.WidthFt);
                SetIf(fi, "KH Height", wall ? p.OutFt : p.HeightFt);
                SetIf(fi, "KH Service OD", p.WidthFt);
                if (wall) SetIf(fi, "KH Wall Distance", p.WallGapFt + p.OutFt / 2);
            }
            else if (mount == "wall" && !frame)
            {
                if (fi.LookupParameter("KH Wall Distance") != null)
                {
                    // a clamp on a wall: origin at the pipe (its bottom, or its axis), KH Wall Distance = wall face to the axis
                    var axis = symbol.LookupParameter("KH Origin")?.AsString() == "pipe axis";
                    var to = axis ? p.Center : new XYZ(p.Center.X, p.Center.Y, p.Bottom.Z);
                    ElementTransformUtils.MoveElement(doc, fi.Id, to - at);
                    SetIf(fi, "KH Wall Distance", p.WallGapFt + p.WidthFt / 2);
                    SetIf(fi, "KH Service OD", p.WidthFt);
                }
                else
                {
                    SetIf(fi, "KH Arm Length", Ft(p.ArmMm));
                    SetIf(fi, "KH Width", p.WidthFt);
                }
            }
            else if (mount != null)
            {
                // a KH family: its own parameters, by name; the ones the family does not have are skipped.
                // Width = the span (all tiers of a stack, or every pipe of a group); upper tiers: rod length 0
                SetIf(fi, "KH Width", p.SpanFt > 0 ? p.SpanFt : p.WidthFt);
                SetIf(fi, "KH Height", p.HeightFt);
                if (!frame) SetIf(fi, "KH Service OD", p.WidthFt);
                if (mount == "floor" || mount == "floor_frame") SetIf(fi, "KH Leg Height", Ft(p.LegMm ?? 300));
                else if (mount == "soffit")
                {
                    // the strap reaches the soffit: from the top of the clamp (its size) to the slab
                    doc.Regenerate();
                    var clamp = fi.LookupParameter("KH Clamp Size")?.AsDouble() ?? p.HeightFt;
                    var soffit = p.StructureZ.Length > 0 && p.StructureZ[0].HasValue ? p.StructureZ[0].Value : p.Bottom.Z + p.HeightFt;
                    SetIf(fi, "KH Soffit Gap", Math.Max(0, soffit - p.Bottom.Z - clamp));
                }
                else SetIf(fi, "KH Rod Length", Ft(p.RodMm ?? 300));
                if (frame && p.Station is Station st) Tiers(fi, st);
                if (p.Stack != null && fi.LookupParameter("KH Tiers") != null) StackTiers(fi, p);
            }
            else
            {
                Set(fi, widthParam, p.SpanFt > 0 ? p.SpanFt : p.WidthFt, missing);
                if (p.RodMm.HasValue) Set(fi, rodParam, Ft(p.RodMm.Value), missing);
            }
            Product(fi, symbol, frame ? 0 : SupportPoint.Mm(p.WidthFt), check, plan.Id, frame ? (double?)null : p.WidthFt);
            RunData(fi, plan, p);
            fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Comment(plan, p, mount == "floor", frame));
            return fi.Id;
        }

        /// <summary>
        /// The clamp of a pipe of a group, at the bottom of the pipe: on the shared channel (KH Stand Off = channel top
        /// to the bottom of the pipe; an insulated clamp gets the bare OD and KH Insulation), or, under a floor frame, a
        /// hanger from its beam (KH Rod Length = bottom of the pipe to the underside of the beam).
        /// </summary>
        public static ElementId PlaceClamp(Document doc, HostPlan plan, SupportPoint p, FamilySymbol symbol, ICollection<OdCheck> check = null)
        {
            var g = p.Group;
            var fi = NewInstance(doc, plan, symbol, p.Bottom, p.Across);
            if (fi.LookupParameter("KH Insulation") != null)
            {
                SetIf(fi, "KH Service OD", p.OdFt);
                SetIf(fi, "KH Insulation", p.InsFt);
            }
            else SetIf(fi, "KH Service OD", p.WidthFt);
            // R-06: on a channel or on top of a floor frame beam, always a stand-off from its top, never a rod
            SetIf(fi, "KH Stand Off", g.Station != null ? p.StandOffFt : Math.Max(0, p.Bottom.Z - g.GroupZ));
            Product(fi, symbol, SupportPoint.Mm(p.WidthFt), check, plan.Id, fi.LookupParameter("KH Insulation") != null ? p.OdFt : p.WidthFt);
            RunData(fi, plan, p);
            fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Comment(plan, p));
            return fi.Id;
        }

        /// <summary>
        /// R-13 run data on a KH support: KH_Run_Id, KH_Service, KH_Run_OD_mm, KH_Insulation_mm, KH_Fixing,
        /// KH_Support_Reason (R-07), KH_Rule_Version, and on grouped supports KH_Tiers and KH_Group_Id. A shared support
        /// carries every run on it (ids comma separated, the largest OD); a clamp its own run.
        /// </summary>
        static void RunData(FamilyInstance fi, HostPlan plan, SupportPoint p, string reasonPrefix = null)
        {
            var frame = p.IsGroupRoot && fi.LookupParameter("KH Service OD") == null || p.Stack != null;
            var runs = p.IsGroupRoot && frame ? p.Members : p.Stack != null ? new[] { p }.Concat(p.Tiers).ToList() : new List<SupportPoint> { p };
            Text(fi, "KH_Run_Id", string.Join(",", runs.Select(r => r.Plan.Id.ToString(CultureInfo.InvariantCulture)).Distinct()));
            Text(fi, "KH_Service", string.Join(", ", runs.Select(r => r.Plan.SystemType ?? r.Plan.System).Where(x => !string.IsNullOrEmpty(x)).Distinct()));
            var od = runs.Select(r => r.Plan.System == "pipe" || r.Plan.Round ? r.Plan.BareOdMm : SupportPoint.Mm(r.WidthFt)).DefaultIfEmpty(0).Max();
            Number(fi, "KH_Run_OD_mm", od);
            Number(fi, "KH_Insulation_mm", runs.Select(r => r.Plan.InsulationMm).DefaultIfEmpty(0).Max());
            var holder = p.IsMember || (p.InGroup && !frame) ? null : p;   // a clamp on a shared support has no fixing of its own
            Text(fi, "KH_Fixing", holder?.Fixing ?? "");
            Text(fi, FamilyBuilder.ReasonParam, string.Join("; ", new[] { reasonPrefix, ReasonOf(p), holder?.FixingWhy, holder != null && holder.Brace.Count > 0 ? "braced (R-09): " + string.Join(", ", holder.Brace) : null }
                .Where(x => !string.IsNullOrEmpty(x))));
            Text(fi, "KH_Rule_Version", plan.RuleVersion ?? "");
            var (tiers, group) = GroupOf(p);
            if (group != null)
            {
                var prm = fi.LookupParameter("KH_Tiers");
                if (prm != null && !prm.IsReadOnly && prm.StorageType == StorageType.Integer) prm.Set(tiers);
                Text(fi, "KH_Group_Id", group);
            }
        }

        /// <summary>KH_Tiers and KH_Group_Id of a grouped support (null group = not grouped).</summary>
        public static (int Tiers, string Group) GroupOf(SupportPoint p)
        {
            var root = p.Group ?? p.Root ?? p;
            if (root.Station != null) return (root.Station.TierCount, root.Station.Id);
            if (root.IsGroupRoot) return (1, $"PG-{root.Plan.Id}-{root.PositionM:0.00}".Replace(",", "."));
            if (root.Stack != null) return (root.Stack.Tiers, $"ST-{root.Plan.Id}-{root.PositionM:0.00}".Replace(",", "."));
            return (1, null);
        }

        static void Text(Element e, string name, string value)
        {
            var prm = e.LookupParameter(name);
            if (prm != null && !prm.IsReadOnly && prm.StorageType == StorageType.String) prm.Set(value ?? "");
        }

        static void Number(Element e, string name, double value)
        {
            var prm = e.LookupParameter(name);
            if (prm != null && !prm.IsReadOnly && prm.StorageType == StorageType.Double) prm.Set(value);
        }

        /// <summary>
        /// R-09: SB-01 at the rod end of a braced support (45 degrees across the run up to the structure), and on every
        /// n-th braced support of a run SB-02 along it. Schematic: brace length = rod length x 1.41; check the bracing
        /// design (spacing, angle, anchorage) with the seismic / structural engineer.
        /// </summary>
        public static void PlaceBraces(Document doc, HostPlan plan, SupportPoint p, FamilySymbol lateral, FamilySymbol longitudinal, List<ElementId> ids)
        {
            if (p.Brace.Count == 0 || !(p.RodMm is double rod) || rod <= 0) return;
            var x = p.RodX != null && p.RodX.Length > 0 ? p.RodX.Max() : 0;
            var at = (p.Base ?? p.Bottom) + p.Across * x;
            var free = rod;
            if (Math.Abs(x) < 1e-6)
            {
                // a single rod above the service (a pipe hanger): the brace starts above the service and its clamp,
                // never through it
                var top = p.Bottom.Z + p.HeightFt + Ft(30);
                if (top > at.Z) { free = Math.Max(0, rod - Mm(top - at.Z)); at = new XYZ(at.X, at.Y, top); }
            }
            if (free < 100) return;
            var length = Ft(Math.Max(300, free) * Math.Sqrt(2));
            foreach (var (symbol, which) in new[] { (lateral, "lateral"), (p.BraceLongitudinal ? longitudinal : null, "longitudinal") })
            {
                if (symbol == null) continue;
                var fi = NewInstance(doc, plan, symbol, at, p.Across);
                SetIf(fi, "KH Brace Length", length);
                RunData(fi, plan, p, $"R-09 {which} brace");
                fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(string.Format(CultureInfo.InvariantCulture,
                    "{0} host={1} system={2} brace={3} at={4:0.00}m on=bracing", Tag, plan.Id, plan.System, which, p.PositionM));
                ids.Add(fi.Id);
            }
        }

        /// <summary>The R-07 reason text of a support.</summary>
        public static string ReasonOf(SupportPoint p)
        {
            var root = p.Group ?? p;
            var mount = p.Riser != null ? $"riser ({p.Riser})"
                : p.Wall ? $"wall bracket: wall {Mm(p.WallGapFt):0} mm from the run (arm {p.ArmMm:0} mm)"
                : p.Soffit ? "conduit strap on the soffit"
                : p.InGroup && root.Station != null ? $"conduit station {root.Station.Id}"
                : root.MountReason ?? p.MountReason;
            return string.Join("; ", new[] { mount, p.Reason }.Where(x => !string.IsNullOrEmpty(x)));
        }

        static double Mm(double ft) => SupportPoint.Mm(ft);

        /// <summary>A KH Service OD as set, to check once the model is regenerated (R-12: the clamp must hold the run).</summary>
        public sealed class OdCheck
        {
            public ElementId Id;
            public double OdFt;
            /// <summary>KH Service OD read right after it was set (a value Revit did not take shows here).</summary>
            public double ReadFt;
            public long Host;
        }

        /// <summary>
        /// KH_Product (R-12): the catalogue item whose range holds the run's design OD (OD + 2 x insulation), from the run
        /// itself, not from the family's parameter; empty when none fits (the report has the Error).
        /// </summary>
        static void Product(FamilyInstance fi, FamilySymbol symbol, double designOdMm, ICollection<OdCheck> check, long host, double? wantFt = null)
        {
            var od = fi.LookupParameter("KH Service OD");
            if (od != null && check != null && !od.IsReadOnly && od.StorageType == StorageType.Double)
                check.Add(new OdCheck { Id = fi.Id, OdFt = wantFt ?? od.AsDouble(), ReadFt = od.AsDouble(), Host = host });
            var prm = fi.LookupParameter(FamilyBuilder.ProductParam);
            var code = symbol.LookupParameter("KH Code")?.AsString();
            if (prm == null || prm.IsReadOnly || code == null || designOdMm <= 0) return;
            prm.Set(FamilyBuilder.ProductFor(code, designOdMm) ?? "");
        }

        /// <summary>
        /// A multi-tier trapeze (CN-04): KH Tiers, the height of each channel above the lowest, channel height, rod tail
        /// and edge margin. Heights of channels not shown are kept above the last one (valid geometry).
        /// </summary>
        static void Tiers(FamilyInstance fi, Station st)
        {
            var n = st.TierCount;
            var tiers = fi.LookupParameter("KH Tiers");
            if (tiers != null && !tiers.IsReadOnly && tiers.StorageType == StorageType.Integer) tiers.Set(n);
            var last = 0.0;
            for (var j = 2; j <= 4; j++)
            {
                var h = j <= n ? st.TierTopZ[n - j] - st.LowestTopZ : last + 200;
                SetIf(fi, $"KH Tier {j} Height", Ft(h));
                last = h;
            }
            SetIf(fi, "KH Channel Height", Ft(st.ChannelHeightMm));
            SetIf(fi, "KH Rod Tail", Ft(st.RodTailMm));
            SetIf(fi, "KH Edge Margin", Ft(st.EdgeMarginMm));
        }

        /// <summary>
        /// R-05: one CT-04 / MS-02 / MS-04 for every tier of a stack: KH Tiers, KH Tier n Height (channel tops above the
        /// lowest one), KH Width = channel length so its rods / posts stand where the planner put them.
        /// </summary>
        static void StackTiers(FamilyInstance fi, SupportPoint p)
        {
            var st = p.Stack;
            var tiers = fi.LookupParameter("KH Tiers");
            if (tiers != null && !tiers.IsReadOnly && tiers.StorageType == StorageType.Integer) tiers.Set(Math.Min(4, st.Tiers));
            for (var j = 2; j <= 4; j++) SetIf(fi, $"KH Tier {j} Height", Ft(st.TierHeightMm(j)));
            var rodX = p.RodX.Length > 0 ? p.RodX.Max() : p.SpanFt / 2 + ClearFt;
            var margin = Ft(50);
            SetIf(fi, "KH Edge Margin", margin);
            SetIf(fi, "KH Width", 2 * rodX + margin);
            SetIf(fi, "KH Channel Height", ChannelFt);
        }

        /// <summary>The KH Mount of a KH support family type (ceiling, floor, wall, ...), null for other families.</summary>
        public static string KhMount(FamilySymbol symbol) =>
            symbol.LookupParameter("KH Code") == null ? null : (symbol.LookupParameter("KH Mount")?.AsString() ?? "ceiling");

        /// <summary>
        /// Every size set on a placed support (the last value per element and parameter), when the placement asks for
        /// it: Revit does not always take a value set on a new instance in the transaction that created it, so the
        /// placement sets them all again in a transaction of its own.
        /// </summary>
        [ThreadStatic] public static Dictionary<(ElementId, string), double> Wanted;

        static void SetIf(Element e, string name, double valueFt)
        {
            var prm = e.LookupParameter(name);
            if (prm != null && !prm.IsReadOnly && prm.StorageType == StorageType.Double)
            {
                prm.Set(valueFt);
                if (Wanted != null) Wanted[(e.Id, name)] = valueFt;
            }
        }

        static void Set(Element e, string name, double valueFt, ICollection<string> missing)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var prm = e.LookupParameter(name);
            if (prm == null || prm.IsReadOnly || prm.StorageType != StorageType.Double) { missing.Add(name); return; }
            prm.Set(valueFt);
        }
    }
}
