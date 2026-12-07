using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
    public sealed class CableRow
    {
        public string Code { get; set; } = "";
        public string OdMm { get; set; } = "";
        public string Qty { get; set; } = "1";
    }

    /// <summary>
    /// KH Tray Sizer window (built in code, no XAML): cables grid, options,
    /// live result, and Apply to the selected trays.
    /// </summary>
    public sealed class TraySizerWindow : Window
    {
        readonly ObservableCollection<CableRow> _rows = new ObservableCollection<CableRow>();
        readonly ComboBox _formation = Combo("touching", "spaced");
        readonly ComboBox _method = Combo("fill_ratio", "single_layer");
        readonly TextBox _fill = new TextBox { Text = "40", Width = 50 };
        readonly TextBox _spare = new TextBox { Text = "25", Width = 50 };
        readonly TextBlock _result = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(0, 8, 0, 8) };
        readonly Button _apply;
        TrayResult _last;

        public List<CableEntry> Entries { get; private set; }
        public string Formation => (string)_formation.SelectedItem;
        public string Method => (string)_method.SelectedItem;
        public double FillLimit => Percent(_fill) ?? 40;
        public double Spare => Percent(_spare) ?? 25;

        public TraySizerWindow(int trayCount, string currentSizes, string prefill)
        {
            Title = "KH Tray Sizer";
            Width = 600;
            Height = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");

            var root = new DockPanel { Margin = new Thickness(12) };

            // Header
            var header = new StackPanel();
            header.Children.Add(new TextBlock
            {
                Text = trayCount + " cable tray(s) selected" + (string.IsNullOrEmpty(currentSizes) ? "" : "   (now: " + currentSizes + ")"),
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
            options.Children.Add(MakeLabel("Formation")); options.Children.Add(_formation);
            options.Children.Add(MakeLabel("Method")); options.Children.Add(_method);
            options.Children.Add(MakeLabel("Fill limit %")); options.Children.Add(_fill);
            options.Children.Add(MakeLabel("Spare %")); options.Children.Add(_spare);
            bottom.Children.Add(options);

            bottom.Children.Add(_result);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(MakeButton("Calculate", (s, e) => Calculate()));
            _apply = MakeButton("Apply to " + trayCount + " tray(s)", (s, e) => { if (Calculate()) DialogResult = true; });
            _apply.IsEnabled = trayCount > 0;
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
            grid.Columns.Add(TemplateColumn("or OD mm", "OdMm", editableCombo: false, width: 1));
            grid.Columns.Add(TemplateColumn("Qty", "Qty", editableCombo: false, width: 1));
            root.Children.Add(grid);

            Content = root;

            try
            {
                if (!string.IsNullOrWhiteSpace(prefill))
                    foreach (var c in TraySizer.Parse(prefill))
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
                _last = TraySizer.Size(Entries, Formation, Method, FillLimit / 100, Spare / 100);
                _result.Foreground = Brushes.DarkGreen;
                _result.Text = "Recommended tray: " + _last.Summary +
                               "\n" + _last.CableCount + " cables, total area " + _last.TotalCableAreaMm2 + " mm², largest OD " + _last.MaxOdMm + " mm" +
                               (_last.Method == "fill_ratio" ? ", spare " + _last.SparePct + "%" : "");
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

        static DataGridTemplateColumn TemplateColumn(string header, string path, bool editableCombo, double width)
        {
            var binding = new Binding(path) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged };
            FrameworkElementFactory factory;
            if (editableCombo)
            {
                factory = new FrameworkElementFactory(typeof(ComboBox));
                factory.SetValue(ComboBox.IsEditableProperty, true);
                factory.SetValue(ItemsControl.ItemsSourceProperty, Catalog.Cables.Keys.OrderBy(k => k).ToList());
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
