using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// One preview square on Copy Me. Clicking anywhere on it ticks or
    /// unticks the file; the picture is fetched once and then cached.
    /// </summary>
    public partial class AssetTile : UserControl
    {
        public AssetTile()
        {
            InitializeComponent();
            DataContextChanged += delegate { LoadPicture(); };
            Loaded += delegate { LoadPicture(); };
        }

        private void LoadPicture()
        {
            var item = DataContext as AssetItem;
            if (item == null)
            {
                return;
            }

            var cached = AssetThumbs.Cached(item.PreviewUrl);
            if (cached != null)
            {
                Show(cached);
                return;
            }

            AssetThumbs.Fetch(item.PreviewUrl, delegate(ImageSource image)
            {
                if (DataContext == item)
                {
                    Show(image);
                }
            });
        }

        private void Show(ImageSource image)
        {
            if (image == null)
            {
                Pic.Visibility = Visibility.Collapsed;
                Fallback.Visibility = Visibility.Visible;
                return;
            }
            ImageEffects.Reveal(Pic, image);
            Fallback.Visibility = Visibility.Collapsed;
        }

        private void OnClick(object sender, MouseButtonEventArgs e)
        {
            // The tick box handles its own click; clicking it should not flip
            // the value twice.
            if (FindCheckBox(e.OriginalSource as DependencyObject) != null)
            {
                return;
            }

            var item = DataContext as AssetItem;
            if (item != null)
            {
                item.IsSelected = !item.IsSelected;
            }
        }

        private static CheckBox FindCheckBox(DependencyObject node)
        {
            while (node != null)
            {
                var box = node as CheckBox;
                if (box != null)
                {
                    return box;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }
    }
}
