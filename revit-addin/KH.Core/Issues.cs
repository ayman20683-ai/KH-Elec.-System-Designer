using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace KH.Revit.Supports.Core
{
    public enum Severity { Error, Warning, Info }

    /// <summary>One line of the support validation report: Severity | Rule | Element IDs | Message.</summary>
    public sealed class Issue
    {
        public Severity Severity { get; set; }
        public string Rule { get; set; }
        public List<long> Ids { get; set; } = new List<long>();
        public string Message { get; set; }
        /// <summary>A product that could not be matched (R-12): may be allowed with allow_unassigned.</summary>
        public bool Unassigned { get; set; }

        public string IdText => string.Join(", ", Ids.Select(i => i.ToString(CultureInfo.InvariantCulture)));

        public override string ToString() => $"{Severity} | {Rule} | {IdText} | {Message}";
    }

    /// <summary>The validation report of one preview / place.</summary>
    public sealed class IssueList
    {
        public List<Issue> Items { get; } = new List<Issue>();

        public Issue Add(Severity severity, string rule, IEnumerable<long> ids, string message, bool unassigned = false)
        {
            var issue = new Issue { Severity = severity, Rule = rule, Ids = (ids ?? Enumerable.Empty<long>()).Distinct().ToList(), Message = message, Unassigned = unassigned };
            Items.Add(issue);
            return issue;
        }

        public Issue Error(string rule, IEnumerable<long> ids, string message) => Add(Severity.Error, rule, ids, message);
        public Issue Warning(string rule, IEnumerable<long> ids, string message) => Add(Severity.Warning, rule, ids, message);

        public int Errors => Items.Count(i => i.Severity == Severity.Error);
        public int Warnings => Items.Count(i => i.Severity == Severity.Warning);

        /// <summary>Errors that block placing; allowUnassigned lets product (R-12) errors through.</summary>
        public List<Issue> Blocking(bool allowUnassigned) =>
            Items.Where(i => i.Severity == Severity.Error && !(allowUnassigned && i.Unassigned)).ToList();

        public List<Issue> Sorted() =>
            Items.OrderBy(i => i.Severity).ThenBy(i => i.Rule, StringComparer.Ordinal).ThenBy(i => i.Ids.FirstOrDefault()).ToList();

        public static readonly string[] Columns = { "Severity", "Rule", "Element IDs", "Message" };

        public List<IList<object>> Rows() =>
            Sorted().Select(i => (IList<object>)new List<object> { i.Severity.ToString(), i.Rule, i.IdText, i.Message }).ToList();
    }
}
