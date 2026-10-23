using System;
using System.Windows;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// Day and night, in one place.
    ///
    /// Every control looks its colours up with {DynamicResource}, so switching
    /// theme is nothing more than replacing the palette dictionary merged into
    /// the application resources.  Windows, pages and controls that are already
    /// on screen follow along on their own - nothing is rebuilt and nothing is
    /// reloaded, which is why the switch is instant.
    /// </summary>
    public static class Theme
    {
        public const string Night = "night";
        public const string Day = "day";

        private static string _current = Night;

        /// <summary>Raised after the palette changed.</summary>
        public static event Action Changed;

        public static string Current
        {
            get { return _current; }
        }

        public static bool IsNight
        {
            get { return _current == Night; }
        }

        public static void Apply(string name)
        {
            var wanted = string.Equals(name, Day, StringComparison.OrdinalIgnoreCase)
                ? Day
                : Night;

            var app = Application.Current;
            if (app == null)
            {
                _current = wanted;
                return;
            }

            var merged = app.Resources.MergedDictionaries;
            ResourceDictionary previous = null;
            foreach (var dictionary in merged)
            {
                var source = dictionary.Source == null ? "" : dictionary.Source.OriginalString;
                if (source.IndexOf("Palette.", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    previous = dictionary;
                    break;
                }
            }

            var fresh = new ResourceDictionary
            {
                Source = new Uri(
                    "Theme/Palette." + (wanted == Day ? "Light" : "Dark") + ".xaml",
                    UriKind.Relative)
            };

            if (previous != null)
            {
                // Replacing it in place keeps the styles looking at the same
                // slot in the list, so their dynamic lookups re-resolve.
                var index = merged.IndexOf(previous);
                merged.RemoveAt(index);
                merged.Insert(index, fresh);
            }
            else
            {
                merged.Add(fresh);
            }

            _current = wanted;

            var handler = Changed;
            if (handler != null)
            {
                handler();
            }
        }

        public static void Toggle()
        {
            Apply(IsNight ? Day : Night);
        }

        /// <summary>
        /// A palette brush, read fresh each time.  Anything that keeps a
        /// Brush in a field has to ask again after a theme change, and this is
        /// how it asks.
        /// </summary>
        public static Brush Brush(string key)
        {
            var app = Application.Current;
            var found = app == null ? null : app.TryFindResource(key);
            return found as Brush;
        }

        /// <summary>The mark that belongs on the current background.</summary>
        public static ImageSource Mark()
        {
            var app = Application.Current;
            var found = app == null ? null : app.TryFindResource("AppMark");
            return found as ImageSource;
        }
    }
}
