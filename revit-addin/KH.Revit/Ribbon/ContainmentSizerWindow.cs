using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using KH.Revit.Commands;
using KH.Revit.Sizing;

namespace KH.Revit.Ribbon
{
    /// <summary>One cable line in the grid.</summary>
    public sealed class CableRow : INotifyPropertyChanged
    {
        string _code = "";

        public string Code
        {
            get => _code;
            set
            {
                _code = value ?? "";
                Changed(nameof(Code));
                Changed(nameof(CatalogInfo));
            }
        }

        public string OdMm { get; set; } = "";
        public string Qty { get; set; } = "1";

        /// <summary>What the catalog says about the chosen code: OD (used for sizing), construction, supplier code.</summary>
        public string CatalogInfo
        {
            get
            {
                var code = _code.Trim();
                if (code.Length == 0) return "";
                try
                {
                    if (!Catalog.Cables.TryGetValue(code, out var c)) return "not in the catalog";
                    var od = c.OdMm.ToString("0.##", CultureInfo.InvariantCulture) + " mm";
                    var extra = string.Join(", ", new[] { c.Construction, c.Voltage, c.ProductCode }.Where(x => !string.IsNullOrEmpty(x)));
                    return extra.Length > 0 ? od + "   (" + extra + ")" : od;
                }
                catch (Exception) { return ""; }
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>
    /// KH Containment Sizer window (built in code, no XAML): cables grid,
    /// system and options, live result, and Apply to the selected elements.
    /// </summary>
    public sealed class ContainmentSizerWindow : Window
    {
        readonly ObservableCollection<CableRow> _rows = new ObservableCollection<CableRow>();
        readonly ComboBox _system;
        readonly ComboBox _formation = Combo("touching", "spaced");
        readonly ComboBox _method = Combo("fill_ratio", "single_layer");
        readonly TextBox _fill = new TextBox { Text = "40", Width = 50 };
        readonly TextBox _spare = new TextBox { Text = "25", Width = 50 };
        readonly TextBlock _result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 8, 0, 8) };
        readonly Button _apply;
        readonly List<UIElement> _trayOnly = new List<UIElement>();
        readonly List<UIElement> _notConduit = new List<UIElement>();
        const string Any = "All";
        readonly ComboBox _fCatalog = FilterCombo(), _fGroup = FilterCombo(), _fCores = FilterCombo(), _fSize = FilterCombo();
        readonly TextBlock _fCount = new TextBlock { VerticalAlignment = VerticalAlignment.Bottom, Foreground = Brushes.Gray, Margin = new Thickness(10, 0, 0, 4) };
        // The pick list of every code cell: the catalog codes that pass the filters.
        readonly ListCollectionView _codes = new ListCollectionView(Catalog.Codes.ToList());
        SizeResult _last;
        readonly UserDefaults _defaults;

        public List<CableEntry> Entries { get; private set; }
        public string SelectedSystem => (string)_system.SelectedItem;
        public string Formation => (string)_formation.SelectedItem;
        public string Method => (string)_method.SelectedItem;
        public double FillLimit => Percent(_fill) ?? 40;
        public double Spare => Percent(_spare) ?? 25;

        /// <param name="system">tray, trunking or conduit (detected from the selection)</param>
        /// <param name="project">model name, for the user's saved defaults (KH library)</param>
        public ContainmentSizerWindow(int count, string system, string currentSizes, string prefill, string project = null)
        {
            _defaults = UserDefaults.For(project);
            _formation.SelectedItem = _defaults.TrayFormation;
            _method.SelectedItem = _defaults.TrayMethod;
            _fill.Text = Pct(system == Systems.Trunking ? _defaults.TrunkingFill : _defaults.TrayFill);
            _spare.Text = Pct(system == Systems.Trunking ? _defaults.TrunkingSpare : _defaults.TraySpare);
            Title = "KH Containment Sizer";
            _system = system == Systems.Conduit ? Combo(Systems.Conduit) : Combo(Systems.Tray, Systems.Trunking);
            _system.SelectedItem = system;
            _system.IsEnabled = system != Systems.Conduit;
            Width = 820;
            Height = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");

            var root = new DockPanel { Margin = new Thickness(12) };

            // Header
            var header = new StackPanel();
            header.Children.Add(new TextBlock
            {
 Text = count + (system == Systems.Conduit ? " conduit(s)" : " cable tray(s)") + " selected" + (string.IsNullOrEmpty(currentSizes) ? "" : "   (now: " + currentSizes + ")"),
                FontWeight = FontWeights.Bold,
            });
            if (Catalog.Source == "sample")
                header.Children.Add(new TextBlock
                {
                    Text = "Sample catalog: OD values are approximate. Put the official catalog (cables.json) in " + Catalog.UserDataFolder,
                    Foreground = Brushes.DarkOrange, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
                });
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Filters for the cable code lists (the catalog has thousands of cables)
            var filters = BuildFilters();
            DockPanel.SetDock(filters, Dock.Top);
            root.Children.Add(filters);

            // Bottom: options, result, buttons
            var bottom = new StackPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);

            var gridButtons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
            gridButtons.Children.Add(MakeButton("+ Add cable", (s, e) => _rows.Add(new CableRow())));
            gridButtons.Children.Add(MakeButton("− Remove last", (s, e) => { if (_rows.Count > 0) _rows.RemoveAt(_rows.Count - 1); }));
            bottom.Children.Add(gridButtons);

            var options = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
            options.Children.Add(MakeLabel("System")); options.Children.Add(_system);
            AddOption(options, "Formation", _formation, _trayOnly);
            AddOption(options, "Method", _method, _trayOnly);
            AddOption(options, "Fill limit %", _fill, _notConduit);
            AddOption(options, "Spare %", _spare, _notConduit);
            bottom.Children.Add(options);
            var conduitNote = new TextBlock
            {
                Text = "Conduit fill: 53% for 1 cable, 31% for 2, 40% for 3 or more.",
                Foreground = Brushes.Gray, Margin = new Thickness(0, 4, 0, 0),
            };
            bottom.Children.Add(conduitNote);
            _system.SelectionChanged += (s, e) => OnSystemChanged(conduitNote);
            OnSystemChanged(conduitNote);

            bottom.Children.Add(_result);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(MakeButton("Calculate", (s, e) => Calculate()));
            _apply = MakeButton("Apply to " + count + " element(s)", (s, e) => { if (Calculate()) DialogResult = true; });
            _apply.IsEnabled = count > 0;
            _apply.FontWeight = FontWeights.Bold;
            buttons.Children.Add(_apply);
            buttons.Children.Add(MakeButton("Close", (s, e) => DialogResult = false));
            bottom.Children.Add(buttons);
            root.Children.Add(bottom);

            // Cables grid
            var grid = new DataGrid
            {
                ItemsSource = _rows,
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                Margin = new Thickness(0, 8, 0, 0),
            };
            grid.Columns.Add(TemplateColumn("Cable code (catalog)", "Code", _codes, width: 3));
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = "Catalog OD",
                Binding = new Binding("CatalogInfo") { Mode = BindingMode.OneWay },
                IsReadOnly = true,
                Width = new DataGridLength(3.2, DataGridLengthUnitType.Star),
            });
            grid.Columns.Add(TemplateColumn("or own OD mm", "OdMm", null, width: 1.2));
            grid.Columns.Add(TemplateColumn("Qty", "Qty", null, width: 1));
            root.Children.Add(grid);

            Content = root;

            try
            {
                if (!string.IsNullOrWhiteSpace(prefill))
                    foreach (var c in ContainmentSizer.Parse(prefill))
                        _rows.Add(new CableRow
                        {
                            Code = c.Code ?? "",
                            OdMm = c.OdMm?.ToString(CultureInfo.InvariantCulture) ?? "",
                            Qty = c.Qty.ToString(CultureInfo.InvariantCulture),
                        });
            }
            catch (CommandException) { /* bad KH_Cables text: start empty */ }
            if (_rows.Count == 0) _rows.Add(new CableRow());
        }

        bool Calculate()
        {
            try
            {
                Entries = ReadEntries();
                switch (SelectedSystem)
                {
                    case Systems.Conduit: _last = ContainmentSizer.SizeConduit(Entries); break;
                    case Systems.Trunking: _last = ContainmentSizer.SizeTrunking(Entries, FillLimit / 100, Spare / 100); break;
                    default: _last = ContainmentSizer.SizeTray(Entries, Formation, Method, FillLimit / 100, Spare / 100); break;
                }
                _result.Foreground = Brushes.DarkGreen;
                _result.Text = "Recommended " + SelectedSystem + ": " + _last.Summary +
                               "\n" + _last.CableCount + " cables, total area " + _last.TotalCableAreaMm2 + " mm², largest OD " + _last.MaxOdMm + " mm" +
                               (_last.Method == "fill_ratio" || _last.System == Systems.Trunking ? ", spare " + _last.SparePct + "%" : "");
                return true;
            }
            catch (CommandException ex)
            {
                _last = null;
                _result.Foreground = Brushes.Firebrick;
                _result.Text = ex.Message;
                return false;
            }
        }

        List<CableEntry> ReadEntries()
        {
            var list = new List<CableEntry>();
            foreach (var r in _rows)
            {
                var code = (r.Code ?? "").Trim();
                var odText = (r.OdMm ?? "").Trim().Replace(',', '.');
                if (code.Length == 0 && odText.Length == 0) continue;
                if (!int.TryParse((r.Qty ?? "1").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qty) || qty < 1)
                    throw new CommandException("Quantity must be a whole number of 1 or more (row " + (list.Count + 1) + ").");
                if (odText.Length > 0)
                {
                    if (!double.TryParse(odText, NumberStyles.Float, CultureInfo.InvariantCulture, out var od))
                        throw new CommandException("OD '" + r.OdMm + "' is not a number.");
                    list.Add(new CableEntry { OdMm = od, Qty = qty });
                }
                else list.Add(new CableEntry { Code = code, Qty = qty });
            }
            if (list.Count == 0) throw new CommandException("Add at least one cable.");
            return list;
        }

        // ------------------------------------------------------------- filters

        UIElement BuildFilters()
        {
            var cables = Catalog.Codes.Select(c => Catalog.Cables[c]).ToList();
            Fill(_fCatalog, cables.Select(c => c.CatalogName).Distinct());
            Fill(_fGroup, Groups.All.Where(g => cables.Any(c => c.Group == g)));
            Fill(_fCores, cables.Select(c => c.Cores).Where(n => n > 0).Distinct().OrderBy(n => n).Select(n => n.ToString(CultureInfo.InvariantCulture)));
            Fill(_fSize, cables.Select(c => c.SizeMm2).Where(x => x > 0).Distinct().OrderBy(x => x).Select(Mm2));

            var panel = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            panel.Children.Add(Labelled("Catalog", _fCatalog, 150));
            panel.Children.Add(Labelled("Type (LV / MV / ELV / FIRE)", _fGroup, 150));
            panel.Children.Add(Labelled("No. of cores", _fCores, 90));
            panel.Children.Add(Labelled("Size mm²", _fSize, 90));
            var clear = MakeButton("Clear filters", (s, e) =>
            {
                foreach (var f in new[] { _fCatalog, _fGroup, _fCores, _fSize }) f.SelectedIndex = 0;
            });
            clear.VerticalAlignment = VerticalAlignment.Bottom;
            clear.Margin = new Thickness(10, 0, 0, 0);
            panel.Children.Add(clear);
            panel.Children.Add(_fCount);

            foreach (var f in new[] { _fCatalog, _fGroup, _fCores, _fSize })
                f.SelectionChanged += (s, e) => ApplyFilters();
            ApplyFilters();
            return panel;
        }

        void ApplyFilters()
        {
            string Pick(ComboBox c) => c.SelectedItem is string v && v != Any ? v : null;
            var catalog = Pick(_fCatalog);
            var group = Pick(_fGroup);
            var cores = Pick(_fCores);
            var size = Pick(_fSize);
            // A code already in a row stays, even when the new filter hides it from the list.
            var kept = _rows.Select(r => r.Code).ToList();
            _codes.Filter = o =>
            {
                if (!Catalog.Cables.TryGetValue((string)o, out var c)) return false;
                return (catalog == null || c.CatalogName == catalog)
                       && (group == null || c.Group == group)
                       && (cores == null || c.Cores.ToString(CultureInfo.InvariantCulture) == cores)
                       && (size == null || Mm2(c.SizeMm2) == size);
            };
            for (var i = 0; i < kept.Count && i < _rows.Count; i++)
                if (_rows[i].Code != kept[i]) _rows[i].Code = kept[i];
            _fCount.Text = _codes.Count + " of " + Catalog.Codes.Count + " cables";
        }

        static string Mm2(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);

        static void Fill(ComboBox combo, IEnumerable<string> values)
        {
            combo.ItemsSource = new[] { Any }.Concat(values).ToList();
            combo.SelectedIndex = 0;
        }

        static ComboBox FilterCombo() => new ComboBox { MaxDropDownHeight = 400 };

        static UIElement Labelled(string label, ComboBox combo, double width)
        {
            combo.Width = width;
            var panel = new StackPanel { Margin = new Thickness(0, 0, 10, 0) };
            panel.Children.Add(new TextBlock { Text = label, Foreground = Brushes.DimGray, Margin = new Thickness(0, 0, 0, 2) });
            panel.Children.Add(combo);
            return panel;
        }

        // ------------------------------------------------------------- helpers

        void OnSystemChanged(TextBlock conduitNote)
        {
            var sys = SelectedSystem;
            foreach (var el in _trayOnly) el.Visibility = sys == Systems.Tray ? Visibility.Visible : Visibility.Collapsed;
            foreach (var el in _notConduit) el.Visibility = sys == Systems.Conduit ? Visibility.Collapsed : Visibility.Visible;
            conduitNote.Visibility = sys == Systems.Conduit ? Visibility.Visible : Visibility.Collapsed;
            // Switching tray <-> trunking: move to the other system's default unless the user typed a value.
            if (_defaults == null) return;
            string trayFill = Pct(_defaults.TrayFill), traySpare = Pct(_defaults.TraySpare);
            string trunkFill = Pct(_defaults.TrunkingFill), trunkSpare = Pct(_defaults.TrunkingSpare);
            if (sys == Systems.Trunking)
            {
                if (_spare.Text == traySpare) _spare.Text = trunkSpare;
                if (_fill.Text == trayFill) _fill.Text = trunkFill;
            }
            else if (sys == Systems.Tray)
            {
                if (_spare.Text == trunkSpare) _spare.Text = traySpare;
                if (_fill.Text == trunkFill) _fill.Text = trayFill;
            }
        }

        static void AddOption(Panel panel, string label, UIElement control, List<UIElement> group)
        {
            var l = MakeLabel(label);
            panel.Children.Add(l);
            panel.Children.Add(control);
            group.Add(l);
            group.Add(control);
        }

        /// <param name="items">pick list for an editable combo; null = plain text box</param>
        static DataGridTemplateColumn TemplateColumn(string header, string path, System.Collections.IEnumerable items, double width)
        {
            var binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
            FrameworkElementFactory factory;
            if (items != null)
            {
                factory = new FrameworkElementFactory(typeof(ComboBox));
                factory.SetValue(ComboBox.IsEditableProperty, true);
                // shared filtered view: never let one row's pick move the others
                factory.SetValue(Selector.IsSynchronizedWithCurrentItemProperty, false);
                factory.SetValue(ItemsControl.ItemsSourceProperty, items);
                // about 2000 catalog codes: only draw the visible ones
                factory.SetValue(ItemsControl.ItemsPanelProperty,
                    new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel))));
                factory.SetBinding(ComboBox.TextProperty, binding);
            }
            else
            {
                factory = new FrameworkElementFactory(typeof(TextBox));
                factory.SetBinding(TextBox.TextProperty, binding);
            }
            return new DataGridTemplateColumn
            {
                Header = header,
                CellTemplate = new DataTemplate { VisualTree = factory },
                Width = new DataGridLength(width, DataGridLengthUnitType.Star),
            };
        }

        static ComboBox Combo(params string[] items)
        {
            var c = new ComboBox { Width = 110, ItemsSource = items, SelectedIndex = 0 };
            return c;
        }

        static TextBlock MakeLabel(string text) =>
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0) };

        static Button MakeButton(string text, RoutedEventHandler onClick)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4, 0, 0, 0) };
            b.Click += onClick;
            return b;
        }

        static string Pct(double fraction) => (fraction * 100).ToString("0.##", CultureInfo.InvariantCulture);

        static double? Percent(TextBox box) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
    }
}
