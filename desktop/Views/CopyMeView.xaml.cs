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
    /// Copy Me: look inside a server, tick the emojis and stickers worth
    /// keeping, and write them into a folder named after that server.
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
        private readonly ObservableCollection<AssetItem> _preview =
            new ObservableCollection<AssetItem>();
        private readonly List<AssetItem> _watched = new List<AssetItem>();
        private readonly Dictionary<AssetItem, AssetGuildRow> _assetOwners =
            new Dictionary<AssetItem, AssetGuildRow>();

        private string _kind = "all";
        private string _root;
        private bool _scanned;
        private bool _busy;
        private bool _rescanPending;
        private bool _updatingServerChecks;
        private AssetGuildRow _focused;
        private EngineState _state;

        public CopyMeView()
        {
            InitializeComponent();

            Servers.ItemsSource = _rows;
            Tiles.ItemsSource = _preview;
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

            _root = UiSettings.Get(RootKey, DefaultRoot());
            RootPath.Text = _root;
            PreviewEmpty.Visibility = Visibility.Visible;
        }

        public const string RootKey = "copy_me_root";

        private static string DefaultRoot()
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

        private string Root()
        {
            if (string.IsNullOrEmpty(_root))
            {
                _root = DefaultRoot();
            }
            return _root;
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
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
                _rescanPending = true;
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
                if (_rescanPending)
                {
                    _rescanPending = false;
                    Load();
                }
                return;
            }

            // Keep what was ticked and which files were unticked across a
            // rescan; ids and URLs are stable.
            var picked = new Dictionary<string, HashSet<string>>();
            foreach (var row in _rows)
            {
                picked[row.Id] = new HashSet<string>(
                    row.Emojis.Concat(row.Stickers)
                              .Where(i => i.IsSelected)
                              .Select(AssetKey));
            }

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

                    HashSet<string> kept;
                    if (picked.TryGetValue(row.Id, out kept))
                    {
                        foreach (var item in row.Emojis.Concat(row.Stickers))
                        {
                            item.IsSelected = kept.Contains(AssetKey(item));
                        }
                    }

                    var total = row.EmojiCount + row.StickerCount;
                    row.IsChecked = total > 0 && row.SelectedCount == total;
                    fresh.Add(row);
                }
            }

            UnwatchAllAssets();
            _rows.Clear();
            foreach (var row in fresh)
            {
                _rows.Add(row);
                WatchAssets(row);
            }
            _scanned = true;

            CountText.Text = _rows.Count == 1 ? "1 server" : _rows.Count + " servers";
            ApplyFilter();
            UpdateSelectionSummary();
            ProgressText.Text = _rows.Count == 0
                ? "No servers came back - are the accounts connected?"
                : "Ready. Pick a server to see what it has.";

            // Land on something useful instead of an empty preview.
            if (_focused == null || !_rows.Contains(_focused))
            {
                _focused = _rows.FirstOrDefault(r => r.EmojiCount + r.StickerCount > 0)
                           ?? _rows.FirstOrDefault();
                Servers.SelectedItem = _focused;
            }
            ShowPreview();
            if (_rescanPending)
            {
                _rescanPending = false;
                Load();
            }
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
                    Animated = Json.GetFlag(item, "animated", false) ||
                               Json.Get(item, "ext", "png") == "gif",
                    Format = Json.GetInt(item, "format", 0),
                    Kind = kind
                });
            }
            return list;
        }

        private static string AssetKey(AssetItem item)
        {
            return item.Kind + "/" + item.Id;
        }

        private void WatchAssets(AssetGuildRow row)
        {
            foreach (var item in row.Emojis.Concat(row.Stickers))
            {
                _assetOwners[item] = row;
                item.PropertyChanged += OnAssetChanged;
                _watched.Add(item);
            }
        }

        private void UnwatchAllAssets()
        {
            foreach (var item in _watched)
            {
                item.PropertyChanged -= OnAssetChanged;
            }
            _watched.Clear();
            _assetOwners.Clear();
        }

        /// <summary>
        /// The one line that says what the Download button will do: how many
        /// files are ticked, split by kind, and over how many servers.  The
        /// numbers count every server, not only the ones on screen, because
        /// that is exactly what a download would fetch.
        /// </summary>
        private void UpdateSelectionSummary()
        {
            var emojis = 0;
            var stickers = 0;
            var servers = 0;
            foreach (var row in _rows)
            {
                var pickedEmojis = row.Emojis.Count(item => item.IsSelected);
                var pickedStickers = row.Stickers.Count(item => item.IsSelected);
                emojis += pickedEmojis;
                stickers += pickedStickers;
                if (pickedEmojis + pickedStickers > 0)
                {
                    servers++;
                }
            }

            var total = emojis + stickers;
            if (total == 0)
            {
                SelectedCountText.Text = "Nothing selected";
                return;
            }

            SelectedCountText.Text = total + " selected: " +
                                     emojis + (emojis == 1 ? " emoji, " : " emojis, ") +
                                     stickers + (stickers == 1 ? " sticker" : " stickers") +
                                     " across " + servers +
                                     (servers == 1 ? " server" : " servers");
        }

        /// <summary>
        /// Untick everything everywhere - including servers hidden by the
        /// search box - so "clear every selection" means the whole page and
        /// not just what happens to be visible.
        /// </summary>
        private void OnClearEverySelection(object sender, RoutedEventArgs e)
        {
            _updatingServerChecks = true;
            foreach (var row in _rows)
            {
                row.SelectAll(false);
                row.IsChecked = false;
            }
            SelectAll.IsChecked = false;
            _updatingServerChecks = false;
            UpdateSelectionSummary();
            ProgressText.Text = _rows.Count == 0
                ? "Nothing is loaded yet."
                : "Selection cleared.";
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
            CountText.Text = shown == _rows.Count
                ? (_rows.Count == 1 ? "1 server" : _rows.Count + " servers")
                : shown + " of " + _rows.Count;
        }

        // -- the preview -------------------------------------------------

        private void OnServerSelected(object sender, SelectionChangedEventArgs e)
        {
            _focused = Servers.SelectedItem as AssetGuildRow;
            ShowPreview();
        }

        private void ShowPreview()
        {
            _preview.Clear();

            if (_focused == null)
            {
                PreviewTitle.Text = "Pick a server";
                PreviewCount.Text = "";
                PreviewEmpty.Text = "Choose a server on the left to see what it has.";
                PreviewEmpty.Visibility = Visibility.Visible;
                return;
            }

            var source = _kind == "emoji"
                ? _focused.Emojis
                : _kind == "sticker"
                    ? _focused.Stickers
                    : _focused.Emojis.Concat(_focused.Stickers).ToList();

            foreach (var item in source)
            {
                _preview.Add(item);
            }

            PreviewTitle.Text = _focused.Name;
            var emojis = _focused.EmojiCount == 1 ? "1 emoji" : _focused.EmojiCount + " emojis";
            var stickers = _focused.StickerCount == 1 ? "1 sticker" : _focused.StickerCount + " stickers";
            PreviewCount.Text = emojis + "  ·  " + stickers;

            var empty = _preview.Count == 0;
            PreviewEmpty.Text = _focused.EmojiCount + _focused.StickerCount == 0
                ? "This server has no custom emojis or stickers."
                : "Nothing in this filter.";
            PreviewEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        private void OnFilterAll(object sender, RoutedEventArgs e)
        {
            SetKind("all");
        }

        private void OnFilterEmojis(object sender, RoutedEventArgs e)
        {
            SetKind("emoji");
        }

        private void OnFilterStickers(object sender, RoutedEventArgs e)
        {
            SetKind("sticker");
        }

        private void SetKind(string kind)
        {
            _kind = kind;
            FilterAll.Style = (Style)FindResource(kind == "all" ? "ChoiceOn" : "ChoiceOff");
            FilterEmojis.Style = (Style)FindResource(kind == "emoji" ? "ChoiceOn" : "ChoiceOff");
            FilterStickers.Style = (Style)FindResource(kind == "sticker" ? "ChoiceOn" : "ChoiceOff");
            ShowPreview();
        }

        private void OnSelectAllAssets(object sender, RoutedEventArgs e)
        {
            SetPreviewSelection(true);
        }

        private void OnClearAssets(object sender, RoutedEventArgs e)
        {
            SetPreviewSelection(false);
        }

        private void SetPreviewSelection(bool on)
        {
            if (_focused == null)
            {
                return;
            }
            _updatingServerChecks = true;
            try
            {
                foreach (var item in _focused.Emojis.Concat(_focused.Stickers))
                {
                    item.IsSelected = on;
                }
                _focused.IsChecked = on;
                _focused.SelectionChanged();
            }
            finally
            {
                _updatingServerChecks = false;
            }
            UpdateSelectionSummary();
        }

        private void OnServerTicked(object sender, RoutedEventArgs e)
        {
            if (_updatingServerChecks)
            {
                return;
            }
            var row = (sender as FrameworkElement)?.DataContext as AssetGuildRow;
            if (row != null)
            {
                _updatingServerChecks = true;
                try
                {
                    row.SelectAll(true);
                }
                finally
                {
                    _updatingServerChecks = false;
                }
                UpdateSelectionSummary();
                if (ReferenceEquals(row, _focused))
                {
                    ShowPreview();
                }
            }
        }

        private void OnServerUnticked(object sender, RoutedEventArgs e)
        {
            if (_updatingServerChecks)
            {
                return;
            }
            var row = (sender as FrameworkElement)?.DataContext as AssetGuildRow;
            if (row == null)
            {
                return;
            }
            _updatingServerChecks = true;
            try
            {
                row.SelectAll(false);
            }
            finally
            {
                _updatingServerChecks = false;
            }
            UpdateSelectionSummary();
            if (ReferenceEquals(row, _focused))
            {
                ShowPreview();
            }
        }

        private void OnAssetChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_updatingServerChecks || e.PropertyName != "IsSelected")
            {
                return;
            }
            AssetGuildRow row;
            if (_assetOwners.TryGetValue(sender as AssetItem, out row))
            {
                row.SelectionChanged();
                var total = row.EmojiCount + row.StickerCount;
                _updatingServerChecks = true;
                row.IsChecked = total > 0 && row.SelectedCount == total;
                _updatingServerChecks = false;
                UpdateSelectionSummary();
            }
        }

        /// <summary>
        /// The "All" tick above the server list.  It selects the files of
        /// every server that the search box is showing, and does it directly
        /// rather than through the per-row tick boxes: a row that is scrolled
        /// out of view has no tick box to raise an event.
        /// </summary>
        private void OnSelectAllServers(object sender, RoutedEventArgs e)
        {
            if (_updatingServerChecks)
            {
                return;
            }

            var on = SelectAll.IsChecked == true;
            _updatingServerChecks = true;
            foreach (var row in _rows)
            {
                if (row.Visible != Visibility.Visible)
                {
                    continue;
                }
                row.SelectAll(on);
                row.IsChecked = on;
            }
            _updatingServerChecks = false;

            UpdateSelectionSummary();
            if (_focused != null)
            {
                ShowPreview();
            }
        }

        private void OnScan(object sender, RoutedEventArgs e)
        {
            Load();
        }

        private void OnCloneToServer(object sender, RoutedEventArgs e)
        {
            var assets = _rows.SelectMany(row => row.Emojis.Concat(row.Stickers))
                .Where(item => item.IsSelected)
                .ToList();
            if (assets.Count == 0)
            {
                Ui.Tell("Select at least one emoji or sticker first.", true);
                return;
            }
            if (_state == null || !_state.Accounts.Any(account => account.LoggedIn))
            {
                Ui.Tell("Connect an account before cloning assets.", true);
                return;
            }

            var dialog = new AssetCloneWindow(_state.Accounts, assets)
            {
                Owner = Window.GetWindow(this)
            };
            dialog.ShowDialog();
        }

        // -- where it goes -----------------------------------------------

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Where should Copy Me save the files?";
                dialog.SelectedPath = Root();
                dialog.ShowNewFolderButton = true;
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _root = dialog.SelectedPath;
                    UiSettings.Set(RootKey, _root);
                    RootPath.Text = _root;
                }
            }
        }

        private void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            var root = Root();
            Directory.CreateDirectory(root);
            Ui.Open(root);
        }

        // -- saving ------------------------------------------------------

        private async void OnDownload(object sender, RoutedEventArgs e)
        {
            var selected = _rows.Select(row => new SelectedServer
                {
                    Row = row,
                    Assets = row.Emojis.Concat(row.Stickers)
                        .Where(item => item.IsSelected)
                        .ToList()
                })
                .Where(entry => entry.Assets.Count > 0)
                .ToList();
            if (selected.Count == 0)
            {
                Ui.Tell("Select at least one asset from any server first.", true);
                return;
            }

            var root = Root();
            var duplicateNames = new HashSet<string>(
                _rows.GroupBy(row => SafeName(row.Name), StringComparer.OrdinalIgnoreCase)
                     .Where(group => group.Count() > 1)
                     .Select(group => group.Key),
                StringComparer.OrdinalIgnoreCase);

            // Build both layouts up front: the dialog previews exactly what
            // will be written, including the numbered duplicate names.
            var perServerJobs = BuildJobs(selected, AssetDownloadPreferences.PerServer,
                                          root, duplicateNames);
            var combinedJobs = BuildJobs(selected, AssetDownloadPreferences.Combined,
                                         root, duplicateNames);
            var preview = new List<AssetDownloadPreviewItem>();
            for (var i = 0; i < perServerJobs.Count && i < combinedJobs.Count; i++)
            {
                var one = perServerJobs[i];
                var two = combinedJobs[i];
                preview.Add(new AssetDownloadPreviewItem
                {
                    ServerName = one.ServerName,
                    FolderName = Path.GetFileName(Path.GetDirectoryName(one.Folder)),
                    Kind = one.Item.Kind,
                    PerServerFileName = one.FileName,
                    CombinedFileName = two.FileName,
                    Url = one.Item.PreviewUrl,
                    Animated = one.Item.Animated,
                    Badge = one.Item.Badge
                });
            }

            var layout = AssetDownloadPreferences.GetLayout();
            var dialog = new AssetDownloadLayoutWindow(
                layout.Length == 0 ? AssetDownloadPreferences.PerServer : layout)
            {
                Owner = Window.GetWindow(this)
            };
            dialog.SetPreview(root, preview);
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            layout = dialog.SelectedLayout;
            var rememberDays = dialog.RememberDays;
            if (rememberDays != 0)
            {
                AssetDownloadPreferences.Remember(layout, rememberDays);
            }
            else
            {
                AssetDownloadPreferences.Clear();
            }

            var jobs = layout == AssetDownloadPreferences.Combined
                ? combinedJobs
                : perServerJobs;

            var total = jobs.Count;
            var done = 0;
            var saved = 0;
            var skipped = 0;
            var failed = 0;
            DownloadButton.IsEnabled = false;
            ProgressText.Text = "Saving 0 of " + total + "…";
            DownloadProgress.Maximum = total;
            DownloadProgress.Value = 0;
            DownloadProgress.Visibility = Visibility.Visible;

            var failures = new ConcurrentQueue<string>();
            var queue = new ConcurrentQueue<DownloadJob>(jobs);
            var workers = Enumerable.Range(0, 6).Select(async _ =>
            {
                while (queue.TryDequeue(out var job))
                {
                    var result = await SaveOne(job);
                    if (result.Status == 1)
                    {
                        Interlocked.Increment(ref saved);
                    }
                    else if (result.Status == 2)
                    {
                        Interlocked.Increment(ref skipped);
                    }
                    else
                    {
                        Interlocked.Increment(ref failed);
                        failures.Enqueue(job.FileName + ": " + result.Error);
                    }

                    var n = Interlocked.Increment(ref done);
                    var text = "Saving " + n + " of " + total + "…";
                    var ignored = Dispatcher.BeginInvoke(new Action(delegate
                    {
                        ProgressText.Text = text;
                        DownloadProgress.Value = n;
                    }));
                }
            }).ToArray();

            await Task.WhenAll(workers);

            DownloadButton.IsEnabled = true;
            DownloadProgress.Value = total;
            var parts = new List<string>();
            parts.Add("Saved " + saved + " file" + (saved == 1 ? "" : "s"));
            if (skipped > 0)
            {
                parts.Add(skipped + " already there");
            }
            if (failed > 0)
            {
                parts.Add(failed + " failed (" + string.Join("; ", failures.Take(3)) + ")");
            }
            if (saved > 0)
            {
                try
                {
                    Directory.CreateDirectory(Root());
                    Ui.Open(Root());
                    parts.Add("Opened " + Root());
                }
                catch (Exception ex)
                {
                    parts.Add("Open the folder manually: " + ex.Message);
                }
            }
            ProgressText.Text = string.Join(", ", parts) + ".";
        }

        private static async Task<SaveResult> SaveOne(DownloadJob job)
        {
            try
            {
                if (string.IsNullOrEmpty(job.Item.Url))
                {
                    return new SaveResult(0, "missing download URL");
                }
                Directory.CreateDirectory(job.Folder);
                var path = Path.Combine(job.Folder, job.FileName);

                // A second run is cheap: what is already there is left alone.
                if (File.Exists(path) && new FileInfo(path).Length > 0)
                {
                    return new SaveResult(2, "");
                }

                var bytes = await Http.GetByteArrayAsync(job.Item.Url);
                if (bytes == null || bytes.Length == 0)
                {
                    return new SaveResult(0, "the downloaded file was empty");
                }
                File.WriteAllBytes(path, bytes);
                return new SaveResult(1, "");
            }
            catch (Exception ex)
            {
                return new SaveResult(0, ex.Message);
            }
        }

        private sealed class SelectedServer
        {
            public AssetGuildRow Row { get; set; }
            public List<AssetItem> Assets { get; set; }
        }

        /// <summary>Turn the ticks into concrete files for one layout.  Both
        /// layouts are built so the dialog can preview either one exactly.</summary>
        private static List<DownloadJob> BuildJobs(List<SelectedServer> selected,
                                                   string layout, string root,
                                                   HashSet<string> duplicateNames)
        {
            var jobs = new List<DownloadJob>();
            var reservedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reservedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var flat = layout == AssetDownloadPreferences.Combined;
            foreach (var entry in selected)
            {
                var row = entry.Row;
                var folder = flat
                    ? root
                    : FolderFor(root, row.Name, row.Id,
                                duplicateNames.Contains(SafeName(row.Name)),
                                reservedFolders);
                foreach (var item in entry.Assets)
                {
                    var targetFolder = flat
                        ? folder
                        : Path.Combine(folder, item.Kind == "sticker" ? "Stickers" : "Emojis");
                    var proposedName = flat
                        ? SafeName(row.Name) + "_" + item.Kind + "_" +
                          SafeName(item.Name) + "." +
                          (string.IsNullOrEmpty(item.Ext) ? "png" : item.Ext)
                        : SafeName(item.Name) + "." +
                          (string.IsNullOrEmpty(item.Ext) ? "png" : item.Ext);
                    var fileName = UniqueFileName(targetFolder, proposedName, reservedFiles);
                    jobs.Add(new DownloadJob(item, targetFolder, fileName, row.Name));
                }
            }
            return jobs;
        }

        private sealed class DownloadJob
        {
            public AssetItem Item { get; private set; }
            public string Folder { get; private set; }
            public string FileName { get; private set; }
            public string ServerName { get; private set; }

            public DownloadJob(AssetItem item, string folder, string fileName,
                               string serverName)
            {
                Item = item;
                Folder = folder;
                FileName = fileName;
                ServerName = serverName;
            }
        }

        private sealed class SaveResult
        {
            public int Status { get; private set; }
            public string Error { get; private set; }

            public SaveResult(int status, string error)
            {
                Status = status;
                Error = error;
            }
        }

        /// <summary>
        /// Reuse a server's folder across downloads. If two selected servers
        /// share a name, add the server id to keep their files separate.
        /// </summary>
        private static string FolderFor(string root, string server, string serverId,
                                        bool disambiguate,
                                        HashSet<string> reserved)
        {
            var name = SafeName(server);
            if (disambiguate)
            {
                name += " (" + SafeName(serverId) + ")";
            }
            var first = Path.Combine(root, name);
            if (reserved.Add(first))
            {
                return first;
            }

            for (var i = 2; ; i++)
            {
                var next = Path.Combine(root, name + " (" + i + ")");
                if (reserved.Add(next))
                {
                    return next;
                }
            }
        }

        private static string UniqueFileName(string folder, string fileName,
                                             HashSet<string> reserved)
        {
            var extension = Path.GetExtension(fileName);
            var name = Path.GetFileNameWithoutExtension(fileName);
            var candidate = fileName;
            var index = 2;
            while (!reserved.Add(Path.Combine(folder, candidate)))
            {
                candidate = name + " (" + index++ + ")" + extension;
            }
            return candidate;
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
            if (text.Length == 0)
            {
                return "untitled";
            }
            if (IsWindowsReservedName(text))
            {
                return "_" + text;
            }
            return text;
        }

        private static bool IsWindowsReservedName(string name)
        {
            switch (name.ToUpperInvariant())
            {
                case "CON": case "PRN": case "AUX": case "NUL":
                case "COM1": case "COM2": case "COM3": case "COM4": case "COM5":
                case "COM6": case "COM7": case "COM8": case "COM9":
                case "LPT1": case "LPT2": case "LPT3": case "LPT4": case "LPT5":
                case "LPT6": case "LPT7": case "LPT8": case "LPT9":
                    return true;
                default:
                    return false;
            }
        }

        private static HttpClient CreateHttp()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Alvoxa/0.0.5");
            return http;
        }
    }
}
