using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KH.Revit.Commands;
using KH.Revit.Supports;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ribbon
{
    public sealed class SupportsWindow : Window
    {
        const string Simple = "KH simple support (Generic Model, no family needed)";
        const string SimpleWall = "KH simple wall bracket (Generic Model, no family needed)";
        readonly Autodesk.Revit.UI.UIApplication _uiapp;
        readonly string _project;
        readonly RadioButton _scopeSel, _scopeView, _scopeAll;
        readonly Dictionary<string, CheckBox> _systems = new Dictionary<string, CheckBox>();
        readonly Dictionary<string, ObservableCollection<SupportRule>> _rules = new Dictionary<string, ObservableCollection<SupportRule>>();
        readonly Dictionary<string, ComboBox> _families = new Dictionary<string, ComboBox>();
        readonly Func<List<(string Label, string Value, string Mount)>> _options;
        static readonly (string Key, string Label)[] FamilyRows =
        {
            ("tray", "Cable trays"), ("duct", "Rectangular ducts"), ("duct_round", "Round ducts"), ("pipe", "Pipes DN ≤ 100, bare"), ("conduit", "Conduits"),
            ("pipe_large", "Pipes DN > 100, bare"), ("pipe_insulated", "Insulated pipes"),
            ("tray_wall", "Trays by a wall"), ("duct_wall", "Ducts by a wall"), ("pipe_wall", "Pipes by a wall"),
            ("pipe_wall_small", "Pipes ≤ 50 mm by a wall"), ("conduit_wall", "Conduits by a wall"),
            ("conduit_soffit", "Conduits under the slab"),
            ("conduit_group", "Conduit group: trapeze (tiers)"), ("conduit_clamp", "Conduit group: strut clamp"),
            ("pipe_group", "Pipe group: trapeze"), ("pipe_clamp", "Pipe group: clamp"), ("pipe_clamp_insulated", "Pipe group: insulated"),
            ("tray_floor", "Trays on the floor"), ("duct_floor", "Ducts on the floor"), ("duct_round_floor", "Round ducts on the floor"), ("pipe_floor", "Pipes on the floor"),
            ("conduit_floor", "Conduits on the floor"), ("pipe_floor_group", "Pipe group on the floor"),
            ("tray_stack", "Stacked trays, one service"), ("stack", "Stacked runs, mixed services"), ("floor_stack", "Stacked runs on the floor"),
            ("mixed_trapeze", "Mixed services side by side"), ("mixed_floor", "Mixed services side by side, floor"),
            ("brace_lateral", "Sway brace across (R-09)"), ("brace_longitudinal", "Sway brace along (R-09)"),
            ("tray_riser_slab", "Tray riser at a slab"), ("tray_riser_wall", "Tray riser on a wall"),
            ("duct_riser_slab", "Duct riser at a slab"), ("duct_riser_wall", "Duct riser on a wall"),
            ("duct_round_riser_slab", "Round duct riser, slab"), ("duct_round_riser_wall", "Round duct riser, wall"),
            ("pipe_riser_slab", "Pipe riser at a slab"), ("pipe_riser_wall", "Pipe riser on a wall"),
            ("conduit_riser_slab", "Conduit riser at a slab"), ("conduit_riser_wall", "Conduit riser on a wall"),
        };
        readonly CheckBox _wall = new CheckBox { Content = "Wall bracket (not a hanger) when a wall is within", IsChecked = true, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBox _wallGap = new TextBox { Text = "0.3", Width = 50 };
        readonly ComboBox _mount = new ComboBox { Width = 430 };
        static readonly (string Value, string Label)[] Mounts =
        {
            ("auto", "Auto: wall bracket beside a wall, floor stand where the floor is closer, else hanger (default)"),
            ("ceiling", "Always hang from the ceiling / slab (no wall brackets)"),
            ("wall", "Always wall brackets (nearest wall within 3 m; hanger where there is none)"),
            ("floor", "Always on the floor / roof below (stands and frames; hanger where there is no floor)"),
        };
        readonly CheckBox _group = new CheckBox { Content = "Pipes side by side at the same level (gap ≤ 300 mm): one shared trapeze, a clamp per pipe", IsChecked = true };
        readonly CheckBox _risers = new CheckBox { Content = "Vertical runs (risers): a support on every slab they pass through, wall brackets between floors", IsChecked = true };
        readonly CheckBox _braces = new CheckBox { Content = "Draw sway braces (R-09); off: the braces are only listed in the report and the quantities", IsChecked = false };
        readonly CheckBox _stack = new CheckBox { Content = "Trays / ducts stacked above each other: one multi-tier support (common rods, a channel per tier)", IsChecked = true };
        readonly TextBox _widthParam = new TextBox { Text = "Width", Width = 120 };
        readonly TextBox _rodParam = new TextBox { Text = "Rod Length", Width = 120 };
        readonly CheckBox _links = new CheckBox { Content = "Look for slabs, beams and walls in linked models too", IsChecked = true };
        readonly CheckBox _allowUnassigned = new CheckBox { Content = "Place even where no catalogue product fits (KH_Product left empty; the report still lists them)", IsChecked = false };
        readonly CheckBox _replace = new CheckBox { Content = "Replace the KH supports already on these runs", IsChecked = true };
        readonly TextBox _maxRod = new TextBox { Text = "6", Width = 50 };
        readonly TextBlock _result = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8), FontSize = 13 };
        readonly TabControl _tabs = new TabControl { Height = 190 };

        public JObject Args { get; private set; }

        public SupportsWindow(Autodesk.Revit.UI.UIApplication uiapp, string project, int selected, Func<List<(string Label, string Value, string Mount)>> options)
        {
            _options = options;
            _uiapp = uiapp;
            _project = project;
            Title = "KH MEP Supports";
            Width = 820;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");

            var root = new StackPanel { Margin = new Thickness(14) };

            // runs
            _scopeSel = new RadioButton { Content = $"Selected runs ({selected})", IsEnabled = selected > 0, IsChecked = selected > 0, Margin = new Thickness(0, 0, 16, 0) };
            _scopeView = new RadioButton { Content = "Everything in the active view", IsChecked = selected == 0, Margin = new Thickness(0, 0, 16, 0) };
            _scopeAll = new RadioButton { Content = "Whole model" };
            root.Children.Add(Heading("Runs"));
            root.Children.Add(Row(_scopeSel, _scopeView, _scopeAll));
            var systems = new[] { ("duct", "Ducts"), ("pipe", "Pipes"), ("tray", "Cable trays"), ("conduit", "Conduits") };
            var sysRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var (key, label) in systems)
            {
                var cb = new CheckBox { Content = label, IsChecked = true, Margin = new Thickness(0, 0, 16, 0) };
                _systems[key] = cb;
                sysRow.Children.Add(cb);
            }
            root.Children.Add(sysRow);

            // rules
            root.Children.Add(Heading("Maximum spacing (per system and size)"));
            var all = SupportRules.For(project);
            foreach (var (key, label) in systems)
            {
                _rules[key] = new ObservableCollection<SupportRule>(all[key]);
                _tabs.Items.Add(new TabItem { Header = label, Content = RulesGrid(_rules[key]) });
            }
            root.Children.Add(_tabs);
            var save = new Button { Content = "Save for this project", Padding = new Thickness(8, 2, 8, 2) };
            var saveAll = new Button { Content = "Save as my default", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0) };
            var reset = new Button { Content = "Back to standard", Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(6, 0, 0, 0) };
            save.Click += (s, e) => SaveRules(_project);
            saveAll.Click += (s, e) => SaveRules(null);
            reset.Click += (s, e) => ResetRules();
            root.Children.Add(Row(save, saveAll, reset));
            root.Children.Add(new TextBlock
            {
                Text = "Size = nominal diameter (pipes, conduits, round ducts) or width (rectangular ducts, trays). The first matching row is used; " +
                       "'Match' limits a row to types whose name contains it (e.g. PVC). Conduits: NEC 2017; trays, ducts and pipes: project defaults, set yours.",
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, FontSize = 11, Margin = new Thickness(0, 4, 0, 0),
            });

            // support type
            root.Children.Add(Heading("Support family per system"));
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var (key, label) in FamilyRows)
            {
                grid.RowDefinitions.Add(new RowDefinition());
                var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
                var combo = new ComboBox { Margin = new Thickness(0, 2, 0, 2) };
                Grid.SetRow(text, grid.RowDefinitions.Count - 1);
                Grid.SetRow(combo, grid.RowDefinitions.Count - 1);
                Grid.SetColumn(combo, 1);
                grid.Children.Add(text);
                grid.Children.Add(combo);
                _families[key] = combo;
            }
            root.Children.Add(grid);
            FillFamilies();
            var create = new Button { Content = "Create KH support families…", Padding = new Thickness(8, 2, 8, 2) };
            create.Click += (s, e) => CreateFamilies();
            root.Children.Add(Row(create, new TextBlock
            {
                Text = "   Builds the 71 KH families (trapezes, fischer clamps, straps, stands, frames, brackets, bracing, fixings) and loads them.",
                Foreground = Brushes.Gray, FontSize = 11, VerticalAlignment = VerticalAlignment.Center,
            }));
            root.Children.Add(Row(new TextBlock { Text = "Other families - width parameter:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, _widthParam,
                                  new TextBlock { Text = "   Rod length parameter:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, _rodParam));
            root.Children.Add(new TextBlock
            {
                Text = "Your own family: origin at the centre of the top of the support bar (underside of the run), X axis across the run. " +
                       "KH families set their own parameters (KH Width, KH Service OD, KH Rod Length / KH Leg Height).",
                Foreground = Brushes.Gray, FontSize = 11, TextWrapping = TextWrapping.Wrap,
            });
            foreach (var (value, label) in Mounts) _mount.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            _mount.SelectedIndex = 0;
            _mount.SelectionChanged += (s, e) => _wall.IsEnabled = _wallGap.IsEnabled = (string)((ComboBoxItem)_mount.SelectedItem).Tag == "auto";
            root.Children.Add(Row(new TextBlock { Text = "Support type:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, _mount));
            root.Children.Add(Row(_links));
            root.Children.Add(Row(_wall, new TextBlock { Text = " ", VerticalAlignment = VerticalAlignment.Center }, _wallGap,
                                  new TextBlock { Text = " m of the side of the run (rods are not hung there)", VerticalAlignment = VerticalAlignment.Center }));
            root.Children.Add(Row(_stack));
            root.Children.Add(Row(_group));
            root.Children.Add(Row(_risers));
            root.Children.Add(Row(_braces));
            root.Children.Add(Row(new TextBlock { Text = "Longest rod (m):", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) }, _maxRod,
                                  new TextBlock { Text = "   " }, _replace));

            root.Children.Add(Row(_allowUnassigned));
            root.Children.Add(_result);
            var preview = new Button { Content = "Preview", Padding = new Thickness(14, 4, 14, 4) };
            var place = new Button { Content = "Place supports", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = true };
            var export = new Button { Content = "Export supports to Excel", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
            var report = new Button { Content = "Report to Excel", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
            report.Click += (s, e) => Report();
            var cancel = new Button { Content = "Close", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            preview.Click += (s, e) => Preview();
            place.Click += (s, e) => { if (Build() is JObject a) { Args = a; DialogResult = true; } };
            export.Click += (s, e) => Export();
            var check = new Button { Content = "Check model", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0),
                                     ToolTip = "R-15: checks the KH supports already placed (duplicates, legs, clamp sizes, hangers under frames, upper-tier instances, hydronic pipes)" };
            check.Click += (s, e) => CheckModel();
            root.Children.Add(Row(preview, report, place, export, check, cancel));
            Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 900 };
        }

        static TextBlock Heading(string text) => new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 12, 0, 4) };

        static StackPanel Row(params UIElement[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
            foreach (var i in items) row.Children.Add(i);
            return row;
        }

        static DataGrid RulesGrid(ObservableCollection<SupportRule> rows)
        {
            var grid = new DataGrid { ItemsSource = rows, AutoGenerateColumns = false, CanUserAddRows = true, CanUserDeleteRows = true, HeadersVisibility = DataGridHeadersVisibility.Column };
            grid.Columns.Add(new DataGridTextColumn { Header = "Match (type name)", Binding = new System.Windows.Data.Binding("Match"), Width = 120 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Up to size (mm)", Binding = new System.Windows.Data.Binding("MaxSizeMm") { TargetNullValue = "" }, Width = 100 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Spacing (m)", Binding = new System.Windows.Data.Binding("SpacingM"), Width = 80 });
            grid.Columns.Add(new DataGridTextColumn { Header = "From ends (m)", Binding = new System.Windows.Data.Binding("EndM"), Width = 90 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Source", Binding = new System.Windows.Data.Binding("Source"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            return grid;
        }

        bool ValidRules(out string error)
        {
            foreach (var kv in _rules)
                foreach (var r in kv.Value)
                    if (r.SpacingM < 0.1 || r.SpacingM > 20 || r.EndM < 0 || r.EndM > r.SpacingM)
                    {
                        error = $"{kv.Key}: spacing 0.1-20 m and 'from ends' between 0 and the spacing ({r.Describe}).";
                        return false;
                    }
            error = null;
            return true;
        }

        void SaveRules(string project)
        {
            if (!ValidRules(out var error)) { _result.Text = error; return; }
            foreach (var kv in _rules)
                SupportRules.Save(kv.Key, kv.Value.ToList(), project);
            _result.Text = project == null ? "Saved as your default rules (all projects)." : $"Saved for project {project}.";
        }

        void ResetRules()
        {
            foreach (var key in _rules.Keys.ToList())
            {
                SupportRules.Save(key, null, _project);
                SupportRules.Save(key, null, null);
            }
            var all = SupportRules.For(_project);
            foreach (var kv in _rules)
            {
                kv.Value.Clear();
                foreach (var r in all[kv.Key]) kv.Value.Add(r);
            }
            _result.Text = "Back to the standard rules (your saved rules for this project and your defaults were removed).";
        }

                JObject Build()
        {
            if (!ValidRules(out var error)) { _result.Text = error; return null; }
            var systems = _systems.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
            if (systems.Count == 0) { _result.Text = "Tick at least one system."; return null; }
            if (!double.TryParse(_maxRod.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var maxRod) || maxRod <= 0)
            {
                _result.Text = "Longest rod: a number of metres, e.g. 6.";
                return null;
            }
            if (!double.TryParse(_wallGap.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var wallGap) || wallGap < 0 || wallGap > 3)
            {
                _result.Text = "Wall distance: metres between 0 and 3, e.g. 0.3.";
                return null;
            }
            // the rules on screen are used as they are (saved or not)
            var rules = new JObject();
            foreach (var kv in _rules) rules[kv.Key] = new JArray(kv.Value.Select(r => r.ToJson()));
            var a = new JObject
            {
                ["systems"] = new JArray(systems),
                ["include_links"] = _links.IsChecked == true,
                ["max_rod_m"] = maxRod,
                ["wall_brackets"] = _wall.IsChecked == true,
                ["wall_gap_m"] = wallGap,
                ["stack_tiers"] = _stack.IsChecked == true,
                ["group_pipes"] = _group.IsChecked == true,
                ["risers"] = _risers.IsChecked == true,
                ["braces"] = _braces.IsChecked == true,
                ["mount"] = (string)((ComboBoxItem)_mount.SelectedItem).Tag,
                ["replace"] = _replace.IsChecked == true,
                ["allow_unassigned"] = _allowUnassigned.IsChecked == true,
                ["project"] = _project,
                ["rules"] = rules,
            };
            if (_scopeView.IsChecked == true) a["view"] = true;
            else if (_scopeAll.IsChecked == true) a["all"] = true;
            var types = new JObject();
            foreach (var kv in _families)
                if ((kv.Value.SelectedItem as ComboBoxItem)?.Tag is string value) types[kv.Key] = value;
            if (types.Count > 0)
            {
                a["family_types"] = types;
                a["width_parameter"] = _widthParam.Text.Trim();
                a["rod_parameter"] = _rodParam.Text.Trim();
            }
            return a;
        }

        void Preview()
        {
            var a = Build();
            if (a == null) return;
            try
            {
                var r = JObject.FromObject(CommandRegistry.Run(_uiapp, "preview_supports", a, Origin.User));
                var lines = new List<string> { $"{r["supports"]} support(s) on {r["runs"]} run(s):" };
                foreach (var p in r["by_system"].Children<JProperty>())
                {
                    var v = p.Value;
                    lines.Add($"  {p.Name}: {v["supports"]} on {v["runs"]} run(s), {v["length_m"]} m" +
                              ((int)v["wall_brackets"] > 0 ? $", {v["wall_brackets"]} wall bracket(s)" : "") +
                              ((int)v["no_wall"] > 0 ? $", {v["no_wall"]} with no wall within 3 m (hangers there)" : "") +
                              ((int)v["upper_tiers"] > 0 ? $", {v["upper_tiers"]} on a multi-tier support with the run below" : "") +
                              ((int)v["group_supports"] > 0 ? $", {v["group_supports"]} shared pipe-group support(s) ({v["on_group_supports"]} clamps)" : "") +
                              ((int)v["floor"] > 0 ? $", {v["floor"]} on the floor" : "") +
                              ((int)v["on_floor"] > 0 ? $", {v["on_floor"]} not placed (the run lies on the floor)" : "") +
                              ((int)v["no_floor"] > 0 ? $", {v["no_floor"]} with no floor below (hangers there)" : "") +
                              ((int)v["riser_on_slabs"] > 0 ? $", {v["riser_on_slabs"]} riser support(s) on slabs" : "") +
                              ((int)v["riser_wall_brackets"] > 0 ? $", {v["riser_wall_brackets"]} riser wall bracket(s)" : "") +
                              ((int)v["riser_no_wall"] > 0 ? $", {v["riser_no_wall"]} riser support(s) with no wall within 1 m (not placed)" : "") +
                              ((int)v["soffit_straps"] > 0 ? $", {v["soffit_straps"]} strap(s) on the soffit" : "") +
                              ((int)v["no_structure"] > 0 ? $", {v["no_structure"]} with no slab / beam above" : "") +
                              ((int)v["skipped_runs"] > 0 ? $", {v["skipped_runs"]} run(s) skipped (vertical, curved or too short)" : ""));
                }
                // the validation report (R-14): Errors block Place supports
                var errors = (int)r["errors"];
                var warnings = (int)r["warnings"];
                var groups = r["conduit_groups"];
                if ((int)groups["stations"] > 0)
                    lines.Add($"  conduit groups: {groups["stations"]} shared support(s), {groups["channels"]} channel(s), {groups["clamps"]} strut clamp(s), {groups["rods"]} rods");
                lines.Add(errors == 0 && warnings == 0 ? "Report: no errors, no warnings."
                    : $"Report: {errors} Error(s), {warnings} Warning(s)" + ((bool)r["can_place"] ? "" : " - Place supports is blocked until the Errors are fixed") + ":");
                foreach (var i in r["issues"].Children<JObject>().Take(14))
                    lines.Add($"  {i["severity"]} | {i["rule"]} | {string.Join(", ", i["ids"].Select(t => (string)t))} | {i["message"]}");
                var more = r["issues"].Count() - 14 + (int)r["more_issues"];
                if (more > 0) lines.Add($"  ... {more} more (Report to Excel)");
                _result.Text = string.Join("\n", lines);
            }
            catch (CommandException ex) { _result.Text = ex.Message; }
        }

        void Report()
        {
            var a = Build();
            if (a == null) return;
            try
            {
                a["excel"] = true;
                var r = JObject.FromObject(CommandRegistry.Run(_uiapp, "preview_supports", a, Origin.User));
                var file = (string)r["excel"]?["report"];
                _result.Text = $"Report: {r["errors"]} Error(s), {r["warnings"]} Warning(s) -> {file}" +
                               (r["excel"]?["boq"]?.Type == JTokenType.String ? $"\nStation BOQ -> {r["excel"]["boq"]}" : "");
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true }); }
                catch (Exception) { /* no Excel: the path is shown */ }
            }
            catch (CommandException ex) { _result.Text = ex.Message; }
        }

        void CheckModel()
        {
            try
            {
                var r = JObject.FromObject(CommandRegistry.Run(_uiapp, "check_supports", new JObject { ["excel"] = true }, Origin.User));
                var lines = new List<string> { $"Model check (R-15) of {r["supports"]} KH support(s): " + ((bool)r["pass"] ? "PASS" : "FAIL") };
                foreach (var kv in (JObject)r["counts"]) lines.Add($"  {kv.Key}: {kv.Value}");
                if (r["excel"]?.Type == JTokenType.String) lines.Add("Report -> " + r["excel"]);
                _result.Text = string.Join("\n", lines);
            }
            catch (CommandException ex) { _result.Text = ex.Message; }
        }

        void FillFamilies()
        {
            var options = _options();
            var lib = FamilyBuilder.Library();
            var defaults = (JObject)lib["defaults"];
            var keyMounts = (JObject)lib["key_mounts"];
            foreach (var (key, _) in FamilyRows)
            {
                var combo = _families[key];
                var wallRow = (key.EndsWith("_wall", StringComparison.Ordinal) && !key.Contains("_riser_")) || key == "pipe_wall_small";
                var baseRow = !key.Contains("_") || key == "duct_round" || key == "pipe_large" || key == "pipe_insulated";
                var allowed = (keyMounts?[key] as JArray)?.Select(t => (string)t).ToList() ?? new List<string>();
                var keep = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
                combo.Items.Clear();
                combo.Items.Add(new ComboBoxItem { Content = wallRow ? SimpleWall : Simple, Tag = SupportCommands.SimpleValue });
                // the KH default even when not loaded yet: Place supports builds it
                var code = (string)defaults[key];
                if (code != null && !options.Any(o => string.Equals(o.Value, code, StringComparison.OrdinalIgnoreCase)))
                    combo.Items.Add(new ComboBoxItem { Content = $"{code}  (KH default, built when you place)", Tag = code });
                // each row: the KH families of its mounts; your own families on the system rows
                foreach (var (label, value, mount) in options.Where(o => o.Mount == null ? baseRow : allowed.Contains(o.Mount)))
                    combo.Items.Add(new ComboBoxItem { Content = label, Tag = value });
                var want = keep ?? (string)defaults[key];
                var match = combo.Items.Cast<ComboBoxItem>().FirstOrDefault(i => i.Tag is string t && string.Equals(t, want, StringComparison.OrdinalIgnoreCase));
                combo.SelectedItem = match ?? combo.Items[0];
            }
        }

        void CreateFamilies()
        {
            try
            {
                Cursor = System.Windows.Input.Cursors.Wait;
                var r = JObject.FromObject(CommandRegistry.Run(_uiapp, "create_support_families", new JObject(), Origin.User));
                var lines = new List<string> { $"{r["built"]} KH families built and loaded, {r["failed"]} failed, {r["with_warnings"]} with warnings. Folder: {r["folder"]}" };
                foreach (var f in r["families"].Children<JObject>().Where(f => (string)f["status"] != "ok").Take(8))
                    lines.Add($"  {f["code"]}: {f["status"]} {f["message"]} {string.Join("; ", (f["warnings"] as JArray)?.Take(2).Select(w => (string)w) ?? new string[0])}");
                _result.Text = string.Join("\n", lines);
                FillFamilies();
            }
            catch (CommandException ex) { _result.Text = ex.Message; }
            finally { Cursor = null; }
        }

        void Export()
        {
            try
            {
                var r = JObject.FromObject(CommandRegistry.Run(_uiapp, "export_supports", new JObject(), Origin.User));
                _result.Text = $"{r["supports"]} support(s) exported to {r["file"]}";
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo((string)r["file"]) { UseShellExecute = true }); }
                catch (Exception) { /* no Excel: the path is shown */ }
            }
            catch (CommandException ex) { _result.Text = ex.Message; }
        }
    }
}
