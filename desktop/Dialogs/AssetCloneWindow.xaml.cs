using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    public partial class AssetCloneWindow : Window
    {
        private readonly List<AssetItem> _assets;
        private readonly List<CloneJob> _failedJobs = new List<CloneJob>();
        private readonly ObservableCollection<AssetTargetRow> _targets =
            new ObservableCollection<AssetTargetRow>();
        private readonly List<AccountState> _accounts;
        private int _targetLoadVersion;

        public AssetCloneWindow(IEnumerable<AccountState> accounts,
                                IEnumerable<AssetItem> assets)
        {
            InitializeComponent();
            _assets = (assets ?? Enumerable.Empty<AssetItem>()).ToList();
            _accounts = (accounts ?? Enumerable.Empty<AccountState>()).ToList();
            AssetCountText.Text = _assets.Count + " selected item(s). Names are preserved.";
            var choices = _accounts
                .Select(account => new AccountChoice
                {
                    Id = account.Id,
                    Display = string.IsNullOrEmpty(account.Tag) ? account.Name : account.Tag,
                    UserId = account.UserId,
                    AvatarHash = account.AvatarHash,
                    Status = account.LoggedIn ? "Connected" : "Not connected",
                    Guilds = account.Guilds
                })
                .ToList();
            AccountBox.ItemsSource = choices;
            Targets.ItemsSource = _targets;
            Progress.Maximum = 1;
            // Open on the account that was used last time: cloning the same
            // library twice should not mean finding the same account twice.
            var lastId = UiSettings.Get("clone_account", "");
            var last = choices.FindIndex(choice => choice.Id == lastId);
            if (choices.Count > 0)
            {
                AccountBox.SelectedIndex = last >= 0 ? last : 0;
            }
        }

        private async void OnAccountChanged(object sender, SelectionChangedEventArgs e)
        {
            var chosen = AccountBox.SelectedItem as AccountChoice;
            if (chosen != null)
            {
                UiSettings.Set("clone_account", chosen.Id);
            }
            await LoadTargets(chosen);
        }

        private async void OnRefreshTargets(object sender, RoutedEventArgs e)
        {
            await LoadTargets(AccountBox.SelectedItem as AccountChoice);
        }

        private async Task LoadTargets(AccountChoice account)
        {
            var version = ++_targetLoadVersion;
            _targets.Clear();
            if (account == null)
            {
                return;
            }

            ProgressText.Text = "Loading servers…";
            object reply;
            try
            {
                reply = await App.Client.Send(
                    "guilds.assetTargets",
                    Json.New(new object[] { "id", account.Id }));
            }
            catch (EngineException ex)
            {
                if (version != _targetLoadVersion)
                {
                    return;
                }
                AddKnownTargets(account);
                ProgressText.Text = IsUnknownCommand(ex)
                    ? "This installed engine is outdated. Update/reinstall Alvoxa, then restart it."
                    : ex.Message;
                Errors.Items.Add(ex.Message);
                return;
            }
            catch (Exception ex)
            {
                if (version != _targetLoadVersion)
                {
                    return;
                }
                AddKnownTargets(account);
                ProgressText.Text = "Could not load servers: " + ex.Message;
                Errors.Items.Add(ex.Message);
                return;
            }
            if (version != _targetLoadVersion)
            {
                return;
            }

            var guilds = Json.Arr(Json.Obj(reply), "guilds");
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
                        PermissionsKnown = Json.GetFlag(item, "permissions_known", true),
                        EmojiUsed = Json.GetInt(item, "emoji_used"),
                        EmojiLimit = Json.GetInt(item, "emoji_limit"),
                        EmojiLeft = Json.GetInt(item, "emoji_left", -1),
                        StickerUsed = Json.GetInt(item, "sticker_used"),
                        StickerLimit = Json.GetInt(item, "sticker_limit"),
                        StickerLeft = Json.GetInt(item, "sticker_left", -1)
                    });
                }
            }
            if (_targets.Count == 0)
            {
                AddKnownTargets(account);
            }
            ProgressText.Text = _targets.Count == 0
                ? account.Status == "Connected"
                    ? "No servers were found for this account."
                    : "Connect this account to load its servers."
                : "Select destination servers. Missing permissions will be reported.";
        }

        private void AddKnownTargets(AccountChoice account)
        {
            foreach (var guild in account.Guilds ?? new List<GuildRef>())
            {
                if (_targets.Any(target => target.Id == guild.Id))
                {
                    continue;
                }
                _targets.Add(new AssetTargetRow
                {
                    Id = guild.Id,
                    Name = guild.Name,
                    Icon = guild.Icon,
                    PermissionsKnown = false,
                    EmojiLeft = -1,
                    StickerLeft = -1
                });
            }
        }

        private async void OnClone(object sender, RoutedEventArgs e)
        {
            var account = AccountBox.SelectedItem as AccountChoice;
            var destinations = _targets.Where(target => target.IsSelected).ToList();
            if (account == null)
            {
                Ui.Tell("Choose a connected account first.", true);
                return;
            }
            var accountState = _accounts.FirstOrDefault(item => item.Id == account.Id);
            if (accountState == null || !accountState.LoggedIn)
            {
                Ui.Tell("Connect the selected account before cloning.", true);
                return;
            }
            if (destinations.Count == 0)
            {
                Ui.Tell("Select at least one destination server.", true);
                return;
            }

            Errors.Items.Clear();
            _failedJobs.Clear();

            // One account, several servers, and a different number of free
            // slots in each.  Ask for the assets that fit instead of firing
            // everything and letting Discord stop the run halfway.
            var jobs = new List<CloneJob>();
            var skippedServers = 0;
            foreach (var target in destinations)
            {
                var chosen = new List<AssetItem>();
                var emojis = _assets.Where(asset => asset.Kind != "sticker").ToList();
                var stickers = _assets.Where(asset => asset.Kind == "sticker").ToList();

                if (emojis.Count > 0)
                {
                    if (target.PermissionsKnown && !target.CanEmoji)
                    {
                        Errors.Items.Add(target.Name +
                            ": this account cannot manage emojis there. Pick another account or server.");
                        skippedServers++;
                    }
                    else
                    {
                        var picked = ChooseForSlots(target, "emoji", emojis,
                                                    target.EmojiLeft);
                        if (picked == null)
                        {
                            return;
                        }
                        chosen.AddRange(picked);
                    }
                }

                if (stickers.Count > 0)
                {
                    if (target.PermissionsKnown && !target.CanSticker)
                    {
                        Errors.Items.Add(target.Name +
                            ": this account cannot manage stickers there. Pick another account or server.");
                        skippedServers++;
                    }
                    else
                    {
                        var picked = ChooseForSlots(target, "sticker", stickers,
                                                    target.StickerLeft);
                        if (picked == null)
                        {
                            return;
                        }
                        chosen.AddRange(picked);
                    }
                }

                if (chosen.Count == 0)
                {
                    continue;
                }
                jobs.AddRange(chosen.Select(asset =>
                    new CloneJob(account.Id, target, asset)));
            }

            if (jobs.Count == 0)
            {
                ProgressText.Text = skippedServers > 0
                    ? "Nothing could be queued. Check the notes below, then pick another account or server."
                    : "There is nothing to upload to the selected server(s).";
                return;
            }
            await UploadJobs(jobs, false);
        }

        /// <summary>
        /// Return the assets that fit, or null when the user cancels the
        /// whole run.  A server with zero free slots is skipped with a note
        /// instead of opening a chooser that cannot succeed.
        /// </summary>
        private List<AssetItem> ChooseForSlots(AssetTargetRow target, string kind,
                                               List<AssetItem> assets, int slotsLeft)
        {
            if (slotsLeft < 0 || assets.Count <= slotsLeft)
            {
                return assets;
            }
            if (slotsLeft == 0)
            {
                Errors.Items.Add(target.Name + ": no " +
                    (kind == "sticker" ? "sticker" : "emoji") +
                    " slots left; skipped this kind.");
                return new List<AssetItem>();
            }

            var choices = assets.Select(asset => new SlotChoice
            {
                Name = asset.Name,
                Kind = asset.Kind,
                Payload = asset
            }).ToList();
            var dialog = new AssetSlotChooserWindow(
                "Not enough " + (kind == "sticker" ? "sticker" : "emoji") + " slots",
                target.Name + " has " + slotsLeft + " " +
                (kind == "sticker" ? "sticker" : "emoji") +
                " slot(s) left, but " + assets.Count +
                " selected. Tick the ones to upload; the rest stay out.",
                choices,
                kind == "sticker" ? -1 : slotsLeft,
                kind == "sticker" ? slotsLeft : -1)
            {
                Owner = this
            };
            if (dialog.ShowDialog() != true)
            {
                ProgressText.Text = "Cancelled. Nothing was uploaded.";
                return null;
            }
            return dialog.SelectedChoices
                .Select(choice => choice.Payload as AssetItem)
                .Where(asset => asset != null)
                .ToList();
        }

        private async void OnRetryFailed(object sender, RoutedEventArgs e)
        {
            if (_failedJobs.Count == 0)
            {
                return;
            }
            var retry = _failedJobs.ToList();
            _failedJobs.Clear();
            Errors.Items.Clear();
            await UploadJobs(retry, true);
        }

        private async Task UploadJobs(List<CloneJob> jobs, bool retry)
        {
            var complete = 0;
            var uploaded = 0;
            var skipped = 0;
            CloneButton.IsEnabled = false;
            RetryButton.IsEnabled = false;
            Progress.Maximum = Math.Max(1, jobs.Count);
            Progress.Value = 0;
            var blockedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var index = 0; index < jobs.Count; index++)
            {
                var job = jobs[index];
                var blockKey = job.Target.Id + ":" + job.Asset.Kind;
                if (blockedTargets.Contains(blockKey))
                {
                    Errors.Items.Add(job.Target.Name + " / " + job.Asset.Name +
                                     ": skipped because this server reached its asset limit.");
                    _failedJobs.Add(job);
                    complete++;
                    Progress.Value = complete;
                    continue;
                }
                try
                {
                    await App.Client.Send(
                        "guilds.assetUpload",
                        Json.New(new object[]
                        {
                            "id", job.AccountId,
                            "guild_id", job.Target.Id,
                            "source", job.Asset.Url,
                            "kind", job.Asset.Kind,
                            "name", job.Asset.Name
                        }));
                    uploaded++;
                }
                catch (EngineException ex)
                {
                    if (ex.Code == "already_exists")
                    {
                        // A second run over the same server is not a failure:
                        // the file is already where it was going.
                        skipped++;
                        Errors.Items.Add(job.Target.Name + " / " + job.Asset.Name +
                                         ": already in that server; skipped.");
                    }
                    else
                    {
                        Errors.Items.Add(job.Target.Name + " / " + job.Asset.Name +
                                         ": " + ex.Message);
                        _failedJobs.Add(job);
                        if (IsUnknownCommand(ex))
                        {
                            for (var remaining = index + 1; remaining < jobs.Count; remaining++)
                            {
                                _failedJobs.Add(jobs[remaining]);
                            }
                            ProgressText.Text = "The engine is outdated. Update/reinstall Alvoxa, then restart before retrying.";
                            break;
                        }
                        if (ex.Code == "asset_limit")
                        {
                            blockedTargets.Add(blockKey);
                            ProgressText.Text = job.Target.Name +
                                " reached its " + job.Asset.Kind +
                                " limit; remaining uploads of that kind to it will be skipped.";
                        }
                    }
                }
                catch (Exception ex)
                {
                    Errors.Items.Add(job.Target.Name + " / " + job.Asset.Name +
                                     ": " + ex.Message);
                    _failedJobs.Add(job);
                }

                complete++;
                Progress.Value = complete;
                ProgressText.Text = (retry ? "Retrying " : "Uploading ") +
                                    complete + " of " + jobs.Count +
                                    " — " + uploaded + " uploaded.";
            }

            CloneButton.IsEnabled = true;
            RetryButton.IsEnabled = _failedJobs.Count > 0;
            if (!ProgressText.Text.StartsWith("The engine is outdated", StringComparison.Ordinal))
            {
                ProgressText.Text = "Finished: " + uploaded + " uploaded, " +
                                    skipped + " already there, " +
                                    _failedJobs.Count + " failed.";
                if (blockedTargets.Count > 0)
                {
                    ProgressText.Text += " Some server asset limits were reached; free a slot before retrying.";
                }
            }
        }

        private static bool IsUnknownCommand(EngineException error)
        {
            return error.Code == "unknown_command" ||
                   error.Message.IndexOf("Unknown command", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private sealed class AccountChoice
        {
            public string Id { get; set; }
            public string Display { get; set; }
            public string UserId { get; set; }
            public string AvatarHash { get; set; }
            public string Status { get; set; }
            public List<GuildRef> Guilds { get; set; }
            public string Initial { get { return Initials.Of(Display); } }
            public System.Windows.Media.Brush Avatar { get { return RowSync.Avatar(Display); } }
            public System.Windows.Media.Brush InitialInk { get { return RowSync.AvatarInk(Display); } }
        }

        private sealed class CloneJob
        {
            public string AccountId { get; private set; }
            public AssetTargetRow Target { get; private set; }
            public AssetItem Asset { get; private set; }

            public CloneJob(string accountId, AssetTargetRow target, AssetItem asset)
            {
                AccountId = accountId;
                Target = target;
                Asset = asset;
            }
        }
    }
}
