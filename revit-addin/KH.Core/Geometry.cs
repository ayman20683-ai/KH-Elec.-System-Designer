using System;
using System.Collections.Generic;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    /// <summary>A point / vector in millimetres (project coordinates).</summary>
    public struct Vec
    {
        public double X, Y, Z;
        public Vec(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static Vec operator +(Vec a, Vec b) => new Vec(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Vec operator -(Vec a, Vec b) => new Vec(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Vec operator *(Vec a, double k) => new Vec(a.X * k, a.Y * k, a.Z * k);
        public double Dot(Vec b) => X * b.X + Y * b.Y + Z * b.Z;
        public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
        public Vec Flat => new Vec(X, Y, 0);
        public Vec Unit { get { var l = Length; return l < 1e-12 ? new Vec(1, 0, 0) : this * (1 / l); } }
        public double DistanceTo(Vec b) => (this - b).Length;
        public override string ToString() => $"({X:0.#}, {Y:0.#}, {Z:0.#})";
    }

    /// <summary>A straight horizontal run as the core sees it: centre line and sizes in mm.</summary>
    public sealed class RunGeo
    {
        public long Id { get; set; }
        public string System { get; set; }      // conduit, pipe, tray, duct
        public Vec A { get; set; }
        public Vec B { get; set; }
        /// <summary>Outside width (design OD for round runs: OD + 2 x insulation), mm.</summary>
        public double WidthMm { get; set; }
        /// <summary>Outside height (= WidthMm for round runs), mm.</summary>
        public double HeightMm { get; set; }
        public double SpacingMm { get; set; }
        public double EndMm { get; set; }
        public double KgPerM { get; set; }
        public object Tag { get; set; }

        public double LengthMm => (B - A).Length;
        public Vec Along => (B - A).Flat.Unit;
        public Vec Across { get { var a = Along; return new Vec(-a.Y, a.X, 0); } }
        public double CentreZ => (A.Z + B.Z) / 2;

        /// <summary>Fraction t (0 at A, 1 at B) of the centre line where it is at s along 'axis' from 'o' (horizontal).</summary>
        public double T(Vec o, Vec axis, double s)
        {
            var d = B - A;
            var k = d.Flat.Dot(axis);
            return Math.Abs(k) < 1e-9 ? 0 : (s - (A - o).Flat.Dot(axis)) / k;
        }

        /// <summary>The point of the centre line at s along 'axis' from 'o'.</summary>
        public Vec At(Vec o, Vec axis, double s) => A + (B - A) * T(o, axis, s);

        /// <summary>Distance (mm) along the run's own line from A to its point at s along 'axis'.</summary>
        public double LineAt(Vec o, Vec axis, double s) => T(o, axis, s) * LengthMm;

        public (double Lo, double Hi) Span(Vec o, Vec axis)
        {
            var a = (A - o).Flat.Dot(axis);
            var b = (B - o).Flat.Dot(axis);
            return (Math.Min(a, b), Math.Max(a, b));
        }
    }

    /// <summary>Positions along a run (same as library.support_positions / support_positions_with in the MCP server).</summary>
    public static class Spacing
    {
        public static List<double> Positions(double length, double spacing, double end)
        {
            var list = new List<double>();
            if (length <= 0) return list;
            if (length <= 2 * end) { list.Add(length / 2); return list; }
            var inner = length - 2 * end;
            var n = Math.Max(1, (int)Math.Ceiling(inner / spacing - 1e-9));
            for (var i = 0; i <= n; i++) list.Add(end + inner * i / n);
            return list;
        }

        public static List<double> Fill(double length, double spacing, double end, IEnumerable<double> fixedAt)
        {
            var fixedList = fixedAt.Where(f => f >= 0 && f <= length).OrderBy(f => f).ToList();
            if (fixedList.Count == 0) return Positions(length, spacing, end);
            end = Math.Min(end, length / 2);
            IEnumerable<double> Between(double a, double b)
            {
                var n = Math.Max(1, (int)Math.Ceiling((b - a) / spacing - 1e-9));
                for (var i = 1; i < n; i++) yield return a + (b - a) * i / n;
            }
            var list = new List<double>();
            if (fixedList[0] > end + 1e-6) { list.Add(end); list.AddRange(Between(end, fixedList[0])); }
            for (var i = 0; i < fixedList.Count; i++)
            {
                list.Add(fixedList[i]);
                if (i + 1 < fixedList.Count) list.AddRange(Between(fixedList[i], fixedList[i + 1]));
            }
            var stop = length - end;
            if (fixedList[fixedList.Count - 1] < stop - 1e-6) { list.AddRange(Between(fixedList[fixedList.Count - 1], stop)); list.Add(stop); }
            return list;
        }
    }
}
