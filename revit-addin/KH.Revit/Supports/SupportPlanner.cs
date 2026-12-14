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

        /// <summary>From the structure to the underside of the run (the longest rod), mm.</summary>
        public double? RodMm => StructureZ.All(z => z.HasValue)
            ? Mm(StructureZ.Max(z => z.Value) - Bottom.Z)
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
            rod_mm_min = Points.Select(p => p.RodMm).Where(r => r.HasValue).Select(r => r.Value).DefaultIfEmpty().Min(),
            rod_mm_max = Points.Select(p => p.RodMm).Where(r => r.HasValue).Select(r => r.Value).DefaultIfEmpty().Max(),
            no_structure = Points.Count(p => p.RodMm == null),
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

        static readonly BuiltInCategory[] StructureCategories =
        {
            BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_StructuralFraming,
        };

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

        public static List<HostPlan> Plan(Document doc, IEnumerable<Element> hosts, Dictionary<string, List<SupportRule>> rules,
                                          View3D view, bool links, double maxRodM)
        {
            ReferenceIntersector ray = null;
            if (view != null)
                ray = new ReferenceIntersector(new ElementMulticategoryFilter(StructureCategories.ToList()), FindReferenceTarget.Face, view)
                {
                    FindReferencesInRevitLinks = links,
                };
            var maxRod = Ft(maxRodM * 1000);
            var plans = new List<HostPlan>();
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
                var across = new XYZ(-along.Y, along.X, 0);
                var trapeze = system == "duct" || system == "tray";
                var rodX = trapeze ? new[] { -(w / 2 + ClearFt), w / 2 + ClearFt } : new[] { 0.0 };
                foreach (var m in SupportRules.Positions(plan.LengthM, plan.Rule.SpacingM, plan.Rule.EndM))
                {
                    var c = line.GetEndPoint(0) + dir * (m / 0.3048);
                    var top = c.Z + h / 2;
                    var pt = new SupportPoint
                    {
                        Center = c, Bottom = new XYZ(c.X, c.Y, c.Z - h / 2), Along = along, Across = across,
                        WidthFt = w, HeightFt = h, Trapeze = trapeze, RodX = rodX, PositionM = m,
                        StructureZ = rodX.Select(x =>
                        {
                            if (ray == null) return (double?)null;
                            var from = new XYZ(c.X, c.Y, top + Ft(5)) + across * x;
                            var hit = ray.FindNearest(from, XYZ.BasisZ);
                            return hit != null && hit.Proximity <= maxRod ? from.Z + hit.Proximity : (double?)null;
                        }).ToArray(),
                    };
                    if (ray != null)
                    {
                        var below = new XYZ(c.X, c.Y, pt.Bottom.Z - Ft(5));
                        var hit = ray.FindNearest(below, -XYZ.BasisZ);
                        if (hit != null && hit.Proximity <= maxRod) pt.FloorZ = below.Z - hit.Proximity;
                    }
                    plan.Points.Add(pt);
                }
                if (plan.Points.Any(p => p.RodMm == null))
                {
                    plan.Status = "no structure";
                    plan.Message = $"{plan.Points.Count(p => p.RodMm == null)} support(s) found no floor, roof or beam within {maxRodM:0.#} m above" +
                                   (links ? "" : " (linked models were not searched)");
                }
            }
            return plans;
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
                var view = View3D.CreateIsometric(doc, type.Id);
                doc.Regenerate();
                try { return work(view); }
                finally { doc.Delete(view.Id); }
            }
            using (var t = new Transaction(doc, "KH supports - temporary 3D view"))
            {
                t.Start();
                try
                {
                    var view = View3D.CreateIsometric(doc, type.Id);
                    doc.Regenerate();
                    return work(view);
                }
                finally { t.RollBack(); }
            }
        }

        // ------------------------------------------------------------ placing

        public static string Comment(HostPlan plan, SupportPoint p, bool floor = false) =>
            string.Format(CultureInfo.InvariantCulture, "{0} host={1} system={2} size={3} {4}={5} at={6:0.00}m",
                Tag, plan.Id, plan.System, plan.SizeMm?.ToString(CultureInfo.InvariantCulture) ?? "?", floor ? "leg" : "rod",
                (floor ? p.LegMm : p.RodMm)?.ToString(CultureInfo.InvariantCulture) ?? "none", p.PositionM);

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
            if (p.Trapeze)
            {
                var channelZ = p.Bottom.Z - ChannelFt;
                var len = p.WidthFt + 2 * (ClearFt + Ft(50));
                solids.Add(Box(new XYZ(p.Bottom.X, p.Bottom.Y, channelZ), p.Along, p.Across, ChannelFt, len, ChannelFt));
                for (var i = 0; i < p.RodX.Length; i++)
                {
                    var top = p.StructureZ[i] ?? fallbackTop;
                    var b = new XYZ(p.Bottom.X, p.Bottom.Y, channelZ) + p.Across * p.RodX[i];
                    if (top - channelZ > RodFt) solids.Add(Box(b, p.Along, p.Across, RodFt, RodFt, top - channelZ));
                }
            }
            else
            {
                var strap = Ft(6);
                solids.Add(Box(new XYZ(p.Bottom.X, p.Bottom.Y, p.Bottom.Z - strap), p.Along, p.Across, Ft(25), p.WidthFt + Ft(20), strap));
                var topOfRun = p.Bottom.Z + p.HeightFt;
                var top = p.StructureZ[0] ?? fallbackTop;
                if (top - topOfRun > RodFt) solids.Add(Box(new XYZ(p.Center.X, p.Center.Y, topOfRun), p.Along, p.Across, RodFt, RodFt, top - topOfRun));
            }
            var ds = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
            ds.ApplicationId = "KH-Elec";
            ds.ApplicationDataId = "MEP support";
            ds.SetShape(solids);
            ds.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.Set(Comment(plan, p));
            return ds.Id;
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
            var fi = level != null
                ? doc.Create.NewFamilyInstance(p.Bottom, symbol, level, StructuralType.NonStructural)
                : doc.Create.NewFamilyInstance(p.Bottom, symbol, StructuralType.NonStructural);
            doc.Regenerate();
            if (fi.Location is LocationPoint lp && !lp.Point.IsAlmostEqualTo(p.Bottom))
                ElementTransformUtils.MoveElement(doc, fi.Id, p.Bottom - lp.Point);
            var x = fi.GetTransform().BasisX;
            var angle = Math.Atan2(x.X * p.Across.Y - x.Y * p.Across.X, x.X * p.Across.X + x.Y * p.Across.Y);
            if (Math.Abs(angle) > 1e-6)
                ElementTransformUtils.RotateElement(doc, fi.Id, Line.CreateBound(p.Bottom, p.Bottom + XYZ.BasisZ), angle);
            var mount = KhMount(symbol);
            if (mount != null)
            {
                // a KH family: its own parameters, by name; the ones the family does not have are skipped
                SetIf(fi, "KH Width", p.WidthFt);
                SetIf(fi, "KH Height", p.HeightFt);
                SetIf(fi, "KH Service OD", p.WidthFt);
                if (mount == "floor") SetIf(fi, "KH Leg Height", Ft(p.LegMm ?? 300));
                else SetIf(fi, "KH Rod Length", Ft(p.RodMm ?? 300));
            }
            else
            {
                Set(fi, widthParam, p.WidthFt, missing);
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
