using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace KH.Revit.Util
{
    public static class RevitUtil
    {
        // Revit 2024+ uses 64-bit element ids.
        public static long Id(this ElementId id) => id.Value;
        public static ElementId ToId(long value) => new ElementId(value);

        /// <summary>
        /// Resolve "Walls", "OST_Walls", "Cable Trays" or "cable_trays" to a category of this document.
        /// </summary>
        public static Category ResolveCategory(Document doc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var key = name.Trim();
            var bicName = key.StartsWith("OST_", StringComparison.OrdinalIgnoreCase)
                ? key
                : "OST_" + key.Replace(" ", "").Replace("_", "");
            if (Enum.TryParse(bicName, true, out BuiltInCategory bic))
            {
                try
                {
                    var cat = Category.GetCategory(doc, bic);
                    if (cat != null) return cat;
                }
                catch (Exception)
                {
                    // not a real category in this document
                }
            }
            var plain = Normalise(key);
            foreach (Category c in doc.Settings.Categories)
                if (Normalise(c.Name) == plain) return c;
            return null;
        }

        static string Normalise(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

        public static IEnumerable<Category> ModelCategories(Document doc)
        {
            foreach (Category c in doc.Settings.Categories)
                if (c.CategoryType == CategoryType.Model && c.AllowsBoundParameters) yield return c;
        }

        /// <summary>Loaded Revit links of a host document.</summary>
        public static IEnumerable<(RevitLinkInstance Instance, Document Doc)> Links(Document host)
        {
            foreach (RevitLinkInstance link in new FilteredElementCollector(host).OfClass(typeof(RevitLinkInstance)))
            {
                var linkDoc = link.GetLinkDocument();
                if (linkDoc != null) yield return (link, linkDoc);
            }
        }

        public static string TypeName(Document doc, Element e) => doc.GetElement(e.GetTypeId())?.Name;

        public static string FamilyName(Document doc, Element e) =>
            (doc.GetElement(e.GetTypeId()) as ElementType)?.FamilyName;

        public static double? Metric(Element e, BuiltInParameter bip, ForgeTypeId unit)
        {
            var p = e.get_Parameter(bip);
            if (p == null || !p.HasValue || p.StorageType != StorageType.Double) return null;
            return Math.Round(UnitUtils.ConvertFromInternalUnits(p.AsDouble(), unit), 3);
        }

        public static object ParameterValue(Parameter p)
        {
            if (p == null || !p.HasValue) return null;
            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString();
                case StorageType.Integer: return p.AsValueString() ?? (object)p.AsInteger();
                case StorageType.Double: return p.AsValueString();
                case StorageType.ElementId: return p.AsValueString() ?? p.AsElementId().Id().ToString();
                default: return null;
            }
        }

        public static Parameter FindParameter(Document doc, Element e, string name)
        {
            return e.LookupParameter(name) ?? doc.GetElement(e.GetTypeId())?.LookupParameter(name);
        }
    }
}
