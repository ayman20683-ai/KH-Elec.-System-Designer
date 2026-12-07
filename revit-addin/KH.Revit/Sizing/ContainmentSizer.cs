using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using KH.Revit.Commands;

namespace KH.Revit.Sizing
{
    public sealed class CableEntry
    {
        public string Code;   // catalog code, or null when OdMm is given
        public double? OdMm;
        public int Qty = 1;
    }

    public sealed class CableLine
    {
        public string Label;
        public double OdMm;
        public int Qty;
        public double AreaMm2 => Math.PI * OdMm * OdMm / 4 * Qty;
    }

    public static class Systems
    {
        public const string Tray = "tray";
        public const string Trunking = "trunking";
        public const string Conduit = "conduit";
    }

    public sealed class SizeResult
    {
        public string System;               // tray | trunking | conduit
        public double WidthMm;              // tray / trunking
        public double DepthMm;              // tray depth or trunking height
        public double SizeMm;               // conduit trade size (nominal Ø)
        public double InsideDiameterMm;     // conduit
        public string Formation;            // tray only
        public string Method;               // tray only
        public double? FillPct;             // fill_ratio method, trunking, conduit
        public double? WidthUtilisationPct; // tray single_layer method
        public double FillLimitPct;
        public double SparePct;
        public int CableCount;
        public double TotalCableAreaMm2;
        public double SumOfDiametersMm;
        public double MaxOdMm;

        public string SizeText => System == Systems.Conduit
            ? "Ø" + SizeMm
            : WidthMm + " x " + DepthMm;

        public string Summary =>
            SizeText + " mm, " + (FillPct != null
                ? "fill " + FillPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "% (limit " + FillLimitPct + "%)"
                : "width used " + WidthUtilisationPct.Value.ToString("0.0", CultureInfo.InvariantCulture) + "%");
    }

    /// <summary>
    /// C# port of mcp-server/src/kh_elec_mcp/calculations.py (size_tray,
    /// size_trunking, size_conduit, parse_cable_list). Keep the two in step:
    /// the Python side has the tests.
    /// </summary>
    public static class ContainmentSizer
    {
        static readonly Regex QtyPrefix = new Regex(@"^\s*(?<qty>\d+)\s*[x×*]\s*(?<what>.+?)\s*$", RegexOptions.IgnoreCase);
        static readonly Regex QtySuffix = new Regex(@"^\s*(?<what>.+?)\s*(?:[x×*]\s*(?<qty>\d+))?\s*$", RegexOptions.IgnoreCase);
        static readonly Regex Od = new Regex(@"^(?:OD\s*)?(?<od>\d+(?:\.\d+)?)\s*(?:mm)?$", RegexOptions.IgnoreCase);

        /// <summary>"CU-XLPE-4C-95 x6; CU-XLPE-1C-240 x12; OD26.5 x3"</summary>
        public static List<CableEntry> Parse(string text)
        {
            var items = new List<CableEntry>();
            foreach (var raw in Regex.Split(NormaliseDigits(text ?? ""), @"[;,\n\r]+"))
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var m = QtyPrefix.Match(raw);
                if (!m.Success) m = QtySuffix.Match(raw);
                var what = m.Groups["what"].Value.Trim();
                var qty = m.Groups["qty"].Success ? int.Parse(m.Groups["qty"].Value, CultureInfo.InvariantCulture) : 1;
                var od = Od.Match(what);
                items.Add(od.Success
                    ? new CableEntry { OdMm = double.Parse(od.Groups["od"].Value, CultureInfo.InvariantCulture), Qty = qty }
                    : new CableEntry { Code = what, Qty = qty });
            }
            if (items.Count == 0) throw new CommandException("The cable list is empty.");
            return items;
        }

        /// <summary>Arabic-Indic digits (٠-٩, ۰-۹) and the Arabic decimal mark (٫) to ASCII.</summary>
        static string NormaliseDigits(string s)
        {
            var chars = s.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                var c = chars[i];
                if (c >= '\u0660' && c <= '\u0669') chars[i] = (char)('0' + (c - '\u0660'));
                else if (c >= '\u06F0' && c <= '\u06F9') chars[i] = (char)('0' + (c - '\u06F0'));
                else if (c == '\u066B') chars[i] = '.';
            }
            return new string(chars);
        }

        public static string Format(IEnumerable<CableEntry> items) =>
            string.Join("; ", items.Select(i =>
                (i.OdMm != null ? "OD" + i.OdMm.Value.ToString("0.##", CultureInfo.InvariantCulture) : i.Code) + " x" + i.Qty));

        public static List<CableLine> Resolve(IEnumerable<CableEntry> items)
        {
            var lines = new List<CableLine>();
            var i = 0;
            foreach (var item in items)
            {
                if (item.Qty < 1) throw new CommandException("Cable " + i + ": quantity must be at least 1.");
                if (item.OdMm != null)
                {
                    if (item.OdMm <= 0) throw new CommandException("Cable " + i + ": OD must be more than 0.");
                    lines.Add(new CableLine { Label = item.Code ?? "OD " + item.OdMm + " mm", OdMm = item.OdMm.Value, Qty = item.Qty });
                }
                else if (!string.IsNullOrWhiteSpace(item.Code))
                {
                    if (!Catalog.Cables.TryGetValue(item.Code.Trim(), out var cable))
                        throw new CommandException("Unknown cable code '" + item.Code + "'.");
                    lines.Add(new CableLine { Label = cable.Code, OdMm = cable.OdMm, Qty = item.Qty });
                }
                else throw new CommandException("Cable " + i + ": give a code or an OD.");
                i++;
            }
            if (lines.Count == 0) throw new CommandException("No cables given.");
            return lines;
        }

        /// <param name="formation">touching or spaced (spaced = one diameter gap, single layer)</param>
        /// <param name="method">fill_ratio or single_layer</param>
        /// <param name="fillLimit">fraction, e.g. 0.40</param>
        /// <param name="spare">fraction, e.g. 0.25</param>
        public static SizeResult SizeTray(IEnumerable<CableEntry> items, string formation = "touching",
                                      string method = "fill_ratio", double fillLimit = 0.40, double spare = 0.25)
        {
            if (!(fillLimit > 0 && fillLimit <= 1)) throw new CommandException("Fill limit must be between 0 and 1 (0.4 = 40%).");
            if (!(spare >= 0 && spare <= 1)) throw new CommandException("Spare must be between 0 and 1 (0.25 = 25%).");
            formation = (formation ?? "touching").ToLowerInvariant();
            method = (method ?? "fill_ratio").ToLowerInvariant();
            if (formation != "touching" && formation != "spaced") throw new CommandException("Formation must be 'touching' or 'spaced'.");
            if (method != "fill_ratio" && method != "single_layer") throw new CommandException("Method must be 'fill_ratio' or 'single_layer'.");
            if (formation == "spaced") method = "single_layer";

            var result = Summarise(items, Systems.Tray);
            result.Formation = formation; result.Method = method;
            result.FillLimitPct = fillLimit * 100; result.SparePct = spare * 100;
            var area = result.TotalCableAreaMm2; var sumOd = result.SumOfDiametersMm; var maxOd = result.MaxOdMm;

            if (method == "single_layer")
            {
                var reqW = sumOd * (formation == "spaced" ? 2.0 : 1.0) * (1 + spare);
                foreach (var (w, d) in Catalog.TraySizes.OrderBy(s => s.W).ThenBy(s => s.D))
                {
                    if (w >= reqW && d >= maxOd)
                    {
                        result.WidthMm = w; result.DepthMm = d;
                        result.WidthUtilisationPct = Math.Round(reqW / w * 100, 1);
                        return result;
                    }
                }
                throw new CommandException("No standard tray is wide enough (needs " + Math.Round(reqW) + " mm). Split the route.");
            }

            var reqArea = area * (1 + spare);
            foreach (var (w, d) in Catalog.TraySizes.OrderBy(s => s.W * s.D).ThenBy(s => s.W))
            {
                if (d >= maxOd && reqArea <= fillLimit * w * d)
                {
                    result.WidthMm = w; result.DepthMm = d;
                    result.FillPct = Math.Round(area / (w * d) * 100, 1);
                    return result;
                }
            }
            throw new CommandException("No standard tray is large enough. Split the cables over several trays.");
        }

        /// <summary>Rounded like the Python version so both give identical answers.</summary>
        static SizeResult Summarise(IEnumerable<CableEntry> items, string system)
        {
            var lines = Resolve(items);
            return new SizeResult
            {
                System = system,
                CableCount = lines.Sum(l => l.Qty),
                TotalCableAreaMm2 = Math.Round(lines.Sum(l => l.AreaMm2), 1),
                SumOfDiametersMm = Math.Round(lines.Sum(l => l.OdMm * l.Qty), 1),
                MaxOdMm = lines.Max(l => l.OdMm),
            };
        }

        /// <summary>Smallest standard trunking: cable area * (1+spare) &lt;= fillLimit * W * H.</summary>
        public static SizeResult SizeTrunking(IEnumerable<CableEntry> items, double fillLimit = 0.40, double spare = 0.0)
        {
            if (!(fillLimit > 0 && fillLimit <= 1)) throw new CommandException("Fill limit must be between 0 and 1 (0.4 = 40%).");
            if (!(spare >= 0 && spare <= 1)) throw new CommandException("Spare must be between 0 and 1 (0.25 = 25%).");
            var r = Summarise(items, Systems.Trunking);
            r.FillLimitPct = fillLimit * 100; r.SparePct = spare * 100;
            var req = r.TotalCableAreaMm2 * (1 + spare);
            foreach (var (w, h) in Catalog.TrunkingSizes.OrderBy(s => s.W * s.H).ThenBy(s => s.W))
            {
                if (Math.Min(w, h) >= r.MaxOdMm && req <= fillLimit * w * h)
                {
                    r.WidthMm = w; r.DepthMm = h;
                    r.FillPct = Math.Round(r.TotalCableAreaMm2 / (w * h) * 100, 1);
                    return r;
                }
            }
            throw new CommandException("No standard trunking is large enough.");
        }

        /// <summary>Conduit fill limit by cable count: 53% / 31% / 40% for 1 / 2 / 3+ cables.</summary>
        public static double ConduitFillLimit(int cableCount) => cableCount == 1 ? 0.53 : cableCount == 2 ? 0.31 : 0.40;

        public static SizeResult SizeConduit(IEnumerable<CableEntry> items)
        {
            var r = Summarise(items, Systems.Conduit);
            var limit = ConduitFillLimit(r.CableCount);
            r.FillLimitPct = limit * 100;
            foreach (var (size, id) in Catalog.ConduitSizes)
            {
                var inner = Math.PI * id * id / 4;
                if (id > r.MaxOdMm && r.TotalCableAreaMm2 <= limit * inner)
                {
                    r.SizeMm = size; r.InsideDiameterMm = id;
                    r.FillPct = Math.Round(r.TotalCableAreaMm2 / inner * 100, 1);
                    return r;
                }
            }
            throw new CommandException("No standard conduit is large enough. Use several conduits or trunking.");
        }
    }
}
