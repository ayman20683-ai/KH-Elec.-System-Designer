using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;

namespace KH.Revit.Util
{
    public static class ExcelWriter
    {
        /// <summary>Write one table to a new workbook in the Exports folder and return its path.</summary>
        public static string WriteTable(string fileName, string title, IList<string> columns, IEnumerable<IList<object>> rows)
        {
            var path = Path.Combine(Paths.Exports, Paths.SafeFileName(fileName, ".xlsx"));
            using (var wb = new XLWorkbook())
            {
                var ws = wb.Worksheets.Add(SheetName(title));
                ws.Cell(1, 1).Value = title;
                ws.Cell(1, 1).Style.Font.Bold = true;
                ws.Cell(1, 1).Style.Font.FontSize = 14;
                ws.Cell(2, 1).Value = "Generated " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + " by KH Elec.";

                const int headerRow = 4;
                for (var c = 0; c < columns.Count; c++)
                    ws.Cell(headerRow, c + 1).Value = columns[c];
                var header = ws.Range(headerRow, 1, headerRow, columns.Count);
                header.Style.Font.Bold = true;
                header.Style.Font.FontColor = XLColor.White;
                header.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E78");

                var r = headerRow + 1;
                foreach (var row in rows)
                {
                    for (var c = 0; c < row.Count && c < columns.Count; c++)
                        ws.Cell(r, c + 1).Value = ToCell(row[c]);
                    r++;
                }
                if (r > headerRow + 1)
                    ws.Range(headerRow, 1, r - 1, columns.Count).SetAutoFilter();
                ws.SheetView.FreezeRows(headerRow);
                ws.Columns().AdjustToContents(headerRow, r, 8, 60);
                wb.SaveAs(path);
            }
            return path;
        }

        static XLCellValue ToCell(object v)
        {
            switch (v)
            {
                case null: return Blank.Value;
                case double d: return d;
                case float f: return f;
                case int i: return i;
                case long l: return l;
                case bool b: return b;
                default: return v.ToString();
            }
        }

        static string SheetName(string title)
        {
            var bad = new[] { ':', '\\', '/', '?', '*', '[', ']' };
            var name = new string((title ?? "Data").Where(ch => !bad.Contains(ch)).ToArray()).Trim();
            if (name.Length == 0) name = "Data";
            return name.Length > 31 ? name.Substring(0, 31) : name;
        }
    }
}
