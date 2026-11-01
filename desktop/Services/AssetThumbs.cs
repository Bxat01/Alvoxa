using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Alvoxa
{
    /// <summary>
    /// The little preview pictures on Copy Me. A server can offer hundreds of
    /// emojis, so the pictures are fetched a few at a time and kept in memory.
    /// </summary>
    public static class AssetThumbs
    {
        private static readonly HttpClient Http = CreateHttp();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(6);
        private static readonly Dictionary<string, ImageSource> Ready =
            new Dictionary<string, ImageSource>();
        private static readonly Dictionary<string, List<Action<ImageSource>>> Waiting =
            new Dictionary<string, List<Action<ImageSource>>>();
        private static readonly object Lock = new object();

        private static HttpClient CreateHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Alvoxa/0.0.7");
            return http;
        }

        private static string KeyOf(string url)
        {
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(url ?? ""));
                var text = new StringBuilder(hash.Length * 2);
                foreach (var b in hash)
                {
                    text.Append(b.ToString("x2"));
                }
                return text.ToString();
            }
        }

        public static ImageSource Cached(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            var key = KeyOf(url);
            lock (Lock)
            {
                ImageSource found;
                if (Ready.TryGetValue(key, out found))
                {
                    return found;
                }
            }
            return null;
        }

        public static void Fetch(string url, Action<ImageSource> ready)
        {
            if (ready == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(url))
            {
                ready(null);
                return;
            }

            var key = KeyOf(url);
            lock (Lock)
            {
                ImageSource found;
                if (Ready.TryGetValue(key, out found))
                {
                    ready(found);
                    return;
                }
                List<Action<ImageSource>> waiting;
                if (Waiting.TryGetValue(key, out waiting))
                {
                    waiting.Add(ready);
                    return;
                }
            }

            lock (Lock)
            {
                List<Action<ImageSource>> waiting;
                if (Waiting.TryGetValue(key, out waiting))
                {
                    waiting.Add(ready);
                    return;
                }
                Waiting[key] = new List<Action<ImageSource>> { ready };
            }

            Task.Run(async delegate
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                ImageSource image = null;
                try
                {
                    var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                    image = Decode(bytes);
                }
                catch (Exception)
                {
                    image = null;
                }
                finally
                {
                    Gate.Release();
                }

                Deliver(key, image);
            });
        }

        private static void Deliver(string key, ImageSource image)
        {
            List<Action<ImageSource>> waiting;
            lock (Lock)
            {
                waiting = Waiting.ContainsKey(key) ? Waiting[key] : null;
                Waiting.Remove(key);
                if (image != null)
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
    }
}
