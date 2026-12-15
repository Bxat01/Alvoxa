using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// A round picture of an account or a member, from the two things Discord
    /// gives us: the user id and the avatar hash.
    ///
    /// Until the picture arrives - or if it never does - the control draws
    /// nothing at all, so whatever is behind it (the coloured circle with the
    /// initials) stays visible instead of leaving a hole in the row.
    /// </summary>
    public sealed class AvatarImage : Image
    {
        private System.Windows.Threading.DispatcherTimer _retryTimer;

        public static readonly DependencyProperty UserIdProperty =
            DependencyProperty.Register("UserId", typeof(string), typeof(AvatarImage),
                new PropertyMetadata("", OnKeyChanged));

        public static readonly DependencyProperty HashProperty =
            DependencyProperty.Register("Hash", typeof(string), typeof(AvatarImage),
                new PropertyMetadata("", OnKeyChanged));

        /// <summary>Keep the picture inside its circle.</summary>
        public static readonly DependencyProperty RoundProperty =
            DependencyProperty.Register("Round", typeof(bool), typeof(AvatarImage),
                new PropertyMetadata(true, OnKeyChanged));

        /// <summary>The id and hash of a server rather than a person, whose
        /// picture comes from a different place and is shaped like a tile.</summary>
        public static readonly DependencyProperty GuildProperty =
            DependencyProperty.Register("Guild", typeof(bool), typeof(AvatarImage),
                new PropertyMetadata(false, OnKeyChanged));

        public AvatarImage()
        {
            Stretch = Stretch.UniformToFill;
            SnapsToDevicePixels = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            ClipToBounds = true;
        }

        public string UserId
        {
            get { return (string)GetValue(UserIdProperty) ?? ""; }
            set { SetValue(UserIdProperty, value); }
        }

        public string Hash
        {
            get { return (string)GetValue(HashProperty) ?? ""; }
            set { SetValue(HashProperty, value); }
        }

        public bool Round
        {
            get { return (bool)GetValue(RoundProperty); }
            set { SetValue(RoundProperty, value); }
        }

        public bool Guild
        {
            get { return (bool)GetValue(GuildProperty); }
            set { SetValue(GuildProperty, value); }
        }

        private static void OnKeyChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
        {
            ((AvatarImage)target).Repaint();
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var size = base.ArrangeOverride(finalSize);
            if (Round)
            {
                Clip = new EllipseGeometry(
                    new Point(size.Width / 2.0, size.Height / 2.0),
                    size.Width / 2.0,
                    size.Height / 2.0);
            }
            else
            {
                // A server tile is a rounded square, the shape Discord gives
                // it, rather than the circle a person gets.
                var radius = Math.Min(12.0, Math.Min(size.Width, size.Height) / 2.0);
                Clip = new RectangleGeometry(new Rect(size), radius, radius);
            }
            return size;
        }

        private void Repaint()
        {
            StopRetry();
            var id = UserId;
            var guild = Guild;
            var hash = Hash;
            if (string.IsNullOrEmpty(id) || (guild && string.IsNullOrEmpty(hash)))
            {
                Source = null;
                Visibility = Visibility.Hidden;
                return;
            }

            var known = AvatarImages.Cached(id, hash, guild);
            if (known != null)
            {
                ImageEffects.Reveal(this, known);
                return;
            }

            Visibility = Visibility.Hidden;
            AvatarImages.Fetch(id, hash, guild, delegate(ImageSource source)
            {
                if (id != UserId || hash != Hash || guild != Guild)
                {
                    return;
                }
                if (source == null)
                {
                    ScheduleRetry();
                    return;
                }
                StopRetry();
                ImageEffects.Reveal(this, source);
            });
        }

        private void ScheduleRetry()
        {
            if (_retryTimer == null)
            {
                _retryTimer = new System.Windows.Threading.DispatcherTimer
                {
                    Interval = TimeSpan.FromMinutes(2).Add(TimeSpan.FromSeconds(1))
                };
                _retryTimer.Tick += delegate
                {
                    _retryTimer.Stop();
                    Repaint();
                };
            }
            _retryTimer.Stop();
            _retryTimer.Start();
        }

        private void StopRetry()
        {
            if (_retryTimer != null)
            {
                _retryTimer.Stop();
            }
        }
    }
}
