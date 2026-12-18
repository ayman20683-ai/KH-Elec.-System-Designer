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
        RadioButton _scopeSel, _scopeView, _scopeAll;
        readonly Dictionary<string, System.Windows.Controls.Primitives.ToggleButton> _systems = new Dictionary<string, System.Windows.Controls.Primitives.ToggleButton>();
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
        readonly TextBox _wallGap = new TextBox { Text = "0.3", Width = 54, Margin = new Thickness(6, 0, 6, 0) };
        readonly ComboBox _mount = new ComboBox { Margin = new Thickness(0, 0, 0, 6) };
        static readonly (string Value, string Label)[] Mounts =
        {
            ("auto", "Auto: wall bracket beside a wall, floor stand where the floor is closer, else hanger (default)"),
            ("ceiling", "Always hang from the ceiling / slab (no wall brackets)"),
            ("wall", "Always wall brackets (nearest wall within 3 m; hanger where there is none)"),
            ("floor", "Always on the floor / roof below (stands and frames; hanger where there is no floor)"),
        };
        readonly CheckBox _group = new CheckBox { Content = "Pipes side by side (gap ≤ 300 mm): one shared trapeze, a clamp per pipe", IsChecked = true };
        readonly CheckBox _risers = new CheckBox { Content = "Risers: a support on every slab, wall brackets between floors", IsChecked = true };
        readonly CheckBox _braces = new CheckBox { Content = "Draw sway braces (R-09) - off: listed in the report and quantities only", IsChecked = false };
        readonly CheckBox _stack = new CheckBox { Content = "Stacked trays / ducts: one multi-tier support (a channel per tier)", IsChecked = true };
        readonly TextBox _widthParam = new TextBox { Text = "Width", Width = 130 };
        readonly TextBox _rodParam = new TextBox { Text = "Rod Length", Width = 130 };
        readonly CheckBox _links = new CheckBox { Content = "Look for slabs, beams and walls in linked models too", IsChecked = true };
        readonly CheckBox _allowUnassigned = new CheckBox { Content = "Place even where no catalogue product fits (KH_Product left empty)", IsChecked = false };
        readonly CheckBox _replace = new CheckBox { Content = "Replace the KH supports already on these runs", IsChecked = true };
        readonly TextBox _maxRod = new TextBox { Text = "6", Width = 54, Margin = new Thickness(6, 0, 6, 0) };
        readonly TextBlock _result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12.5 };
        readonly TabControl _ruleTabs = new TabControl();
        readonly ObservableCollection<IssueRow> _issues = new ObservableCollection<IssueRow>();
        readonly System.Windows.Data.ListCollectionView _issueView;
        readonly ComboBox _ruleFilter = new ComboBox { Width = 120, Margin = new Thickness(0, 0, 8, 0) };
        readonly TextBox _search = new TextBox { Width = 180 };
        readonly Dictionary<string, TextBlock> _stats = new Dictionary<string, TextBlock>();

        public JObject Args { get; private set; }

        /// <summary>One line of the R-14 report on the right.</summary>
        public sealed class IssueRow
        {
            public string Severity { get; set; }
            public string Rule { get; set; }
            public string Ids { get; set; }
            public string Message { get; set; }
        }

        static readonly (string Title, string[] Keys)[] FamilyGroups =
        {
            ("Hung from the slab", new[] { "tray", "duct", "duct_round", "pipe", "pipe_large", "pipe_insulated", "conduit", "conduit_soffit" }),
            ("By a wall", new[] { "tray_wall", "duct_wall", "pipe_wall", "pipe_wall_small", "conduit_wall" }),
            ("Groups side by side", new[] { "conduit_group", "conduit_clamp", "pipe_group", "pipe_clamp", "pipe_clamp_insulated", "mixed_trapeze" }),
            ("On the floor", new[] { "tray_floor", "duct_floor", "duct_round_floor", "pipe_floor", "conduit_floor", "pipe_floor_group", "mixed_floor" }),
            ("Stacked (multi-tier)", new[] { "tray_stack", "stack", "floor_stack" }),
            ("Risers", new[] { "tray_riser_slab", "tray_riser_wall", "duct_riser_slab", "duct_riser_wall", "duct_round_riser_slab", "duct_round_riser_wall",
                               "pipe_riser_slab", "pipe_riser_wall", "conduit_riser_slab", "conduit_riser_wall" }),
            ("Sway bracing (R-09)", new[] { "brace_lateral", "brace_longitudinal" }),
        };

        public SupportsWindow(Autodesk.Revit.UI.UIApplication uiapp, string project, int selected, Func<List<(string Label, string Value, string Mount)>> options)
        {
            _options = options;
            _uiapp = uiapp;
            _project = project;
            Title = "KH BIM Tools · MEP Supports";
            Width = 1260;
            Height = 820;
            MinWidth = 1000;
            MinHeight = 600;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            KH.Revit.Ui.KhTheme.Apply(this, "supports");
            _issueView = new System.Windows.Data.ListCollectionView(_issues);

            var dock = new DockPanel();
            var header = KH.Revit.Ui.KhTheme.Header(this, "supports", "MEP Supports", project, SupportRules.Config().RuleVersion, ShowHelp);
            DockPanel.SetDock(header, Dock.Top);
            dock.Children.Add(header);
            var footer = Footer();
            DockPanel.SetDock(footer, Dock.Bottom);
            dock.Children.Add(footer);

            var body = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(480) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tabs = new TabControl();
            tabs.Items.Add(new TabItem { Header = "Scope", Content = Scroll(ScopeTab(selected)) });
            tabs.Items.Add(new TabItem { Header = "Rules", Content = Scroll(RulesTab()) });
            tabs.Items.Add(new TabItem { Header = "Families", Content = Scroll(FamiliesTab()) });
            tabs.Items.Add(new TabItem { Header = "Options", Content = Scroll(OptionsTab()) });
            body.Children.Add(tabs);
            var right = ResultsPanel();
            Grid.SetColumn(right, 2);
            body.Children.Add(right);
            dock.Children.Add(body);
            Content = dock;
            FillFamilies();
            _result.Text = "Choose the runs and options on the left, then Preview. The report and the counts show here.";
        }

        static ScrollViewer Scroll(UIElement content) =>
            new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(0, 0, 4, 0) };

        static StackPanel Stack(params UIElement[] items)
        {
            var p = new StackPanel();
            foreach (var i in items) p.Children.Add(i);
            return p;
        }

        static TextBlock Label(string text) => new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };

        // ------------------------------------------------------------ tabs

        UIElement ScopeTab(int selected)
        {
            _scopeSel = new RadioButton { Content = $"Selected runs ({selected})", IsEnabled = selected > 0, IsChecked = selected > 0 };
            _scopeView = new RadioButton { Content = "Everything in the active view", IsChecked = selected == 0 };
            _scopeAll = new RadioButton { Content = "Whole model" };
            var chips = new WrapPanel();
            foreach (var (key, label) in Systems)
            {
                var t = new System.Windows.Controls.Primitives.ToggleButton { Content = label, IsChecked = true, Style = TryFindResource("KH.Chip") as Style };
                _systems[key] = t;
                chips.Children.Add(t);
            }
            return Stack(
                KH.Revit.Ui.KhTheme.Card("Runs", Stack(_scopeSel, _scopeView, _scopeAll)),
                KH.Revit.Ui.KhTheme.Card("Systems", Stack(chips, Muted("Untick a system to leave its runs out.", 4))),
                KH.Revit.Ui.KhTheme.Card("Support type", Stack(_mount, Row(_wall, _wallGap, Label("m from the side of the run")))));
        }

        UIElement RulesTab()
        {
            var all = SupportRules.For(_project);
            foreach (var (key, label) in Systems)
            {
                _rules[key] = new ObservableCollection<SupportRule>(all[key]);
                _ruleTabs.Items.Add(new TabItem { Header = label, Content = RulesGrid(_rules[key]) });
            }
            _ruleTabs.Height = 300;
            var save = KH.Revit.Ui.KhTheme.Btn("Save for this project", "KH.Outline");
            var saveAll = KH.Revit.Ui.KhTheme.Btn("Save as my default");
            var reset = KH.Revit.Ui.KhTheme.Btn("Back to standard");
            save.Click += (s, e) => SaveRules(_project);
            saveAll.Click += (s, e) => SaveRules(null);
            reset.Click += (s, e) => ResetRules();
            return Stack(KH.Revit.Ui.KhTheme.Card("Maximum spacing (per system and size)", Stack(
                _ruleTabs, Row(save, saveAll, reset),
                Muted("Size = nominal diameter (pipes, conduits, round ducts) or width (rectangular ducts, trays). The first matching row is used; " +
                      "'Match' limits a row to types whose name contains it (e.g. PVC). Conduits: NEC 2017; trays, ducts and pipes: project defaults, set yours.", 8))));
        }

        UIElement FamiliesTab()
        {
            var create = KH.Revit.Ui.KhTheme.Btn("Create KH support families…", "KH.Primary");
            create.Click += (s, e) => CreateFamilies();
            var labels = FamilyRows.ToDictionary(r => r.Key, r => r.Label);
            var groups = new StackPanel();
            var first = true;
            foreach (var (title, keys) in FamilyGroups)
            {
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                foreach (var key in keys)
                {
                    grid.RowDefinitions.Add(new RowDefinition());
                    var text = new TextBlock { Text = labels[key], VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                    var combo = new ComboBox { Margin = new Thickness(0, 2, 0, 2) };
                    Grid.SetRow(text, grid.RowDefinitions.Count - 1);
                    Grid.SetRow(combo, grid.RowDefinitions.Count - 1);
                    Grid.SetColumn(combo, 1);
                    grid.Children.Add(text);
                    grid.Children.Add(combo);
                    _families[key] = combo;
                }
                groups.Children.Add(new Expander { Header = $"{title}  ({keys.Length})", Content = grid, IsExpanded = first });
                first = false;
            }
            return Stack(
                KH.Revit.Ui.KhTheme.Card("KH families", Stack(Row(create),
                    Muted("Builds the KH families (trapezes, fischer clamps, straps, stands, frames, brackets, bracing, fixings) and loads them. " +
                          "Place supports builds any default that is missing.", 6))),
                KH.Revit.Ui.KhTheme.Card("Family per support", groups),
                KH.Revit.Ui.KhTheme.Card("Your own families", Stack(
                    Row(Label("Width parameter"), _widthParam), Row(Label("Rod length parameter"), _rodParam),
                    Muted("Origin at the centre of the top of the support bar (underside of the run), X axis across the run. " +
                          "KH families set their own parameters (KH Width, KH Service OD, KH Rod Length / KH Leg Height).", 6))));
        }

        UIElement OptionsTab()
        {
            foreach (var (value, label) in Mounts) _mount.Items.Add(new ComboBoxItem { Content = label, Tag = value });
            _mount.SelectedIndex = 0;
            _mount.SelectionChanged += (s, e) => _wall.IsEnabled = _wallGap.IsEnabled = (string)((ComboBoxItem)_mount.SelectedItem).Tag == "auto";
            return Stack(
                KH.Revit.Ui.KhTheme.Card("Layout", Stack(_stack, _group, _risers, _braces)),
                KH.Revit.Ui.KhTheme.Card("Structure", Stack(_links)),
                KH.Revit.Ui.KhTheme.Card("Placing", Stack(Row(Label("Longest rod"), _maxRod, Label("m")), _replace, _allowUnassigned)));
        }

        // ------------------------------------------------------------ right: counts and report

        UIElement ResultsPanel()
        {
            var stats = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(0, 0, -8, 10) };
            foreach (var (key, label, brush) in new[]
                     {
                         ("all", "Supports", KH.Revit.Ui.KhTheme.Text), ("tray", "Trays", KH.Revit.Ui.KhTheme.Accent),
                         ("duct", "Ducts", KH.Revit.Ui.KhTheme.Purple), ("pipe", "Pipes", KH.Revit.Ui.KhTheme.Green),
                         ("conduit", "Conduits", KH.Revit.Ui.KhTheme.Muted), ("errors", "Errors", KH.Revit.Ui.KhTheme.Red),
                         ("warnings", "Warnings", KH.Revit.Ui.KhTheme.Amber),
                     })
            {
                stats.Children.Add(KH.Revit.Ui.KhTheme.Stat(label, brush, out var value));
                _stats[key] = value;
            }
            var panel = new DockPanel();
            DockPanel.SetDock(stats, Dock.Top);
            panel.Children.Add(stats);
            var summary = KH.Revit.Ui.KhTheme.Card("Summary", new ScrollViewer { Content = _result, MaxHeight = 130, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            DockPanel.SetDock(summary, Dock.Top);
            panel.Children.Add(summary);

            // the report: filter by rule, search, double-click to select the element in Revit
            _ruleFilter.SelectionChanged += (s, e) => _issueView.Refresh();
            _search.TextChanged += (s, e) => _issueView.Refresh();
            _issueView.Filter = o =>
            {
                var i = (IssueRow)o;
                var rule = _ruleFilter.SelectedItem as string;
                var q = _search.Text.Trim();
                return (rule == null || rule == "All rules" || i.Rule == rule)
                       && (q.Length == 0 || (i.Message + " " + i.Ids + " " + i.Rule).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            };
            var grid = new DataGrid { ItemsSource = _issueView, AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single };
            grid.Columns.Add(new DataGridTemplateColumn { Header = "Severity", CellTemplate = SeverityPill(), Width = 90 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Rule", Binding = new System.Windows.Data.Binding("Rule"), Width = 60 });
            grid.Columns.Add(new DataGridTextColumn { Header = "Element", Binding = new System.Windows.Data.Binding("Ids"), Width = 110 });
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = "Message", Binding = new System.Windows.Data.Binding("Message"), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                ElementStyle = new Style(typeof(TextBlock)) { Setters = { new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap) } },
            });
            grid.MouseDoubleClick += (s, e) => { if (grid.SelectedItem is IssueRow row) ShowInRevit(row); };

            var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(tools, Dock.Right);
            tools.Children.Add(_ruleFilter);
            tools.Children.Add(_search);
            bar.Children.Add(tools);
            bar.Children.Add(new TextBlock { Text = "REPORT", FontSize = 11.5, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var report = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            report.Children.Add(bar);
            var hint = Muted("Double-click a row to select and zoom to the element in Revit.", 6);
            DockPanel.SetDock(hint, Dock.Bottom);
            report.Children.Add(hint);
            report.Children.Add(grid);
            panel.Children.Add(KH.Revit.Ui.KhTheme.Box(report, new Thickness(12, 10, 12, 10), new Thickness(0)));
            SetIssues(new List<IssueRow>());
            return panel;
        }

        DataTemplate SeverityPill()
        {
            var pill = new FrameworkElementFactory(typeof(Border), "pill");
            pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            pill.SetValue(Border.PaddingProperty, new Thickness(7, 1, 7, 2));
            pill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            pill.SetResourceReference(Border.BackgroundProperty, KH.Revit.Ui.KhTheme.Amber);
            var text = new FrameworkElementFactory(typeof(TextBlock));
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Severity"));
            text.SetValue(TextBlock.ForegroundProperty, Brushes.White);
            text.SetValue(TextBlock.FontSizeProperty, 11.0);
            text.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            pill.AppendChild(text);
            var t = new DataTemplate { VisualTree = pill };
            var error = new DataTrigger { Binding = new System.Windows.Data.Binding("Severity"), Value = "Error" };
            error.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension(KH.Revit.Ui.KhTheme.Red), "pill"));
            t.Triggers.Add(error);
            return t;
        }

        void SetIssues(IEnumerable<IssueRow> rows)
        {
            _issues.Clear();
            foreach (var r in rows) _issues.Add(r);
            var keep = _ruleFilter.SelectedItem as string;
            var rules = new List<string> { "All rules" };
            rules.AddRange(_issues.Select(i => i.Rule).Distinct().OrderBy(x => x));
            _ruleFilter.ItemsSource = rules;
            _ruleFilter.SelectedItem = rules.Contains(keep) ? keep : rules[0];
            _issueView.Refresh();
        }

        void SetStats(JObject r)
        {
            foreach (var t in _stats.Values) t.Text = "–";
            if (r == null) return;
            _stats["all"].Text = (string)r["supports"] ?? "–";
            foreach (var key in new[] { "tray", "duct", "pipe", "conduit" })
                _stats[key].Text = (string)r["by_system"]?[key]?["supports"] ?? "0";
            _stats["errors"].Text = (string)r["errors"] ?? "0";
            _stats["warnings"].Text = (string)r["warnings"] ?? "0";
        }

        void ShowInRevit(IssueRow row)
        {
            try
            {
                var uidoc = _uiapp.ActiveUIDocument;
                var ids = row.Ids.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => long.TryParse(x, out var v) ? new Autodesk.Revit.DB.ElementId(v) : null)
                    .Where(id => id != null && uidoc.Document.GetElement(id) != null).ToList();
                if (ids.Count == 0) { _result.Text = $"Element {row.Ids} is not in this model (or was deleted)."; return; }
                uidoc.Selection.SetElementIds(ids);
                uidoc.ShowElements(ids);
                _result.Text = $"Selected {string.Join(", ", ids.Select(i => i.ToString()))} in Revit.";
            }
            catch (Exception ex) { _result.Text = "Cannot show the element: " + ex.Message; }
        }

        // ------------------------------------------------------------ footer and help

        UIElement Footer()
        {
            var preview = KH.Revit.Ui.KhTheme.Btn("Preview", "KH.Outline");
            var place = KH.Revit.Ui.KhTheme.Btn("Place supports", "KH.Primary");
            place.IsDefault = true;
            place.Margin = new Thickness(0);
            var export = KH.Revit.Ui.KhTheme.Btn("Export supports");
            var report = KH.Revit.Ui.KhTheme.Btn("Report to Excel");
            var check = KH.Revit.Ui.KhTheme.Btn("Check model");
            check.ToolTip = "R-15: checks the KH supports already placed (duplicates, legs, clamp sizes, hangers under frames, upper-tier instances, hydronic pipes)";
            var close = KH.Revit.Ui.KhTheme.Btn("Close");
            close.IsCancel = true;
            close.Margin = new Thickness(0, 0, 18, 0);
            preview.Click += (s, e) => Preview();
            report.Click += (s, e) => Report();
            export.Click += (s, e) => Export();
            check.Click += (s, e) => CheckModel();
            place.Click += (s, e) => { if (Build() is JObject a) { Args = a; DialogResult = true; } };
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var b in new[] { close, check, report, export, preview, place }) right.Children.Add(b);
            var bar = new DockPanel();
            DockPanel.SetDock(right, Dock.Right);
            bar.Children.Add(right);
            bar.Children.Add(Muted("KH BIM Tools · KH Elec.", 0));
            var host = new Border { Child = bar, Padding = new Thickness(16, 10, 16, 10), BorderThickness = new Thickness(0, 1, 0, 0) };
            host.SetResourceReference(Border.BackgroundProperty, KH.Revit.Ui.KhTheme.Panel);
            host.SetResourceReference(Border.BorderBrushProperty, KH.Revit.Ui.KhTheme.Line);
            return host;
        }

        void ShowHelp() => MessageBox.Show(this,
            "1. Scope: pick the runs (selection, active view or whole model) and the systems.\n" +
            "2. Rules: maximum spacing per system and size; save them for the project or as your default.\n" +
            "3. Families: Create KH support families once, then choose the family for each kind of support.\n" +
            "4. Options: multi-tier stacks, pipe groups, risers, braces, longest rod.\n" +
            "5. Preview: the counts and the report (R-14) show on the right. Errors block Place supports;\n" +
            "   double-click a row to select the element in Revit.\n" +
            "6. Place supports. Check model (R-15) checks the KH supports already in the model.",
            "KH MEP Supports - Help", MessageBoxButton.OK, MessageBoxImage.Information);

        static readonly (string Key, string Label)[] Systems = { ("tray", "Cable trays"), ("duct", "Ducts"), ("pipe", "Pipes"), ("conduit", "Conduits") };

        static TextBlock Muted(string text, double top)
        {
            var t = KH.Revit.Ui.KhTheme.MutedText(text);
            t.Margin = new Thickness(0, top, 0, 0);
            return t;
        }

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
                if ((int)r["more_issues"] > 0) lines.Add($"  the report below shows the first {r["issues"].Count()}; {r["more_issues"]} more in Report to Excel");
                _result.Text = string.Join("\n", lines);
                SetStats(r);
                SetIssues(r["issues"].Children<JObject>().Select(i => new IssueRow
                {
                    Severity = (string)i["severity"], Rule = (string)i["rule"],
                    Ids = string.Join(", ", i["ids"].Select(t => (string)t)), Message = (string)i["message"],
                }));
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
