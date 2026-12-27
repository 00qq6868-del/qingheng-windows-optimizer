using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace WinOpt
{
    internal static class Ui
    {
        public const string Ink = "#142D42", Accent = "#007B75", Muted = "#536F83", Rule = "#DBE5EC",
            Back = "#F3F7FA", White = "#FFFFFF", Gold = "#9A5809", Red = "#B73838", Blue = "#286EC3",
            Violet = "#7455BC", Pale = "#E5F6F1", MutedWhite = "#B8CFDD", Dark = "#102A40";
        public static readonly FontFamily Face = new FontFamily("Microsoft YaHei UI, Segoe UI");
        public static readonly FontFamily Symbols = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        private static readonly Dictionary<string, SolidColorBrush> colors = new Dictionary<string, SolidColorBrush>();

        public static SolidColorBrush Brush(string key)
        {
            SolidColorBrush value;
            if (!colors.TryGetValue(key, out value))
            {
                value = new SolidColorBrush((Color)ColorConverter.ConvertFromString(key));
                value.Freeze();
                colors.Add(key, value);
            }
            return value;
        }
        public static T Space<T>(this T element, double left = 0, double top = 0, double right = 0, double bottom = 0) where T : FrameworkElement
        {
            element.Margin = new Thickness(left, top, right, bottom);
            return element;
        }
        public static T Add<T>(this T panel, params UIElement[] items) where T : Panel
        {
            foreach (var x in items) if (x != null) panel.Children.Add(x);
            return panel;
        }
        public static T Identify<T>(this T control, string id, string label) where T : FrameworkElement
        {
            AutomationProperties.SetAutomationId(control, id);
            AutomationProperties.SetName(control, label);
            return control;
        }
        public static StackPanel Col(params UIElement[] items) { return new StackPanel().Add(items); }
        public static StackPanel Row(params UIElement[] items)
        {
            return new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }.Add(items);
        }
        public static DockPanel Sides(UIElement body, UIElement end)
        {
            DockPanel.SetDock(end, Dock.Right);
            return new DockPanel().Add(end, body);
        }
        public static Grid Columns(int gap, params UIElement[] items)
        {
            var grid = new Grid();
            for (int i=0; i<items.Length; ++i)
            {
                if (i > 0) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
                grid.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(items[i], i * 2);
                grid.Children.Add(items[i]);
            }
            return grid;
        }
        public static TextBlock Txt(string s, double size = 14, string color = Ink, bool bold = false)
        {
            return new TextBlock {
                Text = s ?? "", FontSize = size, Foreground = Brush(color), TextWrapping = TextWrapping.Wrap,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, LineHeight = Math.Ceiling(size * 1.54)
            };
        }
        public static TextBlock Sub(string s) { return Txt(s, 13, Muted); }
        public static TextBlock Head(string s) { return Txt(s, 17, Ink, true); }
        public static TextBlock Glyph(string s, double size = 17, string color = Accent)
        {
            return new TextBlock { FontFamily = Symbols, Text = s, FontSize = size, Foreground = Brush(color),
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        }
        public static Border Box(UIElement child, string bg = White, double pad = 18, double radius = 12, string edge = Rule)
        {
            return new Border { Background = Brush(bg), BorderBrush = Brush(edge ?? bg),
                BorderThickness = new Thickness(edge == null ? 0 : 1), Padding = new Thickness(pad),
                CornerRadius = new CornerRadius(radius), Child = child };
        }
        public static Border Pill(string s, string fg = Accent, string bg = Pale)
        {
            var pill = Box(Txt(s, 12, fg, true), bg, 0, 7, null);
            pill.HorizontalAlignment = HorizontalAlignment.Left;
            pill.VerticalAlignment = VerticalAlignment.Center;
            pill.Padding = new Thickness(10, 4, 10, 4);
            return pill;
        }
        public static Border Notice(string text, bool amber = false)
        {
            var icon = Glyph(amber ? "\uE7BA" : "\uE946", 16, amber ? Gold : Accent).Space(0, 1, 11);
            icon.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(icon, Dock.Left);
            var note = Box(new DockPanel().Add(icon, Txt(text, 13, amber ? "#834D14" : "#1E615E")),
                amber ? "#FFF3E1" : "#E3F4F2", 0, 9, null);
            note.Padding = new Thickness(14, 12, 14, 12);
            return note;
        }
        public static Button Btn(string id, string label, Action clicked, bool primary = false, string symbol = null, bool danger = false)
        {
            var b = new Button().Identify(id, label);
            if (primary || danger)
            {
                b.Background = Brush(danger ? Red : Accent);
                b.Foreground = Brushes.White;
                b.BorderBrush = b.Background;
            }
            b.Content = symbol == null ? (object)label : Row(Glyph(symbol, 15, primary || danger ? White : Ink).Space(0,0,8), Txt(label,14,primary || danger ? White : Ink, true));
            b.Click += delegate { if (b.IsEnabled) clicked(); };
            return b;
        }
        public static ComboBox Choice(string id, string label, int index, params string[] values)
        {
            return new ComboBox { ItemsSource = values, SelectedIndex = index, MinWidth = 100, VerticalAlignment = VerticalAlignment.Center }
                .Identify(id, label);
        }
        private static ScrollViewer NearestScroll(DependencyObject node)
        {
            while (node != null && !(node is ScrollViewer))
                node = node is FrameworkContentElement
                    ? ((FrameworkContentElement)node).Parent : VisualTreeHelper.GetParent(node);
            return node as ScrollViewer;
        }

        // A DataGrid's own ScrollViewer consumes wheel events even at its boundary.
        // Keep normal inner scrolling, focus, selection and all keyboard routing intact.
        private static void OnTableWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0 || Keyboard.Modifiers != ModifierKeys.None) return;
            var table = (DataGrid)sender;
            var page = NearestScroll(table);
            var inner = NearestScroll(e.OriginalSource as DependencyObject);
            if (page == null || inner == null || inner == page) return;
            if (e.Delta > 0 ? inner.VerticalOffset > 0 : inner.VerticalOffset < inner.ScrollableHeight) return;
            e.Handled = true;
            page.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                { RoutedEvent = Mouse.MouseWheelEvent, Source = page });
        }

        public static DataGrid Table(string id, string label, double maxHeight, params string[] fields)
        {
            var grid = new DataGrid { AutoGenerateColumns = false, MaxHeight = maxHeight,
                IsSynchronizedWithCurrentItem = false, CanUserSortColumns = false, MinHeight = 38 }.Identify(id, label);
            grid.PreviewMouseWheel += OnTableWheel;
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.NoWrap));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding("Text") { RelativeSource = RelativeSource.Self }));
            for (int i = 0; i < fields.Length; i += 3)
            {
                double width = double.Parse(fields[i + 2], CultureInfo.InvariantCulture);
                grid.Columns.Add(new DataGridTextColumn { Header = fields[i], Binding = new Binding(fields[i+1]),
                    ElementStyle = style, MinWidth = 60,
                    Width = width < 0 ? new DataGridLength(-width, DataGridLengthUnitType.Star) : new DataGridLength(width) });
            }
            return grid;
        }
        public static void Fill(this DataGrid table, IEnumerable data)
        {
            table.ItemsSource = null;
            table.ItemsSource = data;
            table.SelectedIndex = -1;
            table.Visibility = table.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        public static string Num(double? n, string unit = "", string fmt = "0.0")
        {
            return n.HasValue && !double.IsNaN(n.Value) && !double.IsInfinity(n.Value) ?
                n.Value.ToString(fmt, CultureInfo.InvariantCulture) + unit : "—";
        }
        internal static string IntervalShare(double? percent,int over,int valid)
        {
            if(valid<=0 || !percent.HasValue || !(percent>=0 && percent<=100)) return "—";
            if(over==0) return "0.00%";
            if(over==valid) return "100.00%";
            if(percent<0.01) return "<0.01%";
            if(percent>99.99) return ">99.99%";
            return Num(percent,"%","0.00");
        }
        public static string Size(long value)
        {
            if (value < 1024) return value + " B";
            return value < 1048576 ? Num(value / 1024d, " KiB") : Num(value / 1048576d, " MiB", "0.00");
        }
        public static string Date(DateTime? t)
        {
            return t.HasValue ? t.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "—";
        }
        public static Border Meter(string caption, string value, double? ratio, string details, string hue)
        {
            var track = new Grid { Height = 6 };
            double amount = Math.Max(0, Math.Min(100, ratio.GetValueOrDefault()));
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(amount, GridUnitType.Star) });
            track.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - amount, GridUnitType.Star) });
            track.Children.Add(Box(null, hue, 0, 3, null));
            return Box(Col(Txt(caption, 13, Muted, true), Txt(value, 26, Ink, true).Space(0,3,0,10),
                Box(track,"#EAF0F4",0,3,null), Txt(details, 12, Muted).Space(0,10)), White, 16);
        }
    }
}
