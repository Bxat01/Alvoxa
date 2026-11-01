using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Alvoxa
{
    /// <summary>
    /// Custom emoji pictures, fetched once and kept in memory.
    ///
    /// Discord writes a custom emoji as &lt;:name:id&gt; and the id is the
    /// whole of its address on the CDN. Nothing is written to disk.
    /// </summary>
    public static class EmojiImages
    {
        private static readonly Dictionary<string, ImageSource> Ready =
            new Dictionary<string, ImageSource>();
        private static readonly Dictionary<string, DateTime> FailedAt =
            new Dictionary<string, DateTime>();
        private static readonly Dictionary<string, List<Action<ImageSource>>> Waiting =
            new Dictionary<string, List<Action<ImageSource>>>();
        private static readonly object Gate = new object();

        private static string Key(string id, bool animated)
        {
            return (animated ? "a" : "s") + id;
        }

        // ------------------------------------------------------------------
        // Unicode emoji
        //
        // WPF draws the emoji characters in Segoe UI Emoji in black and white:
        // it never asks the font for its colour layers.  Discord itself draws
        // emoji with Twemoji, so the same pictures are fetched here and cached
        // like any custom emoji. The character itself stays as the fallback,
        // so an emoji still reads even with no network at all.
        // ------------------------------------------------------------------
        private static string UnicodeUrlOf(string code)
        {
            return "https://cdn.jsdelivr.net/gh/twitter/twemoji@14.0.2/assets/72x72/" +
                   code + ".png";
        }

        /// <summary>The picture for a run of emoji characters, if we have it.</summary>
        public static ImageSource UnicodeCached(string sequence)
        {
            var code = CodeOf(sequence);
            if (code.Length == 0)
            {
                return null;
            }
            var key = "u-" + code;
            lock (Gate)
            {
                ImageSource found;
                if (Ready.TryGetValue(key, out found))
                {
                    return found;
                }
                if (RecentlyFailed(key))
                {
                    return null;
                }
            }
            return null;
        }

        /// <summary>Ask for the colour picture of a run of emoji characters.</summary>
        public static void UnicodeFetch(string sequence, Action<ImageSource> ready)
        {
            var code = CodeOf(sequence);
            if (code.Length == 0)
            {
                if (ready != null)
                {
                    ready(null);
                }
                return;
            }

            // A null callback still starts the download, so the next row with
            // the same emoji has the picture at once.
            FetchFrom("u-" + code, UnicodeUrlOf(code), ready ?? delegate { });
        }

        /// <summary>
        /// The Twemoji file name for a run of emoji: the code points in hex,
        /// with the invisible variation selector left out, the way Twemoji
        /// names its own files.
        /// </summary>
        private static string CodeOf(string sequence)
        {
            if (string.IsNullOrEmpty(sequence))
            {
                return "";
            }
            var parts = new List<string>();
            for (var i = 0; i < sequence.Length; i++)
            {
                int point = sequence[i];
                if (char.IsHighSurrogate(sequence[i]) && i + 1 < sequence.Length &&
                    char.IsLowSurrogate(sequence[i + 1]))
                {
                    point = char.ConvertToUtf32(sequence[i], sequence[i + 1]);
                    i++;
                }
                if (point == 0xFE0F)
                {
                    continue;
                }
                parts.Add(point.ToString("x"));
            }
            return string.Join("-", parts.ToArray());
        }

        private static string UrlOf(string id, bool animated)
        {
            return "https://cdn.discordapp.com/emojis/" + id +
                   (animated ? ".gif" : ".png") + "?size=48&quality=lossless";
        }

        /// <summary>The picture if we already have it, otherwise null.</summary>
        public static ImageSource Cached(string id, bool animated)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            lock (Gate)
            {
                ImageSource found;
                if (Ready.TryGetValue(Key(id, animated), out found))
                {
                    return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Ask for a picture.  <paramref name="ready"/> is called with it once
        /// it is here (or with null if it is never going to be).
        /// </summary>
        public static void Fetch(string id, bool animated, Action<ImageSource> ready)
        {
            if (ready == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(id))
            {
                ready(null);
                return;
            }
            FetchFrom(Key(id, animated), UrlOf(id, animated), ready);
        }

        /// <summary>
        /// Forget every picture held in memory so images are fetched again.
        /// </summary>
        public static void ClearMemory()
        {
            lock (Gate)
            {
                Ready.Clear();
                FailedAt.Clear();
            }
        }

        private static bool RecentlyFailed(string key)        {
            DateTime when;
            if (!FailedAt.TryGetValue(key, out when))
            {
                return false;
            }
            // A picture that failed once is tried again later: the usual cause
            // is the network not being up yet, not a missing emoji. Five
            // minutes keeps a genuinely dead id from being hammered.
            return (DateTime.UtcNow - when).TotalMinutes < 5.0;
        }

        /// <summary>The shared download path, whatever the picture came from.</summary>
        private static void FetchFrom(string key, string url, Action<ImageSource> ready)
        {
            lock (Gate)
            {
                if (Ready.ContainsKey(key))
                {
                    ready(Ready[key]);
                    return;
                }
                if (RecentlyFailed(key))
                {
                    ready(null);
                    return;
                }
                List<Action<ImageSource>> waiting;
                if (Waiting.TryGetValue(key, out waiting))
                {
                    waiting.Add(ready);
                    return;
                }
                Waiting[key] = new List<Action<ImageSource>> { ready };
            }

            Task.Run(delegate
            {
                var image = Download(url);
                Deliver(key, image);
            });
        }

        private static ImageSource Download(string url)
        {
            try
            {
                using (var client = new WebClient())
                {
                    client.Headers["User-Agent"] = "Alvoxa";
                    return Decode(client.DownloadData(url));
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static ImageSource Decode(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return null;
            }
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(data);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static void Deliver(string key, ImageSource image)
        {
            List<Action<ImageSource>> waiting;
            lock (Gate)
            {
                waiting = Waiting.ContainsKey(key) ? Waiting[key] : null;
                Waiting.Remove(key);
                if (image == null)
                {
                    FailedAt[key] = DateTime.UtcNow;
                }
                else
                {
                    FailedAt.Remove(key);
                    Ready[key] = image;
                }
            }
            if (waiting == null)
            {
                return;
            }

            var dispatcher = Application.Current == null ? null : Application.Current.Dispatcher;
            foreach (var callback in waiting)
            {
                var tell = callback;
                if (dispatcher == null)
                {
                    tell(image);
                }
                else
                {
                    dispatcher.BeginInvoke(new Action(delegate { tell(image); }));
                }
            }
        }
    }
}
