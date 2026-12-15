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
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(6);
        private static readonly Dictionary<string, AssetThumbPreview> Ready =
            new Dictionary<string, AssetThumbPreview>();
        private static readonly Dictionary<string, List<Action<AssetThumbPreview>>> Waiting =
            new Dictionary<string, List<Action<AssetThumbPreview>>>();
        private static readonly object Lock = new object();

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
                Waiting[key] = new List<Action<AssetThumbPreview>> { ready };
            }

            Task.Run(async delegate
            {
                await Gate.WaitAsync().ConfigureAwait(false);
                AssetThumbPreview image = null;
                try
                {
                    // Shared client + disk cache: a server's emoji are fetched
                    // once and then load instantly on the next visit, instead
                    // of being downloaded again every time Copy Me opens.
                    var bytes = NetCache.ReadBytes(url);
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
                using (var stream = new MemoryStream(data))
                {
                    // GIF and APNG both decode to more than one frame when the
                    // platform codec understands them.  A static PNG/WebP gives a
                    // single frame, so one path covers every asset Discord serves.
                    var decoder = BitmapDecoder.Create(
                        stream,
                        BitmapCreateOptions.PreservePixelFormat,
                        BitmapCacheOption.OnLoad);
                    var count = decoder.Frames.Count;
                    if (count > 1)
                    {
                        return CompositeAnimated(decoder);
                    }
                }

                using (var stream = new MemoryStream(data))
                {
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.DecodePixelWidth = 64;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();
                    return new AssetThumbPreview(
                        new List<ImageSource> { image },
                        new List<int> { 100 });
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static AssetThumbPreview CompositeAnimated(BitmapDecoder decoder)
        {
            var first = decoder.Frames[0];
            var canvasWidth = MetadataInt(decoder.Metadata, "/logscrdesc/Width", first.PixelWidth);
            var canvasHeight = MetadataInt(decoder.Metadata, "/logscrdesc/Height", first.PixelHeight);
            if (canvasWidth <= 0) canvasWidth = first.PixelWidth;
            if (canvasHeight <= 0) canvasHeight = first.PixelHeight;

            var frames = new List<ImageSource>(decoder.Frames.Count);
            var delays = new List<int>(decoder.Frames.Count);
            ImageSource currentCanvas = null;
            ImageSource previousCanvas = null;

            for (var index = 0; index < decoder.Frames.Count; index++)
            {
                var frame = decoder.Frames[index];
                var meta = frame.Metadata as BitmapMetadata;
                var left = MetadataInt(meta, "/imgdesc/Left", 0);
                var top = MetadataInt(meta, "/imgdesc/Top", 0);
                var width = MetadataInt(meta, "/imgdesc/Width", frame.PixelWidth);
                var height = MetadataInt(meta, "/imgdesc/Height", frame.PixelHeight);
                if (width <= 0) width = frame.PixelWidth;
                if (height <= 0) height = frame.PixelHeight;
                var disposal = MetadataInt(meta, "/grctlext/Disposal", 0);

                var prior = currentCanvas;
                var visual = new DrawingVisual();
                using (var ctx = visual.RenderOpen())
                {
                    if (currentCanvas != null)
                    {
                        ctx.DrawImage(currentCanvas, new Rect(0, 0, canvasWidth, canvasHeight));
                    }
                    ctx.DrawImage(frame, new Rect(left, top, width, height));
                }

                var target = new RenderTargetBitmap(canvasWidth, canvasHeight, 96, 96, PixelFormats.Pbgra32);
                target.Render(visual);
                target.Freeze();
                frames.Add(target);
                delays.Add(FrameDelay(frame));

                if (disposal == 2)
                {
                    // Clear the frame rectangle back to transparent by clipping it out.
                    var bgTarget = new RenderTargetBitmap(canvasWidth, canvasHeight, 96, 96, PixelFormats.Pbgra32);
                    var mask = new DrawingVisual();
                    using (var ctx = mask.RenderOpen())
                    {
                        var outer = new RectangleGeometry(new Rect(0, 0, canvasWidth, canvasHeight));
                        var hole = new RectangleGeometry(new Rect(left, top, width, height));
                        ctx.PushClip(new CombinedGeometry(GeometryCombineMode.Exclude, outer, hole));
                        ctx.DrawImage(target, new Rect(0, 0, canvasWidth, canvasHeight));
                        ctx.Pop();
                    }
                    bgTarget.Render(mask);
                    bgTarget.Freeze();
                    previousCanvas = currentCanvas;
                    currentCanvas = bgTarget;
                }
                else if (disposal == 3)
                {
                    currentCanvas = previousCanvas ?? prior;
                }
                else
                {
                    previousCanvas = prior;
                    currentCanvas = target;
                }
            }

            return new AssetThumbPreview(frames, delays);
        }

        private static int MetadataInt(ImageMetadata metadata, string query, int fallback)
        {
            try
            {
                var data = metadata as BitmapMetadata;
                if (data != null && data.ContainsQuery(query))
                {
                    return Convert.ToInt32(data.GetQuery(query));
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
            catch (InvalidCastException) { }
            return fallback;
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
