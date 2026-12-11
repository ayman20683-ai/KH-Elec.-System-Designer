using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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
        SizeResult _last;

        public List<CableEntry> Entries { get; private set; }
        public string SelectedSystem => (string)_system.SelectedItem;
        public string Formation => (string)_formation.SelectedItem;
        public string Method => (string)_method.SelectedItem;
        public double FillLimit => Percent(_fill) ?? 40;
        public double Spare => Percent(_spare) ?? 25;

        /// <param name="system">tray, trunking or conduit (detected from the selection)</param>
        public ContainmentSizerWindow(int count, string system, string currentSizes, string prefill)
        {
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
            grid.Columns.Add(TemplateColumn("Cable code (catalog)", "Code", editableCombo: true, width: 3));
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = "Catalog OD",
                Binding = new Binding("CatalogInfo") { Mode = BindingMode.OneWay },
                IsReadOnly = true,
                Width = new DataGridLength(3.2, DataGridLengthUnitType.Star),
            });
            grid.Columns.Add(TemplateColumn("or own OD mm", "OdMm", editableCombo: false, width: 1.2));
            grid.Columns.Add(TemplateColumn("Qty", "Qty", editableCombo: false, width: 1));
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

        // ------------------------------------------------------------- helpers

        void OnSystemChanged(TextBlock conduitNote)
        {
            var sys = SelectedSystem;
            foreach (var el in _trayOnly) el.Visibility = sys == Systems.Tray ? Visibility.Visible : Visibility.Collapsed;
            foreach (var el in _notConduit) el.Visibility = sys == Systems.Conduit ? Visibility.Collapsed : Visibility.Visible;
            conduitNote.Visibility = sys == Systems.Conduit ? Visibility.Visible : Visibility.Collapsed;
            // Defaults like the desktop app: trays keep 25% spare, trunking 0%.
            if (sys == Systems.Trunking && _spare.Text == "25") _spare.Text = "0";
            if (sys == Systems.Tray && _spare.Text == "0") _spare.Text = "25";
        }

        static void AddOption(Panel panel, string label, UIElement control, List<UIElement> group)
        {
            var l = MakeLabel(label);
            panel.Children.Add(l);
            panel.Children.Add(control);
            group.Add(l);
            group.Add(control);
        }

        static DataGridTemplateColumn TemplateColumn(string header, string path, bool editableCombo, double width)
        {
            var binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
            FrameworkElementFactory factory;
            if (editableCombo)
            {
                factory = new FrameworkElementFactory(typeof(ComboBox));
                factory.SetValue(ComboBox.IsEditableProperty, true);
                factory.SetValue(ItemsControl.ItemsSourceProperty, Catalog.Codes);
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

        static double? Percent(TextBox box) =>
            double.TryParse(box.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : (double?)null;
    }
}
