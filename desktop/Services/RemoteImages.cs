using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Alvoxa
{
    /// <summary>
    /// Pictures posted in a channel, fetched once and then kept.
    ///
    /// A message attachment is just a URL on Discord's CDN, so this is a small
    /// download-and-cache: the file lands in %LOCALAPPDATA%\Alvoxa\media under
    /// the hash of its address.  Nothing is uploaded anywhere, and anything too
    /// big to be a chat picture is not kept at all.
    /// </summary>
    public static class RemoteImages
    {
        private const long MaxBytes = 12L * 1024 * 1024;

        private static readonly Dictionary<string, ImageSource> Ready =
            new Dictionary<string, ImageSource>();
        private static readonly HashSet<string> Failed = new HashSet<string>();
        private static readonly Dictionary<string, List<Action<ImageSource>>> Waiting =
            new Dictionary<string, List<Action<ImageSource>>>();
        private static readonly object Gate = new object();

        private static string KeyOf(string url)
        {
            using (var sha = SHA256.Create())
            {
                var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(url ?? ""));
                var text = new StringBuilder(bytes.Length * 2);
                foreach (var b in bytes)
                {
                    text.Append(b.ToString("x2"));
                }
                return text.ToString(0, 32);
            }
        }

        /// <summary>The picture if we already have it, otherwise null.</summary>
        public static ImageSource Cached(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            var key = KeyOf(url);
            lock (Gate)
            {
                ImageSource found;
                if (Ready.TryGetValue(key, out found))
                {
                    return found;
                }
                if (Failed.Contains(key))
                {
                    return null;
                }
            }

            return null;
        }

        /// <summary>Ask for a picture; <paramref name="ready"/> gets it, or null.</summary>
        public static void Fetch(string url, Action<ImageSource> ready)
        {
            if (ready == null || string.IsNullOrEmpty(url))
            {
                if (ready != null)
                {
                    ready(null);
                }
                return;
            }

            var key = KeyOf(url);
            lock (Gate)
            {
                if (Ready.ContainsKey(key))
                {
                    ready(Ready[key]);
                    return;
                }
                if (Failed.Contains(key))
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
                    var data = client.DownloadData(url);
                    return data != null && data.LongLength <= MaxBytes
                        ? Decode(data)
                        : null;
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
                    Failed.Add(key);
                }
                else
                {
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
