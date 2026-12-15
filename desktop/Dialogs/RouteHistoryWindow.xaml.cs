using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Alvoxa
{
    /// <summary>
    /// The saved maps, newest first, with a real miniature of the board so a
    /// save can be recognised before it replaces what is on the canvas.
    /// </summary>
    public partial class RouteHistoryWindow : Window
    {
        private readonly List<RouteSaveItem> _items = new List<RouteSaveItem>();

        public string SelectedPath { get; private set; }

        public RouteHistoryWindow(string folder)
        {
            InitializeComponent();
            SelectedPath = "";
            KeyDown += OnKeyDown;
            Load(folder);
        }

        private void Load(string folder)
        {
            _items.Clear();
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (var path in Directory.GetFiles(folder, "*.json"))
                    {
                        var item = Describe(path);
                        if (item != null)
                        {
                            _items.Add(item);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FooterHint.Text = "Could not read the history folder: " + ex.Message;
            }
            SavesList.ItemsSource = _items
                .OrderByDescending(item => item.Saved)
                .ToList();
            if (SavesList.Items.Count > 0)
            {
                SavesList.SelectedIndex = 0;
            }
            else
            {
                PreviewHint.Text = "No saves yet - use Save or Save as on the map.";
            }
        }

        private static RouteSaveItem Describe(string path)
        {
            try
            {
                var document = Json.Obj(Json.Parse(File.ReadAllText(path)));
                if (document == null)
                {
                    return null;
                }
                var nodes = Json.Arr(document, "nodes") ?? new List<object>();
                var wires = Json.Arr(document, "wires") ?? new List<object>();
                var saved = File.GetLastWriteTime(path);
                return new RouteSaveItem
                {
                    Path = path,
                    Title = System.IO.Path.GetFileNameWithoutExtension(path),
                    Sub = saved.ToString("g") + " · " + nodes.Count +
                          (nodes.Count == 1 ? " card" : " cards") + " · " +
                          wires.Count + (wires.Count == 1 ? " wire" : " wires"),
                    Saved = saved,
                    Document = document
                };
            }
            catch
            {
                return null;
            }
        }

        private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = SavesList.SelectedItem as RouteSaveItem;
            OpenButton.IsEnabled = item != null;
            DrawPreview(item);
        }

        private void DrawPreview(RouteSaveItem item)
        {
            PreviewCanvas.Children.Clear();
            if (item == null || item.Document == null)
            {
                PreviewHint.Text = "Pick a save on the left";
                return;
            }

            var nodes = Json.Arr(item.Document, "nodes") ?? new List<object>();
            var wires = Json.Arr(item.Document, "wires") ?? new List<object>();
            if (nodes.Count == 0)
            {
                PreviewHint.Text = "This save is empty";
                return;
            }

            var width = Math.Max(1.0, PreviewCanvas.ActualWidth);
            var height = Math.Max(1.0, PreviewCanvas.ActualHeight);
            if (width < 10 || height < 10)
            {
                width = 520;
                height = 320;
            }

            var minX = double.MaxValue;
            var minY = double.MaxValue;
            var maxX = double.MinValue;
            var maxY = double.MinValue;
            var boxes = new List<Tuple<string, string, string, string, Rect>>();
            foreach (var raw in nodes)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                var x = Json.GetNum(map, "x");
                var y = Json.GetNum(map, "y");
                var w = Math.Max(60, Json.GetNum(map, "width", 250));
                var h = Math.Max(40, Json.GetNum(map, "height", 200));
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x + w);
                maxY = Math.Max(maxY, y + h);
                boxes.Add(Tuple.Create(Json.Get(map, "id"),
                                       Json.Get(map, "kind"),
                                       Json.Get(map, "guildName"),
                                       Json.Get(map, "guildId"),
                                       new Rect(x, y, w, h)));
            }
            if (boxes.Count == 0)
            {
                PreviewHint.Text = "This save is empty";
                return;
            }

            var spanX = Math.Max(1.0, maxX - minX);
            var spanY = Math.Max(1.0, maxY - minY);
            var scale = Math.Min((width - 40) / spanX, (height - 40) / spanY);
            scale = Math.Min(scale, 0.55);
            var offsetX = (width - spanX * scale) / 2 - minX * scale;
            var offsetY = (height - spanY * scale) / 2 - minY * scale;
            Func<double, double> px = value => value * scale + offsetX;
            Func<double, double> py = value => value * scale + offsetY;

            foreach (var raw in wires)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                var from = boxes.FirstOrDefault(box =>
                    box.Item1 == Json.Get(map, "from"));
                var to = boxes.FirstOrDefault(box =>
                    box.Item2 == "server" &&
                    box.Item4 == Json.Get(map, "guildId"));
                if (from == null || to == null)
                {
                    continue;
                }
                PreviewCanvas.Children.Add(new Line
                {
                    X1 = px(from.Item5.X + from.Item5.Width),
                    Y1 = py(from.Item5.Y + from.Item5.Height / 2),
                    X2 = px(to.Item5.X),
                    Y2 = py(to.Item5.Y + to.Item5.Height / 2),
                    Stroke = RowSync.Accent,
                    StrokeThickness = 1.4,
                    Opacity = 0.7
                });
            }

            foreach (var box in boxes)
            {
                var rect = new Border
                {
                    Width = Math.Max(14, box.Item5.Width * scale),
                    Height = Math.Max(10, box.Item5.Height * scale),
                    CornerRadius = new CornerRadius(4),
                    Background = Theme.Brush("Bg2"),
                    BorderBrush = box.Item2 == "server"
                        ? RowSync.Busy
                        : RowSync.Accent,
                    BorderThickness = new Thickness(1),
                    ToolTip = box.Item3
                };
                Canvas.SetLeft(rect, px(box.Item5.X));
                Canvas.SetTop(rect, py(box.Item5.Y));
                PreviewCanvas.Children.Add(rect);
            }

            PreviewHint.Text = boxes.Count + " card(s) · " + wires.Count + " wire(s)";
        }

        private void OnOpen(object sender, RoutedEventArgs e)
        {
            var item = SavesList.SelectedItem as RouteSaveItem;
            if (item == null)
            {
                return;
            }
            SelectedPath = item.Path;
            DialogResult = true;
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                DialogResult = false;
                e.Handled = true;
            }
        }

        private void OnTitleBar(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        private sealed class RouteSaveItem
        {
            public string Path { get; set; }
            public string Title { get; set; }
            public string Sub { get; set; }
            public DateTime Saved { get; set; }
            public Dictionary<string, object> Document { get; set; }
        }
    }
}
