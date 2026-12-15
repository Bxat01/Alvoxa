using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Alvoxa
{
    /// <summary>
    /// One shared way to fetch a picture off the internet.
    ///
    /// The emoji, sticker and attachment code all used to build a fresh
    /// <see cref="WebClient"/> per picture.  A channel with 80 custom emoji
    /// therefore opened 80 TLS connections, one after another, which is exactly
    /// why "loading the emojis" took so long.  Here there is:
    ///
    ///   - one keep-alive HttpClient, so every picture reuses the connection;
    ///   - a bound on how many downloads run at once, so the UI stays smooth
    ///     and Discord's CDN never sees a burst;
    ///   - a disk cache under %LOCALAPPDATA%\Alvoxa\cache\img keyed by the URL,
    ///     so the second time a server's emoji load is instant - even after a
    ///     restart;
    ///   - a small in-memory cache of decoded pictures, shared by every caller.
    ///
    /// Everything returned is frozen, so a caller may use it on any thread.
    /// </summary>
    public static class NetCache
    {
        private const int MaxMemoryPictures = 600;
        private const int ParallelDownloads = 8;

        private static readonly HttpClient Http = CreateHttp();
        private static readonly SemaphoreSlim Gate = new SemaphoreSlim(
            ParallelDownloads, ParallelDownloads);

        private static readonly Dictionary<string, ImageSource> Pictures =
            new Dictionary<string, ImageSource>();
        private static readonly object Lock = new object();
        private static string _folder;

        private static HttpClient CreateHttp()
        {
            // The framework's default is 2 connections per host, which makes a
            // grid of emoji crawl.  Raising it plus keep-alive is the whole
            // reason this class exists.
            ServicePointManager.DefaultConnectionLimit = 64;
            try
            {
                ServicePointManager.SecurityProtocol =
                    SecurityProtocolType.Tls12 | SecurityProtocolType.Tls11;
            }
            catch
            {
                // Older runtimes: the default is fine.
            }

            var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(20)
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Alvoxa");
            try
            {
                client.DefaultRequestHeaders.ConnectionClose = false;
            }
            catch
            {
                // Header not settable on some runtimes; keep the default.
            }
            return client;
        }

        private static string Folder
        {
            get
            {
                if (_folder != null)
                {
                    return _folder;
                }
                var root = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                var path = Path.Combine(root, "Alvoxa", "cache", "img");
                try
                {
                    Directory.CreateDirectory(path);
                }
                catch
                {
                    path = null;
                }
                _folder = path;
                return _folder;
            }
        }

        public static string KeyOf(string url)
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

        /// <summary>The picture if it is already decoded, otherwise null.</summary>
        public static ImageSource Cached(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            lock (Lock)
            {
                ImageSource found;
                return Pictures.TryGetValue(url, out found) ? found : null;
            }
        }

        /// <summary>
        /// Blocking load: memory, then disk, then the network.  Call it from a
        /// background thread (every caller here already does).  Returns null
        /// when the picture cannot be had.
        /// </summary>
        public static ImageSource Get(string url, int decodeWidth = 0,
                                      long maxBytes = 0)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            lock (Lock)
            {
                ImageSource found;
                if (Pictures.TryGetValue(url, out found))
                {
                    return found;
                }
            }

            var data = ReadFromDisk(url);
            if (data == null)
            {
                data = Download(url, maxBytes);
            }
            if (data == null)
            {
                return null;
            }
            if (maxBytes > 0 && data.LongLength > maxBytes)
            {
                return null;
            }

            var image = Decode(data, decodeWidth);
            if (image == null)
            {
                return null;
            }
            lock (Lock)
            {
                if (Pictures.Count >= MaxMemoryPictures)
                {
                    Pictures.Clear();
                }
                Pictures[url] = image;
            }
            return image;
        }

        /// <summary>
        /// The raw bytes of a URL: disk first, then the network.  Used by the
        /// thumbnail loader, which needs the original bytes to keep an
        /// animated GIF's frames.
        /// </summary>
        public static byte[] ReadBytes(string url, long maxBytes = 0)
        {
            if (string.IsNullOrEmpty(url))
            {
                return null;
            }
            var data = ReadFromDisk(url);
            if (data != null)
            {
                return data;
            }
            return Download(url, maxBytes);
        }

        private static byte[] ReadFromDisk(string url)
        {
            var folder = Folder;
            if (folder == null)
            {
                return null;
            }
            try
            {
                var path = Path.Combine(folder, KeyOf(url));
                return File.Exists(path) ? File.ReadAllBytes(path) : null;
            }
            catch
            {
                return null;
            }
        }

        private static void WriteToDisk(string url, byte[] data)
        {
            var folder = Folder;
            if (folder == null || data == null || data.Length == 0)
            {
                return;
            }
            try
            {
                EnsureDiskBudget();
                var path = Path.Combine(folder, KeyOf(url));
                var temp = path + ".tmp" + Environment.CurrentManagedThreadId;
                File.WriteAllBytes(temp, data);
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                File.Move(temp, path);
            }
            catch
            {
                // A read-only profile is not a reason to fail a picture.
            }
        }

        private static bool _trimmed;

        /// <summary>Keep the cache folder from growing without end: once per
        /// run, if it holds a lot of files, drop the ones nobody has touched
        /// for a week.  Emoji are a few KB each, so this is a safety valve
        /// rather than a real limit.</summary>
        private static void EnsureDiskBudget()
        {
            if (_trimmed)
            {
                return;
            }
            _trimmed = true;
            var folder = Folder;
            if (folder == null)
            {
                return;
            }
            try
            {
                var files = Directory.GetFiles(folder);
                if (files.Length <= 3000)
                {
                    return;
                }
                var cutoff = DateTime.UtcNow.AddDays(-7.0);
                foreach (var file in files)
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(file) < cutoff)
                        {
                            File.Delete(file);
                        }
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }

        private static byte[] Download(string url, long maxBytes)
        {
            Gate.Wait();
            try
            {
                // Second look: another thread may have fetched it while this
                // one was queued.
                var cached = ReadFromDisk(url);
                if (cached != null)
                {
                    return cached;
                }

                using (var response = Http.GetAsync(url,
                        HttpCompletionOption.ResponseHeadersRead)
                    .GetAwaiter().GetResult())
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        return null;
                    }
                    var length = response.Content.Headers.ContentLength;
                    if (maxBytes > 0 && length.HasValue && length.Value > maxBytes)
                    {
                        return null;
                    }
                    var data = response.Content.ReadAsByteArrayAsync()
                        .GetAwaiter().GetResult();
                    if (data != null && data.Length > 0)
                    {
                        WriteToDisk(url, data);
                    }
                    return data;
                }
            }
            catch (Exception)
            {
                return null;
            }
            finally
            {
                Gate.Release();
            }
        }

        private static ImageSource Decode(byte[] data, int decodeWidth)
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
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (decodeWidth > 0)
                {
                    // Decoding an emoji at 48 px instead of its full size is
                    // most of the speed and all of the memory saving.
                    image.DecodePixelWidth = decodeWidth;
                }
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

        /// <summary>Drop every decoded picture (the disk cache stays).</summary>
        public static void ClearMemory()
        {
            lock (Lock)
            {
                Pictures.Clear();
            }
        }

        /// <summary>Drop the disk cache as well.  Used by Settings.</summary>
        public static void ClearDisk()
        {
            ClearMemory();
            var folder = Folder;
            if (folder == null)
            {
                return;
            }
            try
            {
                foreach (var file in Directory.GetFiles(folder))
                {
                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        }
    }
}
