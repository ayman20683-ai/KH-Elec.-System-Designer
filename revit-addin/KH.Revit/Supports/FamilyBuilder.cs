using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using KH.Revit.Commands;
using KH.Revit.Sizing;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Supports
{
    /// <summary>
    /// Builds the KH MEP support families (Data\support_families.json) as parametric Generic Model
    /// families from the Revit Generic Model template, saves them as .rfa and loads them.
    ///
    /// How a recipe becomes a parametric family:
    ///  - KH parameters (KH Width, KH Rod Length, ...) are shared parameters with fixed GUIDs, so they can be
    ///    scheduled in the project; every formula used by a part is a family parameter.
    ///  - boxes are extruded up from Z = 0; their bottom and top are the extrusion start / end, associated with
    ///    parameters; their X / Y faces that follow a parameter are aligned and locked to reference planes held at
    ///    that distance from the centre planes by labelled dimensions.
    ///  - clamps (rings) have one extrusion per listed size; the one that fits the service OD is visible.
    ///  - rods are round. A rod at a fixed centre is a circle extruded up; a rod whose centre follows a parameter
    ///    (the two rods of a trapeze follow KH Width) is a nested KH_Rod_M10 family whose centre planes are
    ///    aligned and locked to reference planes, and whose KH Rod Bottom / Top follow the host's formulas.
    /// </summary>
    public static class FamilyBuilder
    {
        public const string SharedGroup = "KH Supports";

        static readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>
        {
            { "steel", new Color(64, 86, 106) }, { "fixing", new Color(192, 104, 32) },
            { "concrete", new Color(200, 200, 200) }, { "resin", new Color(225, 180, 120) }, { "rubber", new Color(38, 38, 38) },
        };

        static readonly string[] TextParams = { "KH Code", "KH Description", "KH Mount", "KH Rod Size", "KH Channel", "KH Origin", RecipeParam };

        /// <summary>
        /// R-13: instance parameters on EVERY KH support, written when it is placed (schedulable shared parameters).
        /// KH_Tiers and KH_Group_Id are filled on grouped supports (conduit stations, pipe groups, stacks).
        /// </summary>
        public static readonly (string Name, string Kind)[] RunParams =
        {
            ("KH_Run_Id", "text"), ("KH_Service", "text"), ("KH_Run_OD_mm", "number"), ("KH_Insulation_mm", "number"),
            (ProductParam, "text"), ("KH_Fixing", "text"), (ReasonParam, "text"), ("KH_Rule_Version", "text"),
            ("KH_Tiers", "int"), ("KH_Group_Id", "text"),
        };

        static ForgeTypeId SpecOf(string kind) => kind == "number" ? SpecTypeId.Number : kind == "int" ? SpecTypeId.Int.Integer : SpecTypeId.String.Text;

        /// <summary>Type text: a hash of the recipe the family was built from, to rebuild families of an older recipe.</summary>
        public const string RecipeParam = "KH Recipe";

        /// <summary>Short hash of a recipe and its clamp list: changes whenever the family's geometry or parameters do.</summary>
        public static string RecipeHash(JObject recipe, JObject lib)
        {
            var list = recipe["clamp"] is JObject c ? lib["clamp_lists"]?[(string)c["list"]]?.ToString(Newtonsoft.Json.Formatting.None) : "";
            using (var md5 = MD5.Create())
            {
                var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(BuildVersion + "|" + recipe.ToString(Newtonsoft.Json.Formatting.None) + "|" + list));
                return BitConverter.ToString(hash, 0, 6).Replace("-", "").ToLowerInvariant();
            }
        }

        /// <summary>Instance text: the catalogue product that fits the service, written when the support is placed.</summary>
        public const string ProductParam = "KH_Product";

        /// <summary>Instance text (R-07): why this support (hanger / floor / wall and the type), written when placed.</summary>
        public const string ReasonParam = "KH_Support_Reason";

        /// <summary>Bumped when every family needs rebuilding (new instance parameters).</summary>
        const string BuildVersion = "r16";

        public static JObject Library() => Catalog.Read("support_families.json");

        static JObject _products;
        static DateTime _productsRead;

        /// <summary>The recipe library, read once a minute at most (product matching runs for every support placed).</summary>
        public static JObject CachedLibrary()
        {
            if (_products == null || (DateTime.UtcNow - _productsRead).TotalSeconds > 60)
            {
                _products = Library();
                _productsRead = DateTime.UtcNow;
            }
            return _products;
        }

        /// <summary>
        /// R-12: the catalogue item of a KH family's product table (fischer FRSR, USP, ...) whose range holds the design OD
        /// (OD + 2 x insulation). Null when the family names no product or no item fits: never the next range up.
        /// </summary>
        public static string ProductFor(string code, double designOdMm) =>
            KH.Revit.Supports.Core.Products.For(CachedLibrary(), code, designOdMm).Name;

        public static string DefaultFolder(Application app) =>
            Path.Combine(Paths.Root, "families", "Revit " + app.VersionNumber);

        // ------------------------------------------------------------ template

        public static string FindTemplate(Application app, string given)
        {
            if (!string.IsNullOrWhiteSpace(given))
            {
                if (File.Exists(given)) return given;
                throw new CommandException($"Template not found: {given}");
            }
            var roots = new List<string>();
            if (!string.IsNullOrEmpty(app.FamilyTemplatePath)) roots.Add(app.FamilyTemplatePath);
            var data = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            roots.Add(Path.Combine(data, "Autodesk", "RVT " + app.VersionNumber, "Family Templates"));
            var bad = new[] { "face", "wall", "line", "adaptive", "pattern", "ceiling", "floor", "roof", "based", "hosted", "two level" };
            foreach (var root in roots.Where(Directory.Exists))
            {
                List<string> files;
                try { files = Directory.EnumerateFiles(root, "*.rft", SearchOption.AllDirectories).ToList(); }
                catch (Exception) { continue; }
                var exact = files.FirstOrDefault(f => Path.GetFileName(f).Equals("Metric Generic Model.rft", StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
                var near = files.Where(f =>
                {
                    var n = Path.GetFileNameWithoutExtension(f).ToLowerInvariant();
                    return n.Contains("generic model") && !bad.Any(n.Contains);
                }).OrderByDescending(f => Path.GetFileName(f).ToLowerInvariant().Contains("metric")).FirstOrDefault();
                if (near != null) return near;
            }
            throw new CommandException("The Revit 'Metric Generic Model.rft' family template was not found (Revit content not installed?). " +
                                       "Give its path (template_path), e.g. C:\\ProgramData\\Autodesk\\RVT " + app.VersionNumber +
                                       "\\Family Templates\\English\\Metric Generic Model.rft");
        }

        // ------------------------------------------------------------ shared parameters

        /// <summary>The same GUID for the same name on every PC, so schedules work across projects and families.</summary>
        static Guid GuidFor(string name)
        {
            using (var md5 = MD5.Create())
                return new Guid(md5.ComputeHash(Encoding.UTF8.GetBytes("KH-Elec support parameter:" + name)));
        }

        public static string SharedParameterFile => Path.Combine(Paths.Root, "families", "KH_Supports_SharedParameters.txt");

        /// <summary>The KH shared parameter definitions (app.SharedParametersFilename must be the KH file).</summary>
        static Dictionary<string, ExternalDefinition> SharedDefinitions(DefinitionFile defFile, IEnumerable<(string Name, ForgeTypeId Spec)> wanted)
        {
            var group = defFile.Groups.get_Item(SharedGroup) ?? defFile.Groups.Create(SharedGroup);
            var result = new Dictionary<string, ExternalDefinition>();
            foreach (var (name, spec) in wanted)
            {
                var def = group.Definitions.get_Item(name) as ExternalDefinition;
                if (def == null)
                    def = (ExternalDefinition)group.Definitions.Create(new ExternalDefinitionCreationOptions(name, spec)
                    {
                        GUID = GuidFor(name),
                        Visible = true,
                        Description = "KH-Elec MEP supports",
                    });
                result[name] = def;
            }
            return result;
        }

        // ------------------------------------------------------------ build all

        public sealed class Result
        {
            public string Code, Family, File, Status, Message;
            public List<string> Warnings = new List<string>();

            public object ToJson() => new { code = Code, family = Family, file = File, status = Status, message = Message, warnings = Warnings.Count > 0 ? Warnings : null };
        }

        public static List<Result> BuildAll(Application app, IList<JObject> recipes, string template, string folder)
        {
            Directory.CreateDirectory(folder);
            var lib = Library();
            var names = new HashSet<string>();
            var ints = new HashSet<string>();
            foreach (var r in recipes)
            {
                foreach (var p in ((JObject)r["params"] ?? new JObject()).Properties()) names.Add(p.Name);
                foreach (var p in ((JObject)r["ints"] ?? new JObject()).Properties()) ints.Add(p.Name);
                if (r["clamp"] != null) names.Add("KH Clamp Size");
            }
            var wanted = names.Select(n => (n, SpecTypeId.Length))
                              .Concat(ints.Select(n => (n, SpecTypeId.Int.Integer)))
                              .Concat(TextParams.Select(n => (n, SpecTypeId.String.Text)))
                              .Concat(RunParams.Select(p => (p.Name, SpecOf(p.Kind)))).ToList();
            var file = SharedParameterFile;
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            if (!File.Exists(file)) File.WriteAllText(file, "", Encoding.Unicode);
            var old = app.SharedParametersFilename;
            var results = new List<Result>();
            // the nested round rod families, one per diameter used by a rod whose centre follows a parameter
            var rods = new Dictionary<double, string>();
            var rodErrors = new Dictionary<double, string>();
            foreach (var d in recipes.SelectMany(r => r["parts"].Children<JObject>())
                         .Where(p => (string)p["shape"] == "rod" && !(IsFixed((string)p["x"]) && IsFixed((string)p["y"])))
                         .Select(p => (double?)p["d"] ?? 10).Distinct())
            {
                try
                {
                    var path = Path.Combine(folder, RodFamilyName(d) + ".rfa");
                    Builder.BuildRod(app, template, path, d);
                    rods[d] = path;
                }
                catch (Exception ex) { rodErrors[d] = ex.Message; }
            }
            try
            {
                app.SharedParametersFilename = file;
                foreach (var r in recipes)
                {
                    var res = new Result { Code = (string)r["code"], Family = (string)r["name"] };
                    try
                    {
                        res.File = Path.Combine(folder, res.Family + ".rfa");
                        // definitions belong to the open definition file: open it for each family and keep it alive
                        var defFile = app.OpenSharedParameterFile() ?? throw new CommandException("Cannot open " + file);
                        var shared = SharedDefinitions(defFile, wanted);
                        new Builder(app, r, lib, shared, res, rods, rodErrors).Build(template, res.File);
                        GC.KeepAlive(defFile);
                        res.Status = res.Warnings.Count == 0 ? "ok" : "built with warnings";
                    }
                    catch (Exception ex)
                    {
                        res.Status = "failed";
                        res.Message = ex.Message;
                    }
                    results.Add(res);
                }
            }
            finally
            {
                // put the user's own shared parameter file back
                try { app.SharedParametersFilename = old ?? ""; } catch (Exception) { /* could not be put back */ }
            }
            return results;
        }

        public const string RodBottom = "KH Rod Bottom", RodTop = "KH Rod Top";

        static string RodFamilyName(double d) => "KH_Rod_M" + d.ToString("0.#", CultureInfo.InvariantCulture);

        static bool IsFixed(string coord) =>
            coord == null || double.TryParse(coord.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out _);

        // ------------------------------------------------------------ one family

        sealed class Builder
        {
            readonly Application _app;
            readonly JObject _r, _lib;
            readonly Dictionary<string, ExternalDefinition> _shared;
            readonly Result _res;
            readonly Dictionary<double, string> _rodFiles, _rodErrors;
            readonly Dictionary<double, FamilySymbol> _rodSymbols = new Dictionary<double, FamilySymbol>();
            Document _doc;
            FamilyManager _fm;
            View _plan, _front, _side;
            ReferencePlane _centerX, _centerY;
            SketchPlane _skZ, _skY;
            readonly Dictionary<string, FamilyParameter> _derived = new Dictionary<string, FamilyParameter>();
            readonly Dictionary<string, ReferencePlane> _planes = new Dictionary<string, ReferencePlane>();
            readonly Dictionary<string, ElementId> _materials = new Dictionary<string, ElementId>();
            readonly Dictionary<string, FamilyParameter> _visibleBy = new Dictionary<string, FamilyParameter>();
            bool _clamp;
            int _n;

            public Builder(Application app, JObject r, JObject lib, Dictionary<string, ExternalDefinition> shared, Result res,
                           Dictionary<double, string> rodFiles, Dictionary<double, string> rodErrors)
            {
                _app = app; _r = r; _lib = lib; _shared = shared; _res = res; _rodFiles = rodFiles; _rodErrors = rodErrors;
            }

            /// <summary>The nested round rod: a circle at the origin extruded from KH Rod Bottom up to KH Rod Top.</summary>
            public static void BuildRod(Application app, string template, string path, double dMm)
            {
                var doc = app.NewFamilyDocument(template);
                try
                {
                    using (var t = new Transaction(doc, "KH rod"))
                    {
                        t.Start();
                        var units = doc.GetUnits();
                        units.SetFormatOptions(SpecTypeId.Length, new FormatOptions(UnitTypeId.Millimeters));
                        doc.SetUnits(units);
                        var cat = Category.GetCategory(doc, BuiltInCategory.OST_GenericModel);
                        if (cat != null && doc.OwnerFamily.FamilyCategory?.Id != cat.Id) doc.OwnerFamily.FamilyCategory = cat;
                        var fm = doc.FamilyManager;
                        if (fm.CurrentType == null) fm.NewType("Standard");
                        var bottom = fm.AddParameter(RodBottom, GroupTypeId.Constraints, SpecTypeId.Length, true);
                        var top = fm.AddParameter(RodTop, GroupTypeId.Constraints, SpecTypeId.Length, true);
                        fm.Set(bottom, 0.0);
                        fm.Set(top, Ft(500));
                        var size = fm.AddParameter("KH Rod Size", GroupTypeId.IdentityData, SpecTypeId.String.Text, false);
                        fm.Set(size, "M" + N(dMm));
                        var sk = SketchPlane.Create(doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
                        var caa = new CurveArrArray();
                        caa.Append(Loop(Circle(XYZ.Zero, Ft(dMm) / 2, XYZ.BasisX, XYZ.BasisY)));
                        var e = doc.FamilyCreate.NewExtrusion(true, caa, sk, Ft(500));
                        e.StartOffset = 0;
                        e.EndOffset = Ft(500);
                        fm.AssociateElementParameterToFamilyParameter(e.get_Parameter(BuiltInParameter.EXTRUSION_START_PARAM), bottom);
                        fm.AssociateElementParameterToFamilyParameter(e.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM), top);
                        var matId = Material.Create(doc, "KH Support Steel");
                        var m = (Material)doc.GetElement(matId);
                        m.Color = Colors["steel"];
                        m.SurfaceForegroundPatternColor = Colors["steel"];
                        e.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM)?.Set(matId);
                        t.Commit();
                    }
                    doc.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1 });
                }
                finally
                {
                    doc.Close(false);
                }
            }

            static double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
            static double Mm(double ft) => UnitUtils.ConvertFromInternalUnits(ft, UnitTypeId.Millimeters);
            static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

            public void Build(string template, string path)
            {
                _doc = _app.NewFamilyDocument(template);
                try
                {
                    using (var t = new Transaction(_doc, "KH support family"))
                    {
                        t.Start();
                        Setup();
                        Parameters();
                        _doc.Regenerate();
                        // clamp rings last: a ring drawn before a box is aligned to its reference plane can be caught by
                        // that alignment (an ear overlapping the ring at the default size), and the ring sketch then
                        // stretches with the size (DT-11: a 500 mm duct got a 685 mm ring)
                        var parts = _r["parts"].Children<JObject>().ToList();
                        foreach (var part in parts.Where(q => (string)q["shape"] != "ring")) Part(part);
                        foreach (var part in parts.Where(q => (string)q["shape"] == "ring")) Part(part);
                        t.Commit();
                    }
                    foreach (var (half, hold) in _holds)
                    {
                        var collector = new Collector();
                        using (var t = new Transaction(_doc, "KH clamp ring"))
                        {
                            var opts = t.GetFailureHandlingOptions();
                            opts.SetFailuresPreprocessor(collector);
                            t.SetFailureHandlingOptions(opts);
                            t.Start();
                            try { hold(); }
                            catch (Exception ex) { collector.Errors.Add(ex.Message); }
                            if (collector.Errors.Count > 0 && t.GetStatus() == TransactionStatus.Started) t.RollBack();
                            else t.Commit();
                        }
                        if (collector.Errors.Count > 0)
                            _res.Warnings.Add($"clamp ring ({half}) does not follow KH Clamp Size: " + string.Join("; ", collector.Errors.Distinct().Take(2)));
                    }
                    Flex();
                    _doc.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = true, MaximumBackups = 1 });
                }
                finally
                {
                    _doc.Close(false);
                }
            }

            void Setup()
            {
                var units = _doc.GetUnits();
                units.SetFormatOptions(SpecTypeId.Length, new FormatOptions(UnitTypeId.Millimeters));
                _doc.SetUnits(units);
                var cat = Category.GetCategory(_doc, BuiltInCategory.OST_GenericModel);
                if (cat != null && _doc.OwnerFamily.FamilyCategory?.Id != cat.Id) _doc.OwnerFamily.FamilyCategory = cat;
                _fm = _doc.FamilyManager;
                if (_fm.CurrentType == null) _fm.NewType("Standard");

                var views = new FilteredElementCollector(_doc).OfClass(typeof(View)).Cast<View>().Where(v => !v.IsTemplate).ToList();
                _plan = views.OfType<ViewPlan>().FirstOrDefault(v => v.ViewType == ViewType.FloorPlan)
                        ?? throw new CommandException("The template has no floor plan view.");
                var elevations = views.Where(v => v.ViewType == ViewType.Elevation).ToList();
                _front = elevations.FirstOrDefault(v => Math.Abs(v.ViewDirection.Y) > 0.99) ?? _plan;
                _side = elevations.FirstOrDefault(v => Math.Abs(v.ViewDirection.X) > 0.99) ?? _plan;

                var planes = new FilteredElementCollector(_doc).OfClass(typeof(ReferencePlane)).Cast<ReferencePlane>().ToList();
                _centerX = planes.FirstOrDefault(p => Math.Abs(p.Normal.X) > 0.999 && Math.Abs(p.BubbleEnd.X) < 1e-6) ?? NewPlane('x', 0);
                _centerY = planes.FirstOrDefault(p => Math.Abs(p.Normal.Y) > 0.999 && Math.Abs(p.BubbleEnd.Y) < 1e-6) ?? NewPlane('y', 0);

                _skZ = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisZ, XYZ.Zero));
                _skY = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisY, XYZ.Zero));

                foreach (var kv in Colors)
                {
                    var name = "KH Support " + char.ToUpperInvariant(kv.Key[0]) + kv.Key.Substring(1);
                    var id = Material.Create(_doc, name);
                    var m = (Material)_doc.GetElement(id);
                    m.Color = kv.Value;
                    m.SurfaceForegroundPatternColor = kv.Value;
                    _materials[kv.Key] = id;
                }
            }

            // ---------------------------------------------------- parameters

            FamilyParameter Shared(string name, bool instance, ForgeTypeId group)
            {
                var existing = _fm.get_Parameter(name);
                if (existing != null) return existing;
                return _fm.AddParameter(_shared[name], group, instance);
            }

            void Parameters()
            {
                foreach (var p in ((JObject)_r["params"]).Properties())
                {
                    var fp = Shared(p.Name, true, GroupTypeId.Geometry);
                    _fm.Set(fp, Ft((double)p.Value));
                }
                // whole numbers (KH Tiers: how many channels of a multi-tier trapeze are shown)
                foreach (var p in ((JObject)_r["ints"] ?? new JObject()).Properties())
                {
                    var fp = Shared(p.Name, true, GroupTypeId.Geometry);
                    _fm.Set(fp, (int)p.Value);
                }
                var texts = new Dictionary<string, string>
                {
                    { "KH Code", (string)_r["code"] },
                    { "KH Description", (string)_r["title"] + ". " + (string)_r["description"] },
                    { "KH Mount", (string)_r["mount"] },
                    { RecipeParam, RecipeHash(_r, _lib) },
                };
                foreach (var p in ((JObject)_r["texts"] ?? new JObject()).Properties()) texts[p.Name] = (string)p.Value;
                foreach (var kv in texts)
                {
                    var fp = Shared(kv.Key, false, GroupTypeId.IdentityData);
                    _fm.Set(fp, kv.Value);
                }
                // R-13: the run data, filled per support by the placement (KH_Product: the product range that fits the run)
                foreach (var (name, kind) in RunParams)
                {
                    var rp = Shared(name, true, GroupTypeId.IdentityData);
                    if (kind == "text") _fm.Set(rp, "");
                }
                if (_r["clamp"] is JObject clamp)
                {
                    var source = (string)clamp["source"];
                    // KH Clamp Size = the service OD itself; each clamp ring is one ring whose radii and centre are held
                    // by labelled dimensions (no fixed rings per size)
                    _clamp = true;
                    var fp = Shared("KH Clamp Size", true, GroupTypeId.Geometry);
                    Formula(fp, source);
                }
            }

            /// <summary>Set a formula; if Revit refuses the ' mm' units in it, try plain numbers (the family is in mm).</summary>
            void Formula(FamilyParameter fp, string formula)
            {
                try { _fm.SetFormula(fp, formula); }
                catch (Exception)
                {
                    var plain = Regex.Replace(formula, @"(\d)\s*mm\b", "$1");
                    _fm.SetFormula(fp, plain);
                }
            }

            static (int Sign, string Core) SplitSign(string coord)
            {
                var s = coord.Trim();
                if (!s.StartsWith("-")) return (1, s);
                var core = s.Substring(1).Trim();
                if (core.StartsWith("(") && core.EndsWith(")") && Balanced(core.Substring(1, core.Length - 2)))
                    core = core.Substring(1, core.Length - 2).Trim();
                return (-1, core);
            }

            static bool Balanced(string s)
            {
                var depth = 0;
                foreach (var c in s)
                {
                    if (c == '(') depth++;
                    if (c == ')') depth--;
                    if (depth < 0) return false;
                }
                return depth == 0;
            }

            static bool IsNumber(string s, out double v) =>
                double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

            /// <summary>The family parameter holding a formula (one per distinct formula).</summary>
            FamilyParameter Derived(string formula, char axis)
            {
                var existing = _fm.get_Parameter(formula);
                if (existing != null) return existing;
                if (_derived.TryGetValue(formula, out var fp)) return fp;
                fp = _fm.AddParameter($"kh_{axis}{++_n:00}", GroupTypeId.Constraints, SpecTypeId.Length, true);
                Formula(fp, formula);
                _derived[formula] = fp;
                return fp;
            }

            double Value(FamilyParameter fp)
            {
                _doc.Regenerate();
                return _fm.CurrentType.AsDouble(fp) ?? 0;
            }

            /// <summary>A coordinate: its value now (ft) and, when it follows a parameter, that parameter.</summary>
            (double Ft, int Sign, FamilyParameter Param) Coord(string coord, char axis)
            {
                if (IsNumber(coord, out var v)) return (Ft(v), 1, null);
                if (axis == 'z')
                {
                    var p = _fm.get_Parameter(coord.Trim()) ?? Derived(coord.Trim(), 'z');
                    return (Value(p), 1, p);
                }
                var (sign, core) = SplitSign(coord);
                var fp = Derived(core, axis);
                return (sign * Value(fp), sign, fp);
            }

            // ---------------------------------------------------- reference planes

            ReferencePlane NewPlane(char axis, double at)
            {
                var a = axis == 'x'
                    ? new[] { new XYZ(at, -3, 0), new XYZ(at, 3, 0) }
                    : new[] { new XYZ(-3, at, 0), new XYZ(3, at, 0) };
                var rp = _doc.FamilyCreate.NewReferencePlane(a[0], a[1], XYZ.BasisZ, _plan);
                _doc.Regenerate();   // a new plane has no geometric reference until the document is regenerated
                return rp;
            }

            /// <summary>A reference plane at sign x distance-parameter from the centre plane, held by a labelled dimension.</summary>
            ReferencePlane PlaneFor(char axis, int sign, FamilyParameter fp, double at)
            {
                var key = axis + (sign > 0 ? "+" : "-") + fp.Definition.Name;
                if (_planes.TryGetValue(key, out var rp)) return rp;
                if (Math.Abs(at) < Ft(0.5)) throw new CommandException($"{fp.Definition.Name} is 0 at the default values");
                rp = NewPlane(axis, at);
                rp.Name = "KH " + key;
                var center = axis == 'x' ? _centerX : _centerY;
                var off = -1.5 - 0.15 * _planes.Count;
                var line = axis == 'x'
                    ? Line.CreateBound(new XYZ(0, off, 0), new XYZ(at, off, 0))
                    : Line.CreateBound(new XYZ(off, 0, 0), new XYZ(off, at, 0));
                var refs = new ReferenceArray();
                refs.Append(center.GetReference());
                refs.Append(rp.GetReference());
                Dimension dim = null;
                Exception last = null;
                foreach (var view in new[] { _plan, axis == 'x' ? _front : _side }.Distinct())
                {
                    try { dim = _doc.FamilyCreate.NewDimension(view, line, refs); break; }
                    catch (Exception ex) { last = ex; }
                }
                if (dim == null) throw new CommandException($"cannot dimension plane {rp.Name}: {last?.Message}");
                _doc.Regenerate();
                dim.FamilyLabel = fp;
                _planes[key] = rp;
                return rp;
            }

            // ---------------------------------------------------- parts

            void Part(JObject part)
            {
                switch ((string)part["shape"])
                {
                    case "box": Box(part); break;
                    case "ring": Ring(part); break;
                    case "cyl": Cylinder(part); break;
                    case "strut": Strut(part); break;
                    case "brace": Brace(part); break;
                    case "rod": Rod(part); break;
                    default: throw new CommandException("Unknown shape " + part["shape"]);
                }
            }

            void Finish(Extrusion e, JObject part)
            {
                var mat = (string)part["mat"] ?? "steel";
                if (_materials.TryGetValue(mat, out var id)) e.get_Parameter(BuiltInParameter.MATERIAL_ID_PARAM)?.Set(id);
                // shown only when a Yes/No formula holds (e.g. "KH Tiers > 1": the second channel of a multi-tier trapeze)
                if (part["visible"] is JValue v && v.Type == JTokenType.String)
                {
                    var formula = (string)v;
                    if (!_visibleBy.TryGetValue(formula, out var fp))
                    {
                        fp = _fm.AddParameter($"kh_show_{_visibleBy.Count + 1:00}", GroupTypeId.Graphics, SpecTypeId.Boolean.YesNo, true);
                        Formula(fp, formula);
                        _visibleBy[formula] = fp;
                    }
                    _fm.AssociateElementParameterToFamilyParameter(e.get_Parameter(BuiltInParameter.IS_VISIBLE_PARAM), fp);
                }
            }

            /// <summary>Extrusion start / end: set now, and follow their parameters.</summary>
            void Extent(Extrusion e, (double Ft, int Sign, FamilyParameter Param) from, (double Ft, int Sign, FamilyParameter Param) to)
            {
                // never let start and end cross while moving them
                if (to.Ft > e.StartOffset) { e.EndOffset = to.Ft; e.StartOffset = from.Ft; }
                else { e.StartOffset = from.Ft; e.EndOffset = to.Ft; }
                if (from.Param != null) _fm.AssociateElementParameterToFamilyParameter(e.get_Parameter(BuiltInParameter.EXTRUSION_START_PARAM), from.Param);
                if (to.Param != null) _fm.AssociateElementParameterToFamilyParameter(e.get_Parameter(BuiltInParameter.EXTRUSION_END_PARAM), to.Param);
            }

            static CurveArray Polygon(params XYZ[] pts)
            {
                var ca = new CurveArray();
                for (var i = 0; i < pts.Length; i++) ca.Append(Line.CreateBound(pts[i], pts[(i + 1) % pts.Length]));
                return ca;
            }

            void Box(JObject part)
            {
                var x = ((JArray)part["x"]).Select(t => Coord((string)t, 'x')).ToArray();
                var y = ((JArray)part["y"]).Select(t => Coord((string)t, 'y')).ToArray();
                var z = ((JArray)part["z"]).Select(t => Coord((string)t, 'z')).ToArray();
                var caa = new CurveArrArray();
                caa.Append(Polygon(new XYZ(x[0].Ft, y[0].Ft, 0), new XYZ(x[1].Ft, y[0].Ft, 0), new XYZ(x[1].Ft, y[1].Ft, 0), new XYZ(x[0].Ft, y[1].Ft, 0)));
                var e = _doc.FamilyCreate.NewExtrusion(true, caa, _skZ, Math.Max(z[1].Ft - z[0].Ft, Ft(1)));
                Extent(e, z[0], z[1]);
                Finish(e, part);
                _doc.Regenerate();
                foreach (var (c, axis, normal) in new[] { (x[0], 'x', -1), (x[1], 'x', 1), (y[0], 'y', -1), (y[1], 'y', 1) })
                {
                    if (c.Param == null) continue;
                    try
                    {
                        var plane = PlaneFor(axis, c.Sign, c.Param, c.Ft);
                        Align(e, plane, axis, normal, c.Ft);
                    }
                    catch (Exception ex)
                    {
                        _res.Warnings.Add($"{axis} face at {N(Mm(c.Ft))} mm does not follow {c.Param.Definition.Name}: {ex.Message}");
                    }
                }
            }

            void Align(Extrusion e, ReferencePlane plane, char axis, int normal, double at)
            {
                var face = Faces(e).FirstOrDefault(f =>
                {
                    var n = f.FaceNormal;
                    var on = axis == 'x' ? n.X : n.Y;
                    var pos = axis == 'x' ? f.Origin.X : f.Origin.Y;
                    return Math.Abs(on - normal) < 1e-6 && Math.Abs(pos - at) < 1e-6;
                });
                // only a face of this extrusion: never lock another element that touches it
                if (face?.Reference != null && face.Reference.ElementId != e.Id) face = null;
                if (face?.Reference == null)
                {
                    _res.Warnings.Add($"{axis} face at {N(Mm(at))} mm not found: it will not follow {plane.Name}");
                    return;
                }
                Exception last = null;
                foreach (var view in axis == 'x' ? new[] { _front, _plan } : new[] { _side, _plan })
                {
                    try
                    {
                        var a = _doc.FamilyCreate.NewAlignment(view, plane.GetReference(), face.Reference);
                        a.IsLocked = true;
                        return;
                    }
                    catch (Exception ex) { last = ex; }
                }
                _res.Warnings.Add($"cannot lock the {axis} face at {N(Mm(at))} mm to {plane.Name}: {last?.Message}");
            }

            IEnumerable<PlanarFace> Faces(Element e)
            {
                var geo = e.get_Geometry(new Options { ComputeReferences = true, IncludeNonVisibleObjects = true });
                if (geo == null) yield break;
                foreach (var o in geo)
                    if (o is Solid s)
                        foreach (Face f in s.Faces)
                            if (f is PlanarFace pf) yield return pf;
            }

            static IEnumerable<Curve> Circle(XYZ c, double r, XYZ ax, XYZ ay)
            {
                yield return Arc.Create(c, r, 0, Math.PI, ax, ay);
                yield return Arc.Create(c, r, Math.PI, 2 * Math.PI, ax, ay);
            }

            static CurveArray Loop(IEnumerable<Curve> curves)
            {
                var ca = new CurveArray();
                foreach (var c in curves) ca.Append(c);
                return ca;
            }

            /// <summary>
            /// One clamp ring: outer and inner arcs drawn at the default size, then held by labelled dimensions in its
            /// sketch. Each arc end sits at a fixed angle on its circle: its distance from the centre plane is
            /// r x |cos a| and from the axis plane r x |sin a| (r = KH Clamp Size / 2 + gap (+ t)), and each arc has a
            /// labelled radius. No end lies on the centre line and no arc is a half circle (both make the sketch
            /// over-constrained). A ring that sits on the origin has its axis plane held at KH Clamp Size / 2 + z0.
            /// </summary>
            void Ring(JObject part)
            {
                if (!_clamp) throw new CommandException("ring without clamp");
                var t = (double)part["t"];
                var gap = (double?)part["gap"] ?? 0;
                var vertical = (string)part["axis"] == "z";
                var half = (string)part["part"] ?? "full";
                var ext = vertical
                    ? ((JArray)part["z"]).Select(c => Coord((string)c, 'z')).ToArray()
                    : ((JArray)part["y"]).Select(c => Coord((string)c, 'z')).ToArray();   // along Y: start / end like Z
                var z0 = (double?)part["z0"] ?? 0;
                var onOrigin = !vertical && (string)part["center"] != "origin";
                var kIn = $"KH Clamp Size / 2 + {N(gap)} mm";
                var kOut = $"KH Clamp Size / 2 + {N(gap + t)} mm";
                var ri = Derived(kIn, 'r');
                var ro = Derived(kOut, 'r');
                var riFt = Value(ri);
                var roFt = Value(ro);
                XYZ center, ax, ay;
                SketchPlane sk;
                ReferencePlane axis;
                if (vertical) { center = XYZ.Zero; ax = XYZ.BasisX; ay = XYZ.BasisY; sk = _skZ; axis = _centerY; }
                else
                {
                    var czFt = onOrigin ? Value(Derived($"KH Clamp Size / 2 + {N(z0)} mm", 'c')) : Ft(z0);
                    center = new XYZ(0, 0, czFt);
                    ax = XYZ.BasisX; ay = XYZ.BasisZ; sk = _skY;
                    axis = AxisPlane(onOrigin ? Derived($"KH Clamp Size / 2 + {N(z0)} mm", 'c') : null, czFt);
                }
                // arc ends (degrees): never on the centre line (sin or cos = 0), no arc of 180 degrees
                var full = half == "full";
                // ends where cos and sin are exact short decimals (3-4-5 and 7-24-25 triangles), so the labelled
                // distances r x |cos| and r x |sin| agree exactly with the labelled radius at every size
                double Deg(double c, double sn) => Math.Atan2(sn, c) * 180 / Math.PI;
                var angles = full
                    ? new[] { Deg(0.6, 0.8), Deg(-0.8, 0.6), Deg(0.28, -0.96) + 360, Deg(0.6, 0.8) + 360 }
                    // a half ring runs to 4.35 degrees off the axis line (sin 0.07584 = 237 / 3125, exact in six
                    // decimals: Revit keeps six in a formula), where the ears are
                    : half == "top"
                        ? new[] { Deg(0.99712, 0.07584), Deg(0.6, 0.8), Deg(-0.99712, 0.07584) }
                        : new[] { Deg(-0.99712, -0.07584) + 360, Deg(0.6, -0.8) + 360, Deg(0.99712, -0.07584) + 360 };
                Curve[] Arcs(double r) => angles.Zip(angles.Skip(1), (a0, a1) =>
                    (Curve)Arc.Create(center, r, a0 * Math.PI / 180, a1 * Math.PI / 180, ax, ay)).ToArray();
                var outer = Arcs(roFt);
                var inner = Arcs(riFt);
                var caa = new CurveArrArray();
                if (full)
                {
                    caa.Append(Loop(outer));
                    caa.Append(Loop(inner));
                }
                else
                {
                    var o0 = outer[0].GetEndPoint(0);
                    var o1 = outer[outer.Length - 1].GetEndPoint(1);
                    var i0 = inner[0].GetEndPoint(0);
                    var i1 = inner[inner.Length - 1].GetEndPoint(1);
                    var loop = new List<Curve>(outer) { Line.CreateBound(o1, i1) };
                    loop.AddRange(Enumerable.Reverse(inner).Select(c => c.CreateReversed()));
                    loop.Add(Line.CreateBound(i0, o0));
                    caa.Append(Loop(loop));
                }
                // the sketch plane normal is +Y for horizontal rings: the extrusion runs along +Y
                var e = _doc.FamilyCreate.NewExtrusion(true, caa, sk, Math.Max(ext[1].Ft - ext[0].Ft, Ft(1)));
                Extent(e, ext[0], ext[1]);
                Finish(e, part);
                _doc.Regenerate();
                // held in a transaction of its own after the family is built: a sketch Revit cannot solve is
                // rolled back (the ring stays at the default size, with a warning) instead of stopping the build
                _holds.Add((half, () => HoldRing(e, center, riFt, roFt, kIn, kOut, ri, ro, axis, vertical)));
            }

            /// <summary>Labelled dimensions on the ring's sketch arcs: each radius, each end from the centre and axis planes.</summary>
            void HoldRing(Extrusion e, XYZ center, double riFt, double roFt, string kIn, string kOut,
                          FamilyParameter ri, FamilyParameter ro, ReferencePlane axis, bool vertical)
            {
                var view = vertical ? _plan : _front;
                var arcs = new List<Arc>();
                foreach (CurveArray loop in e.Sketch.Profile)
                    foreach (Curve c in loop)
                        if (c is Arc arc) arcs.Add(arc);
                if (arcs.Count == 0) throw new CommandException("no arcs in the ring sketch");
                var done = new HashSet<string>();
                foreach (var arc in arcs)
                {
                    var isOuter = Math.Abs(arc.Radius - roFt) < Math.Abs(arc.Radius - riFt);
                    var k = isOuter ? kOut : kIn;
                    var mid = arc.Evaluate(0.5, true);
                    var rd = _doc.FamilyCreate.NewRadialDimension(view, arc.Reference, mid + (mid - center).Normalize() * Ft(30));
                    rd.FamilyLabel = isOuter ? ro : ri;
                    for (var i = 0; i < 2; i++)
                    {
                        var p = arc.GetEndPoint(i);
                        var u = (p.X - center.X) / arc.Radius;                                   // cos a
                        var w = vertical ? (p.Y - center.Y) / arc.Radius : (p.Z - center.Z) / arc.Radius;   // sin a
                        var key = (isOuter ? "o" : "i") + Math.Round(Math.Atan2(w, u) * 180 / Math.PI);
                        if (!done.Add(key)) continue;   // an end shared by two arcs is held once
                        var r = arc.GetEndPointReference(i);
                        var step = Ft(isOuter ? 70 : 45);
                        // across: from the centre plane
                        var rx = new ReferenceArray();
                        rx.Append(_centerX.GetReference());
                        rx.Append(r);
                        var offA = vertical ? new XYZ(0, Math.Sign(w) * step, 0) : new XYZ(0, 0, Math.Sign(w) * step);
                        var dx = _doc.FamilyCreate.NewDimension(view, Line.CreateBound(new XYZ(0, p.Y, p.Z) + offA, p + offA), rx);
                        dx.FamilyLabel = Derived($"({k}) * {Exact(u)}", 'r');
                        // up / along: from the axis plane
                        var ry = new ReferenceArray();
                        ry.Append(axis.GetReference());
                        ry.Append(r);
                        var offB = new XYZ(Math.Sign(u) * step, 0, 0);
                        var foot = vertical ? new XYZ(p.X, center.Y, p.Z) : new XYZ(p.X, p.Y, center.Z);
                        var dy = _doc.FamilyCreate.NewDimension(view, Line.CreateBound(foot + offB, p + offB), ry);
                        dy.FamilyLabel = Derived($"({k}) * {Exact(w)}", 'r');
                    }
                }
                _doc.Regenerate();
            }

            /// <summary>|cos| or |sin| of a ring end: one of the exact values the ends are placed at.</summary>
            static string Exact(double v)
            {
                var a = Math.Abs(v);
                // only exact values: Revit rounds a formula's numbers to six decimals, and the labelled distances must
                // agree exactly with the labelled radius
                var exact = new[] { 0.07584, 0.28, 0.6, 0.8, 0.96, 0.99712 }.OrderBy(x => Math.Abs(x - a)).First();
                if (Math.Abs(exact - a) > 1e-9) throw new CommandException($"ring end off its angle ({a})");
                return exact.ToString("0.######", CultureInfo.InvariantCulture);
            }

            readonly List<(string Half, Action Hold)> _holds = new List<(string, Action)>();
            readonly Dictionary<string, ReferencePlane> _axes = new Dictionary<string, ReferencePlane>();

            /// <summary>A horizontal reference plane at the ring axis: held at cz above the origin when it follows the size.</summary>
            ReferencePlane AxisPlane(FamilyParameter cz, double czFt)
            {
                var key = cz?.Definition.Name ?? N(Mm(czFt));
                if (_axes.TryGetValue(key, out var rp)) return rp;
                rp = _doc.FamilyCreate.NewReferencePlane(new XYZ(-3, 0, czFt), new XYZ(3, 0, czFt), XYZ.BasisY, _front);
                rp.Name = "KH Axis " + _axes.Count;
                _doc.Regenerate();
                if (cz != null)
                {
                    var level = new FilteredElementCollector(_doc).OfClass(typeof(Level)).Cast<Level>()
                        .FirstOrDefault(l => Math.Abs(l.Elevation) < 1e-6);
                    var floor = level?.GetPlaneReference()
                                ?? throw new CommandException("no level at Z = 0 to hold the ring axis");
                    var refs = new ReferenceArray();
                    refs.Append(floor);
                    refs.Append(rp.GetReference());
                    var x = -2.0 - 0.2 * _axes.Count;
                    var dim = _doc.FamilyCreate.NewDimension(_front, Line.CreateBound(new XYZ(x, 0, 0), new XYZ(x, 0, czFt)), refs);
                    _doc.Regenerate();
                    dim.FamilyLabel = cz;
                }
                _axes[key] = rp;
                return rp;
            }

            /// <summary>A round rod, vertical from z[0] to z[1].</summary>
            void Rod(JObject part)
            {
                var d = (double?)part["d"] ?? 10;
                var x = Coord((string)part["x"], 'x');
                var y = Coord((string)part["y"], 'y');
                var z = ((JArray)part["z"]).Select(c => Coord((string)c, 'z')).ToArray();
                var symbol = x.Param == null && y.Param == null ? null : RodSymbol(d);
                if (symbol == null)
                {
                    // fixed centre (or no nested rod family): a circle extruded up from Z = 0
                    var caa = new CurveArrArray();
                    caa.Append(Loop(Circle(new XYZ(x.Ft, y.Ft, 0), Ft(d) / 2, XYZ.BasisX, XYZ.BasisY)));
                    var e = _doc.FamilyCreate.NewExtrusion(true, caa, _skZ, Math.Max(z[1].Ft - z[0].Ft, Ft(1)));
                    Extent(e, z[0], z[1]);
                    Finish(e, part);
                    return;
                }
                var inst = _doc.FamilyCreate.NewFamilyInstance(new XYZ(x.Ft, y.Ft, 0), symbol, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                _doc.Regenerate();
                var pb = inst.LookupParameter(RodBottom) ?? throw new CommandException("the nested rod has no " + RodBottom);
                var pt = inst.LookupParameter(RodTop) ?? throw new CommandException("the nested rod has no " + RodTop);
                void SetEnd(Parameter p, (double Ft, int Sign, FamilyParameter Param) c)
                {
                    if (c.Param != null) _fm.AssociateElementParameterToFamilyParameter(p, c.Param);
                    else p.Set(c.Ft);
                }
                // never let bottom and top cross while setting them
                if (z[1].Ft > pb.AsDouble()) { SetEnd(pt, z[1]); SetEnd(pb, z[0]); }
                else { SetEnd(pb, z[0]); SetEnd(pt, z[1]); }
                _doc.Regenerate();
                foreach (var (c, axis) in new[] { (x, 'x'), (y, 'y') })
                {
                    if (c.Param == null) continue;
                    try
                    {
                        var plane = PlaneFor(axis, c.Sign, c.Param, c.Ft);
                        AlignInstance(inst, plane, axis, c.Ft);
                    }
                    catch (Exception ex)
                    {
                        _res.Warnings.Add($"rod at {axis} = {N(Mm(c.Ft))} mm does not follow {c.Param.Definition.Name}: {ex.Message}");
                    }
                }
            }

            FamilySymbol RodSymbol(double d)
            {
                if (_rodSymbols.TryGetValue(d, out var s)) return s;
                s = null;
                if (_rodFiles.TryGetValue(d, out var path))
                {
                    try
                    {
                        _doc.LoadFamily(path, out Family family);
                        if (family != null)
                        {
                            s = family.GetFamilySymbolIds().Select(id => _doc.GetElement(id)).OfType<FamilySymbol>().FirstOrDefault();
                            if (s != null && !s.IsActive) s.Activate();
                            _doc.Regenerate();
                        }
                    }
                    catch (Exception ex) { _res.Warnings.Add($"cannot load the nested rod {Path.GetFileName(path)}: {ex.Message}"); }
                }
                else if (_rodErrors.TryGetValue(d, out var why))
                    _res.Warnings.Add($"the nested rod family could not be built ({why}); rods are round but do not follow the width");
                _rodSymbols[d] = s;
                return s;
            }

            /// <summary>Align and lock the nested family's centre plane (Center Left/Right or Front/Back) to a reference plane.</summary>
            void AlignInstance(FamilyInstance inst, ReferencePlane plane, char axis, double at)
            {
                var type = axis == 'x' ? FamilyInstanceReferenceType.CenterLeftRight : FamilyInstanceReferenceType.CenterFrontBack;
                var r = inst.GetReferences(type).FirstOrDefault()
                        ?? throw new CommandException("the nested rod has no centre reference");
                Exception last = null;
                foreach (var view in new[] { _plan, axis == 'x' ? _front : _side }.Distinct())
                {
                    try
                    {
                        var a = _doc.FamilyCreate.NewAlignment(view, plane.GetReference(), r);
                        a.IsLocked = true;
                        return;
                    }
                    catch (Exception ex) { last = ex; }
                }
                throw new CommandException($"cannot lock it to {plane.Name}: {last?.Message}");
            }

            void Cylinder(JObject part)
            {
                if ((string)part["axis"] == "x")
                {
                    // along X: a circle in the YZ plane, extruded from x[0] to x[1] (they may follow parameters)
                    var cx = new XYZ(0, Ft((double)part["y"]), Ft((double)part["z"]));
                    var rx = Ft((double)part["r"]);
                    var xs = ((JArray)part["x"]).Select(t => Coord((string)t, 'z')).ToArray();
                    var skX = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(XYZ.BasisX, XYZ.Zero));
                    var cax = new CurveArrArray();
                    cax.Append(Loop(Circle(cx, rx, XYZ.BasisY, XYZ.BasisZ)));
                    var ex = _doc.FamilyCreate.NewExtrusion(true, cax, skX, Math.Max(xs[1].Ft - xs[0].Ft, Ft(1)));
                    Extent(ex, xs[0], xs[1]);
                    Finish(ex, part);
                    return;
                }
                var c = new XYZ(Ft((double)part["x"]), 0, Ft((double)part["z"]));
                var r = Ft((double)part["r"]);
                var y = ((JArray)part["y"]).Select(t => Coord((string)t, 'z')).ToArray();
                var caa = new CurveArrArray();
                caa.Append(Loop(Circle(c, r, XYZ.BasisX, XYZ.BasisZ)));
                var e = _doc.FamilyCreate.NewExtrusion(true, caa, _skY, Math.Max(y[1].Ft - y[0].Ft, Ft(1)));
                Extent(e, y[0], y[1]);
                Finish(e, part);
            }

            /// <summary>A straight member between two fixed points in the XZ plane, extruded along Y.</summary>
            void Strut(JObject part)
            {
                var pts = ((JArray)part["pts"]).Select(p => new XYZ(Ft((double)p[0]), 0, Ft((double)p[1]))).ToArray();
                var a = Ft((double)part["a"]) / 2;
                var dir = (pts[1] - pts[0]).Normalize();
                var n = new XYZ(-dir.Z, 0, dir.X) * a;
                var caa = new CurveArrArray();
                caa.Append(Polygon(pts[0] + n, pts[1] + n, pts[1] - n, pts[0] - n));
                var y = ((JArray)part["y"]).Select(t => Coord((string)t, 'z')).ToArray();
                var e = _doc.FamilyCreate.NewExtrusion(true, caa, _skY, Math.Max(y[1].Ft - y[0].Ft, Ft(1)));
                Extent(e, y[0], y[1]);
                Finish(e, part);
            }

            /// <summary>A member along a fixed direction from a fixed point; its start / end along it follow parameters.</summary>
            void Brace(JObject part)
            {
                var o = new XYZ(Ft((double)part["origin"][0]), Ft((double)part["origin"][1]), Ft((double)part["origin"][2]));
                var dir = new XYZ((double)part["dir"][0], (double)part["dir"][1], (double)part["dir"][2]).Normalize();
                var u = (Math.Abs(dir.Z) < 0.9 ? XYZ.BasisZ : XYZ.BasisX).CrossProduct(dir).Normalize();
                var v = dir.CrossProduct(u).Normalize();
                var a = Ft((double)part["a"]) / 2;
                var sk = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(dir, o));
                var caa = new CurveArrArray();
                caa.Append(Polygon(o + u * a + v * a, o - u * a + v * a, o - u * a - v * a, o + u * a - v * a));
                var s = ((JArray)part["s"]).Select(t => Coord((string)t, 'z')).ToArray();
                var e = _doc.FamilyCreate.NewExtrusion(true, caa, sk, Math.Max(s[1].Ft - s[0].Ft, Ft(1)));
                Extent(e, s[0], s[1]);
                Finish(e, part);
            }

            // ---------------------------------------------------- flex test

            sealed class Collector : IFailuresPreprocessor
            {
                public readonly List<string> Errors = new List<string>();

                public FailureProcessingResult PreprocessFailures(FailuresAccessor fa)
                {
                    var error = false;
                    foreach (var m in fa.GetFailureMessages())
                    {
                        if (m.GetSeverity() == FailureSeverity.Warning) { fa.DeleteWarning(m); continue; }
                        error = true;
                        Errors.Add(m.GetDescriptionText());
                    }
                    return error ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue;
                }
            }

            /// <summary>Change each size parameter and check Revit can rebuild the family; then back to the defaults.</summary>
            void Flex()
            {
                foreach (var p in ((JObject)_r["params"]).Properties())
                {
                    var fp = _fm.get_Parameter(p.Name);
                    if (fp == null) continue;
                    var def = (double)p.Value;
                    var test = p.Name == "KH Service OD" && _clamp ? def * 1.6 : def * 1.4;
                    var collector = new Collector();
                    using (var t = new Transaction(_doc, "flex " + p.Name))
                    {
                        var opts = t.GetFailureHandlingOptions();
                        opts.SetFailuresPreprocessor(collector);
                        t.SetFailureHandlingOptions(opts);
                        t.Start();
                        try
                        {
                            _fm.Set(fp, Ft(test));
                            _doc.Regenerate();
                        }
                        catch (Exception ex) { collector.Errors.Add(ex.Message); }
                        t.Commit();
                    }
                    if (collector.Errors.Count > 0)
                        _res.Warnings.Add($"{p.Name} = {N(test)} mm: " + string.Join("; ", collector.Errors.Distinct().Take(2)));
                    using (var t = new Transaction(_doc, "back to default"))
                    {
                        var back = t.GetFailureHandlingOptions();
                        back.SetFailuresPreprocessor(new Collector());
                        t.SetFailureHandlingOptions(back);
                        t.Start();
                        _fm.Set(fp, Ft(def));
                        t.Commit();
                    }
                }
            }
        }

        // ------------------------------------------------------------ loading

        sealed class LoadOptions : IFamilyLoadOptions
        {
            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = true;
                return true;
            }

            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
            {
                source = FamilySource.Family;
                overwriteParameterValues = true;
                return true;
            }
        }

        /// <summary>Load the built families into the project (caller holds the transaction).</summary>
        public static void Load(Document doc, IEnumerable<Result> results)
        {
            foreach (var r in results.Where(r => r.Status != "failed"))
            {
                try
                {
                    if (!doc.LoadFamily(r.File, new LoadOptions(), out _)) r.Warnings.Add("already loaded and unchanged");
                }
                catch (Exception ex)
                {
                    r.Status = "built, not loaded";
                    r.Message = ex.Message;
                }
            }
        }

        /// <summary>The KH support family types loaded in the project, by KH Code.</summary>
        public static Dictionary<string, FamilySymbol> Loaded(Document doc)
        {
            var result = new Dictionary<string, FamilySymbol>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>())
            {
                var code = s.LookupParameter("KH Code")?.AsString();
                if (!string.IsNullOrEmpty(code) && !result.ContainsKey(code)) result[code] = s;
            }
            return result;
        }
    }
}
