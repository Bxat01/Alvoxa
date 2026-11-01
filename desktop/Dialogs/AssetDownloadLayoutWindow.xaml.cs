using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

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

        public string SelectedLayout { get; private set; }
        public bool RememberForWeek { get { return RememberChoice.IsChecked == true; } }

        public AssetDownloadLayoutWindow(string initialLayout)
        {
            InitializeComponent();
            SelectedLayout = initialLayout == AssetDownloadPreferences.Combined
                ? AssetDownloadPreferences.Combined
                : AssetDownloadPreferences.PerServer;
            _ready = true;
            UpdateSelection();
            KeyDown += OnKeyDown;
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
}
