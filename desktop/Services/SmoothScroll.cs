using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Alvoxa
{
    public static class SmoothScroll
    {
        private static readonly DependencyProperty StateProperty =
            DependencyProperty.RegisterAttached(
                "State",
                typeof(ScrollState),
                typeof(SmoothScroll),
                new PropertyMetadata(null));

        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached(
                "IsEnabled",
                typeof(bool),
                typeof(SmoothScroll),
                new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(DependencyObject element)
        {
            return (bool)element.GetValue(IsEnabledProperty);
        }

        public static void SetIsEnabled(DependencyObject element, bool value)
        {
            element.SetValue(IsEnabledProperty, value);
        }

        private static void OnIsEnabledChanged(
            DependencyObject element,
            DependencyPropertyChangedEventArgs e)
        {
            var viewer = element as ScrollViewer;
            if (viewer == null)
            {
                return;
            }

            if ((bool)e.NewValue)
            {
                viewer.PreviewMouseWheel += OnPreviewMouseWheel;
                viewer.Unloaded += OnViewerUnloaded;
                return;
            }

            viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            viewer.Unloaded -= OnViewerUnloaded;
            StopAnimation(viewer);
        }

        private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            var viewer = sender as ScrollViewer;
            if (viewer == null || e.Handled ||
                FindNearestViewer(e.OriginalSource as DependencyObject) != viewer)
            {
                return;
            }

            var candidate = viewer;
            while (candidate != null)
            {
                var state = candidate.GetValue(StateProperty) as ScrollState;
                if (state == null)
                {
                    state = new ScrollState(candidate);
                    candidate.SetValue(StateProperty, state);
                }

                var current = state.Timer.IsEnabled
                    ? state.TargetOffset
                    : candidate.VerticalOffset;
                // 0.30 keeps one wheel notch at about 36 pixels: enough to
                // feel responsive, slow enough that a long account or channel
                // list does not shoot past the row you were aiming for.
                var target = Clamp(
                    current - e.Delta * 0.30, 0, candidate.ScrollableHeight);
                if (Math.Abs(target - current) >= 0.1)
                {
                    state.StartOffset = candidate.VerticalOffset;
                    state.TargetOffset = target;
                    state.StartedAt = DateTime.UtcNow;
                    if (!state.Timer.IsEnabled)
                    {
                        state.Timer.Start();
                    }
                    e.Handled = true;
                    return;
                }

                candidate = FindParentViewer(candidate);
            }
        }

        private static ScrollViewer FindNearestViewer(DependencyObject node)
        {
            while (node != null)
            {
                var viewer = node as ScrollViewer;
                if (viewer != null)
                {
                    return viewer;
                }

                node = GetParent(node);
            }
            return null;
        }

        private static ScrollViewer FindParentViewer(ScrollViewer viewer)
        {
            return FindNearestViewer(GetParent(viewer));
        }

        private static DependencyObject GetParent(DependencyObject node)
        {
            if (node is Visual || node is Visual3D)
            {
                return VisualTreeHelper.GetParent(node);
            }
            if (node is ContentElement)
            {
                return ContentOperations.GetParent((ContentElement)node);
            }
            return null;
        }

        private static void OnViewerUnloaded(object sender, RoutedEventArgs e)
        {
            var viewer = sender as ScrollViewer;
            if (viewer != null)
            {
                StopAnimation(viewer);
            }
        }

        private static void StopAnimation(ScrollViewer viewer)
        {
            var state = viewer.GetValue(StateProperty) as ScrollState;
            if (state != null && state.Timer.IsEnabled)
            {
                state.Timer.Stop();
                state.TargetOffset = viewer.VerticalOffset;
            }
        }

        private static double Clamp(double value, double minimum, double maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }

        private sealed class ScrollState
        {
            public readonly DispatcherTimer Timer;
            public double StartOffset;
            public double TargetOffset;
            public DateTime StartedAt;

            public ScrollState(ScrollViewer viewer)
            {
                Timer = new DispatcherTimer(DispatcherPriority.Input, viewer.Dispatcher);
                Timer.Interval = TimeSpan.FromMilliseconds(16);
                Timer.Tick += delegate
                {
                    var progress = (DateTime.UtcNow - StartedAt).TotalMilliseconds / 280.0;
                    if (progress >= 1.0)
                    {
                        viewer.ScrollToVerticalOffset(TargetOffset);
                        Timer.Stop();
                        return;
                    }

                    var eased = 1.0 - Math.Pow(1.0 - progress, 3.0);
                    viewer.ScrollToVerticalOffset(
                        StartOffset + (TargetOffset - StartOffset) * eased);
                };
            }
        }
    }
}
