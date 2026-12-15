using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Alvoxa
{
    /// <summary>
    /// One file that carries every setting: the accounts, the per-account
    /// music, the routing maps and the window settings.
    ///
    /// Saving is a plain .zip with predictable names, so a backup can be
    /// inspected (or hand-edited) with any archive tool.  Restoring writes the
    /// files back where each one belongs and keeps a `.before-restore` copy of
    /// whatever it replaces, because a restore is the one action that can lose
    /// a working setup.
    /// </summary>
    public static class SettingsBackup
    {
        public const string AccountsEntry = "accounts.json";
        public const string MusicEntry = "music-by-account.json";
        public const string UiEntry = "ui.json";
        public const string RoutesEntry = "routes";

        private static string AppData
        {
            get
            {
                var root = Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData);
                return Path.Combine(root, "Alvoxa");
            }
        }

        private static string LocalAppData
        {
            get
            {
                var root = Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(root, "Alvoxa");
            }
        }

        /// <summary>Where accounts.json lives: the packaged data folder first,
        /// then the project root of a source checkout.</summary>
        private static string AccountsPath()
        {
            var candidates = new List<string>
            {
                Path.Combine(LocalAppData, "accounts.json"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "accounts.json")
            };
            var folder = AppDomain.CurrentDomain.BaseDirectory;
            for (var i = 0; i < 4 && !string.IsNullOrEmpty(folder); i++)
            {
                candidates.Add(Path.Combine(folder, "accounts.json"));
                var parent = Directory.GetParent(folder);
                folder = parent == null ? "" : parent.FullName;
            }
            return candidates.FirstOrDefault(File.Exists);
        }

        public static List<string> Describe()
        {
            var lines = new List<string>();
            var accounts = AccountsPath();
            lines.Add(accounts == null
                ? "accounts: not found yet"
                : "accounts: " + accounts);
            lines.Add("music: " + Path.Combine(AppData, MusicEntry));
            lines.Add("window: " + Path.Combine(LocalAppData, UiEntry));
            lines.Add("routes: " + Path.Combine(AppData, RoutesEntry));
            return lines;
        }

        public static string Export(string zipPath)
        {
            if (string.IsNullOrEmpty(zipPath))
            {
                throw new ArgumentException("Pick a file first.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath));
            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            var saved = 0;
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var accounts = AccountsPath();
                if (accounts != null)
                {
                    archive.CreateEntryFromFile(accounts, AccountsEntry);
                    saved++;
                }
                var music = Path.Combine(AppData, MusicEntry);
                if (File.Exists(music))
                {
                    archive.CreateEntryFromFile(music, MusicEntry);
                    saved++;
                }
                var ui = Path.Combine(LocalAppData, UiEntry);
                if (File.Exists(ui))
                {
                    archive.CreateEntryFromFile(ui, UiEntry);
                    saved++;
                }
                var routes = Path.Combine(AppData, RoutesEntry);
                if (Directory.Exists(routes))
                {
                    foreach (var file in Directory.GetFiles(routes, "*.json"))
                    {
                        archive.CreateEntryFromFile(
                            file, RoutesEntry + "/" + Path.GetFileName(file));
                        saved++;
                    }
                }

                var manifest = archive.CreateEntry("README.txt");
                using (var writer = new StreamWriter(manifest.Open()))
                {
                    writer.WriteLine("Alvoxa settings backup");
                    writer.WriteLine(DateTime.UtcNow.ToString("o"));
                    writer.WriteLine("");
                    writer.WriteLine(AccountsEntry + "  - the account list (tokens included!)");
                    writer.WriteLine(MusicEntry + "   - per-account music");
                    writer.WriteLine(UiEntry + "       - window and app settings");
                    writer.WriteLine(RoutesEntry + "/     - saved routing maps");
                }
            }
            return "Saved " + saved + " file(s) to " + Path.GetFileName(zipPath) + ".";
        }

        public static string Import(string zipPath)
        {
            if (!File.Exists(zipPath))
            {
                throw new FileNotFoundException("That backup file was not found.");
            }

            var restored = 0;
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    var target = TargetFor(entry.FullName);
                    if (target == null)
                    {
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if (File.Exists(target))
                    {
                        var backup = target + ".before-restore";
                        try
                        {
                            File.Copy(target, backup, true);
                        }
                        catch
                        {
                        }
                    }
                    entry.ExtractToFile(target, true);
                    restored++;
                }
            }
            return "Restored " + restored + " file(s). Restart Alvoxa to use them.";
        }

        private static string TargetFor(string entryName)
        {
            var name = entryName.Replace('\\', '/');
            if (name.Equals(AccountsEntry, StringComparison.OrdinalIgnoreCase))
            {
                var existing = AccountsPath();
                return existing ?? Path.Combine(LocalAppData, "accounts.json");
            }
            if (name.Equals(MusicEntry, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(AppData, MusicEntry);
            }
            if (name.Equals(UiEntry, StringComparison.OrdinalIgnoreCase))
            {
                return Path.Combine(LocalAppData, UiEntry);
            }
            if (name.StartsWith(RoutesEntry + "/", StringComparison.OrdinalIgnoreCase))
            {
                var file = Path.GetFileName(name);
                if (file.Length == 0)
                {
                    return null;
                }
                return Path.Combine(AppData, RoutesEntry, file);
            }
            return null;
        }
    }
}
