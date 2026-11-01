using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Alvoxa
{
    internal static class ImageEffects
    {
        public static void Reveal(Image image, ImageSource source)
        {
            image.BeginAnimation(UIElement.OpacityProperty, null);
            image.Source = source;
            image.Opacity = 0.0;
            image.Visibility = System.Windows.Visibility.Visible;
            image.BeginAnimation(
                UIElement.OpacityProperty,
                new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                });
        }
    }
}
