using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// One preview square on Copy Me. Clicking anywhere on it ticks or
    /// unticks the file; the picture is fetched once and then cached.
    /// </summary>
    public partial class AssetTile : UserControl
    {
        private AssetThumbPreview _preview;
        private DispatcherTimer _animation;
        private int _frameIndex;

        public AssetTile()
        {
            InitializeComponent();
            DataContextChanged += delegate
            {
                StopAnimation();
                _preview = null;
                LoadPicture();
            };
            Loaded += delegate { LoadPicture(); };
            Unloaded += delegate { StopAnimation(); };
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

            AssetThumbs.Fetch(item.PreviewUrl, delegate(AssetThumbPreview preview)
            {
                if (DataContext == item)
                {
                    Show(preview);
                }
            });
        }

        private void Show(AssetThumbPreview preview)
        {
            _preview = preview;
            if (preview == null || preview.Frames.Count == 0)
            {
                Pic.Visibility = Visibility.Collapsed;
                Fallback.Visibility = Visibility.Visible;
                return;
            }
            _frameIndex = 0;
            ImageEffects.Reveal(Pic, preview.Frames[0]);
            Fallback.Visibility = Visibility.Collapsed;
            StartAnimation();
        }

        private void StartAnimation()
        {
            StopAnimation();
            if (!IsLoaded || _preview == null || _preview.Frames.Count < 2)
            {
                return;
            }

            _animation = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(_preview.Delays[0])
            };
            _animation.Tick += OnAnimationTick;
            _animation.Start();
        }

        private void StopAnimation()
        {
            if (_animation == null)
            {
                return;
            }
            _animation.Stop();
            _animation.Tick -= OnAnimationTick;
            _animation = null;
        }

        private void OnAnimationTick(object sender, EventArgs e)
        {
            if (_preview == null || _preview.Frames.Count < 2)
            {
                StopAnimation();
                return;
            }

            _frameIndex = (_frameIndex + 1) % _preview.Frames.Count;
            Pic.Source = _preview.Frames[_frameIndex];
            _animation.Interval = TimeSpan.FromMilliseconds(_preview.Delays[_frameIndex]);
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
