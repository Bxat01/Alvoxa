using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Alvoxa
{
    public partial class AssetDownloadLayoutWindow : Window
    {
        /// <summary>
        /// False while the XAML is still being read.  A RadioButton with
        /// IsChecked="True" raises Checked during that read, before the
        /// named cards below it exist, so the handler has to keep quiet
        /// until the whole window is built.
        /// </summary>
        private bool _ready;
        private bool _closed;
        private int _previewGeneration;

        private string _previewRoot = "";
        private List<AssetDownloadPreviewItem> _previewItems =
            new List<AssetDownloadPreviewItem>();

        public string SelectedLayout { get; private set; }

        /// <summary>0 = just this time, 7 / 13 = days, -1 = forever.</summary>
        public int RememberDays
        {
            get
            {
                var item = RememberChoice == null
                    ? null
                    : RememberChoice.SelectedItem as ComboBoxItem;
                int days;
                return item != null &&
                       int.TryParse(Convert.ToString(item.Tag), out days)
                    ? days
                    : 0;
            }
        }

        public AssetDownloadLayoutWindow(string initialLayout)
        {
            InitializeComponent();
            SelectedLayout = initialLayout == AssetDownloadPreferences.Combined
                ? AssetDownloadPreferences.Combined
                : AssetDownloadPreferences.PerServer;
            _ready = true;
            UpdateSelection();
            KeyDown += OnKeyDown;
            Closed += delegate
            {
                _closed = true;
                _previewGeneration++;
            };
        }

        /// <summary>Hand the dialog the exact files the save will write, so the
        /// preview is the real tree rather than an illustration.</summary>
        public void SetPreview(string root, List<AssetDownloadPreviewItem> items)
        {
            _previewRoot = root ?? "";
            _previewItems = items ?? new List<AssetDownloadPreviewItem>();
            UpdatePreview();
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

        private void OnServerLayout(object sender, MouseButtonEventArgs e)
        {
            Choose(AssetDownloadPreferences.PerServer);
        }

        private void OnCombinedLayout(object sender, MouseButtonEventArgs e)
        {
            Choose(AssetDownloadPreferences.Combined);
        }

        private void OnServerLayoutChecked(object sender, RoutedEventArgs e)
        {
            Choose(AssetDownloadPreferences.PerServer);
        }

        private void OnCombinedLayoutChecked(object sender, RoutedEventArgs e)
        {
            Choose(AssetDownloadPreferences.Combined);
        }

        private void Choose(string layout)
        {
            if (!_ready)
            {
                // The window is still being read; the constructor sets the
                // real choice once every named part exists.
                return;
            }
            SelectedLayout = layout;
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            if (ServerLayoutRadio == null || CombinedLayoutRadio == null ||
                ServerLayoutCard == null || CombinedLayoutCard == null)
            {
                return;
            }
            var perServer = SelectedLayout == AssetDownloadPreferences.PerServer;
            ServerLayoutRadio.IsChecked = perServer;
            CombinedLayoutRadio.IsChecked = !perServer;
            PaintCard(ServerLayoutCard, perServer);
            PaintCard(CombinedLayoutCard, !perServer);
            UpdatePreview();
        }

        /// <summary>Draw the real folder tree and the pictures that will be
        /// saved, for whichever layout is selected right now.</summary>
        private void UpdatePreview()
        {
            if (PreviewTree == null || PreviewImages == null || PreviewSummary == null)
            {
                return;
            }

            var perServer = SelectedLayout == AssetDownloadPreferences.PerServer;
            var tree = new StringBuilder();
            tree.AppendLine(_previewRoot.Length > 0 ? _previewRoot : "(save folder)");

            if (_previewItems.Count == 0)
            {
                tree.AppendLine("  (no files selected)");
                PreviewTree.Text = tree.ToString();
                PreviewSummary.Text = "Nothing selected";
                PreviewImages.Children.Clear();
                return;
            }

            if (perServer)
            {
                foreach (var group in _previewItems
                             .GroupBy(item => item.FolderName ?? "")
                             .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase))
                {
                    tree.AppendLine("  " + group.Key + "\\");
                    foreach (var kind in group
                                 .GroupBy(item => item.Kind == "sticker" ? "Stickers" : "Emojis")
                                 .OrderBy(entry => entry.Key))
                    {
                        tree.AppendLine("    " + kind.Key + "\\");
                        foreach (var item in kind.OrderBy(entry => entry.PerServerFileName,
                                                          StringComparer.OrdinalIgnoreCase))
                        {
                            tree.AppendLine("      " + item.PerServerFileName +
                                            (item.Animated ? "  · animated" : "  · static"));
                        }
                    }
                }
            }
            else
            {
                foreach (var item in _previewItems
                             .OrderBy(entry => entry.CombinedFileName,
                                      StringComparer.OrdinalIgnoreCase))
                {
                    tree.AppendLine("  " + item.CombinedFileName +
                                    (item.Animated ? "  · animated" : "  · static"));
                }
            }

            PreviewTree.Text = tree.ToString();
            var servers = _previewItems.Select(item => item.FolderName)
                                       .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var animated = _previewItems.Count(item => item.Animated);
            PreviewSummary.Text = _previewItems.Count +
                                  (_previewItems.Count == 1 ? " file" : " files") +
                                  "  ·  " + servers +
                                  (servers == 1 ? " server" : " servers") +
                                  (animated > 0 ? "  ·  " + animated + " animated" : "");

            var generation = ++_previewGeneration;
            PreviewImages.Children.Clear();
            foreach (var item in _previewItems.Take(30))
            {
                PreviewImages.Children.Add(BuildPreviewTile(item, perServer, generation));
            }
        }

        private FrameworkElement BuildPreviewTile(AssetDownloadPreviewItem item,
                                                  bool perServer, int generation)
        {
            var cell = new Border
            {
                Width = 72,
                Height = 84,
                Margin = new Thickness(2),
                CornerRadius = new CornerRadius(8),
                Background = Theme.Brush("Bg2"),
                BorderBrush = Theme.Brush("Line"),
                BorderThickness = new Thickness(1),
                ToolTip = item.ServerName + "  ·  " +
                          (perServer ? item.PerServerFileName : item.CombinedFileName) +
                          (item.Animated ? "  ·  animated" : "  ·  static")
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var picture = new Grid { Margin = new Thickness(4, 4, 4, 0) };
            var image = new Image
            {
                Width = 46,
                Height = 46,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            picture.Children.Add(image);

            if (item.Animated)
            {
                var badge = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Padding = new Thickness(3, 0, 3, 0),
                    CornerRadius = new CornerRadius(3),
                    Background = Theme.Brush("Bg0"),
                    BorderBrush = Theme.Brush("Line2"),
                    BorderThickness = new Thickness(1),
                    Child = new TextBlock
                    {
                        Text = string.IsNullOrEmpty(item.Badge) ? "GIF" : item.Badge,
                        FontSize = 7,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Theme.Brush("Text2")
                    }
                };
                picture.Children.Add(badge);
            }

            Grid.SetRow(picture, 0);
            grid.Children.Add(picture);

            var name = new TextBlock
            {
                Text = perServer ? item.PerServerFileName : item.CombinedFileName,
                FontSize = 8,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = Theme.Brush("Text2"),
                Margin = new Thickness(4, 0, 4, 5)
            };
            Grid.SetRow(name, 1);
            grid.Children.Add(name);

            cell.Child = grid;

            var url = item.Url;
            var cached = AssetThumbs.Cached(url);
            if (cached != null)
            {
                ShowPreviewImage(image, cached);
            }
            else
            {
                AssetThumbs.Fetch(url, delegate(AssetThumbPreview preview)
                {
                    if (_closed || generation != _previewGeneration)
                    {
                        return;
                    }
                    ShowPreviewImage(image, preview);
                });
            }
            return cell;
        }

        private void ShowPreviewImage(Image image, AssetThumbPreview preview)
        {
            if (preview == null || preview.Frames.Count == 0)
            {
                return;
            }
            image.Source = preview.Frames[0];
            if (preview.Frames.Count < 2)
            {
                return;
            }

            var generation = _previewGeneration;
            var index = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(preview.Delays[0])
            };
            timer.Tick += delegate
            {
                if (_closed || generation != _previewGeneration)
                {
                    timer.Stop();
                    return;
                }
                index = (index + 1) % preview.Frames.Count;
                image.Source = preview.Frames[index];
                timer.Interval = TimeSpan.FromMilliseconds(preview.Delays[index]);
            };
            image.Unloaded += delegate { timer.Stop(); };
            timer.Start();
        }

        private void PaintCard(System.Windows.Controls.Border card, bool selected)
        {
            card.BorderBrush = Theme.Brush(selected ? "Acc" : "Line");
            card.BorderThickness = new Thickness(selected ? 2 : 1);
        }

        private void OnContinue(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }

    /// <summary>One file shown in the download-layout preview.</summary>
    public sealed class AssetDownloadPreviewItem
    {
        public string ServerName { get; set; }
        public string FolderName { get; set; }
        public string Kind { get; set; }
        public string PerServerFileName { get; set; }
        public string CombinedFileName { get; set; }
        public string Url { get; set; }
        public bool Animated { get; set; }
        public string Badge { get; set; }
    }
}
