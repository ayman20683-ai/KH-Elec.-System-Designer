using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;
using KH.Revit.Commands;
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

        /// <summary>Wall bracket arm: from the wall, under the run, 50 mm past its far side (mm).</summary>
        public double ArmMm => Mm(WallGapFt + WidthFt + UnitUtils.ConvertToInternalUnits(50, UnitTypeId.Millimeters));

        /// <summary>A hanger that found no structure above (wall brackets need none).</summary>
        public bool NoStructure => !Wall && !IsTier && RodMm == null;

        /// <summary>From the structure to the support bar (the longest rod), mm; 0 on an upper tier (the rods are the lowest tier's).</summary>
        public double? RodMm => IsTier ? 0
            : StructureZ != null && StructureZ.Length > 0 && StructureZ.All(z => z.HasValue)
                ? Mm(StructureZ.Max(z => z.Value) - (Base ?? Bottom).Z)
                : (double?)null;

        /// <summary>From the floor / beam below to the underside of the run, mm.</summary>
        public double? LegMm => FloorZ.HasValue ? Mm(Bottom.Z - FloorZ.Value) : (double?)null;

        internal static double Mm(double ft) => Math.Round(UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters));
    }

    /// <summary>The plan for one duct / pipe / tray / conduit run.</summary>
    public sealed class HostPlan
    {
        public Element Element;
        public long Id;
        public string System, Type, Level;
        public double? SizeMm;
        public bool Round;              // pipes, conduits, round ducts
        public double LengthM;
        public SupportRule Rule;
        public List<SupportPoint> Points = new List<SupportPoint>();
        public string Status = "ok";   // ok | no structure | skipped
        public string Message;

        public object ToJson() => new
        {
            id = Id,
            system = System,
            type = Type,
            level = Level,
            size_mm = SizeMm,
            length_m = Math.Round(LengthM, 2),
            rule = Rule?.Describe,
            rule_source = Rule?.Source,
            supports = Points.Count,
            rod_mm_min = Points.Where(p => !p.IsTier).Select(p => p.RodMm).Where(r => r.HasValue).Select(r => r.Value).DefaultIfEmpty().Min(),
            rod_mm_max = Points.Where(p => !p.IsTier).Select(p => p.RodMm).Where(r => r.HasValue).Select(r => r.Value).DefaultIfEmpty().Max(),
            upper_tiers = Points.Count(p => p.IsTier),
            no_structure = Points.Count(p => p.NoStructure),
            wall_brackets = Points.Count(p => p.Wall),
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

            /// <summary>Distance from 'from' along 'dir' to the first solid within max, or null.</summary>
            public double? Nearest(XYZ from, XYZ dir, double max)
            {
                var to = from + dir * max;
                var lo = new XYZ(Math.Min(from.X, to.X), Math.Min(from.Y, to.Y), Math.Min(from.Z, to.Z));
                var hi = new XYZ(Math.Max(from.X, to.X), Math.Max(from.Y, to.Y), Math.Max(from.Z, to.Z));
                Line line;
                try { line = Line.CreateBound(from, to); }
                catch (Exception) { return null; }
                double? best = null;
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
                            if (best == null || d < best.Value) best = d;
                        }
                    }
                }
                return best;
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
        static (double W, double H, double? SizeMm, bool Round) Dimensions(Element e, string system)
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
                    size.HasValue ? SupportPoint.Mm(size.Value) : (double?)null, round);
        }

        /// <summary>A straight run to support.</summary>
        sealed class Run
        {
            public HostPlan Plan;
            public Line Line;
            public XYZ Along, Across;
            public double W, H;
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
                                          string mount = "auto")
        {
            var up = new Ray(doc, StructureCategories, links);
            var down = new Ray(doc, FloorCategories, links);
            mount = (mount ?? "auto").Trim().ToLowerInvariant();
            if (mount != "auto" && mount != "ceiling" && mount != "wall")
                throw new CommandException("mount: auto (default), ceiling or wall.");
            if (mount == "ceiling") wallGapM = null;                  // hangers everywhere, even beside a wall
            if (mount == "wall") wallGapM = ForcedWallSearchM;        // a wall bracket wherever a wall can be reached
            var side = wallGapM.HasValue ? new Ray(doc, WallCategories, links) : null;
            var maxRod = Ft(maxRodM * 1000);
            var wallGap = Ft((wallGapM ?? 0) * 1000);
            var plans = new List<HostPlan>();
            var runs = new List<Run>();
            foreach (var e in hosts)
            {
                var system = SystemOf(e);
                var plan = new HostPlan
                {
                    Element = e, Id = e.Id.Id(), System = system, Type = RevitUtil.TypeName(doc, e),
                    Level = (e as MEPCurve)?.ReferenceLevel?.Name,
                };
                plans.Add(plan);
                var line = (e.Location as LocationCurve)?.Curve as Line;
                if (line == null) { Skip(plan, "not a straight run"); continue; }
                plan.LengthM = line.Length * 0.3048;
                var (w, h, size, round) = Dimensions(e, system);
                plan.SizeMm = size;
                plan.Round = round;
                var dir = line.Direction;
                var horizontal = Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y);
                if (horizontal < 0.3) { Skip(plan, "vertical run (riser supports are not placed)"); continue; }
                plan.Rule = SupportRules.RuleFor(rules, system, size, plan.Type + " " + RevitUtil.FamilyName(doc, e));
                if (plan.Rule == null) { Skip(plan, "no support rule for this size"); continue; }
                if (plan.LengthM < 0.15) { Skip(plan, "shorter than 150 mm"); continue; }
                var along = new XYZ(dir.X, dir.Y, 0).Normalize();
                runs.Add(new Run
                {
                    Plan = plan, Line = line, Along = along, Across = new XYZ(-along.Y, along.X, 0), W = w, H = h,
                    Trapeze = system == "tray" || (system == "duct" && !round),
                });
            }

            // lowest runs first: a stack is built from its bottom tier up
            var roots = new List<SupportPoint>();
            foreach (var run in runs.OrderBy(r => Math.Min(r.Line.GetEndPoint(0).Z, r.Line.GetEndPoint(1).Z)))
            {
                var plan = run.Plan;
                var anchors = new List<(double M, SupportPoint Root)>();
                if (stack && run.Trapeze)
                    foreach (var root in roots)
                        if (TierPosition(run, root) is double m && !anchors.Any(a => Math.Abs(a.M - m) < 0.05))
                            anchors.Add((m, root));
                foreach (var m in SupportRules.Fill(plan.LengthM, plan.Rule.SpacingM, plan.Rule.EndM, anchors.Select(a => a.M)))
                {
                    var pt = MakePoint(run, m, side, wallGap);
                    pt.WallMissing = mount == "wall" && !pt.Wall;
                    var root = anchors.FirstOrDefault(a => Math.Abs(a.M - m) < 1e-9).Root;
                    if (root != null && !pt.Wall) { pt.Root = root; root.Tiers.Add(pt); }
                    else if (run.Trapeze && !pt.Wall) roots.Add(pt);
                    plan.Points.Add(pt);
                }
            }

            foreach (var p in plans.SelectMany(x => x.Points).Where(p => !p.IsTier)) Frame(p, up, maxRod);
            foreach (var p in plans.SelectMany(x => x.Points))
            {
                var below = new XYZ(p.Center.X, p.Center.Y, p.Bottom.Z - Ft(5));
                var d = down.Nearest(below, -XYZ.BasisZ, maxRod);
                if (d.HasValue) p.FloorZ = below.Z - d.Value;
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
                plan.Message = $"{plan.Points.Count(p => p.NoStructure)} support(s) found no slab, roof, beam or ceiling within {maxRodM:0.#} m above" +
                               (links ? "" : " (linked models were not searched)") +
                               (up.Count == 0 ? "; the model" + (links ? " and its loaded links have" : " has") + " no floors, roofs, beams or ceilings" : "");
            }
            return plans;
        }

        static SupportPoint MakePoint(Run run, double m, Ray side, double wallGap)
        {
            var c = run.Line.GetEndPoint(0) + run.Line.Direction * (m / 0.3048);
            var w = run.W;
            var pt = new SupportPoint
            {
                Plan = run.Plan, Center = c, Bottom = new XYZ(c.X, c.Y, c.Z - run.H / 2), Along = run.Along, Across = run.Across,
                WidthFt = w, HeightFt = run.H, Trapeze = run.Trapeze, PositionM = m,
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
        static double? TierPosition(Run run, SupportPoint root)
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
            return m * 0.3048;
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
                var d = up.Nearest(from, XYZ.BasisZ, maxRod);
                return d.HasValue ? from.Z + d.Value : (double?)null;
            }).ToArray();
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

        /// <summary>KH-SUPPORT host=.. system=.. size=.. rod= | leg= | arm= .. at=..m on=ceiling | floor | wall</summary>
        public static string Comment(HostPlan plan, SupportPoint p, bool floor = false)
        {
            var on = p.Wall ? "wall" : floor ? "floor" : "ceiling";
            var (key, value) = p.Wall ? ("arm", (double?)p.ArmMm) : floor ? ("leg", p.LegMm) : ("rod", p.RodMm);
            var tier = p.IsTier ? " tier=upper" : p.Tiers.Count > 0 ? $" tiers={p.Tiers.Count + 1}" : "";
            return string.Format(CultureInfo.InvariantCulture, "{0} host={1} system={2} size={3} {4}={5} at={6:0.00}m on={7}{8}",
                Tag, plan.Id, plan.System, plan.SizeMm?.ToString(CultureInfo.InvariantCulture) ?? "?", key,
                value?.ToString(CultureInfo.InvariantCulture) ?? "none", p.PositionM, on, tier);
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

        /// <summary>A simple support as a Generic Model (no family needed).</summary>
        public static ElementId PlaceShape(Document doc, HostPlan plan, SupportPoint p)
        {
            var solids = new List<GeometryObject>();
            var fallbackTop = p.Bottom.Z + p.HeightFt + Ft(300);   // nothing found above: a 300 mm stub, flagged
            if (p.Wall) solids.AddRange(WallBracket(p));
            else if (p.Trapeze)
            {
                // a channel under each tier (one tier unless runs are stacked), rods from the lowest up to the structure
                var len = p.SpanFt + 2 * (ClearFt + Ft(50));
                foreach (var t in new[] { p }.Concat(p.Tiers))
                    solids.Add(Box(new XYZ(t.Base.X, t.Base.Y, t.Base.Z - ChannelFt), p.Along, p.Across, ChannelFt, len, ChannelFt));
                var channelZ = p.Base.Z - ChannelFt;
                fallbackTop = p.Tiers.Select(t => t.Bottom.Z + t.HeightFt).DefaultIfEmpty(p.Bottom.Z + p.HeightFt).Max() + Ft(300);
                for (var i = 0; i < p.RodX.Length; i++)
                {
                    var top = (p.StructureZ.Length > i ? p.StructureZ[i] : null) ?? fallbackTop;
                    var b = new XYZ(p.Base.X, p.Base.Y, channelZ) + p.Across * p.RodX[i];
                    if (top - channelZ > RodFt) solids.Add(Rod(b, RodFt, top - channelZ));
                }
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
            ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Comment(plan, p));
            return ds.Id;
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

        /// <summary>
        /// The user's support family. Convention: origin at the centre of the top of the support bar (the underside
        /// of the run), family X axis across the run. Width and rod length go to the named parameters when present.
        /// </summary>
        public static ElementId PlaceFamily(Document doc, HostPlan plan, SupportPoint p, FamilySymbol symbol,
                                            string widthParam, string rodParam, ICollection<string> missing)
        {
            if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
            var level = (plan.Element as MEPCurve)?.ReferenceLevel;
            // hangers / stands: origin under the run, family X across it; wall brackets: origin on the wall face,
            // family X out of the wall towards the run
            var at = p.Wall ? p.WallPoint : p.Base ?? p.Bottom;
            var xDir = p.Wall ? p.WallOut : p.Across;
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
            var mount = KhMount(symbol);
            if (mount == "wall")
            {
                SetIf(fi, "KH Arm Length", Ft(p.ArmMm));
                SetIf(fi, "KH Width", p.WidthFt);
            }
            else if (mount != null)
            {
                // a KH family: its own parameters, by name; the ones the family does not have are skipped.
                // Width = the span (all tiers of a stack); upper tiers: rod length 0 (the rods are the lowest tier's)
                SetIf(fi, "KH Width", p.SpanFt > 0 ? p.SpanFt : p.WidthFt);
                SetIf(fi, "KH Height", p.HeightFt);
                SetIf(fi, "KH Service OD", p.WidthFt);
                if (mount == "floor") SetIf(fi, "KH Leg Height", Ft(p.LegMm ?? 300));
                else SetIf(fi, "KH Rod Length", Ft(p.RodMm ?? 300));
            }
            else
            {
                Set(fi, widthParam, p.SpanFt > 0 ? p.SpanFt : p.WidthFt, missing);
                if (p.RodMm.HasValue) Set(fi, rodParam, Ft(p.RodMm.Value), missing);
            }
            fi.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Comment(plan, p, mount == "floor"));
            return fi.Id;
        }

        /// <summary>The KH Mount of a KH support family type (ceiling, floor, wall, ...), null for other families.</summary>
        public static string KhMount(FamilySymbol symbol) =>
            symbol.LookupParameter("KH Code") == null ? null : (symbol.LookupParameter("KH Mount")?.AsString() ?? "ceiling");

        static void SetIf(Element e, string name, double valueFt)
        {
            var prm = e.LookupParameter(name);
            if (prm != null && !prm.IsReadOnly && prm.StorageType == StorageType.Double) prm.Set(valueFt);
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
