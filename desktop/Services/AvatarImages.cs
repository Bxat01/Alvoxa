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
    /// Account and member pictures, fetched once and then kept.
    ///
    /// Discord gives an avatar as a hash, not a URL, so the address is built
    /// here - the same picture Discord itself would show, including the
    /// default one when an account has never set an avatar.  The file lives in
    /// %LOCALAPPDATA%\Alvoxa\avatars.  Nothing is uploaded anywhere.
    /// </summary>
    public static class AvatarImages
    {
        private static readonly Dictionary<string, ImageSource> Ready =
            new Dictionary<string, ImageSource>();
        private static readonly HashSet<string> Failed = new HashSet<string>();
        private static readonly Dictionary<string, List<Action<ImageSource>>> Waiting =
            new Dictionary<string, List<Action<ImageSource>>>();
        private static readonly object Gate = new object();
        private static string _folder;

        private static string Folder()
        {
            if (_folder != null)
            {
                return _folder;
            }
            var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            _folder = Path.Combine(root, "Alvoxa", "avatars");
            try
            {
                Directory.CreateDirectory(_folder);
            }
            catch (Exception)
            {
                // A read-only profile just means the picture is fetched again
                // next time; not worth telling anyone about.
            }
            return _folder;
        }

        /// <summary>Discord's own address for a picture - a user's, or a
        /// server's when <paramref name="guild"/> is set.</summary>
        private static string UrlOf(string userId, string hash, int size, bool guild)
        {
            hash = Clean(hash);
            if (string.IsNullOrEmpty(hash))
            {
                if (guild)
                {
                    // Servers have no stand-in picture of their own; the row
                    // keeps the coloured tile with the initials.
                    return null;
                }
                var index = DefaultIndex(userId);
                return "https://cdn.discordapp.com/embed/avatars/" + index + ".png";
            }
            var animated = hash.StartsWith("a_", StringComparison.Ordinal);
            var kind = guild ? "icons" : "avatars";
            return "https://cdn.discordapp.com/" + kind + "/" + userId + "/" + hash +
                   (animated ? ".gif" : ".png") + "?size=" + size;
        }

        /// <summary>The bare hash part of whatever turned up.
        ///
        /// A hash never contains a slash, a dot or a query string, so
        /// anything that looks like a whole address is cut down to its last
        /// piece.  The engine sends hashes now, but a caller that hands over
        /// an Asset's URL used to build a nonsense address and leave the row
        /// blank with nothing anywhere saying why - this makes that mistake
        /// show the picture instead of hiding it.
        /// </summary>
        private static string Clean(string hash)
        {
            var text = (hash ?? "").Trim();
            if (text.Length == 0)
            {
                return "";
            }
            if (text.IndexOf('/') >= 0 || text.IndexOf('?') >= 0 || text.IndexOf(':') >= 0)
            {
                var cut = text.IndexOf('?');
                if (cut >= 0)
                {
                    text = text.Substring(0, cut);
                }
                text = text.TrimEnd('/');
                var slash = text.LastIndexOf('/');
                if (slash >= 0)
                {
                    text = text.Substring(slash + 1);
                }
                var dot = text.LastIndexOf('.');
                if (dot > 0)
                {
                    text = text.Substring(0, dot);
                }
            }
            return text;
        }

        /// <summary>Which of Discord's plain avatars an account gets.</summary>
        private static int DefaultIndex(string userId)
        {
            ulong id;
            if (!ulong.TryParse(userId, out id))
            {
                return 0;
            }
            return (int)((id >> 22) % 6);
        }

        private static string Key(string userId, string hash, bool guild)
        {
            return (guild ? "g/" : "u/") + userId + "/" + Clean(hash);
        }

        private static string FileOf(string userId, string hash, bool guild)
        {
            var clean = Clean(hash).Replace("/", "_");
            if (clean.Length == 0)
            {
                clean = "default";
            }
            return Path.Combine(Folder(), (guild ? "g-" : "u-") + userId + "-" + clean + ".img");
        }

        /// <summary>The picture if we already have it, otherwise null.</summary>
        public static ImageSource Cached(string userId, string hash)
        {
            return Cached(userId, hash, false);
        }

        /// <summary>The picture of a server if we already have it, otherwise null.</summary>
        public static ImageSource Cached(string userId, string hash, bool guild)
        {
            if (string.IsNullOrEmpty(userId) || (guild && string.IsNullOrEmpty(hash)))
            {
                return null;
            }
            var key = Key(userId, hash, guild);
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
            return FromDisk(userId, hash, key, guild);
        }

        /// <summary>Ask for a picture; <paramref name="ready"/> gets it (or null).</summary>
        public static void Fetch(string userId, string hash, Action<ImageSource> ready)
        {
            Fetch(userId, hash, false, ready);
        }

        /// <summary>Ask for a server's picture; <paramref name="ready"/> gets it
        /// (or null when it has none).</summary>
        public static void Fetch(string userId, string hash, bool guild, Action<ImageSource> ready)
        {
            if (ready == null)
            {
                ready = delegate { };
            }
            if (string.IsNullOrEmpty(userId) || (guild && string.IsNullOrEmpty(hash)))
            {
                ready(null);
                return;
            }

            var key = Key(userId, hash, guild);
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

            var path = FileOf(userId, hash, guild);
            var url = UrlOf(userId, hash, 128, guild);
            Task.Run(delegate
            {
                var image = Download(url, path);
                Deliver(key, image);
            });
        }

        private static ImageSource Download(string url, string path)
        {
            try
            {
                byte[] data = null;
                if (File.Exists(path))
                {
                    data = File.ReadAllBytes(path);
                }
                else
                {
                    using (var client = new WebClient())
                    {
                        client.Headers["User-Agent"] = "Alvoxa";
                        data = client.DownloadData(url);
                    }
                    try
                    {
                        File.WriteAllBytes(path, data);
                    }
                    catch (Exception)
                    {
                        // Not being able to keep it is not a reason not to show it.
                    }
                }
                return Decode(data);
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

        private static ImageSource FromDisk(string userId, string hash, string key, bool guild)
        {
            var path = FileOf(userId, hash, guild);
            if (!File.Exists(path))
            {
                return null;
            }
            byte[] data;
            try
            {
                data = File.ReadAllBytes(path);
            }
            catch (Exception)
            {
                return null;
            }
            var image = Decode(data);
            if (image == null)
            {
                return null;
            }
            lock (Gate)
            {
                Ready[key] = image;
            }
            return image;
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
