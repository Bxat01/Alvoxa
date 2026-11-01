using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    public partial class PasteMeView : UserControl, IPage
    {
        private readonly ObservableCollection<AssetTargetRow> _targets =
            new ObservableCollection<AssetTargetRow>();
        private readonly List<UploadJob> _failedUploads = new List<UploadJob>();
        private EngineState _state;
        private string _loadedAccount = "";
        private string _folder = "";
        private int _loadVersion;

        public PasteMeView()
        {
            InitializeComponent();
            Picker.SelectionChanged += OnAccountSelectionChanged;
            TargetBox.ItemsSource = _targets;
            TargetBox.SelectionChanged += delegate { UpdateTargetHint(); };
            UpdateUploadState();
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            Picker.SelectFirst();
            RefreshTargetList();
        }

        private void OnAccountSelectionChanged()
        {
            RefreshTargetList();
            UpdateUploadState();
        }

        /// <summary>
        /// Say what the selected server allows, in the same breath as saying
        /// whether the button will do anything.  A stale permission reading
        /// is labelled as a hint, not as a verdict: the engine still asks
        /// Discord, which is the only authority.
        /// </summary>
        private void UpdateTargetHint()
        {
            var target = TargetBox.SelectedItem as AssetTargetRow;
            if (target == null)
            {
                PermissionText.Text = _targets.Count == 0
                    ? "Choose an account to load its servers."
                    : "Choose a destination server.";
            }
            else if (!target.PermissionsKnown)
            {
                PermissionText.Text = "Permission data is unavailable for this server; " +
                                      "Discord will check the upload itself.";
            }
            else if (target.CanEmoji && target.CanSticker)
            {
                PermissionText.Text = "Ready: this account can add emojis and stickers here.";
            }
            else if (target.CanEmoji)
            {
                PermissionText.Text = "This account can add emojis here, but not stickers.";
            }
            else if (target.CanSticker)
            {
                PermissionText.Text = "This account can add stickers here, but not emojis.";
            }
            else
            {
                PermissionText.Text = "The last permission check did not see Manage Expressions " +
                                      "here. The upload will still be tried, and Discord's answer " +
                                      "will be shown if it refuses.";
            }
            UpdateUploadState();
        }

        private void UpdateUploadState()
        {
            if (UploadButton == null)
            {
                return;
            }
            UploadButton.IsEnabled = Picker.SelectedId.Length > 0
                                     && TargetBox.SelectedItem != null
                                     && !string.IsNullOrEmpty(_folder)
                                     && Directory.Exists(_folder);
        }

        private void RefreshTargetList()
        {
            var accountId = Picker.SelectedId;
            if (accountId.Length == 0)
            {
                _loadVersion++;
                _loadedAccount = "";
                _targets.Clear();
                PermissionText.Text = "Choose a connected account.";
                UpdateUploadState();
                return;
            }
            if (accountId == _loadedAccount)
            {
                return;
            }
            LoadTargets(accountId);
        }

        private void OnRefreshServers(object sender, RoutedEventArgs e)
        {
            _loadedAccount = "";
            RefreshTargetList();
        }

        private async void LoadTargets(string accountId)
        {
            var version = ++_loadVersion;
            _loadedAccount = accountId;
            _targets.Clear();
            PermissionText.Text = "Loading server permissions…";
            object reply;
            string loadError = "";
            try
            {
                reply = await App.Client.Send(
                    "guilds.assetTargets",
                    Json.New(new object[] { "id", accountId }));
            }
            catch (EngineException ex)
            {
                reply = null;
                loadError = ex.Code == "unknown_command" ||
                            ex.Message.IndexOf("Unknown command", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "The installed engine is outdated. Update/reinstall Alvoxa and restart it."
                    : ex.Message;
            }
            catch (Exception ex)
            {
                reply = null;
                loadError = ex.Message;
            }
            if (version != _loadVersion)
            {
                return;
            }
            if (reply == null)
            {
                ShowKnownServers(accountId);
                PermissionText.Text = _targets.Count > 0
                    ? loadError + " Showing saved servers; permissions will be checked during upload."
                    : "Could not load servers: " + loadError;
                return;
            }

            var guilds = Json.Arr(reply, "guilds");
            if (guilds != null)
            {
                foreach (var raw in guilds)
                {
                    var item = Json.Obj(raw);
                    if (item == null)
                    {
                        continue;
                    }
                    _targets.Add(new AssetTargetRow
                    {
                        Id = Json.Get(item, "id"),
                        Name = Json.Get(item, "name"),
                        Icon = Json.Get(item, "icon"),
                        CanEmoji = Json.GetFlag(item, "can_emoji"),
                        CanSticker = Json.GetFlag(item, "can_sticker"),
                        PermissionsKnown = Json.GetFlag(item, "permissions_known", true)
                    });
                }
            }

            if (_targets.Count == 0)
            {
                ShowKnownServers(accountId);
            }
            if (_targets.Count > 0)
            {
                // Land on a server the account can actually write to, so the
                // first upload is not a refusal.  Servers whose permission
                // data is missing stay selectable: Discord is asked directly.
                var usable = _targets.FirstOrDefault(target =>
                    target.PermissionsKnown && (target.CanEmoji || target.CanSticker));
                TargetBox.SelectedItem = usable ?? _targets[0];
            }
            PermissionText.Text = _targets.Any(target =>
                    target.PermissionsKnown && (target.CanEmoji || target.CanSticker))
                ? "Permissions are checked again for every upload."
                : _targets.Any(target => !target.PermissionsKnown)
                    ? "Permission data is unavailable; the server will check each upload."
                : _targets.Count > 0
                    ? "No upload permissions were reported. Reconnect and refresh to check again."
                    : "No servers found for this account. Confirm it is connected and joined to servers.";
            UpdateTargetHint();
        }

        private void ShowKnownServers(string accountId)
        {
            if (_state == null)
            {
                return;
            }
            var account = _state.Accounts.FirstOrDefault(item => item.Id == accountId);
            if (account == null)
            {
                return;
            }
            foreach (var guild in account.Guilds)
            {
                if (_targets.Any(target => target.Id == guild.Id))
                {
                    continue;
                }
                _targets.Add(new AssetTargetRow
                {
                    Id = guild.Id,
                    Name = guild.Name,
                    Icon = guild.Icon
                });
            }
            if (_targets.Count > 0 && TargetBox.SelectedItem == null)
            {
                TargetBox.SelectedIndex = 0;
            }
        }

        private async void OnBrowse(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Choose a folder containing emoji and sticker files.";
                dialog.SelectedPath = _folder;
                dialog.ShowNewFolderButton = false;
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }
                _folder = dialog.SelectedPath;
                FolderPath.Text = _folder;
                FolderSummary.Text = "Scanning folder…";
                UpdateUploadState();
                var selectedFolder = _folder;
                try
                {
                    var files = await Task.Run(() => FindFiles(selectedFolder));
                    var emojis = files.Count(file => file.Kind == "emoji");
                    var stickers = files.Count(file => file.Kind == "sticker");
                    FolderSummary.Text = files.Count == 0
                        ? "No supported image files were found."
                        : files.Count + " file(s) ready: " + emojis + " emoji(s), " +
                          stickers + " sticker(s).";
                }
                catch (Exception ex)
                {
                    FolderSummary.Text = "Could not read the selected folder.";
                    Ui.Tell("Could not read the selected folder: " + ex.Message, true);
                }
            }
        }

        private static List<UploadFile> FindFiles(string folder)
        {
            var outFiles = new List<UploadFile>();
            foreach (var path in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (!new[] { ".png", ".jpg", ".jpeg", ".gif", ".apng" }.Contains(extension))
                {
                    continue;
                }
                var sticker = path.Split(Path.DirectorySeparatorChar)
                    .Any(part => string.Equals(part, "Stickers",
                                               StringComparison.OrdinalIgnoreCase));
                outFiles.Add(new UploadFile
                {
                    Path = path,
                    Name = Path.GetFileNameWithoutExtension(path),
                    Kind = sticker ? "sticker" : "emoji"
                });
            }
            return outFiles.OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private async void OnUpload(object sender, RoutedEventArgs e)
        {
            var accountId = Picker.SelectedId;
            var target = TargetBox.SelectedItem as AssetTargetRow;
            if (accountId.Length == 0)
            {
                Ui.Tell("Choose a connected account first.", true);
                return;
            }
            if (target == null)
            {
                Ui.Tell("Choose a destination server first.", true);
                return;
            }
            if (string.IsNullOrEmpty(_folder) || !Directory.Exists(_folder))
            {
                Ui.Tell("Choose a folder that exists.", true);
                return;
            }

            List<UploadFile> files;
            try
            {
                var selectedFolder = _folder;
                files = await Task.Run(() => FindFiles(selectedFolder));
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not read the selected folder: " + ex.Message, true);
                return;
            }
            if (files.Count == 0)
            {
                Ui.Tell("No supported image files were found.", true);
                return;
            }

            Errors.Items.Clear();
            _failedUploads.Clear();
            var jobs = files.Select(file => new UploadJob(
                accountId, target.Id, target.Name, file)).ToList();
            await UploadJobs(jobs, false);
        }

        private async void OnRetryFailed(object sender, RoutedEventArgs e)
        {
            if (_failedUploads.Count == 0)
            {
                return;
            }
            var jobs = _failedUploads.ToList();
            _failedUploads.Clear();
            Errors.Items.Clear();
            await UploadJobs(jobs, true);
        }

        private async Task UploadJobs(List<UploadJob> jobs, bool retry)
        {
            var uploaded = 0;
            var skipped = 0;
            UploadButton.IsEnabled = false;
            RetryButton.IsEnabled = false;
            BrowseButton.IsEnabled = false;
            Progress.Maximum = Math.Max(1, jobs.Count);
            Progress.Value = 0;
            var outdated = false;
            var limitReached = false;

            for (var index = 0; index < jobs.Count; index++)
            {
                var job = jobs[index];
                try
                {
                    await App.Client.Send(
                        "guilds.assetUpload",
                        Json.New(new object[]
                        {
                            "id", job.AccountId,
                            "guild_id", job.GuildId,
                            "source", job.File.Path,
                            "kind", job.File.Kind,
                            "name", job.File.Name
                        }));
                    uploaded++;
                }
                catch (EngineException ex)
                {
                    if (ex.Code == "already_exists")
                    {
                        skipped++;
                        Errors.Items.Add(job.File.Name + " → " + job.GuildName +
                                         ": already in that server; skipped.");
                    }
                    else
                    {
                        Errors.Items.Add(job.File.Name + " → " + job.GuildName + ": " + ex.Message);
                        _failedUploads.Add(job);
                        if (IsUnknownCommand(ex))
                        {
                            for (var remaining = index + 1; remaining < jobs.Count; remaining++)
                            {
                                _failedUploads.Add(jobs[remaining]);
                            }
                            outdated = true;
                            break;
                        }
                        if (ex.Code == "asset_limit")
                        {
                            for (var remaining = index + 1; remaining < jobs.Count; remaining++)
                            {
                                _failedUploads.Add(jobs[remaining]);
                                Errors.Items.Add(jobs[remaining].File.Name + " → " +
                                    jobs[remaining].GuildName +
                                    ": not attempted because the server limit was reached.");
                            }
                            limitReached = true;
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Errors.Items.Add(job.File.Name + " → " + job.GuildName + ": " + ex.Message);
                    _failedUploads.Add(job);
                }

                Progress.Value = index + 1;
                ProgressText.Text = (retry ? "Retrying " : "Uploading ") +
                                    (index + 1) + " of " + jobs.Count +
                                    " — " + uploaded + " uploaded.";
            }
            UploadButton.IsEnabled = true;
            BrowseButton.IsEnabled = true;
            RetryButton.IsEnabled = _failedUploads.Count > 0;
            RetryButton.Content = _failedUploads.Count == 0
                ? "Retry failed"
                : "Retry failed (" + _failedUploads.Count + ")";
            ProgressText.Text = outdated
                ? "This engine is outdated. Update/reinstall Alvoxa, restart, then retry."
                : limitReached
                    ? "The server limit was reached. Remaining files were not attempted; free a slot, then retry."
                    : "Finished: " + uploaded + " uploaded, " +
                      skipped + " already there, " +
                      _failedUploads.Count + " failed.";
        }

        private static bool IsUnknownCommand(EngineException error)
        {
            return error.Code == "unknown_command" ||
                   error.Message.IndexOf("Unknown command", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private sealed class UploadFile
        {
            public string Path { get; set; }
            public string Name { get; set; }
            public string Kind { get; set; }
        }

        private sealed class UploadJob
        {
            public string AccountId { get; private set; }
            public string GuildId { get; private set; }
            public string GuildName { get; private set; }
            public UploadFile File { get; private set; }

            public UploadJob(string accountId, string guildId, string guildName,
                             UploadFile file)
            {
                AccountId = accountId;
                GuildId = guildId;
                GuildName = guildName;
                File = file;
            }
        }
    }
}
