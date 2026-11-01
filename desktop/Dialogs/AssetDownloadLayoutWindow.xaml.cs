using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Alvoxa
{
    public partial class AssetDownloadLayoutWindow : Window
    {
        public string SelectedLayout { get; private set; }
        public bool RememberForWeek { get { return RememberChoice.IsChecked == true; } }

        public AssetDownloadLayoutWindow(string initialLayout)
        {
            InitializeComponent();
            SelectedLayout = initialLayout == AssetDownloadPreferences.Combined
                ? AssetDownloadPreferences.Combined
                : AssetDownloadPreferences.PerServer;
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
            SelectedLayout = layout;
            UpdateSelection();
        }

        private void UpdateSelection()
        {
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
