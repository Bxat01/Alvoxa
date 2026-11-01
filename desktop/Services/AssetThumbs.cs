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
        private static readonly Dictionary<string, AssetThumbPreview> Ready =
            new Dictionary<string, AssetThumbPreview>();
        private static readonly Dictionary<string, List<Action<AssetThumbPreview>>> Waiting =
            new Dictionary<string, List<Action<AssetThumbPreview>>>();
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

        public static AssetThumbPreview Cached(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            var key = KeyOf(url);
            lock (Lock)
            {
                AssetThumbPreview found;
                if (Ready.TryGetValue(key, out found))
                {
                    return found;
                }
            }
            return null;
        }

        public static void Fetch(string url, Action<AssetThumbPreview> ready)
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
                AssetThumbPreview found;
                if (Ready.TryGetValue(key, out found))
                {
                    ready(found);
                    return;
                }
                List<Action<AssetThumbPreview>> waiting;
                if (Waiting.TryGetValue(key, out waiting))
                {
                    waiting.Add(ready);
                    return;
                }
            }

            lock (Lock)
            {
                List<Action<AssetThumbPreview>> waiting;
                if (Waiting.TryGetValue(key, out waiting))
                {
                    waiting.Add(ready);
                    return;
                }
                Waiting[key] = new List<Action<AssetThumbPreview>> { ready };
            }

            Task.Run(async delegate
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                AssetThumbPreview image = null;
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

        private static void Deliver(string key, AssetThumbPreview image)
        {
            List<Action<AssetThumbPreview>> waiting;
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

        private static AssetThumbPreview Decode(byte[] data)
        {
            if (data == null || data.Length == 0)
            {
                return null;
            }
            try
            {
                if (data.Length >= 6 &&
                    (Encoding.ASCII.GetString(data, 0, 6) == "GIF87a" ||
                     Encoding.ASCII.GetString(data, 0, 6) == "GIF89a"))
                {
                    var decoder = new GifBitmapDecoder(
                        new MemoryStream(data),
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    var frames = new List<ImageSource>();
                    var delays = new List<int>();
                    var count = decoder.Frames.Count;
                    for (var index = 0; index < count; index++)
                    {
                        var frame = decoder.Frames[index];
                        frame.Freeze();
                        frames.Add(frame);
                        delays.Add(FrameDelay(frame));
                    }
                    return frames.Count == 0 ? null : new AssetThumbPreview(frames, delays);
                }

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 64;
                image.StreamSource = new MemoryStream(data);
                image.EndInit();
                image.Freeze();
                return new AssetThumbPreview(
                    new List<ImageSource> { image },
                    new List<int> { 100 });
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static int FrameDelay(BitmapFrame frame)
        {
            try
            {
                var metadata = frame.Metadata as BitmapMetadata;
                if (metadata != null && metadata.ContainsQuery("/grctlext/Delay"))
                {
                    var delay = Convert.ToInt32(metadata.GetQuery("/grctlext/Delay"));
                    return Math.Max(20, delay * 10);
                }
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            catch (FormatException)
            {
            }
            catch (InvalidCastException)
            {
            }
            return 100;
        }
    }

    public sealed class AssetThumbPreview
    {
        public IList<ImageSource> Frames { get; private set; }
        public IList<int> Delays { get; private set; }

        public AssetThumbPreview(IList<ImageSource> frames, IList<int> delays)
        {
            Frames = frames;
            Delays = delays;
        }
    }
}
