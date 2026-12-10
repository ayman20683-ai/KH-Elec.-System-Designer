using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace KH.Revit.Util
{
    /// <summary>
    /// Writes .xlsx files with no third-party library. Inside Revit every add-in shares one process, and Excel libraries
    /// (ClosedXML, EPPlus, OpenXML SDK...) are loaded in different versions by different add-ins: whichever loads first wins
    /// and the others break ("Method ... does not have an implementation"). An .xlsx is a zip of a few XML files, so we
    /// write those directly: one sheet, title, styled header, auto-filter, frozen header, column widths.
    /// </summary>
    public static class ExcelWriter
    {
        const int HeaderRow = 4;
        static readonly CultureInfo CI = CultureInfo.InvariantCulture;

        /// <summary>Write one table to a new workbook in the Exports folder and return its path.</summary>
        public static string WriteTable(string fileName, string title, IList<string> columns, IEnumerable<IList<object>> rows)
        {
            var path = Path.Combine(Paths.Exports, Paths.SafeFileName(fileName, ".xlsx"));
            var data = (rows ?? Enumerable.Empty<IList<object>>()).ToList();
            var tmp = path + ".tmp";
            using (var file = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                Entry(zip, "[Content_Types].xml", ContentTypes);
                Entry(zip, "_rels/.rels", RootRels);
                Entry(zip, "xl/workbook.xml", Workbook(SheetName(title)));
                Entry(zip, "xl/_rels/workbook.xml.rels", WorkbookRels);
                Entry(zip, "xl/styles.xml", Styles);
                Entry(zip, "xl/worksheets/sheet1.xml", Sheet(title, columns, data));
            }
            if (File.Exists(path)) File.Delete(path);   // fails clearly if the old file is open in Excel
            File.Move(tmp, path);
            return path;
        }

        // ----------------------------------------------------------------- sheet

        static string Sheet(string title, IList<string> columns, List<IList<object>> rows)
        {
            var n = Math.Max(1, columns.Count);
            var lastRow = HeaderRow + rows.Count;
            var widths = new double[n];
            for (var c = 0; c < n; c++)
            {
                var longest = c < columns.Count ? (columns[c] ?? "").Length : 0;
                foreach (var row in rows)
                    if (c < row.Count && row[c] != null) longest = Math.Max(longest, Text(row[c]).Length);
                widths[c] = Math.Min(Math.Max(longest + 2, 8), 60);
            }

            var x = new StringBuilder();
            x.Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>");
            x.Append("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">");
            x.Append("<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"").Append(HeaderRow)
             .Append("\" topLeftCell=\"A").Append(HeaderRow + 1).Append("\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>");
            x.Append("<cols>");
            for (var c = 0; c < n; c++)
                x.Append("<col min=\"").Append(c + 1).Append("\" max=\"").Append(c + 1).Append("\" width=\"")
                 .Append(widths[c].ToString("0.#", CI)).Append("\" customWidth=\"1\"/>");
            x.Append("</cols><sheetData>");

            Row(x, 1, new object[] { title ?? "" }, 1);
            Row(x, 2, new object[] { "Generated " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CI) + " by KH Elec." }, 0);
            Row(x, HeaderRow, columns.Cast<object>().ToList(), 2);
            for (var i = 0; i < rows.Count; i++) Row(x, HeaderRow + 1 + i, rows[i].Take(n).ToList(), 0);

            x.Append("</sheetData>");
            if (rows.Count > 0)
                x.Append("<autoFilter ref=\"A").Append(HeaderRow).Append(':').Append(Col(n - 1)).Append(lastRow).Append("\"/>");
            x.Append("</worksheet>");
            return x.ToString();
        }

        /// <summary>One row; style 0 normal, 1 title, 2 header.</summary>
        static void Row(StringBuilder x, int r, IList<object> cells, int style)
        {
            x.Append("<row r=\"").Append(r).Append("\">");
            for (var c = 0; c < cells.Count; c++)
            {
                var v = cells[c];
                if (v == null) continue;
                var cell = Col(c) + r;
                var s = style == 0 ? "" : " s=\"" + style + "\"";
                switch (v)
                {
                    case bool b:
                        x.Append("<c r=\"").Append(cell).Append('"').Append(s).Append(" t=\"b\"><v>").Append(b ? '1' : '0').Append("</v></c>");
                        break;
                    case double _: case float _: case decimal _: case int _: case long _: case short _: case byte _: case uint _: case ulong _:
                        var d = Convert.ToDouble(v, CI);
                        if (double.IsNaN(d) || double.IsInfinity(d)) goto default;
                        x.Append("<c r=\"").Append(cell).Append('"').Append(s).Append("><v>").Append(d.ToString("R", CI)).Append("</v></c>");
                        break;
                    default:
                        x.Append("<c r=\"").Append(cell).Append('"').Append(s).Append(" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                         .Append(Escape(Text(v))).Append("</t></is></c>");
                        break;
                }
            }
            x.Append("</row>");
        }

        static string Text(object v) => Convert.ToString(v, CI) ?? "";

        /// <summary>0 → A, 25 → Z, 26 → AA.</summary>
        static string Col(int index)
        {
            var s = "";
            for (var i = index + 1; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s;
            return s;
        }

        /// <summary>XML-escaped, without characters XML cannot hold; Excel's cell limit is 32767 characters.</summary>
        static string Escape(string s)
        {
            if (s.Length > 32767) s = s.Substring(0, 32767);
            var b = new StringBuilder(s.Length);
            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '&': b.Append("&amp;"); break;
                    case '<': b.Append("&lt;"); break;
                    case '>': b.Append("&gt;"); break;
                    case '"': b.Append("&quot;"); break;
                    default:
                        if (ch == '\t' || ch == '\n' || ch == '\r' || (ch >= 0x20 && ch != 0xFFFE && ch != 0xFFFF)) b.Append(ch);
                        break;
                }
            }
            return b.ToString();
        }

        static string SheetName(string title)
        {
            var bad = new[] { ':', '\\', '/', '?', '*', '[', ']' };
            var name = new string((title ?? "Data").Where(ch => !bad.Contains(ch)).ToArray()).Trim().Trim('\'');
            if (name.Length == 0) name = "Data";
            return name.Length > 31 ? name.Substring(0, 31) : name;
        }

        static void Entry(ZipArchive zip, string name, string xml)
        {
            using (var w = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), new UTF8Encoding(false)))
                w.Write(xml);
        }

        // ------------------------------------------------------- fixed parts

        static string Workbook(string sheetName) =>
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            "<sheets><sheet name=\"" + Escape(sheetName) + "\" sheetId=\"1\" r:id=\"rId1\"/></sheets>" +
            "</workbook>";

        const string ContentTypes =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
            "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
            "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
            "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
            "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
            "<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" +
            "</Types>";

        const string RootRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/>" +
            "</Relationships>";

        const string WorkbookRels =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
            "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
            "<Relationship Id=\"rId2\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/>" +
            "</Relationships>";

        /// <summary>cellXfs: 0 normal, 1 title (bold 14), 2 header (bold white on dark blue).</summary>
        const string Styles =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<fonts count=\"3\">" +
            "<font><sz val=\"11\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"14\"/><name val=\"Calibri\"/></font>" +
            "<font><b/><sz val=\"11\"/><color rgb=\"FFFFFFFF\"/><name val=\"Calibri\"/></font>" +
            "</fonts>" +
            "<fills count=\"3\">" +
            "<fill><patternFill patternType=\"none\"/></fill>" +
            "<fill><patternFill patternType=\"gray125\"/></fill>" +
            "<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF1F4E78\"/><bgColor indexed=\"64\"/></patternFill></fill>" +
            "</fills>" +
            "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders>" +
            "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
            "<cellXfs count=\"3\">" +
            "<xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/>" +
            "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"0\" borderId=\"0\" xfId=\"0\" applyFont=\"1\"/>" +
            "<xf numFmtId=\"0\" fontId=\"2\" fillId=\"2\" borderId=\"0\" xfId=\"0\" applyFont=\"1\" applyFill=\"1\"/>" +
            "</cellXfs>" +
            "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>" +
            "</styleSheet>";
    }
}
