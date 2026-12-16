using System;
using System.IO;
using System.Linq;
using KH.Revit.Supports.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace KH.Core.Tests
{
    /// <summary>R-03 floor or ceiling, R-04 pipe selection table.</summary>
    public class Priority2Tests
    {
        static JObject Data(string name) => JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", name)));
        static SupportConfig Config => SupportConfig.From(Data("support_config.json"));
        static readonly SupportLimits L = SupportLimits.From(Data("support_config.json"), null, null);

        static Hold[] Decide(string mount, params (double? Rod, double? Leg)[] pts) =>
            Mounting.Decide(pts.Select(p => (p.Rod, p.Leg)).ToList(), mount, L.MaxRodMm, L.MaxLegMm, 55).ToArray();

        [Fact]
        public void Tray_at_3000_with_soffit_at_4000_hangs_on_1000_mm_rods()
        {
            // floor at 0: a 3000 mm leg is over max_leg (1200): a hanger, not a floor stand
            Assert.Equal(new[] { Hold.Hanger, Hold.Hanger }, Decide("auto", (1000, 3000), (1000, 3000)));
        }

        [Fact]
        public void Floor_only_within_max_leg_or_with_nothing_above()
        {
            Assert.Equal(new[] { Hold.Floor }, Decide("auto", (2500, 800)));        // floor closer and within max_leg
            Assert.Equal(new[] { Hold.Hanger }, Decide("auto", (900, 1100)));       // ceiling closer
            Assert.Equal(new[] { Hold.Floor }, Decide("auto", (null, 2500)));       // nothing above: a tall stand
            Assert.Equal(new[] { Hold.Floor }, Decide("auto", (7000, 1100)));       // rod over max_rod, leg within max_leg
            Assert.Equal(new[] { Hold.OnFloor }, Decide("auto", (3000, 20)));       // lying on the floor
        }

        [Fact]
        public void Both_over_the_limits_is_none_and_an_error()
        {
            Assert.Equal(new[] { Hold.None }, Decide("auto", (7000, 1500)));
            Assert.Equal(new[] { Hold.None }, Decide("auto", (null, null)));
            Assert.Equal(new[] { Hold.None }, Decide("ceiling", (6500, 800)));    // ceiling forced, rod over max_rod
            var tight = SupportLimits.From(Data("support_config.json"), new JObject { ["global"] = new JObject { ["max_rod_mm"] = 800 } }, null);
            Assert.Equal(Hold.None, Mounting.Decide(new[] { ((double?)1000, (double?)3000) }, "auto", tight.MaxRodMm, tight.MaxLegMm, 55)[0]);
        }

        [Fact]
        public void One_kind_along_a_run_where_the_limits_allow()
        {
            // most supports prefer the floor: the whole run stands, even where the ceiling is closer
            Assert.Equal(new[] { Hold.Floor, Hold.Floor, Hold.Floor }, Decide("auto", (2000, 500), (2000, 500), (400, 500)));
            // forced floor: a stand wherever the leg allows, a hanger elsewhere
            Assert.Equal(new[] { Hold.Floor, Hold.Hanger }, Decide("floor", (2000, 500), (2000, 1500)));
        }

        [Fact]
        public void Pipe_selection_table()
        {
            var c = Config;
            Assert.Equal("pipe", c.PipeRowFor("hanger", false, 100).Key);          // DN <= 100 bare: PP-02
            Assert.Equal("pipe_large", c.PipeRowFor("hanger", false, 150).Key);    // DN > 100: PP-01 clevis
            Assert.Equal("pipe_insulated", c.PipeRowFor("hanger", true, 50).Key);  // insulated: PP-10
            Assert.Equal("pipe_clamp_insulated", c.PipeRowFor("group_clamp", true, 80).Key);
            Assert.Equal("pipe_clamp", c.PipeRowFor("group_clamp", false, 300).Key);
            Assert.Null(c.PipeRowFor("nope", false, 50));
            var lib = Data("support_families.json");
            var defaults = (JObject)lib["defaults"];
            Assert.Equal("PP-02", (string)defaults["pipe"]);
            Assert.Equal("PP-01", (string)defaults["pipe_large"]);
            Assert.Equal("PP-10", (string)defaults["pipe_insulated"]);
            // the clevis has a fischer FCH range for every DN > 100 steel pipe OD
            foreach (var od in new[] { 114.3, 139.7, 168.3, 219.1, 273, 323.9 })
                Assert.NotNull(Products.For(lib, "PP-01", od).Name);
        }

        [Fact]
        public void Floor_frame_pipes_sit_on_top_never_hang()
        {
            var lib = Data("support_families.json");
            var pp16 = lib["families"].Children<JObject>().First(f => (string)f["code"] == "PP-16");
            Assert.Contains("top of the beam", (string)pp16["description"]);
            // every part of the frame is at or below its origin (the top of the beam): nothing hangs under the pipes
            foreach (var part in pp16["parts"].Children<JObject>())
            {
                var top = (string)part["z"][1];
                Assert.True(top == "0" || top.StartsWith("-"), "part above the beam top: " + top);
            }
            Assert.Equal(new[] { "floor_frame" }, lib["key_mounts"]["pipe_floor_group"].Select(t => (string)t));
        }

        [Fact]
        public void Pipe_table_falls_back_when_the_catalogue_has_no_size()
        {
            var c = Config;
            var lib = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Data", "support_families.json")));
            var codes = new System.Collections.Generic.Dictionary<string, string> { ["pipe"] = "PP-02", ["pipe_large"] = "PP-01", ["pipe_insulated"] = "PP-10" };
            bool Fits(string k, double od) { var m = Products.For(lib, codes[k], od); return !m.HasTable || m.Ok; }
            // DN 150 modelled with OD 152 / 203: FCH (PP-01) has 165-171 and 217-221 only: FRSR (PP-02) 148-153 / 193-203
            Assert.Equal("pipe", c.PipeKeyFor("hanger", false, 150, k => true, k => Fits(k, 152))?.Key);
            Assert.Equal("pipe", c.PipeKeyFor("hanger", false, 200, k => true, k => Fits(k, 203))?.Key);
            Assert.Contains("instead", c.PipeKeyFor("hanger", false, 200, k => true, k => Fits(k, 203))?.Why);
            // a real DN 150 steel pipe (168.3) keeps PP-01
            Assert.Equal("pipe_large", c.PipeKeyFor("hanger", false, 150, k => true, k => Fits(k, 168.3))?.Key);
            // nothing fits: the row's own key (R-12 reports it)
            Assert.Equal("pipe_large", c.PipeKeyFor("hanger", false, 200, k => true, k => false)?.Key);
            // the fallback family not set: the row's key
            Assert.Equal("pipe_large", c.PipeKeyFor("hanger", false, 200, k => k != "pipe", k => Fits(k, 203))?.Key);
        }
    }
}
