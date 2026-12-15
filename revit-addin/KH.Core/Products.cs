using System;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>
    /// R-12: the catalogue item of a KH family for a run's design OD (OD + 2 x insulation). A clamping range must hold the
    /// OD ("range" tables: fischer FRSR / FRSM / FCH); a nominal size must be the next one up ("next": U-straps, U-bolts).
    /// No "next range up" fallback: no match is an Error and KH_Product is left empty.
    /// </summary>
    public static class Products
    {
        public sealed class Match
        {
            public bool HasTable;      // the family names a product table
            public string Table;
            public string Name;        // null = no catalogue item fits
            public double DesignOdMm;
            public bool Ok => !HasTable || Name != null;
        }

        public static Match For(JObject lib, string code, double designOdMm)
        {
            var m = new Match { DesignOdMm = designOdMm };
            var fam = lib?["families"]?.Children<JObject>().FirstOrDefault(f => string.Equals((string)f["code"], code, StringComparison.OrdinalIgnoreCase));
            var tableName = (string)fam?["product"];
            if (tableName == null || !(lib["products"]?[tableName] is JObject table)) return m;
            m.HasTable = true;
            m.Table = tableName;
            var range = (string)table["fit"] == "range";
            var items = ((JArray)table["items"]).Select(t => (Name: (string)t[0], Lo: (double)t[1], Hi: (double)t[2])).ToList();
            const double tol = 0.05;
            if (range)
                m.Name = items.FirstOrDefault(it => it.Lo - tol <= designOdMm && designOdMm <= it.Hi + tol).Name;
            else
                m.Name = items.OrderBy(it => it.Hi).FirstOrDefault(it => designOdMm <= it.Hi + tol).Name;
            return m;
        }
    }
}
