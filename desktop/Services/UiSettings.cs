using System;
using System.Collections.Generic;
using System.IO;

namespace Alvoxa
{
    /// <summary>
    /// The handful of choices the window remembers between launches.
    ///
    /// They live in %LOCALAPPDATA%\Alvoxa\ui.json - a per-user file that a
    /// rebuild of the app does not touch, and that has nothing to do with
    /// accounts.json.
    /// </summary>
    public static class UiSettings
    {
        private static readonly object Gate = new object();
        private static Dictionary<string, object> _values;

        public const string ThemeKey = "theme";
        public const string MinimiseToTrayKey = "minimise_to_tray";
        public const string RailKey = "rail_collapsed";

        // The floating Quick Bar: which buttons it shows, where it sits, and
        // whether it is folded or hidden.
        public const string QuickBarKeysKey = "quickbar_actions";
        public const string QuickBarXKey = "quickbar_x";
        public const string QuickBarYKey = "quickbar_y";
        public const string QuickBarCollapsedKey = "quickbar_collapsed";
        public const string QuickBarHiddenKey = "quickbar_hidden";

        public static string FilePath
        {
            get
            {
                var folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Alvoxa");
                return Path.Combine(folder, "ui.json");
            }
        }

        public static string Get(string key, string fallback)
        {
            Ensure();
            lock (Gate)
            {
                object value;
                if (_values != null && _values.TryGetValue(key, out value))
                {
                    return Json.Str(value, fallback);
                }
                return fallback;
            }
        }

        public static bool GetFlag(string key, bool fallback)
        {
            Ensure();
            lock (Gate)
            {
                object value;
                if (_values != null && _values.TryGetValue(key, out value))
                {
                    return Json.Flag(value, fallback);
                }
                return fallback;
            }
        }

        public static void Set(string key, object value)
        {
            Ensure();
            lock (Gate)
            {
                _values[key] = value;
            }
            Save();
        }

        public static void Remove(string key)
        {
            Ensure();
            lock (Gate)
            {
                if (!_values.Remove(key))
                {
                    return;
                }
            }
            Save();
        }

        private static void Ensure()
        {
            if (_values == null)
            {
                Load();
            }
        }

        public static void Load()
        {
            var values = new Dictionary<string, object>();
            try
            {
                var path = FilePath;
                if (File.Exists(path))
                {
                    var parsed = Json.Obj(Json.Parse(File.ReadAllText(path)));
                    if (parsed != null)
                    {
                        values = parsed;
                    }
                }
            }
            catch (Exception)
            {
                // A settings file we cannot read is the same as no settings
                // file at all; the defaults are perfectly usable.
            }

            lock (Gate)
            {
                _values = values;
            }
        }

        public static void Save()
        {
            try
            {
                var path = FilePath;
                var folder = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                string text;
                lock (Gate)
                {
                    text = Json.Write(_values);
                }
                File.WriteAllText(path, text);
            }
            catch (Exception)
            {
                // Not being able to remember a preference is not worth
                // interrupting anyone over.
            }
        }
    }
}
