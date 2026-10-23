using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// Keeps a list's items in step with fresh data, and the handful of
    /// colours the lists share.
    ///
    /// Rebuilding the collection on every state event would reset the
    /// scrollbar (the engine talks roughly once a second while anything is
    /// moving), so we only rebuild when the *set* of rows changed and
    /// otherwise push the new values into the rows already there.
    /// </summary>
    public static class RowSync
    {
        public static void Apply<T>(
            ObservableCollection<T> target,
            List<T> fresh,
            Func<T, string> key,
            Action<T, T> copy) where T : class
        {
            if (fresh == null)
            {
                fresh = new List<T>();
            }

            var same = target.Count == fresh.Count;
            if (same)
            {
                for (var i = 0; i < fresh.Count; i++)
                {
                    if (key(target[i]) != key(fresh[i]))
                    {
                        same = false;
                        break;
                    }
                }
            }

            if (!same)
            {
                target.Clear();
                foreach (var row in fresh)
                {
                    target.Add(row);
                }
                return;
            }

            for (var i = 0; i < fresh.Count; i++)
            {
                copy(target[i], fresh[i]);
            }
        }

        // -- colours -----------------------------------------------------

        private static readonly string[] Hues =
        {
            "#5B6BFF", "#3DD68C", "#F5B942",
            "#FF7A85", "#4FC3F7", "#B388FF",
            "#FF9F43", "#26C6DA", "#EC407A"
        };

        private static readonly Brush[] Ink = new Brush[Hues.Length];
        private static readonly Brush[] Tint = new Brush[Hues.Length];

        private static readonly Dictionary<string, int> Chosen = new Dictionary<string, int>();
        private static readonly object Gate = new object();

        static RowSync()
        {
            for (var i = 0; i < Hues.Length; i++)
            {
                var color = (Color)ColorConverter.ConvertFromString(Hues[i]);
                var solid = new SolidColorBrush(color);
                solid.Freeze();
                Ink[i] = solid;

                var wash = new SolidColorBrush(Color.FromArgb(0x38, color.R, color.G, color.B));
                wash.Freeze();
                Tint[i] = wash;
            }
        }

        private static int SlotFor(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return 0;
            }
            lock (Gate)
            {
                int slot;
                if (Chosen.TryGetValue(name, out slot))
                {
                    return slot;
                }
                var hash = 0;
                foreach (var c in name)
                {
                    hash = (hash * 31) + c;
                }
                if (hash < 0)
                {
                    hash = -hash;
                }
                slot = hash % Hues.Length;
                Chosen[name] = slot;
                return slot;
            }
        }

        /// <summary>The wash behind an account's initial letters.</summary>
        public static Brush Avatar(string name)
        {
            return Tint[SlotFor(name)];
        }

        /// <summary>The initial letters themselves.</summary>
        public static Brush AvatarInk(string name)
        {
            return Ink[SlotFor(name)];
        }

        public static readonly Brush Online = Make("#3DD68C");
        public static readonly Brush Offline = Make("#6E7789");
        public static readonly Brush Busy = Make("#F5B942");
        public static readonly Brush Broken = Make("#FF6B6B");
        public static readonly Brush Accent = Make("#6C7BFF");
        public static readonly Brush Idle = Make("#3A4053");

        /// <summary>Amber and green boxes: "this account can act here", "this one cannot".</summary>
        public static readonly Brush GoodFill = Make("#2E3DD68C");
        public static readonly Brush WarnFill = Make("#2EF5B942");
        public static readonly Brush GoodInk = Make("#3DD68C");
        public static readonly Brush WarnInk = Make("#F5B942");

        private static SolidColorBrush Make(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }

        public static Brush Status(string status)
        {
            switch ((status ?? "").ToLowerInvariant())
            {
                case "online":
                    return Online;
                case "connecting":
                case "listening":
                case "playing":
                    return Busy;
                case "error":
                    return Broken;
                default:
                    return Offline;
            }
        }
    }
}
