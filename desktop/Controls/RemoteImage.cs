using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// A picture from a URL - the frame of a video, or a photo posted in a
    /// channel.  It asks for the picture, draws it once it arrives and stays
    /// out of the way until then, and remembers pictures it has already seen.
    /// </summary>
    public sealed class RemoteImage : Image
    {
        /// <summary>What it points at.</summary>
        public static readonly DependencyProperty UrlProperty =
            DependencyProperty.Register("Url", typeof(string), typeof(RemoteImage),
                new PropertyMetadata("", OnUrlChanged));

        /// <summary>
        /// Pictures have wildly different natural sizes, so a maximum keeps a
        /// 4K screenshot from swallowing the whole channel.
        /// </summary>
        public static readonly DependencyProperty FrameWidthProperty =
            DependencyProperty.Register("FrameWidth", typeof(double), typeof(RemoteImage),
                new PropertyMetadata(0.0));

        public RemoteImage()
        {
            Stretch = Stretch.Uniform;
            SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        }

        public string Url
        {
            get { return (string)GetValue(UrlProperty) ?? ""; }
            set { SetValue(UrlProperty, value); }
        }

        public double FrameWidth
        {
            get { return (double)GetValue(FrameWidthProperty); }
            set { SetValue(FrameWidthProperty, value); }
        }

        private static void OnUrlChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
        {
            ((RemoteImage)target).Repaint();
        }

        private void Repaint()
        {
            var url = Url;
            if (string.IsNullOrEmpty(url))
            {
                Source = null;
                Visibility = Visibility.Collapsed;
                return;
            }

            var known = RemoteImages.Cached(url);
            if (known != null)
            {
                Show(known);
                return;
            }

            Visibility = Visibility.Collapsed;
            RemoteImages.Fetch(url, delegate(ImageSource source)
            {
                if (source == null)
                {
                    // A picture that will not come cannot be drawn; the row
                    // simply goes on without it.
                    return;
                }
                Show(source);
            });
        }

        private void Show(ImageSource source)
        {
            Source = source;
            Visibility = Visibility.Visible;
            if (FrameWidth > 0.0)
            {
                MaxWidth = FrameWidth;
            }
        }
    }
}
