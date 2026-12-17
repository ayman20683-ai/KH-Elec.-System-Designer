using System;
using System.IO;
using System.Linq;
using KH.Revit.Supports.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace KH.Core.Tests
{
    /// <summary>R-05 stacks and mixed services, R-08 wall bracket arms (R-07: the reason travels with the plan).</summary>
    public class Priority3Tests
    {
        static JObject Data(string name) => JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", name)));
        static readonly SupportLimits L = SupportLimits.From(Data("support_config.json"), null, null);

        static StackRun R(long id, string system, string service, double bottom) =>
            new StackRun { Id = id, System = system, Service = service, BottomMm = bottom };

        [Fact]
        public void Stacked_trays_of_one_service_are_one_CT04_with_a_tier_count()
        {
            var issues = new IssueList();
            var s = Stacks.Plan(new[] { R(1, "tray", "Power", 3000), R(2, "tray", "power ", 3300) }, false, L, issues);
            Assert.Equal("tray_stack", s.Key);
            Assert.Equal(2, s.Tiers);
            Assert.False(s.Mixed);
            Assert.Equal(300, s.TierHeightMm(2), 6);
            Assert.Equal(500, s.TierHeightMm(3), 6);   // hidden tiers keep 200 mm steps
            Assert.Equal(0, issues.Errors);
            Assert.Contains("2 tiers", s.Reason);
        }

        [Fact]
        public void Mixed_stacks_are_MS02_and_on_the_floor_MS04()
        {
            var runs = new[] { R(1, "tray", "Power", 3000), R(2, "duct", "Supply Air", 3500) };
            Assert.Equal("stack", Stacks.Plan(runs, false, L).Key);
            Assert.True(Stacks.Plan(runs, false, L).Mixed);
            Assert.Equal("floor_stack", Stacks.Plan(runs, true, L).Key);
            // trays of two services stacked: mixed too
            Assert.Equal("stack", Stacks.Plan(new[] { R(1, "tray", "Power", 3000), R(2, "tray", "Data", 3300) }, false, L).Key);
            // ducts of one system stacked: MS-02 (CT-04 is for trays)
            Assert.Equal("stack", Stacks.Plan(new[] { R(1, "duct", "SA", 3000), R(2, "duct", "SA", 3600) }, false, L).Key);
        }

        [Fact]
        public void Mixed_services_side_by_side_share_MS01()
        {
            var s = Stacks.Plan(new[] { R(1, "tray", "Power", 3000), R(2, "duct", "Supply Air", 3004) }, false, L);
            Assert.Equal(1, s.Tiers);   // within tier_tolerance_mm: one level
            Assert.Equal("mixed_trapeze", s.Key);
            Assert.Equal("mixed_floor", Stacks.Plan(new[] { R(1, "tray", "Power", 3000), R(2, "duct", "Supply Air", 3000) }, true, L).Key);
            // one run alone, or one service: a plain trapeze
            Assert.Null(Stacks.Plan(new[] { R(1, "tray", "Power", 3000) }, false, L).Key);
        }

        [Fact]
        public void Beside_needs_the_same_level_a_small_gap_and_another_service()
        {
            Assert.True(Stacks.Beside(3005, 3000, 100, "tray|power", "duct|sa", L));
            Assert.False(Stacks.Beside(3005, 3000, 100, "tray|power", "tray|power", L));   // same service: own trapeze
            Assert.False(Stacks.Beside(3050, 3000, 100, "tray|power", "duct|sa", L));      // other level
            Assert.False(Stacks.Beside(3000, 3000, 151, "tray|power", "duct|sa", L));      // gap > group_gap_mm
        }

        [Fact]
        public void More_tiers_than_max_tiers_is_an_error()
        {
            var issues = new IssueList();
            var three = SupportLimits.From(Data("support_config.json"), null, null).With(new JObject { ["max_tiers"] = 3 });
            Stacks.Plan(new[] { R(1, "tray", "P", 3000), R(2, "tray", "P", 3300), R(3, "tray", "P", 3600), R(4, "tray", "P", 3900) }, false, three, issues);
            Assert.Equal(1, issues.Errors);
            Assert.Equal("R-05", issues.Items.Single().Rule);
        }

        [Fact]
        public void A_fourth_tier_is_split_off_not_refused()
        {
            var stack = new[] { 3000.0, 3300, 3600 };
            var three = SupportLimits.From(Data("support_config.json"), null, null).With(new JObject { ["max_tiers"] = 3 });
            Assert.True(Stacks.WouldExceed(stack, 3900, three));             // tier 4 > max_tiers 3: own supports
            Assert.False(Stacks.WouldExceed(stack, 3605, three));            // beside on an existing level
            Assert.False(Stacks.WouldExceed(new[] { 3000.0, 3300 }, 3600, three));
            var four = SupportLimits.From(Data("support_config.json"), null, null);   // the project default: 4 tiers on one support
            Assert.False(Stacks.WouldExceed(stack, 3900, four));
            Assert.True(Stacks.WouldExceed(new[] { 3000.0, 3300, 3600, 3900 }, 4200, four));   // the families hold 4 at most
        }

        [Fact]
        public void A_floor_frame_is_widened_over_a_wider_run_below_it()
        {
            // a 300 mm tray on a frame, a 600 mm tray below it (centred): both posts outside the lower tray (+ clearance)
            var (lo, hi, w) = FloorFrames.Widen(-150, 150, new[] { (-350.0, 350.0) }, 130);
            Assert.True(w);
            Assert.Equal(-350, lo);
            Assert.Equal(350, hi);
            // a run off to the side, beyond the posts: left alone
            Assert.False(FloorFrames.Widen(-150, 150, new[] { (400.0, 700.0) }, 130).Widened);
            // a run right where a post would stand: the frame takes it in
            Assert.Equal(500, FloorFrames.Widen(-150, 150, new[] { (200.0, 500.0) }, 130).Hi);
        }

        [Fact]
        public void Long_wall_bracket_arm_needs_structural_review()
        {
            Assert.Equal(50 + 400 + 50, Arms.ArmMm(50, 400, L));
            var issues = new IssueList();
            Assert.True(Arms.Check(7, 500, 1.0, L, issues));
            Assert.False(Arms.Check(7, L.MaxArmMm + 1, 2.0, L, issues));
            Assert.Equal(1, issues.Warnings);
            var w = issues.Items.Single();
            Assert.Equal("R-08", w.Rule);
            Assert.Contains("structural review required", w.Message);
            Assert.Equal(0, issues.Errors);
        }
    }
}
