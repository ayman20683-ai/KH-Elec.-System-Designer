using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KH.Revit.Supports.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace KH.Core.Tests
{
    /// <summary>R-09 bracing, R-10 fixings, R-11 end supports, R-15 Project2 regression and the model check.</summary>
    public class Priority4Tests
    {
        static JObject Data(string name) => JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", name)));
        static SupportConfig Config => SupportConfig.From(Data("support_config.json"));
        static SupportLimits Limits(JObject with = null) => SupportLimits.From(Data("support_config.json"), null, null).With(with);

        // ------------------------------------------------------------ R-09

        [Fact]
        public void Bracing_triggers()
        {
            var l = Limits();
            Assert.Empty(Bracing.Reasons(600, 1, "tray", null, 300, l));                    // rod at the limit: not braced
            Assert.Single(Bracing.Reasons(601, 1, "tray", null, 300, l));                   // rod > brace_rod_mm
            Assert.Single(Bracing.Reasons(300, 2, "conduit", 25, 25, l));                   // multi-tier
            Assert.Single(Bracing.Reasons(300, 1, "pipe", 150, 168, l));                    // DN >= 150
            Assert.Empty(Bracing.Reasons(300, 1, "pipe", 125, 141, l));
            Assert.Single(Bracing.Reasons(300, 1, "duct", null, 600, l));                   // duct width >= 600
            Assert.Empty(Bracing.Reasons(300, 1, "duct", null, 599, l));
            var seismic = Limits(new JObject { ["seismic"] = 1 });
            Assert.Contains("seismic project", Bracing.Reasons(100, 1, "conduit", 20, 20, seismic));
            Assert.Equal(new[] { true, false, true, false }, Enumerable.Range(0, 4).Select(i => Bracing.Longitudinal(i, Config.LongitudinalEvery)));
        }

        [Fact]
        public void Braces_are_reported_but_not_drawn_by_default()
        {
            Assert.False(Config.DrawBraces);
            var on = SupportConfig.From(new JObject { ["bracing"] = new JObject { ["draw"] = true } });
            Assert.True(on.DrawBraces);
        }

        // ------------------------------------------------------------ R-10

        [Fact]
        public void Fixings_by_structure()
        {
            var c = Config;
            Assert.Equal("FX-01", Fixings.For("concrete", false, c).Code);
            Assert.Equal("FX-03", Fixings.For("concrete", true, c).Code);   // rule: seismic -> bonded anchor
            Assert.Equal("FX-04", Fixings.For("steel", false, c).Code);
            Assert.Equal("FX-04", Fixings.For("steel", true, c).Code);
            Assert.Equal("FX-09", Fixings.For("metal_deck", false, c).Code);
            Assert.Null(Fixings.For(null, false, c));                         // a ceiling / unknown: a Warning, not in the BOQ
            Assert.Equal(2, Fixings.Count("hanger", 2, c));                   // one per rod
            Assert.Equal(1, Fixings.Count("hanger", 1, c));
            Assert.Equal(8, Fixings.Count("floor", 2, c));                    // 4 per base plate
            Assert.Equal(2, Fixings.Count("wall", 1, c));
        }

        // ------------------------------------------------------------ R-11

        [Fact]
        public void End_supports_within_end_distance()
        {
            var l = Limits();
            Assert.Equal(0.6, Ends.EndM(0.9, l), 9);    // NEC 900 mm, capped at end_distance_mm 600
            Assert.Equal(0.3, Ends.EndM(0.3, l), 9);
            var issues = new IssueList();
            Ends.Check(1, 12, new[] { 0.6, 3.3, 6, 8.7, 11.4 }, l, issues);
            Assert.Equal(0, issues.Warnings);
            Ends.Check(2, 12, new[] { 0.9, 11.1 }, l, issues);
            Assert.Equal(1, issues.Warnings);
            Ends.Check(3, 0.12, new double[0], l, issues);   // a short run without supports
            Assert.Equal(2, issues.Warnings);
            Assert.All(issues.Items, i => Assert.Equal("R-11", i.Rule));
            Assert.Equal(new[] { 0.6, 3.3, 6, 8.7, 11.4 }, Spacing.Positions(12000, 3000, Ends.EndM(0.9, l) * 1000).Select(x => Math.Round(x) / 1000));
        }

        // ------------------------------------------------------------ R-15

        static readonly long[] Layer1 = { 1349676, 1349704, 1349713, 1349722, 1349731, 1349740 };
        static readonly long[] Layer2 = { 1417030, 1417032, 1417034, 1417036, 1417038, 1417040 };

        static RunGeo Conduit(long id, double y, double z) => new RunGeo
        {
            Id = id, System = "conduit", A = new Vec(0, y, z), B = new Vec(12000, y, z), WidthMm = 32, HeightMm = 32,
            SpacingMm = 3000, EndMm = Ends.EndM(0.9, Limits()) * 1000, KgPerM = Config.KgPerM("conduit", 32, null, 0, 32, 32, true),
        };

        static (List<Station> Stations, IssueList Issues) Bank(double layer2Z)
        {
            var l = Limits();
            var runs = Layer1.Select((id, i) => Conduit(id, i * 50, 3965)).Concat(Layer2.Select((id, i) => Conduit(id, i * 50, layer2Z))).ToList();
            var issues = new IssueList();
            var groups = Grouping.Find(runs, l, l.GroupGapMm, tiers: true);
            Validation.Coincident(groups, issues);
            var plans = groups.Groups.Select(g => Stations.Plan(g, l, Config, issues)).ToList();
            return (plans.SelectMany(p => p.Stations).ToList(), issues);
        }

        /// <summary>The KH supports the stations would put in the model: one CN-04 per station, a CN-08 clamp per conduit.</summary>
        static List<AuditSupport> Model(List<Station> stations)
        {
            var list = new List<AuditSupport>();
            long id = 1;
            foreach (var st in stations)
            {
                list.Add(new AuditSupport { Id = id++, Host = st.Members[0].Run.Id, Origin = st.Centre, On = "ceiling" });
                foreach (var m in st.Members)
                    list.Add(new AuditSupport
                    {
                        Id = id++, Host = m.Run.Id, Clamp = true, On = "channel", Origin = new Vec(m.Point.X, m.Point.Y, m.BottomZ),
                    });
            }
            return list;
        }

        [Fact]
        public void Project2_regression_as_modelled()
        {
            var (stations, issues) = Bank(3965);
            Assert.Equal(6, issues.Items.Count(i => i.Severity == Severity.Warning && i.Message.StartsWith("Coincident")));
            var check = new IssueList();
            var counts = Audit.Run(Model(stations), Limits(), check);
            Assert.All(counts.Values, v => Assert.Equal(0, v));   // layer 2 gets nothing: no identical XYZ
            Assert.All(stations, s => Assert.Equal(1, s.TierCount));
        }

        [Fact]
        public void Project2_regression_layer2_lowered()
        {
            var (stations, issues) = Bank(3965 - 150);
            Assert.Equal(0, issues.Errors);
            Assert.Equal(5, stations.Count);                                       // 5 stations x 1 CN-04
            Assert.All(stations, s => Assert.Equal(2, s.TierCount));               // KH_Tiers = 2
            var boq = stations.Select(s => Stations.Quantities(s)).ToList();
            Assert.Equal(10, boq.Sum(b => b.Channels));
            Assert.Equal(60, boq.Sum(b => b.ClampCount));
            var model = Model(stations);
            Assert.Equal(5, model.Count(s => !s.Clamp));                           // 0 separate upper-tier instances, 0 CN-07
            var counts = Audit.Run(model, Limits(), new IssueList());
            Assert.Equal(Audit.Checks.OrderBy(x => x), counts.Keys.OrderBy(x => x));
            Assert.All(counts.Values, v => Assert.Equal(0, v));
        }

        [Fact]
        public void The_model_check_finds_each_violation()
        {
            var l = Limits();
            var bad = new List<AuditSupport>
            {
                new AuditSupport { Id = 1, Host = 10, Origin = new Vec(0, 0, 3000), On = "ceiling" },
                new AuditSupport { Id = 2, Host = 11, Origin = new Vec(0, 0, 3002), On = "ceiling" },                  // identical XYZ
                new AuditSupport { Id = 3, Host = 12, Origin = new Vec(5000, 0, 0), On = "floor", LegMm = 3000 },      // leg > max_leg
                new AuditSupport { Id = 4, Host = 13, Origin = new Vec(9000, 0, 0), On = "ceiling", ClampOdMm = 88.9, RunOdMm = 152.4 },
                new AuditSupport { Id = 5, Host = 14, Origin = new Vec(13000, 0, 0), On = "frame", Clamp = true, HangerKey = true },
                new AuditSupport { Id = 6, Host = 15, Origin = new Vec(17000, 0, 0), On = "ceiling", UpperTier = true },
                new AuditSupport { Id = 7, Host = 16, Origin = new Vec(21000, 0, 0), On = "ceiling", ClampOdMm = 140, RunOdMm = 140,
                                   HostHydronic = true, HostInsulated = true, InsulatedSupport = false },
            };
            var issues = new IssueList();
            var counts = Audit.Run(bad, l, issues);
            Assert.All(Audit.Checks, c => Assert.Equal(1, counts[c]));
            Assert.Equal(6, issues.Errors);
        }
    }
}
