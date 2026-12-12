using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Codes
{
    /// <summary>
    /// KH Code Search (built in code, no XAML): search the user's own copy of the NEC (or any imported
    /// code) by section number or words, see the part with its printed page, copy it. No AI needed.
    /// Modeless: it can stay open while working in Revit (it never touches the model).
    /// </summary>
    public sealed class CodeSearchWindow : Window
    {
        const string All = "All imported codes";
        readonly TextBox _query = new TextBox { FontSize = 15, Padding = new Thickness(4, 3, 4, 3) };
        readonly ComboBox _document = new ComboBox { Width = 190, Margin = new Thickness(6, 0, 0, 0), VerticalContentAlignment = VerticalAlignment.Center };
        readonly ListBox _results = new ListBox { BorderThickness = new Thickness(0) };
        readonly TextBlock _heading = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        readonly TextBlock _where = new TextBlock { Foreground = Brushes.DimGray, Margin = new Thickness(0, 2, 0, 6), TextWrapping = TextWrapping.Wrap };
        readonly FlowDocumentScrollViewer _viewer = new FlowDocumentScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        readonly TextBlock _status = new TextBlock { Foreground = Brushes.DimGray, Margin = new Thickness(8, 4, 8, 4), TextWrapping = TextWrapping.Wrap };
        readonly Button _copy, _import, _pdf;
        CodeHit _shown;

        static CodeSearchWindow _open;

        /// <summary>One window: a second click brings the open one forward.</summary>
        public static void ShowSingle(IntPtr owner)
        {
            if (_open != null)
            {
                _open.Activate();
                return;
            }
            _open = new CodeSearchWindow();
            new System.Windows.Interop.WindowInteropHelper(_open) { Owner = owner };
            _open.Closed += (s, e) => _open = null;
            _open.Show();
        }

        CodeSearchWindow()
        {
            Title = "KH Code Search";
            Width = 1100;
            Height = 720;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            FontFamily = new FontFamily("Segoe UI");

            var search = new Button { Content = "Search", Padding = new Thickness(14, 3, 14, 3), Margin = new Thickness(6, 0, 0, 0), IsDefault = true };
            search.Click += (s, e) => RunSearch();
            _import = new Button { Content = "Import a code…", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0) };
            _import.Click += async (s, e) => await Import();
            _query.KeyDown += (s, e) => { if (e.Key == Key.Enter) RunSearch(); };
            _document.SelectionChanged += (s, e) => { if (_query.Text.Trim().Length > 0) RunSearch(); };

            var top = new DockPanel { Margin = new Thickness(8) };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(_document);
            right.Children.Add(search);
            right.Children.Add(_import);
            DockPanel.SetDock(right, Dock.Right);
            top.Children.Add(right);
            top.Children.Add(_query);

            _results.SelectionChanged += (s, e) => Show(_results.SelectedItem as CodeHit);
            _results.ItemTemplate = ResultTemplate();
            ScrollViewer.SetHorizontalScrollBarVisibility(_results, ScrollBarVisibility.Disabled);

            _copy = new Button { Content = "Copy with reference", Padding = new Thickness(10, 3, 10, 3), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Left };
            _copy.Click += (s, e) => Copy();
            _pdf = new Button { Content = "PDF page…", Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 0, 0, 0), IsEnabled = false,
                                ToolTip = "Tell it the page number your PDF viewer shows for this result: every result then shows the PDF page too." };
            _pdf.Click += (s, e) => SetPdfPage();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(_copy);
            buttons.Children.Add(_pdf);

            var detail = new DockPanel { Margin = new Thickness(10, 0, 8, 0) };
            var head = new StackPanel();
            head.Children.Add(_heading);
            head.Children.Add(_where);
            head.Children.Add(buttons);
            DockPanel.SetDock(head, Dock.Top);
            detail.Children.Add(head);
            detail.Children.Add(_viewer);

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(400) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(5) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var list = new Border { BorderBrush = Brushes.Gainsboro, BorderThickness = new Thickness(0, 1, 1, 1), Child = _results };
            Grid.SetColumn(list, 0);
            var split = new GridSplitter { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Brushes.WhiteSmoke };
            Grid.SetColumn(split, 1);
            Grid.SetColumn(detail, 2);
            body.Children.Add(list);
            body.Children.Add(split);
            body.Children.Add(detail);

            var root = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(_status, Dock.Bottom);
            root.Children.Add(top);
            root.Children.Add(_status);
            root.Children.Add(body);
            Content = root;

            Loaded += (s, e) => { FillDocuments(); _query.Focus(); };
        }

        static DataTemplate ResultTemplate()
        {
            // ref (bold) + page on the first line, title, then a short snippet
            var panel = new FrameworkElementFactory(typeof(StackPanel));
            panel.SetValue(MarginProperty, new Thickness(4, 4, 4, 6));
            var line1 = new FrameworkElementFactory(typeof(DockPanel));
            var page = new FrameworkElementFactory(typeof(TextBlock));
            page.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("PageLabel"));
            page.SetValue(DockPanel.DockProperty, Dock.Right);
            page.SetValue(TextBlock.ForegroundProperty, Brushes.SteelBlue);
            page.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
            var refText = new FrameworkElementFactory(typeof(TextBlock));
            refText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Ref"));
            refText.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            line1.AppendChild(page);
            line1.AppendChild(refText);
            var title = new FrameworkElementFactory(typeof(TextBlock));
            title.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Section.Title"));
            title.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            var snippet = new FrameworkElementFactory(typeof(TextBlock));
            snippet.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Snippet"));
            snippet.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            snippet.SetValue(TextBlock.ForegroundProperty, Brushes.Gray);
            snippet.SetValue(TextBlock.FontSizeProperty, 11.0);
            snippet.SetValue(TextBlock.MaxHeightProperty, 32.0);
            panel.AppendChild(line1);
            panel.AppendChild(title);
            panel.AppendChild(snippet);
            return new DataTemplate { VisualTree = panel };
        }

        void FillDocuments()
        {
            var docs = CodeIndex.Documents;
            var keep = _document.SelectedItem as string;
            _document.Items.Clear();
            _document.Items.Add(All);
            foreach (var d in docs) _document.Items.Add(d);
            _document.SelectedItem = keep != null && _document.Items.Contains(keep) ? keep : All;
            _status.Text = docs.Count == 0
                ? "No code imported yet. Click \"Import a code…\" and choose your copy (PDF with text, or Markdown). The text stays on this PC."
                : $"{CodeIndex.Sections.Count} sections and tables in {string.Join(", ", docs)}. Type a number (392.22, 392.22(B)(1), Table 310.16) " +
                  "or words (cable tray fill). Pages are the printed pages of your copy.";
        }

        void RunSearch()
        {
            var doc = _document.SelectedItem as string;
            var hits = CodeIndex.Search(_query.Text, doc == All ? null : doc);
            _results.ItemsSource = hits;
            if (hits.Count > 0) _results.SelectedIndex = 0;
            else
            {
                Show(null);
                _heading.Text = CodeIndex.Sections.Count == 0 ? "No code imported yet" : "Nothing found";
                _where.Text = CodeIndex.Sections.Count == 0 ? "Click \"Import a code…\"." : "Try other words, or the section number.";
            }
        }

        void Show(CodeHit hit)
        {
            _shown = hit;
            _copy.IsEnabled = hit != null;
            _pdf.IsEnabled = hit != null && int.TryParse(hit.Page, out _);
            if (hit == null)
            {
                _heading.Text = _where.Text = "";
                _viewer.Document = new FlowDocument();
                return;
            }
            var s = hit.Section;
            _heading.Text = hit.Ref + "  " + s.Title;
            var last = s.PageAt(s.Text.Length);
            _where.Text = $"{s.Document}   •   {hit.PageLabel}" +
                          (hit.Ref != s.Ref ? $"   (part of {s.Ref}, which starts on page {s.Page})" : last != s.Page ? $"   (to page {last})" : "");

            var words = CodeIndex.Words(_query.Text).Where(w => w.Length > 2 && !Regex.IsMatch(w, @"^\d")).ToList();
            var doc = new FlowDocument { FontFamily = new FontFamily("Segoe UI"), FontSize = 13.5, PagePadding = new Thickness(4) };
            Inline focus = null;
            var offset = 0;
            foreach (var line in s.Text.Split('\n'))
            {
                var p = new Paragraph { Margin = new Thickness(0, Regex.IsMatch(line, @"^\((?:[A-Z]|\d{1,2}|[a-z])\)\s") ? 8 : 0, 0, 0) };
                var inFocus = hit.Ref != s.Ref && offset >= hit.Offset;
                foreach (var run in Highlight(line, words))
                {
                    if (inFocus) run.Background = run.Background ?? new SolidColorBrush(Color.FromRgb(0xEE, 0xF5, 0xFF));
                    p.Inlines.Add(run);
                    if (focus == null && (offset >= hit.Offset && hit.Offset > 0 || run.Background == Brushes.Yellow)) focus = run;
                }
                doc.Blocks.Add(p);
                offset += line.Length + 1;
            }
            // a Part: its sections follow, each with its heading and page
            foreach (var r in s.Contains)
            {
                var sec = CodeIndex.Sections.FirstOrDefault(x => x.Kind == "section" && x.Ref == r && x.Document == s.Document);
                if (sec == null) continue;
                var h = new Paragraph { Margin = new Thickness(0, 14, 0, 2), FontWeight = FontWeights.SemiBold };
                h.Inlines.Add(new Run($"{sec.Ref} {sec.Title}"));
                h.Inlines.Add(new Run("   " + CodeIndex.PageLabel(sec, sec.Page)) { Foreground = Brushes.SteelBlue, FontWeight = FontWeights.Normal });
                doc.Blocks.Add(h);
                foreach (var line in sec.Text.Split('\n'))
                {
                    var p = new Paragraph();
                    foreach (var run in Highlight(line, words)) p.Inlines.Add(run);
                    doc.Blocks.Add(p);
                }
            }
            _viewer.Document = doc;
            if (focus != null)
            {
                var target = focus;
                Dispatcher.BeginInvoke(new Action(() => target.BringIntoView()), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        static IEnumerable<Run> Highlight(string line, List<string> words)
        {
            if (words.Count == 0)
            {
                yield return new Run(line);
                yield break;
            }
            var rx = new Regex(string.Join("|", words.Select(Regex.Escape)), RegexOptions.IgnoreCase);
            var at = 0;
            foreach (Match m in rx.Matches(line))
            {
                if (m.Index > at) yield return new Run(line.Substring(at, m.Index - at));
                yield return new Run(m.Value) { Background = Brushes.Yellow };
                at = m.Index + m.Length;
            }
            if (at < line.Length) yield return new Run(line.Substring(at));
        }

        void Copy()
        {
            if (_shown == null) return;
            var s = _shown.Section;
            var text = _shown.Ref != s.Ref ? s.Text.Substring(_shown.Offset) : s.Text;
            var sb = new StringBuilder();
            sb.AppendLine($"{s.Document} {_shown.Ref} {s.Title} ({_shown.PageLabel})");
            sb.AppendLine();
            sb.Append(text);
            try { Clipboard.SetText(sb.ToString()); _status.Text = "Copied " + _shown.Ref + " with its reference and page."; }
            catch (Exception ex) { _status.Text = "Could not copy: " + ex.Message; }
        }

        void SetPdfPage()
        {
            if (_shown == null || !int.TryParse(_shown.Page, out var printed)) return;
            var s = _shown.Section;
            var now = CodeIndex.PdfPage(s, _shown.Page);
            var ask = new PdfPageDialog(_shown.Ref, printed, now) { Owner = this };
            if (ask.ShowDialog() != true) return;
            CodeIndex.SetPdfOffset(s, ask.PdfPage.HasValue ? ask.PdfPage.Value - printed : (int?)null);
            var keep = _results.SelectedIndex;
            _results.ItemsSource = (_results.ItemsSource as List<CodeHit>)?.ToList();   // refresh the page labels
            _results.SelectedIndex = keep;
            _status.Text = ask.PdfPage.HasValue
                ? $"PDF pages on: printed page {printed} = PDF page {ask.PdfPage} (every page of {s.Document} shifted by {ask.PdfPage - printed})."
                : "PDF pages off for " + s.Document + ".";
        }

        async Task Import()
        {
            var exe = CodeIndex.ServerExe;
            if (!File.Exists(exe))
            {
                MessageBox.Show(this, "The KH Elec. program was not found at\n" + exe + "\n\nRun the KH Elec. Setup again.", Title);
                return;
            }
            var pick = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Your copy of the code (NEC / NFPA 70, the Egyptian code, ...)",
                Filter = "Code document (*.pdf;*.md;*.txt)|*.pdf;*.md;*.markdown;*.txt",
            };
            if (pick.ShowDialog(this) != true) return;
            var name = Path.GetFileNameWithoutExtension(pick.FileName);
            var year = Regex.Match(name, @"(?:19|20)\d\d").Value;
            var code = Regex.IsMatch(name, @"nec|nfpa", RegexOptions.IgnoreCase) ? "NEC" : "";
            var ask = new ImportDialog(code, year) { Owner = this };
            if (ask.ShowDialog() != true) return;

            _import.IsEnabled = false;
            _status.Text = "Reading " + Path.GetFileName(pick.FileName) + "… (a large code takes up to a minute)";
            var args = $"--import-code \"{pick.FileName}\" --code \"{ask.Code}\" --edition \"{ask.Edition}\"";
            var (ok, output) = await Task.Run(() => RunExe(exe, args));
            _import.IsEnabled = true;
            try
            {
                var j = JObject.Parse(output.Trim().Split('\n').Last());
                if (!ok || j["error"] != null) throw new Exception((string)j["error"] ?? output);
                var f = j["found"];
                FillDocuments();
                _status.Text = $"Imported {j["code"]} {j["edition"]}: {f["article"]} articles, {f["section"]} sections, {f["table"]} tables. " + _status.Text;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Import failed:\n" + (ex.Message.Length > 600 ? ex.Message.Substring(0, 600) : ex.Message), Title);
                FillDocuments();
            }
        }

        static (bool, string) RunExe(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEndAsync();
                var output = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return (p.ExitCode == 0, output.Trim().Length > 0 ? output : err.Result);
            }
        }
    }

    /// <summary>Asks which page the PDF viewer shows for a printed page.</summary>
    sealed class PdfPageDialog : Window
    {
        readonly TextBox _page = new TextBox { Width = 100, Margin = new Thickness(0, 4, 0, 10) };
        public int? PdfPage => int.TryParse(_page.Text.Trim(), out var p) && p > 0 ? p : (int?)null;

        public PdfPageDialog(string reference, int printed, int? now)
        {
            Title = "PDF page";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _page.Text = now?.ToString() ?? "";
            var ok = new Button { Content = "OK", IsDefault = true, Padding = new Thickness(18, 3, 18, 3) };
            ok.Click += (s, e) => DialogResult = true;
            var panel = new StackPanel { Margin = new Thickness(14), MaxWidth = 380 };
            panel.Children.Add(new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"{reference} is on printed page {printed}. Open your PDF at that place: which page number does the PDF viewer show? " +
                       "(Leave empty to turn PDF pages off.)",
            });
            panel.Children.Add(_page);
            panel.Children.Add(ok);
            Content = panel;
            Loaded += (s, e) => _page.Focus();
        }
    }

    /// <summary>Asks the short name and edition of the code being imported.</summary>
    sealed class ImportDialog : Window
    {
        readonly TextBox _code = new TextBox { Width = 160, Margin = new Thickness(0, 2, 0, 8) };
        readonly TextBox _edition = new TextBox { Width = 160, Margin = new Thickness(0, 2, 0, 8) };
        public string Code => string.IsNullOrWhiteSpace(_code.Text) ? "NEC" : _code.Text.Trim();
        public string Edition => _edition.Text.Trim();

        public ImportDialog(string code, string edition)
        {
            Title = "Import a code";
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _code.Text = code;
            _edition.Text = edition;
            var ok = new Button { Content = "Import", IsDefault = true, Padding = new Thickness(14, 3, 14, 3) };
            ok.Click += (s, e) => DialogResult = true;
            var panel = new StackPanel { Margin = new Thickness(14) };
            panel.Children.Add(new TextBlock { Text = "Code (short name, e.g. NEC, ECP):" });
            panel.Children.Add(_code);
            panel.Children.Add(new TextBlock { Text = "Edition (e.g. 2017):" });
            panel.Children.Add(_edition);
            panel.Children.Add(new TextBlock { Text = "The index stays on this PC only.", Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 8) });
            panel.Children.Add(ok);
            Content = panel;
        }
    }
}
