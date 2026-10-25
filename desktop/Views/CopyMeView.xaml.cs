using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// Copy Me: save the custom emojis and stickers of one server, several,
    /// or every server the accounts can see.
    ///
    /// The engine only describes what exists (name, id, CDN address); the
    /// downloading and the folder layout are done here, because that is
    /// desktop work and the engine has no business writing into Pictures.
    /// </summary>
    public partial class CopyMeView : UserControl, IPage
    {
        private static readonly HttpClient Http = CreateHttp();

        private readonly ObservableCollection<AssetGuildRow> _rows =
            new ObservableCollection<AssetGuildRow>();

        private bool _scanned;
        private bool _busy;

        public CopyMeView()
        {
            InitializeComponent();

            Servers.ItemsSource = _rows;
            Filter.TextChanged += delegate { ApplyFilter(); };
            Picker.SelectionChanged += delegate
            {
                // Only re-read once the page has been used: the picker also
                // announces the ticks the engine restored on its own.
                if (_scanned)
                {
                    Load();
                }
            };

            Where.Text = "Saving to " + Root();
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            Picker.Apply(state);

            // First time an account is actually connected, fill the list so
            // the page is not an empty card waiting for a button press.
            if (!_scanned && !_busy && state.Accounts.Any(a => a.LoggedIn))
            {
                Load();
            }
        }

        // -- reading -----------------------------------------------------

        private async void Load()
        {
            if (_busy)
            {
                return;
            }
            _busy = true;
            ProgressText.Text = "Reading servers…";

            var reply = await Ui.Run("guilds.assets", Ui.Ids(Picker),
                                     "could not read servers");
            _busy = false;

            if (reply == null)
            {
                ProgressText.Text = "";
                return;
            }

            // Keep what was ticked across a rescan; ids are stable.
            var ticked = new HashSet<string>(_rows.Where(r => r.IsChecked).Select(r => r.Id));
            var fresh = new List<AssetGuildRow>();

            var guilds = Json.Arr(reply, "guilds");
            if (guilds != null)
            {
                foreach (var raw in guilds)
                {
                    var guild = Json.Obj(raw);
                    if (guild == null)
                    {
                        continue;
                    }
                    var row = new AssetGuildRow(
                        Json.Get(guild, "id"),
                        Json.Get(guild, "name"),
                        Json.Get(guild, "icon"),
                        Items(Json.Arr(guild, "emojis"), "emoji"),
                        Items(Json.Arr(guild, "stickers"), "sticker"));
                    row.IsChecked = ticked.Contains(row.Id);
                    fresh.Add(row);
                }
            }

            _rows.Clear();
            foreach (var row in fresh)
            {
                _rows.Add(row);
            }
            _scanned = true;

            CountText.Text = _rows.Count == 1 ? "1 server" : _rows.Count + " servers";
            ApplyFilter();
            ProgressText.Text = _rows.Count == 0
                ? "No servers came back - are the accounts connected?"
                : "Ready. Tick the servers you want.";
        }

        private static List<AssetItem> Items(List<object> raw, string kind)
        {
            var list = new List<AssetItem>();
            if (raw == null)
            {
                return list;
            }
            foreach (var entry in raw)
            {
                var item = Json.Obj(entry);
                if (item == null)
                {
                    continue;
                }
                list.Add(new AssetItem
                {
                    Id = Json.Get(item, "id"),
                    Name = Json.Get(item, "name"),
                    Url = Json.Get(item, "url"),
                    Ext = Json.Get(item, "ext", "png"),
                    Kind = kind
                });
            }
            return list;
        }

        private void ApplyFilter()
        {
            var term = Filter.Text.Trim();
            var shown = 0;
            foreach (var row in _rows)
            {
                var hit = term.Length == 0 ||
                          (row.Name ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
                row.Visible = hit ? Visibility.Visible : Visibility.Collapsed;
                if (hit)
                {
                    shown++;
                }
            }

            if (_rows.Count == 0)
            {
                Empty.Text = "Scan a connected account to see what its servers have.";
                Empty.Visibility = Visibility.Visible;
            }
            else if (shown == 0)
            {
                Empty.Text = "Nothing here matches \"" + term + "\".";
                Empty.Visibility = Visibility.Visible;
            }
            else
            {
                Empty.Visibility = Visibility.Collapsed;
            }
        }

        private void OnScan(object sender, RoutedEventArgs e)
        {
            Load();
        }

        private void OnSelectAll(object sender, RoutedEventArgs e)
        {
            var on = SelectAll.IsChecked == true;
            foreach (var row in _rows)
            {
                if (row.Visible == Visibility.Visible)
                {
                    row.IsChecked = on;
                }
            }
        }

        // -- saving ------------------------------------------------------

        private async void OnDownload(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var kind = button == null ? "both" : (button.Tag as string ?? "both");

            var targets = _rows.Where(r => r.IsChecked).ToList();
            if (targets.Count == 0)
            {
                Ui.Tell("Tick at least one server first.", true);
                return;
            }

            // Flatten to one job per file so the workers can share them.
            var jobs = new List<KeyValuePair<AssetItem, string>>();
            foreach (var row in targets)
            {
                var folder = Path.Combine(Root(), SafeName(row.Name));
                if (kind != "sticker")
                {
                    foreach (var item in row.Emojis)
                    {
                        jobs.Add(new KeyValuePair<AssetItem, string>(
                            item, Path.Combine(folder, "Emojis")));
                    }
                }
                if (kind != "emoji")
                {
                    foreach (var item in row.Stickers)
                    {
                        jobs.Add(new KeyValuePair<AssetItem, string>(
                            item, Path.Combine(folder, "Stickers")));
                    }
                }
            }

            if (jobs.Count == 0)
            {
                Ui.Tell("Those servers have nothing to save.", true);
                return;
            }

            var total = jobs.Count;
            var done = 0;
            var saved = 0;
            var failed = 0;
            ProgressText.Text = "Saving 0 of " + total + "…";

            var queue = new ConcurrentQueue<KeyValuePair<AssetItem, string>>(jobs);
            var workers = Enumerable.Range(0, 6).Select(async _ =>
            {
                while (queue.TryDequeue(out var job))
                {
                    var ok = await SaveOne(job.Key, job.Value);
                    var n = Interlocked.Increment(ref done);
                    if (ok)
                    {
                        Interlocked.Increment(ref saved);
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                    }
                    if (n % 5 == 0 || n == total)
                    {
                        var text = "Saving " + n + " of " + total + "…";
                        var ignored = Dispatcher.BeginInvoke(
                            new Action(() => ProgressText.Text = text));
                    }
                }
            }).ToArray();

            await Task.WhenAll(workers);

            ProgressText.Text = failed == 0
                ? "Saved " + saved + " file" + (saved == 1 ? "" : "s") + "."
                : "Saved " + saved + ", " + failed + " failed.";
            Ui.Tell(ProgressText.Text);

            var root = Root();
            Directory.CreateDirectory(root);
            Ui.Open(root);
        }

        private static async Task<bool> SaveOne(AssetItem item, string folder)
        {
            try
            {
                if (string.IsNullOrEmpty(item.Url))
                {
                    return false;
                }
                Directory.CreateDirectory(folder);

                var ext = string.IsNullOrEmpty(item.Ext) ? "png" : item.Ext;
                var path = Path.Combine(folder, SafeName(item.Name) + "." + ext);

                // A second run is cheap: what is already there is left alone.
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    return true;
                }

                var bytes = await Http.GetByteArrayAsync(item.Url);
                if (bytes == null || bytes.Length == 0)
                {
                    return false;
                }
                File.WriteAllBytes(path, bytes);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            var root = Root();
            Directory.CreateDirectory(root);
            Ui.Open(root);
        }

        private static string Root()
        {
            var pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            if (string.IsNullOrEmpty(pictures))
            {
                pictures = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Pictures");
            }
            return Path.Combine(pictures, "Alvoxa", "Copy Me");
        }

        /// <summary>A server name that is legal as a folder name on Windows.</summary>
        private static string SafeName(string name)
        {
            var text = (name ?? "").Trim();
            if (text.Length == 0)
            {
                return "untitled";
            }

            var invalid = Path.GetInvalidFileNameChars();
            var chars = text.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (Array.IndexOf(invalid, chars[i]) >= 0)
                {
                    chars[i] = '_';
                }
            }

            text = new string(chars).Trim().TrimEnd('.');
            return text.Length == 0 ? "untitled" : text;
        }

        private static HttpClient CreateHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Alvoxa/0.0.6");
            return http;
        }
    }
}
