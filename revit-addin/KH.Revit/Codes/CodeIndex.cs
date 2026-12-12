using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Codes
{
    /// <summary>One article / section / table of an imported code, with its printed page.</summary>
    public sealed class CodeSection
    {
        // properties, not fields: the results list binds to them
        public string Code { get; set; }
        public string Edition { get; set; }
        public string Ref { get; set; }
        public string Kind { get; set; }
        public string Title { get; set; }
        public string Page { get; set; }
        public string Text { get; set; }
        public List<KeyValuePair<int, string>> PageMarks { get; } = new List<KeyValuePair<int, string>>();
        /// <summary>For a Part: the sections under it.</summary>
        public List<string> Contains { get; } = new List<string>();
        internal string Lower, Heading;

        public string Document => (Code + " " + Edition).Trim();

        /// <summary>Printed page of the text at this offset (a section can run over several pages).</summary>
        public string PageAt(int offset)
        {
            var page = Page;
            foreach (var m in PageMarks)
            {
                if (m.Key > offset) break;
                page = m.Value;
            }
            return page;
        }
    }

    /// <summary>A search result: the section, where in its text the hit is, and the page there.</summary>
    public sealed class CodeHit
    {
        public CodeSection Section { get; set; }
        public string Ref { get; set; }
        public int Offset { get; set; }
        public double Score { get; set; }
        public string Page => Section.PageAt(Offset);
        /// <summary>"page 982" or, once the PDF offset of this code is known, "page 982 · PDF 1042".</summary>
        public string PageLabel => CodeIndex.PageLabel(Section, Page);

        public string Snippet
        {
            get
            {
                var at = Math.Max(0, Offset - (Ref == Section.Ref ? 60 : 0));
                var len = Math.Min(220, Section.Text.Length - at);
                var s = len > 0 ? Section.Text.Substring(at, len).Replace('\n', ' ') : "";
                return (at > 0 ? "…" : "") + s + (at + len < Section.Text.Length ? "…" : "");
            }
        }

        public override string ToString() => Ref + "   " + Section.Title + "   (p. " + Page + ")";
    }

    /// <summary>
    /// The code indexes the user made from their own copy (import in the Code Search window, or
    /// import_code_document from the AI): %LOCALAPPDATA%\KH-Elec\data\codes\*.json. Same search as the
    /// MCP server's search_code: a section / table number first (also "392.22(B)(1)"), else words.
    /// </summary>
    public static class CodeIndex
    {
        static readonly Regex RefRx = new Regex(@"^(?:(?:table\s+|chapter\s+\d+\s+table\s+)\d{1,4}[A-Z]?|\d{2,4})(?:\.\d{1,3})?(?:\([A-Za-z0-9]+\))*$", RegexOptions.IgnoreCase);
        static readonly Regex SubRx = new Regex(@"^\s*(\d{2,4}\.\d{1,3})((?:\([A-Za-z0-9]+\))+)\s*$");
        static readonly Regex PartRx = new Regex(@"\([A-Za-z0-9]+\)");
        static readonly Regex PrefixRx = new Regex(@"^\s*(?:section|sec\.?|clause|§+)\s*(?=\d)", RegexOptions.IgnoreCase);
        static readonly Regex ArticleRx = new Regex(@"^\s*(?:article|art\.?)\s*(\d{2,4})\s*$", RegexOptions.IgnoreCase);
        static readonly Regex WordRx = new Regex(@"[a-z0-9]+(?:\.[0-9]+)?", RegexOptions.IgnoreCase);

        static List<CodeSection> _sections = new List<CodeSection>();
        static readonly Dictionary<string, DateTime> _stamps = new Dictionary<string, DateTime>();

        public static string Folder
        {
            get
            {
                var data = Environment.GetEnvironmentVariable("KH_DATA_DIR");
                return Path.Combine(string.IsNullOrEmpty(data) ? Path.Combine(Paths.Root, "data") : data, "codes");
            }
        }

        public static IReadOnlyList<CodeSection> Sections { get { Reload(); return _sections; } }

        public static List<string> Documents => Sections.Select(s => s.Document).Distinct().ToList();

        /// <summary>Re-reads the index files when one was added or changed.</summary>
        public static void Reload()
        {
            var files = Directory.Exists(Folder) ? Directory.GetFiles(Folder, "*.json") : new string[0];
            var stamps = files.ToDictionary(f => f, File.GetLastWriteTimeUtc);
            if (stamps.Count == _stamps.Count && stamps.All(kv => _stamps.TryGetValue(kv.Key, out var t) && t == kv.Value)) return;
            var all = new List<CodeSection>();
            foreach (var f in files.OrderBy(f => f))
            {
                try { all.AddRange(Read(f)); }
                catch (Exception) { /* a damaged index is skipped; importing again rewrites it */ }
            }
            _sections = all;
            _stamps.Clear();
            foreach (var kv in stamps) _stamps[kv.Key] = kv.Value;
        }

        static IEnumerable<CodeSection> Read(string file)
        {
            var doc = JObject.Parse(File.ReadAllText(file, Encoding.UTF8));
            var code = (string)doc["code"] ?? "";
            var edition = (string)doc["edition"] ?? "";
            foreach (var t in (JArray)doc["sections"])
            {
                var s = new CodeSection
                {
                    Code = code, Edition = edition,
                    Ref = (string)t["ref"] ?? "", Kind = (string)t["kind"] ?? "", Title = (string)t["title"] ?? "",
                    Page = (string)t["page"] ?? "", Text = (string)t["text"] ?? "",
                };
                if (t["page_marks"] is JArray marks)
                    foreach (var m in marks) s.PageMarks.Add(new KeyValuePair<int, string>((int)m[0], (string)m[1]));
                if (t["contains"] is JArray parts)
                    foreach (var r in parts) s.Contains.Add((string)r);
                s.Lower = (s.Title + "\n" + s.Text).ToLowerInvariant();
                s.Heading = (s.Ref + " " + s.Title).ToLowerInvariant();   // "article 705 part iv microgrid systems"
                yield return s;
            }
        }

        static string Norm(string r) => Regex.Replace(r ?? "", @"\s+", "").ToLowerInvariant().Replace("chapter9", "").Replace("table", "");

        /// <summary>Where "(B)" / "(B)(1)" starts in the section text (at a line start), or -1.</summary>
        public static int SubAt(string text, string sub)
        {
            var at = 0;
            foreach (Match part in PartRx.Matches(sub))
            {
                var m = new Regex(@"(?:^|\n)\s*" + Regex.Escape(part.Value) + @"\s").Match(text, at);
                if (!m.Success) return -1;
                at = m.Index + (text[m.Index] == '\n' ? 1 : 0);
            }
            return at;
        }

        public static List<string> Words(string query) =>
            WordRx.Matches(query ?? "").Cast<Match>().Select(m => m.Value.ToLowerInvariant())
                .Where(w => w.Length > 1 || char.IsDigit(w[0])).Distinct().ToList();

        public static List<CodeHit> Search(string query, string document = null, int limit = 50)
        {
            query = (query ?? "").Trim();
            var hits = new List<CodeHit>();
            if (query.Length == 0) return hits;
            var pool = Sections.Where(s => document == null || s.Document == document).ToList();
            var stripped = PrefixRx.Replace(query, "").Trim();     // "Section 90.2", "Sec. 250.122", "§ 210.8"
            if (stripped.Length > 0) query = stripped;
            var art = ArticleRx.Match(query);                        // "Article 90", "Art. 392"
            if (art.Success)
            {
                foreach (var s in pool.Where(s => s.Kind == "article" && string.Equals(s.Ref, "Article " + art.Groups[1].Value, StringComparison.OrdinalIgnoreCase)))
                    hits.Add(new CodeHit { Section = s, Ref = s.Ref, Offset = 0 });
                if (hits.Count > 0) return hits;
            }

            if (RefRx.IsMatch(query))
            {
                var key = Norm(query);
                var sub = SubRx.Match(query);
                if (sub.Success && query.IndexOf("table", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    foreach (var s in pool.Where(s => s.Kind == "section" && Norm(s.Ref) == Norm(sub.Groups[1].Value)))
                    {
                        var at = SubAt(s.Text, sub.Groups[2].Value);
                        if (at >= 0) hits.Add(new CodeHit { Section = s, Ref = s.Ref + sub.Groups[2].Value, Offset = at, Score = 1e9 });
                    }
                }
                foreach (var s in pool)
                {
                    var n = Norm(s.Ref);
                    if (n == key || (s.Kind != "article" && n.StartsWith(key + "(")))
                        hits.Add(new CodeHit { Section = s, Ref = s.Ref, Offset = 0 });
                }
                if (hits.Count > 0) return hits.Take(limit).ToList();
            }

            var words = Words(query);
            if (words.Count == 0) return hits;
            var scored = new List<CodeHit>();
            // the words together, in this order ("Part IV. Microgrid Systems"): well ahead
            var phrase = words.Count > 1 ? new Regex(string.Join("[^a-z0-9]+", words.Select(Regex.Escape))) : null;
            foreach (var group in pool.GroupBy(s => s.Document))
            {
                var n = group.Count();
                var df = words.ToDictionary(w => w, w => group.Count(s => (s.Lower.Contains(w) || s.Heading.Contains(w))));
                var need = Math.Max(1, (int)Math.Ceiling(words.Count * 0.6));
                foreach (var s in group)
                {
                    var matched = words.Where(w => (s.Lower.Contains(w) || s.Heading.Contains(w))).ToList();
                    if (matched.Count < need) continue;
                    var title = s.Heading;
                    double score = 0;
                    foreach (var w in matched)
                    {
                        var idf = Math.Log(1 + (double)n / (1 + df[w]));
                        score += idf * (Math.Log(1 + Count(s.Lower, w)) + (title.Contains(w) ? 2.0 : 0.0));
                    }
                    score *= (double)matched.Count / words.Count;
                    var lowText = s.Text.ToLowerInvariant();
                    var first = matched.Select(w => lowText.IndexOf(w, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
                    if (phrase != null)
                    {
                        if (phrase.IsMatch(s.Heading)) { score += 20; first = 0; }
                        else
                        {
                            var pm = phrase.Match(lowText);
                            if (pm.Success) { score += 10; first = pm.Index; }
                        }
                    }
                    scored.Add(new CodeHit { Section = s, Ref = s.Ref, Offset = first, Score = score });
                }
            }
            return scored.OrderByDescending(h => h.Score).Take(limit).ToList();
        }

        static int Count(string text, string w)
        {
            int c = 0, i = 0;
            while ((i = text.IndexOf(w, i, StringComparison.Ordinal)) >= 0) { c++; i += w.Length; }
            return c;
        }

        // ------------------------------------------------------------ PDF page numbers
        // The index has the PRINTED page. A PDF viewer counts from the cover, so the body of the book is
        // shifted by a constant (NEC Handbook 2017: printed 982 = PDF 1042, offset 60). The user tells it once.

        static string OffsetsFile => Path.Combine(Folder, "pdf-page-offsets.json");
        static Dictionary<string, int> _offsets;

        static Dictionary<string, int> Offsets
        {
            get
            {
                if (_offsets != null) return _offsets;
                _offsets = new Dictionary<string, int>();
                try
                {
                    if (File.Exists(OffsetsFile))
                        foreach (var kv in JObject.Parse(File.ReadAllText(OffsetsFile, Encoding.UTF8)))
                            _offsets[kv.Key] = (int)kv.Value;
                }
                catch (Exception) { /* start again */ }
                return _offsets;
            }
        }

        public static int? PdfOffset(CodeSection s) => Offsets.TryGetValue(s.Document, out var o) ? o : (int?)null;

        public static void SetPdfOffset(CodeSection s, int? offset)
        {
            if (offset.HasValue) Offsets[s.Document] = offset.Value;
            else Offsets.Remove(s.Document);
            Directory.CreateDirectory(Folder);
            File.WriteAllText(OffsetsFile, new JObject(Offsets.Select(kv => new JProperty(kv.Key, kv.Value))).ToString(), Encoding.UTF8);
        }

        /// <summary>The PDF page of a printed page number, when the offset is known (only numbered pages).</summary>
        public static int? PdfPage(CodeSection s, string page) =>
            PdfOffset(s) is int o && int.TryParse(page, out var p) ? p + o : (int?)null;

        public static string PageLabel(CodeSection s, string page) =>
            PdfPage(s, page) is int pdf ? $"page {page} · PDF {pdf}" : "page " + page;

        /// <summary>The kh-elec-mcp.exe installed next to the add-in folders (it does the importing).</summary>
        public static string ServerExe
        {
            get
            {
                var addin = Path.GetDirectoryName(typeof(CodeIndex).Assembly.Location) ?? "";
                return Path.GetFullPath(Path.Combine(addin, "..", "mcp", "kh-elec-mcp", "kh-elec-mcp.exe"));
            }
        }
    }
}
