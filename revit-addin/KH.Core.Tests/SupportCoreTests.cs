using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KH.Revit.Supports.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace KH.Core.Tests
{
    public class SupportCoreTests
    {
        static JObject Data(string name) =>
            JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", name)));

        static SupportConfig Config => SupportConfig.From(Data("support_config.json"));
        static SupportLimits Limits(JObject saved = null, string project = null) => SupportLimits.From(Data("support_config.json"), saved, project);

        /// <summary>A conduit along X at (y, z centre), 0..length mm; EMT: every 3 m, 900 mm from the ends (NEC 358.30).</summary>
        static RunGeo Conduit(long id, double y, double z, double od = 32, double x0 = 0, double length = 12000) => new RunGeo
        {
            Id = id, System = "conduit", A = new Vec(x0, y, z), B = new Vec(x0 + length, y, z), WidthMm = od, HeightMm = od,
            SpacingMm = 3000, EndMm = 900, KgPerM = Config.KgPerM("conduit", od, null, 0, od, od, true),
        };

        // Project2 conduit bank: layer 1 and layer 2 (modelled at the same Middle Elevation 3965 mm)
        static readonly long[] Layer1 = { 1349676, 1349704, 1349713, 1349722, 1349731, 1349740 };
        static readonly long[] Layer2 = { 1417030, 1417032, 1417034, 1417036, 1417038, 1417040 };

        static List<RunGeo> Bank(double layer2Z) =>
            Layer1.Select((id, i) => Conduit(id, i * 50, 3965))
                  .Concat(Layer2.Select((id, i) => Conduit(id, i * 50, layer2Z))).ToList();

        static (GroupResult Groups, List<GroupPlan> Plans, IssueList Issues) Run(List<RunGeo> runs, SupportLimits limits = null)
        {
            limits = limits ?? Limits();
            var issues = new IssueList();
            var groups = Grouping.Find(runs, limits, limits.GroupGapMm, tiers: true);
            Validation.Coincident(groups, issues);
            var plans = groups.Groups.Select(g => Stations.Plan(g, limits, Config, issues)).ToList();
            return (groups, plans, issues);
        }

        // ------------------------------------------------------------ R-15 / R-01 Project2 conduit bank

        [Fact]
        public void Project2_as_modelled_six_coincident_warnings_no_tiers_no_duplicates()
        {
            var (groups, plans, issues) = Run(Bank(3965));
            var coincident = issues.Items.Where(i => i.Message.StartsWith("Coincident")).ToList();
            Assert.Equal(6, coincident.Count);
            Assert.All(coincident, i => Assert.Equal(Severity.Warning, i.Severity));
            for (var k = 0; k < 6; k++)
                Assert.Contains(coincident, i => i.Ids.Contains(Layer1[k]) && i.Ids.Contains(Layer2[k]));
            Assert.Equal(Layer2.OrderBy(x => x), groups.Duplicates.OrderBy(x => x));
            var g = Assert.Single(groups.Groups);
            Assert.Single(g.Tiers);
            Assert.Equal(Layer1.OrderBy(x => x), g.Runs.Select(r => r.Id));
            var st = plans[0].Stations;
            Assert.Equal(5, st.Count);
            Assert.All(st, s => Assert.Equal(1, s.TierCount));
            Assert.Equal(30, st.Sum(s => s.Members.Count));
            Assert.DoesNotContain(st.SelectMany(s => s.Members), m => Layer2.Contains(m.Run.Id));
            Assert.Equal(0, issues.Errors);
        }

        [Fact]
        public void Project2_layer2_lowered_five_stations_two_tiers_ten_channels_sixty_clamps()
        {
            var (groups, plans, issues) = Run(Bank(3965 - 150));
            Assert.Empty(groups.Coincident);
            var g = Assert.Single(groups.Groups);
            Assert.Equal(2, g.Tiers.Count);
            Assert.Equal(Layer1.OrderBy(x => x), g.Tiers[0].Select(r => r.Id).OrderBy(x => x));   // tier 1 = nearest the soffit
            var st = plans[0].Stations;
            Assert.Equal(5, st.Count);
            Assert.Empty(plans[0].Singles);
            Assert.All(st, s => Assert.Equal(2, s.TierCount));
            var boq = st.Select(s => Stations.Quantities(s)).ToList();
            Assert.Equal(10, boq.Sum(b => b.Channels));
            Assert.Equal(60, boq.Sum(b => b.ClampCount));
            Assert.Equal(10, boq.Sum(b => b.Rods));
            Assert.Equal(0, issues.Errors);
            // stations at the strictest spacing: 900 mm from the ends, no more than 3 m apart
            Assert.Equal(new[] { 900.0, 3450, 6000, 8550, 11100 }, st.Select(s => Math.Round(s.S)));
            // tier 2 channel 150 mm below tier 1, channel = outer OD to outer OD + 2 x 50 mm
            Assert.All(st, s => Assert.Equal(150, s.TierHeightMm(1), 3));
            Assert.All(st, s => Assert.Equal(250 + 32 + 100, s.ChannelLengthMm, 3));
            Assert.All(st, s => Assert.Equal("41x21", s.Channel.Name));
        }

        [Fact]
        public void More_tiers_than_max_tiers_is_an_error()
        {
            var runs = Enumerable.Range(0, 4).SelectMany(t => Enumerable.Range(0, 2).Select(i => Conduit(100 * t + i, i * 50, 4000 - 150 * t))).ToList();
            var (_, plans, issues) = Run(runs, Limits().With(new JObject { ["max_tiers"] = 3 }));
            Assert.Equal(4, plans[0].Stations[0].TierCount);
            Assert.Contains(issues.Items, i => i.Severity == Severity.Error && i.Message.Contains("max_tiers"));
            var limits = Limits().With(new JObject { ["max_tiers"] = 4 });
            Assert.DoesNotContain(Run(runs, limits).Issues.Items, i => i.Message.Contains("max_tiers"));
        }

        [Fact]
        public void Tiers_too_close_is_an_error()
        {
            var runs = new List<RunGeo> { Conduit(1, 0, 4000), Conduit(2, 50, 4000), Conduit(3, 0, 3940), Conduit(4, 50, 3940) };
            var (groups, _, issues) = Run(runs);
            Assert.Equal(2, groups.Groups[0].Tiers.Count);
            Assert.Contains(issues.Items, i => i.Severity == Severity.Error && i.Message.Contains("tier 1 channel only 60 mm"));
        }

        [Fact]
        public void Grouping_limits_gap_angle_overlap()
        {
            var l = Limits();
            // 150 mm clear: grouped; 151: not
            Assert.Single(Grouping.Find(new[] { Conduit(1, 0, 4000), Conduit(2, 182, 4000) }, l, l.GroupGapMm, true).Groups);
            Assert.Empty(Grouping.Find(new[] { Conduit(1, 0, 4000), Conduit(2, 183, 4000) }, l, l.GroupGapMm, true).Groups);
            // 2 degrees apart: not parallel
            var skew = Conduit(2, 60, 4000);
            skew.B = new Vec(12000, 60 + 12000 * Math.Tan(2 * Math.PI / 180), 4000);
            Assert.Empty(Grouping.Find(new[] { Conduit(1, 0, 4000), skew }, l, l.GroupGapMm, true).Groups);
            // overlap 40 % of the shorter run: not grouped; 60 %: grouped
            Assert.Empty(Grouping.Find(new[] { Conduit(1, 0, 4000, length: 10000), Conduit(2, 60, 4000, x0: 6000, length: 10000) }, l, l.GroupGapMm, true).Groups);
            Assert.Single(Grouping.Find(new[] { Conduit(1, 0, 4000, length: 10000), Conduit(2, 60, 4000, x0: 4000, length: 10000) }, l, l.GroupGapMm, true).Groups);
            // a project limit changes it
            var wide = Limits(new JObject { ["projects"] = new JObject { ["Tower"] = new JObject { ["group_gap_mm"] = 200 } } }, "Tower");
            Assert.Single(Grouping.Find(new[] { Conduit(1, 0, 4000), Conduit(2, 183, 4000) }, wide, wide.GroupGapMm, true).Groups);
        }

        [Fact]
        public void A_run_leaving_the_group_gets_its_own_supports()
        {
            var runs = new List<RunGeo> { Conduit(1, 0, 4000, length: 12000), Conduit(2, 60, 4000, length: 7000) };
            var (_, plans, _) = Run(runs);
            Assert.True(plans[0].Stations.Count >= 2);
            Assert.NotEmpty(plans[0].Singles);
            Assert.All(plans[0].Singles, s => Assert.Equal(1, s.Run.Id));
            Assert.All(plans[0].Singles, s => Assert.True(s.Point.X > 7000 - Stations.MinFromEndMm));
        }

        // ------------------------------------------------------------ R-12 products and rods

        [Fact]
        public void Products_match_the_design_od_with_no_fallback()
        {
            var lib = Data("support_families.json");
            Assert.Equal("fischer FRSR 148-153 M8 / M10", Products.For(lib, "PP-02", 152).Name);
            Assert.Equal("fischer FRSR 193-203 M8 / M10", Products.For(lib, "PP-02", 203).Name);
            Assert.Equal("fischer FRSR 87-92 M8 / M10", Products.For(lib, "PP-02", 88.9).Name);
            var gap = Products.For(lib, "PP-02", 95);   // between 87-92 and 99-105: no item, no "next range up"
            Assert.True(gap.HasTable);
            Assert.Null(gap.Name);
            Assert.False(gap.Ok);
            Assert.Equal("fischer U-STRAP 21", Products.For(lib, "CN-07", 20).Name);
            Assert.True(Products.For(lib, "CN-04", 32).Ok);   // no product table: nothing to match
        }

        [Fact]
        public void Rod_size_from_water_filled_weight_and_error_when_too_heavy()
        {
            var c = Config;
            var dn100 = c.KgPerM("pipe", 114.3, 102.3, 25, 164.3, 164.3, true);
            Assert.InRange(dn100, 15, 30);   // steel + water + insulation
            Assert.Equal("M10", c.RodFor(100).Size);
            Assert.Equal("M12", c.RodFor(200).Size);
            Assert.Equal("M16", c.RodFor(400).Size);
            Assert.Null(c.RodFor(1000));
            var heavy = Enumerable.Range(0, 3).Select(i =>
            {
                var r = Conduit(i, i * 400, 4000, od: 300);
                r.System = "pipe";
                r.KgPerM = 200;
                return r;
            }).ToList();
            var l = Limits().With(new JObject { ["group_gap_mm"] = 200 });
            var (_, _, issues) = Run(heavy, l);
            Assert.Contains(issues.Items, i => i.Severity == Severity.Error && i.Message.Contains("per rod"));
        }

        // ------------------------------------------------------------ R-14 report, R-01 duplicates, R-02

        [Fact]
        public void Duplicate_supports_within_5_mm_are_errors()
        {
            var issues = new IssueList();
            var list = new List<PlannedSupport>
            {
                new PlannedSupport { Origin = new Vec(0, 0, 3000), Ids = { 1 }, What = "a" },
                new PlannedSupport { Origin = new Vec(4, 0, 3000), Ids = { 2 }, What = "b" },
                new PlannedSupport { Origin = new Vec(1000, 0, 3000), Ids = { 3 }, What = "c" },
                new PlannedSupport { Origin = new Vec(1006, 0, 3000), Ids = { 4 }, What = "d" },
            };
            Assert.Equal(1, Validation.Duplicates(list, Limits().DuplicateToleranceMm, issues));
            var e = Assert.Single(issues.Items);
            Assert.Equal(Severity.Error, e.Severity);
            Assert.Equal(new long[] { 1, 2 }, e.Ids);
            Assert.Single(issues.Blocking(allowUnassigned: true));
        }

        [Fact]
        public void Report_rows_and_allow_unassigned()
        {
            var issues = new IssueList();
            issues.Warning("R-02", new long[] { 7 }, "w");
            issues.Add(Severity.Error, "R-12", new long[] { 5 }, "no product", unassigned: true);
            Assert.Equal(new[] { "Severity", "Rule", "Element IDs", "Message" }, IssueList.Columns);
            Assert.Equal("Error", issues.Rows()[0][0]);
            Assert.Single(issues.Blocking(false));
            Assert.Empty(issues.Blocking(true));
        }

        [Fact]
        public void Hydronic_pipe_without_insulation_is_a_warning()
        {
            var issues = new IssueList();
            Validation.Insulation(1, "pipe", "SupplyHydronic", "CHW Supply", 0, Config, issues);
            Validation.Insulation(2, "pipe", "Other", "Chilled Water Return", 0, Config, issues);
            Validation.Insulation(3, "pipe", "SupplyHydronic", "CHW Supply", 25, Config, issues);
            Validation.Insulation(4, "pipe", "Sanitary", "Soil", 0, Config, issues);
            Assert.Equal(new long[] { 1, 2 }, issues.Items.SelectMany(i => i.Ids));
            Assert.All(issues.Items, i => Assert.Equal(Severity.Warning, i.Severity));
        }

        // ------------------------------------------------------------ limits are per-project rules

        [Fact]
        public void Limits_defaults_then_global_then_project_then_call()
        {
            var saved = new JObject
            {
                ["global"] = new JObject { ["max_leg_mm"] = 1000, ["max_rod_mm"] = 5000 },
                ["projects"] = new JObject { ["Tower.rvt"] = new JObject { ["max_leg_mm"] = 800 } },
            };
            var d = Limits();
            Assert.Equal(150, d.GroupGapMm);
            Assert.Equal(1200, d.MaxLegMm);
            Assert.Equal(4, d.MaxTiers);
            Assert.Equal(5, d.DuplicateToleranceMm);
            var g = Limits(saved, "Other");
            Assert.Equal(1000, g.MaxLegMm);
            var p = Limits(saved, "tower.rvt");
            Assert.Equal(800, p.MaxLegMm);
            Assert.Equal(5000, p.MaxRodMm);
            Assert.Equal("project", p.Entries.First(e => e.Key == "max_leg_mm").Origin);
            p.With(new JObject { ["max_leg_mm"] = 700 });
            Assert.Equal(700, p.MaxLegMm);
            Assert.Throws<ArgumentException>(() => p.With(new JObject { ["nope"] = 1 }));
            Assert.Throws<ArgumentException>(() => SupportLimits.Check("group_overlap_min", 2));
            Assert.Throws<ArgumentException>(() => SupportLimits.Check("max_tiers", 5));
            Assert.False(string.IsNullOrEmpty(d.RuleVersion));
        }

        [Fact]
        public void Spacing_fill_matches_positions()
        {
            Assert.Equal(new[] { 900.0, 3450, 6000, 8550, 11100 }, Spacing.Positions(12000, 3000, 900).Select(v => Math.Round(v)));
            Assert.Equal(Spacing.Positions(12000, 3000, 900), Spacing.Fill(12000, 3000, 900, new double[0]));
            Assert.Equal(new[] { 1000.0 }, Spacing.Positions(2000, 3000, 1000));
        }
    }
}
