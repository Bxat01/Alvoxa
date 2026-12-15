using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// Mini Discord: read and write a channel without opening Discord.
    ///
    /// It is a real list rather than an embedded web page, which is what lets
    /// several accounts be connected at once, keeps it looking like the rest of
    /// the app, and lets the messages come straight from the engine instead of
    /// being scraped off a page.
    ///
    /// The engine watches exactly one channel at a time, so this page owns that
    /// one channel: picking a new channel tells the engine to move.
    /// </summary>
    public partial class MiniDiscordView : UserControl, IPage
    {
        private readonly ObservableCollection<GuildTileRow> _servers = new ObservableCollection<GuildTileRow>();
        private readonly ObservableCollection<ChannelRow> _channels = new ObservableCollection<ChannelRow>();
        private readonly ObservableCollection<ChatMessageRow> _messages = new ObservableCollection<ChatMessageRow>();
        private readonly ObservableCollection<VoiceMemberRow> _voiceMembers = new ObservableCollection<VoiceMemberRow>();

        /// <summary>
        /// The last messages seen of a channel, kept per channel.  Reopening a
        /// channel paints what was already read at once, and the engine's
        /// answer then replaces it - which is the difference between a chat
        /// that opens and one that thinks about it first.
        /// </summary>
        private readonly Dictionary<string, List<ChatMessageState>> _cache =
            new Dictionary<string, List<ChatMessageState>>();

        private EngineState _state;
        private string _accountId = "";
        private string _guildId = "";
        private string _guildName = "";
        private string _channelId = "";
        private string _channelKind = "text";
        private string _editing = "";
        private string _replyingTo = "";

        private bool _channelsBusy;
        private int _channelsLoadVersion;
        private int _accountSwitchVersion;
        private int _voiceLoadVersion;
        private bool _switchingAccount;
        private string _channelTerm = "";

        /// <summary>Whether the private channels are being shown.</summary>
        private bool _showHidden;
        /// <summary>Which voice channel the panel is describing.</summary>
        private ChannelRow _voiceChannel;
        /// <summary>False when the open channel cannot be written in.</summary>
        private bool _canSend = true;

        // The type glyphs.  These are characters rather than an icon font so
        // they read the same everywhere, and so a custom emoji can sit next to
        // them without looking out of place.
        private const string IconText = "#";
        private const string IconAnnouncement = "\U0001F4E2";
        private const string IconVoice = "\U0001F50A";
        private const string IconStage = "\U0001F3A4";
        private const string IconForum = "\U0001F4AC";
        private const string IconMedia = "\U0001F4F7";
        private const string IconRules = "\U0001F4CB";
        private const string IconOther = "\U0001F4C1";
        private const string IconMuted = "\U0001F507";

        public MiniDiscordView()
        {
            InitializeComponent();

            // Private channels are shown by default, with a padlock, because
            // that is the whole point of the eye button; the choice is kept.
            _showHidden = UiSettings.GetFlag("mini_show_hidden", true);

            ServerRail.ItemsSource = _servers;
            Channels.ItemsSource = _channels;
            Messages.ItemsSource = _messages;
            VoiceMembersList.ItemsSource = _voiceMembers;
            Picker.SelectionChanged += OnAccountPicked;

            ChannelFilter.TextChanged += delegate { _channelTerm = ChannelFilter.Text.Trim(); PaintChannels(); };
            ComposerBox.Send += OnComposerSend;
            ComposerBox.Attach += OnAttach;
            ComposerBox.Typing += OnComposerTyping;
        }

        /// <summary>The glyph that says what kind of channel this is.</summary>
        private static string IconFor(string kind)
        {
            switch ((kind ?? "").ToLowerInvariant())
            {
                case "announcement":
                    return IconAnnouncement;
                case "voice":
                    return IconVoice;
                case "stage":
                    return IconStage;
                case "forum":
                    return IconForum;
                case "media":
                    return IconMedia;
                case "rules":
                    return IconRules;
                case "text":
                    return IconText;
                default:
                    return IconOther;
            }
        }

        private static bool Opens(string kind)
        {
            var lower = (kind ?? "").ToLowerInvariant();
            return lower == "text" || lower == "announcement";
        }

        private static bool IsVoice(string kind)
        {
            var lower = (kind ?? "").ToLowerInvariant();
            return lower == "voice" || lower == "stage";
        }

        // -- state -------------------------------------------------------

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);

            // The page follows the engine: if something else opened a channel,
            // or the account dropped, show what is actually true.
            var chat = state.Chat;
            if (chat != null && chat.ChannelId.Length > 0 &&
                (!_switchingAccount &&
                 (_accountId.Length == 0 ||
                 (chat.AccountId == _accountId &&
                  chat.GuildId == _guildId &&
                  chat.ChannelId == _channelId))))
            {
                _accountId = chat.AccountId;
                _guildId = chat.GuildId;
                _guildName = chat.GuildName;
                _channelId = chat.ChannelId;
            }

            if (_accountId.Length == 0)
            {
                _accountId = Picker.SelectedId;
                if (_accountId.Length == 0)
                {
                    _accountId = FirstOnline(state);
                }
            }

            PaintAccount();
            PaintServers();
            PaintChannels();
            PaintMessages(chat != null &&
                          chat.AccountId == _accountId &&
                          chat.GuildId == _guildId &&
                          chat.ChannelId == _channelId
                ? chat
                : null);
            PaintVoice();
            PaintNotice();
        }

        /// <summary>
        /// The last thing the engine could not do for this account - a voice
        /// channel it has no permission for, a token that stopped working.
        /// Kept on screen so a refusal is never silent.
        /// </summary>
        private void PaintNotice()
        {
            var account = Account();
            var error = account == null ? "" : account.Error;

            // "joining voice…" is progress, not a problem: it belongs in the
            // account row, not in a warning box.
            if (error.Length == 0 || error.StartsWith("joining voice"))
            {
                AccountNotice.Visibility = Visibility.Collapsed;
                AccountNoticeText.Text = "";
                return;
            }
            AccountNoticeText.Text = Shown(account) + "  ·  " + error;
            AccountNotice.Visibility = Visibility.Visible;
        }

        private static string FirstOnline(EngineState state)
        {
            foreach (var account in state.Accounts)
            {
                if (account.LoggedIn)
                {
                    return account.Id;
                }
            }
            return "";
        }

        private AccountState Account()
        {
            return Account(_accountId);
        }

        private AccountState Account(string id)
        {
            if (_state == null || id.Length == 0)
            {
                return null;
            }
            foreach (var account in _state.Accounts)
            {
                if (account.Id == id)
                {
                    return account;
                }
            }
            return null;
        }

        // -- account -----------------------------------------------------

        private void OnAccountPopup(object sender, RoutedEventArgs e)
        {
            PickerPopup.IsOpen = !PickerPopup.IsOpen;
        }

        private async void OnAccountPicked()
        {
            var picked = Picker.SelectedId;
            if (picked == _accountId)
            {
                PickerPopup.IsOpen = false;
                return;
            }

            var version = ++_accountSwitchVersion;
            _switchingAccount = true;
            ++_channelsLoadVersion;
            ++_voiceLoadVersion;
            _channelsBusy = false;
            _accountId = picked;
            _guildId = "";
            _guildName = "";
            _channelId = "";
            _channels.Clear();
            _messages.Clear();
            _channelTerm = "";
            ChannelFilter.Text = "";
            _servers.Clear();
            HideVoicePanel();
            ClearEdit();
            PaintAccount();
            PaintChannels();
            PaintMessages(null);

            // Moving account means a different set of servers entirely, and the
            // channel the engine had open belongs to the old one.
            await Ui.Run("chat.unwatch", Json.New(), "could not close the channel");
            if (version != _accountSwitchVersion || _accountId != picked)
            {
                return;
            }
            _switchingAccount = false;
            PickerPopup.IsOpen = false;
            PaintAccount();
            PaintServers();
            PaintChannels();
        }

        private void PaintAccount()
        {
            var account = Account();
            if (account == null)
            {
                AccountLabel.Text = "Choose an account";
                Subtitle.Text = "Pick an account, then a server and a channel.";
                SelfName.Text = "No account picked";
                SelfWhere.Text = "pick one from the top right";
                SelfInitial.Text = "?";
                SelfAvatarHost.Background = RowSync.Idle;
                SelfPicture.UserId = "";
                SelfPicture.Hash = "";
                ComposerBox.SetEmojiSource("", "");
                SendNote.Visibility = Visibility.Collapsed;
                return;
            }

            AccountLabel.Text = Shown(account);
            Subtitle.Text = account.LoggedIn
                ? "Reading and writing as " + Shown(account) + "."
                : "Reading as " + Shown(account) + " - it is not connected, so nothing will load.";

            // The strip at the bottom of the channel list, so the account this
            // page is acting as is never a guess.
            var label = Shown(account);
            SelfName.Text = label;
            SelfInitial.Text = Initials.Of(label);
            SelfAvatarHost.Background = RowSync.Avatar(label);
            SelfPicture.UserId = account.UserId;
            SelfPicture.Hash = account.AvatarHash;
            SelfWhere.Text = _guildId.Length > 0
                ? (_guildName.Length > 0 ? _guildName : "this server")
                : (account.LoggedIn ? "no server open" : "not connected");
            ComposerBox.SetEmojiSource(account.Id, _guildId);
        }

        // -- servers -----------------------------------------------------

        private void PaintServers()
        {
            var account = Account();
            var fresh = new List<GuildTileRow>();

            if (account != null)
            {
                foreach (var guild in account.Guilds)
                {
                    var row = new GuildTileRow(guild.Id, guild.Name);
                    row.Icon = guild.Icon;
                    row.Selected = guild.Id == _guildId;
                    fresh.Add(row);
                }
            }

            RowSync.Apply(_servers, fresh, row => row.Id, (current, next) => current.Absorb(next));

            RailEmpty.Visibility = _servers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ServerName.Text = _guildName.Length > 0 ? _guildName : "No server picked";
        }

        private async void OnServer(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<GuildTileRow>(sender);
            if (row == null)
            {
                return;
            }

            var version = ++_channelsLoadVersion;
            ++_voiceLoadVersion;
            _channelsBusy = false;
            _guildId = row.Id;
            _guildName = row.Name;
            LoadCollapsedSet(row.Id);
            foreach (var server in _servers)
            {
                server.Selected = server.Id == _guildId;
            }
            var account = Account();
            ComposerBox.SetEmojiSource(account == null ? "" : account.Id, _guildId);
            ServerName.Text = _guildName;
            PaintAccount();

            _channelId = "";
            _channelTerm = "";
            ChannelFilter.Text = "";
            _channels.Clear();
            _messages.Clear();
            ClearEdit();
            HideVoicePanel();
            PaintAccount();
            PaintChannels();
            PaintMessages(null);

            await Ui.Run("chat.unwatch", Json.New(), "could not close the channel");
            if (version == _channelsLoadVersion && _guildId == row.Id)
            {
                LoadChannels();
            }
        }

        private async void LoadChannels()
        {
            if (_accountId.Length == 0 || _guildId.Length == 0)
            {
                return;
            }

            var version = ++_channelsLoadVersion;
            var accountId = _accountId;
            var guildId = _guildId;
            _channelsBusy = true;
            ChannelHint.Text = "Reading the channels…";
            ChannelHint.Visibility = Visibility.Visible;

            try
            {
                var reply = await App.Client.Send("chat.channels",
                    Json.New(new object[] { "id", accountId, "guild_id", guildId }));
                if (version != _channelsLoadVersion ||
                    accountId != _accountId || guildId != _guildId)
                {
                    return;
                }

                var items = Json.Arr(Json.Obj(reply), "channels");
                var fresh = new List<ChannelRow>();
                var category = "\u0000";
                var categoryName = "";
                if (items != null)
                {
                    foreach (var raw in items)
                    {
                        var map = Json.Obj(raw);
                        if (map == null)
                        {
                            continue;
                        }
                        var id = Json.Get(map, "id");
                        if (id.Length == 0)
                        {
                            continue;
                        }

                        // A heading every time the category changes, so the
                        // server is laid out the way Discord lays it out.
                        // The id is the key: two categories can share a name.
                        var group = Json.Get(map, "category_id");
                        var groupName = Json.Get(map, "category");
                        if (group != category)
                        {
                            category = group;
                            categoryName = groupName;
                            if (groupName.Length > 0)
                            {
                                var heading = ChannelRow.Heading(groupName, _guildId, group);
                                // A category the user folded last time stays
                                // folded, which is what Discord remembers too.
                                heading.Collapsed = group.Length > 0 &&
                                                    _collapsed.Contains(group);
                                fresh.Add(heading);
                            }
                        }

                        var kind = Json.Get(map, "type", "text");
                        var row = new ChannelRow(id, _guildId);
                        row.Name = Json.Get(map, "name");
                        row.Guild = categoryName;
                        row.CategoryId = group;
                        row.Collapsed = group.Length > 0 && _collapsed.Contains(group);
                        row.Sub = Subtopic(map);
                        row.Kind = kind;
                        row.Icon = IconFor(kind);
                        row.IsVoice = IsVoice(kind);
                        row.Selected = id == _channelId;
                        row.CanSend = Json.GetFlag(map, "can_send", true);

                        // Private and hidden channels are listed too - the eye
                        // button decides whether they are on screen - and the
                        // padlock says what they are.
                        row.Hidden = !Json.GetFlag(map, "can_view", true);
                        row.Locked = row.Hidden || Json.GetFlag(map, "nsfw", false);

                        if (row.IsVoice)
                        {
                            var members = Json.GetInt(map, "members");
                            var limit = Json.GetInt(map, "limit");
                            row.Members = limit > 0
                                ? members + " / " + limit
                                : members.ToString();
                            row.MembersVisible = Visibility.Visible;
                            row.Preview = VoicePreview(Json.Arr(map, "preview"));
                        }

                        fresh.Add(row);
                    }
                }

                _channels.Clear();
                foreach (var row in fresh)
                {
                    _channels.Add(row);
                }
                PaintChannels();
            }
            catch (EngineException ex)
            {
                if (version == _channelsLoadVersion &&
                    accountId == _accountId && guildId == _guildId)
                {
                    ChannelHint.Text = ex.Message;
                    ChannelHint.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                if (version == _channelsLoadVersion &&
                    accountId == _accountId && guildId == _guildId)
                {
                    ChannelHint.Text = "Could not read the channels: " + ex.Message;
                    ChannelHint.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                if (version == _channelsLoadVersion)
                {
                    _channelsBusy = false;
                }
            }

            if (version != _channelsLoadVersion ||
                accountId != _accountId || guildId != _guildId)
            {
                return;
            }
            var account = Account();
            ComposerBox.SetEmojiSource(account == null ? "" : account.Id, _guildId);
            ComposerBox.CloseEmoji();
            SendNote.Visibility = Visibility.Collapsed;
        }

        /// <summary>"ana, sam · 2 more" - who is already in a voice channel.</summary>
        private static string VoicePreview(List<object> preview)
        {
            if (preview == null || preview.Count == 0)
            {
                return "";
            }
            var names = new List<string>();
            foreach (var raw in preview)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                var name = Json.Get(map, "name");
                if (name.Length > 0)
                {
                    names.Add(name);
                }
            }
            if (names.Count == 0)
            {
                return "";
            }
            if (names.Count <= 3)
            {
                return string.Join(", ", names.ToArray());
            }
            return names[0] + ", " + names[1] + " +" + (names.Count - 2);
        }

        // -- mention picker ----------------------------------------------

        private DispatcherTimer _mentionTimer;
        private bool _mentionInline;
        private int _mentionToken;
        private string _mentionQuery = "";

        private async void OnMention(object sender, RoutedEventArgs e)
        {
            if (_accountId.Length == 0 || _guildId.Length == 0)
            {
                Ui.Tell("Open a channel in a server first.", true);
                return;
            }
            _mentionInline = false;
            MentionPopup.PlacementTarget = MentionButton;
            MentionPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            MentionSearch.Text = "";
            MentionPopup.IsOpen = true;
            MentionSearch.Focus();
            await LoadMentions("");
        }

        /// <summary>As soon as someone types "@", show the people list right
        /// above the composer, the way Discord does.  Picking a name puts
        /// &lt;@id&gt; in place of the half-typed "@name".</summary>
        private void OnComposerTyping(string beforeCaret)
        {
            if (!_canSend || _accountId.Length == 0 || _guildId.Length == 0)
            {
                return;
            }
            var match = Regex.Match(beforeCaret ?? "", @"(?:^|\s)@([^\s@]{0,32})$");
            if (!match.Success)
            {
                if (_mentionInline)
                {
                    _mentionInline = false;
                    MentionPopup.IsOpen = false;
                }
                return;
            }

            _mentionInline = true;
            _mentionQuery = match.Groups[1].Value;
            // The token to replace is the "@" plus everything typed after it.
            _mentionToken = _mentionQuery.Length + 1;
            MentionPopup.PlacementTarget = ComposerBox;
            MentionPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            if (!MentionPopup.IsOpen)
            {
                MentionPopup.IsOpen = true;
            }

            if (_mentionTimer == null)
            {
                _mentionTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(240)
                };
                _mentionTimer.Tick += delegate
                {
                    _mentionTimer.Stop();
                    if (_mentionInline)
                    {
                        var ignored = LoadMentions(_mentionQuery);
                    }
                };
            }
            _mentionTimer.Stop();
            _mentionTimer.Start();
        }

        private void OnMentionSearch(object sender, TextChangedEventArgs e)
        {
            if (_mentionTimer == null)
            {
                // A query per keystroke would hammer Discord; 280 ms after the
                // last key is one request for a typed name.
                _mentionTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(280)
                };
                _mentionTimer.Tick += delegate
                {
                    _mentionTimer.Stop();
                    var ignored = LoadMentions(MentionSearch.Text);
                };
            }
            _mentionTimer.Stop();
            _mentionTimer.Start();
        }

        private async Task LoadMentions(string query)
        {
            if (_accountId.Length == 0 || _guildId.Length == 0)
            {
                return;
            }
            MentionHint.Text = "searching…";
            var reply = await Ui.Run("chat.members",
                                     Json.New(new object[]
                                     {
                                         "id", _accountId,
                                         "guild_id", _guildId,
                                         "query", query ?? "",
                                         "limit", 12
                                     }), "could not read the members");
            MentionList.Children.Clear();
            var members = reply == null ? null : Json.Arr(reply, "members");
            if (members == null || members.Count == 0)
            {
                MentionHint.Text = "No member matched. Type more of the name, " +
                                   "or this account may not see the server.";
                return;
            }
            MentionHint.Text = "Click a name to put the @ in the box.";
            foreach (var raw in members)
            {
                var map = Json.Obj(raw);
                if (map != null)
                {
                    MentionList.Children.Add(BuildMentionRow(map));
                }
            }
        }

        private FrameworkElement BuildMentionRow(Dictionary<string, object> map)
        {
            var name = Json.Get(map, "name");
            var userId = Json.Get(map, "id");
            var tag = Json.Get(map, "tag");

            var row = new Border
            {
                Background = Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
                ToolTip = tag.Length > 0 ? tag : name
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });

            var avatar = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = RowSync.Avatar(name),
                Margin = new Thickness(0, 0, 8, 0)
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(name),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.AvatarInk(name),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            avatarGrid.Children.Add(new AvatarImage
            {
                UserId = userId,
                Hash = Json.Get(map, "avatar")
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            grid.Children.Add(avatar);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = name.Length > 0 ? name : tag,
                Style = (Style)FindResource("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (tag.Length > 0 && !string.Equals(tag, name,
                    StringComparison.OrdinalIgnoreCase))
            {
                text.Children.Add(new TextBlock
                {
                    Text = tag,
                    Style = (Style)FindResource("TCap"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);
            row.Child = grid;

            row.MouseEnter += delegate { row.Background = Theme.Brush("Bg2"); };
            row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
            row.MouseLeftButtonUp += delegate
            {
                if (userId.Length == 0)
                {
                    return;
                }
                if (_mentionInline)
                {
                    ComposerBox.ReplaceBeforeCaret(_mentionToken, "<@" + userId + "> ");
                    _mentionInline = false;
                }
                else
                {
                    ComposerBox.Insert("<@" + userId + "> ");
                }
                MentionPopup.IsOpen = false;
                ComposerBox.FocusBox();
            };
            return row;
        }

        private static string Subtopic(Dictionary<string, object> map)
        {
            var topic = Json.Get(map, "topic");
            if (topic.Length > 0)
            {
                return topic;
            }
            var category = Json.Get(map, "category");
            return category.Length > 0 ? "in " + category : "";
        }

        private void PaintChannels()
        {
            var visible = 0;
            var hiddenCount = 0;
            var searching = _channelTerm.Length > 0;
            foreach (var row in _channels)
            {
                if (row.IsHeader)
                {
                    // Headings are for browsing; while a search is running they
                    // only get in the way - and a fold must not hide a match,
                    // so a search opens every category.
                    row.Collapsed = !searching && row.CategoryId.Length > 0 &&
                                    _collapsed.Contains(row.CategoryId);
                    row.Visible = searching
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                    continue;
                }

                // Folded categories are driven by the heading, not by the
                // filter, so the two never fight over the same flag.
                row.Collapsed = !searching && row.CategoryId.Length > 0 &&
                                _collapsed.Contains(row.CategoryId);

                if (row.Hidden)
                {
                    hiddenCount++;
                    if (!_showHidden)
                    {
                        row.Visible = Visibility.Collapsed;
                        continue;
                    }
                }

                var show = !searching ||
                           (row.Name ?? "").IndexOf(_channelTerm, StringComparison.OrdinalIgnoreCase) >= 0;
                row.Visible = show ? Visibility.Visible : Visibility.Collapsed;
                if (show && !row.Collapsed)
                {
                    visible++;
                }
            }

            // The eye button says how many channels it is holding back.
            HiddenToggle.Content = _showHidden ? "\U0001F441" : "\U0001F441\uFE0F";
            HiddenToggle.Opacity = _showHidden ? 1.0 : 0.55;
            HiddenToggle.ToolTip = hiddenCount == 0
                ? "This server has no hidden or private channels"
                : (_showHidden
                    ? "Hide the " + hiddenCount + " private channel" + (hiddenCount == 1 ? "" : "s") + " again"
                    : "Show " + hiddenCount + " hidden or private channel" + (hiddenCount == 1 ? "" : "s"));

            if (_channels.Count == 0)
            {
                ChannelHint.Text = _guildId.Length == 0
                    ? "Pick a server on the left."
                    : _channelsBusy
                        ? "Reading the channels…"
                        : "This server has no channels this account can see.";
                ChannelHint.Visibility = Visibility.Visible;
            }
            else if (visible == 0)
            {
                var folded = false;
                foreach (var row in _channels)
                {
                    if (row.IsHeader && row.Collapsed)
                    {
                        folded = true;
                        break;
                    }
                }
                ChannelHint.Text = searching
                    ? "Nothing matches \"" + _channelTerm + "\"."
                    : folded
                        ? "Every category is folded - click a heading to open it."
                        : "Every channel here is private - the eye button above shows them.";
                ChannelHint.Visibility = Visibility.Visible;
            }
            else
            {
                ChannelHint.Visibility = Visibility.Collapsed;
            }
        }

        private void OnToggleHidden(object sender, RoutedEventArgs e)
        {
            _showHidden = !_showHidden;
            UiSettings.Set("mini_show_hidden", _showHidden);
            PaintChannels();
            Ui.Tell(_showHidden
                ? "Showing the hidden and private channels."
                : "Hiding the private channels again.");
        }

        // -- folding categories ------------------------------------------

        /// <summary>The category ids the user has folded, for the open server.</summary>
        private readonly HashSet<string> _collapsed = new HashSet<string>();

        private void LoadCollapsedSet(string guildId)
        {
            _collapsed.Clear();
            if (guildId.Length == 0)
            {
                return;
            }
            var raw = UiSettings.Get("mini_collapsed_" + guildId, "");
            foreach (var part in raw.Split(new[] { ',' },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var id = part.Trim();
                if (id.Length > 0)
                {
                    _collapsed.Add(id);
                }
            }
        }

        private void SaveCollapsedSet(string guildId)
        {
            if (guildId.Length == 0)
            {
                return;
            }
            UiSettings.Set("mini_collapsed_" + guildId,
                           string.Join(",", new List<string>(_collapsed).ToArray()));
        }

        /// <summary>Click a category heading to fold it, as Discord does.  The
        /// fold sticks per server, so opening the same server tomorrow looks
        /// the way it was left.</summary>
        private void OnCategoryToggle(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<ChannelRow>(sender);
            if (row == null || !row.IsHeader)
            {
                return;
            }
            var key = row.CategoryId.Length > 0 ? row.CategoryId : row.Name;
            if (key.Length == 0)
            {
                return;
            }
            if (_collapsed.Contains(key))
            {
                _collapsed.Remove(key);
            }
            else
            {
                _collapsed.Add(key);
            }
            SaveCollapsedSet(_guildId);
            var folded = _collapsed.Contains(key);
            foreach (var one in _channels)
            {
                if (one.CategoryId == key)
                {
                    one.Collapsed = folded;
                }
            }
            PaintChannels();
            e.Handled = true;
        }


        // -- the open channel --------------------------------------------

        private async void OnChannel(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<ChannelRow>(sender);
            if (row == null || row.IsHeader)
            {
                return;
            }

            // A voice channel is not read in the message list: it is shown as
            // who is inside it, so joining is a decision rather than a guess.
            if (row.IsVoice)
            {
                _channelId = row.Id;
                _channelKind = row.Kind;
                _voiceChannel = row;
                foreach (var other in _channels)
                {
                    other.Selected = other.Id == row.Id;
                }
                VoiceTitle.Text = row.Name;
                Ui.ShowVoice(_guildId, _guildName, row.Id, row.Name, _accountId);
                return;
            }

            if (!Opens(row.Kind))
            {
                Ui.Tell("That kind of channel cannot be read here.");
                return;
            }

            if (_accountId.Length == 0)
            {
                Ui.Tell("Pick an account first.");
                return;
            }

            HideVoicePanel();

            _channelId = row.Id;
            _channelKind = row.Kind;
            _canSend = row.CanSend;
            foreach (var other in _channels)
            {
                other.Selected = other.Id == _channelId;
            }
            ChannelIcon.Text = IconFor(row.Kind);
            ReadOnlyPill.Visibility = row.CanSend ? Visibility.Collapsed : Visibility.Visible;
            PrivatePill.Visibility = row.Hidden ? Visibility.Visible : Visibility.Collapsed;

            ClearEdit();
            _messages.Clear();

            // What was read here before goes up immediately; the engine's
            // answer replaces it as soon as it lands, so the channel opens
            // rather than thinking about it first.
            List<ChatMessageState> cached;
            var cacheKey = MessageCacheKey(_accountId, _guildId, row.Id);
            if (_cache.TryGetValue(cacheKey, out cached))
            {
                MessagesHint.Text = "Opening " + row.Name + "…";
                MessagesHint.Visibility = Visibility.Visible;
                PaintCached(cached);
            }
            else
            {
                PaintMessages(null);
            }
            PaintComposerState();

            await Ui.Run("chat.watch", Json.New(new object[]
            {
                "id", _accountId,
                "guild_id", _guildId,
                "channel_id", row.Id,
                "guild_name", _guildName,
                "channel_name", row.Name
            }), "could not open that channel");
        }

        /// <summary>The messages read from this channel earlier in the session.</summary>
        private void PaintCached(List<ChatMessageState> messages)
        {
            var fresh = new List<ChatMessageRow>();
            foreach (var message in messages)
            {
                var row = new ChatMessageRow(message.Id);
                row.Copy(message);
                fresh.Add(row);
            }
            RowSync.Apply(_messages, fresh, row => row.Id, (current, next) => current.Absorb(next));
            ApplyMessageGrouping();
        }

        /// <summary>
        /// Discord draws the picture and the name once per run of messages from
        /// the same author (within seven minutes), and only the text under the
        /// rest of the run.  This walks the list and marks the continuations.
        /// </summary>
        private void ApplyMessageGrouping()
        {
            ChatMessageRow previous = null;
            for (var i = 0; i < _messages.Count; i++)
            {
                var row = _messages[i];
                if (row == null)
                {
                    continue;
                }
                var grouped = false;
                if (previous != null && !previous.IsSystem && !row.IsSystem &&
                    previous.AuthorId.Length > 0 &&
                    string.Equals(previous.AuthorId, row.AuthorId,
                                  StringComparison.Ordinal) &&
                    previous.When != DateTime.MinValue &&
                    row.When != DateTime.MinValue)
                {
                    var gap = row.When - previous.When;
                    grouped = gap >= TimeSpan.Zero &&
                              gap <= TimeSpan.FromMinutes(7.0);
                }
                row.Grouped = grouped;
                previous = row;
            }
        }

        private static string MessageCacheKey(string accountId, string guildId, string channelId)
        {
            return accountId + "/" + guildId + "/" + channelId;
        }

        // -- voice -------------------------------------------------------

        /// <summary>
        /// Show who is in the picked voice channel, before anything is sent
        /// into it.  The names come from whichever connected account can see
        /// the channel, so it works even when this account cannot see it.
        /// </summary>
        private async void LoadVoiceMembers()
        {
            var channel = _voiceChannel;
            if (channel == null)
            {
                return;
            }
            var version = ++_voiceLoadVersion;
            var accountId = _accountId;
            var guildId = _guildId;

            VoicePanel.Visibility = Visibility.Visible;
            VoiceTitle.Text = channel.Name;
            VoiceSubtitle.Text = "Reading who is inside…";
            VoicePanelHint.Text = "";
            _voiceMembers.Clear();

            try
            {
                var reply = await App.Client.Send("voice.members", Json.New(new object[]
                {
                    "id", accountId,
                    "guild_id", guildId,
                    "channel_id", channel.Id
                }));
                if (version != _voiceLoadVersion ||
                    accountId != _accountId || guildId != _guildId ||
                    !ReferenceEquals(channel, _voiceChannel))
                {
                    return;
                }

                var members = Json.Arr(Json.Obj(reply), "members");
                _voiceMembers.Clear();
                if (members != null)
                {
                    foreach (var raw in members)
                    {
                        var member = VoiceMemberState.Read(Json.Obj(raw));
                        if (member != null)
                        {
                            _voiceMembers.Add(new VoiceMemberRow(member));
                        }
                    }
                }

                var limit = Json.GetInt(Json.Obj(reply), "limit");
                VoiceSubtitle.Text = _voiceMembers.Count == 0
                    ? "Nobody is in this channel right now."
                    : _voiceMembers.Count + (limit > 0 ? " / " + limit : "") +
                      (_voiceMembers.Count == 1
                          ? " person is in this channel."
                          : " people are in this channel.");
            }
            catch (EngineException ex)
            {
                if (version == _voiceLoadVersion)
                {
                    VoiceSubtitle.Text = ex.Message;
                }
            }
            catch (Exception ex)
            {
                if (version == _voiceLoadVersion)
                {
                    VoiceSubtitle.Text = "Could not read who is in this channel: " + ex.Message;
                }
            }

            if (version != _voiceLoadVersion)
            {
                return;
            }
            VoicePanelHint.Text = _accountId.Length == 0
                ? "Pick an account first."
                : "Joining sends " + AccountName() + " into this channel.";
        }

        private string AccountName()
        {
            var account = Account();
            if (account == null)
            {
                return "the picked account";
            }
            return Shown(account);
        }

        /// <summary>
        /// What to call an account on screen: the Discord username once the
        /// account has connected, and the label it was saved with until then.
        /// </summary>
        private static string Shown(AccountState account)
        {
            var tag = (account.Tag ?? "").Trim();
            if (tag.Length > 0)
            {
                return tag;
            }
            var name = (account.Name ?? "").Trim();
            return name.Length > 0 ? name : account.Id;
        }

        private void HideVoicePanel()
        {
            VoicePanel.Visibility = Visibility.Collapsed;
            _voiceChannel = null;
            _voiceMembers.Clear();
        }

        private void OnVoiceRefresh(object sender, RoutedEventArgs e)
        {
            LoadVoiceMembers();
        }

        /// <summary>
        /// A click on someone sitting in the voice channel: take the Voice page
        /// to that channel, so the join controls and the bulk buttons are right
        /// there for it.
        /// </summary>
        private void OnVoiceMember(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            var channel = _voiceChannel;
            if (channel == null || channel.Id.Length == 0)
            {
                return;
            }
            Ui.ShowVoice(_guildId, _guildName, channel.Id, channel.Name, _accountId);
        }

        private async void OnVoiceJoin(object sender, RoutedEventArgs e)
        {
            var channel = _voiceChannel;
            if (channel == null)
            {
                return;
            }
            await JoinVoice(channel);
        }

        /// <summary>Send this account into a voice channel.</summary>
        private async Task JoinVoice(ChannelRow row)
        {
            var account = Account();
            if (account == null)
            {
                Ui.Tell("Pick an account first.");
                return;
            }
            if (!account.LoggedIn)
            {
                Ui.Tell(Shown(account) + " is offline. Connect it before joining voice.", true);
                return;
            }
            if (!InServer(account, _guildId))
            {
                Ui.Tell(Shown(account) + " is not in " + _guildName + ".", true);
                return;
            }

            var reply = await Ui.Run("voice.join", Json.New(new object[]
            {
                "id", _accountId,
                "guild_id", _guildId,
                "channel_id", row.Id,
                "auto_rejoin", true
            }), "could not send that account into voice");

            if (reply != null)
            {
                VoicePanelHint.Text = Json.Get(reply, "message",
                                               "Sending " + AccountName() + " into " + row.Name + "…");
                Ui.Tell(Json.Get(reply, "message", "Sending the account into voice…"));
                Ui.ShowVoice(_guildId, _guildName, row.Id, row.Name, _accountId);
            }
        }

        private static bool InServer(AccountState account, string guildId)
        {
            if (account == null || account.Guilds == null || guildId.Length == 0)
            {
                return false;
            }
            foreach (var guild in account.Guilds)
            {
                if (guild.Id == guildId)
                {
                    return true;
                }
            }
            return false;
        }

        // -- files -------------------------------------------------------

        private void OnOpenAttachment(object sender, MouseButtonEventArgs e)
        {
            var element = sender as FrameworkElement;
            if (element != null)
            {
                OpenUrl(Convert.ToString(element.Tag));
            }
        }

        private void OnOpenFile(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            if (button != null)
            {
                OpenUrl(Convert.ToString(button.Tag));
            }
        }

        /// <summary>Hand a link to the system, which knows what opens what.</summary>
        private static void OpenUrl(string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = url,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not open that: " + ex.Message);
            }
        }

        /// <summary>
        /// The strip that shows where the chosen account is sitting, if it is
        /// anywhere.  It reads the same state the Voice page reads, so the two
        /// always agree.
        /// </summary>
        private void PaintVoice()
        {
            var account = Account();
            if (account == null || !account.InVoice)
            {
                VoiceBar.Visibility = Visibility.Collapsed;
                return;
            }

            VoiceBar.Visibility = Visibility.Visible;
            VoiceIcon.Text = account.SelfMute ? IconMuted : IconVoice;
            VoiceWhere.Text = account.VoiceChannelName.Length > 0
                ? "Voice: " + account.VoiceChannelName
                : "In voice";

            var bits = new List<string>();
            bits.Add("as " + Shown(account));
            if (account.VoiceMembers > 0)
            {
                bits.Add(account.VoiceMembers + " in the channel");
            }
            if (account.SelfMute)
            {
                bits.Add("muted");
            }
            if (account.SelfDeaf)
            {
                bits.Add("deafened");
            }
            if (account.Playing)
            {
                bits.Add("playing");
            }
            VoiceNote.Text = string.Join("  ·  ", bits.ToArray());

            VoiceMuteButton.Content = account.SelfMute ? "Unmute" : "Mute";
            VoiceDeafButton.Content = account.SelfDeaf ? "Undeafen" : "Deafen";
        }

        private async void OnVoiceMute(object sender, RoutedEventArgs e)
        {
            var account = Account();
            if (account == null || _accountId.Length == 0)
            {
                return;
            }
            await Ui.Run("voice.state", Json.New(new object[]
            {
                "id", _accountId,
                "mute", !account.SelfMute
            }), "could not change the mute");
        }

        private async void OnVoiceDeaf(object sender, RoutedEventArgs e)
        {
            var account = Account();
            if (account == null || _accountId.Length == 0)
            {
                return;
            }
            await Ui.Run("voice.state", Json.New(new object[]
            {
                "id", _accountId,
                "deaf", !account.SelfDeaf
            }), "could not change the deafen");
        }

        private async void OnVoiceLeave(object sender, RoutedEventArgs e)
        {
            if (_accountId.Length == 0)
            {
                return;
            }
            await Ui.Run("voice.leave", Json.New(new object[] { "id", _accountId }),
                         "could not leave voice");
        }

        private async void OnCloseChannel(object sender, RoutedEventArgs e)
        {
            ClearEdit();
            _channelId = "";
            foreach (var row in _channels)
            {
                row.Selected = false;
            }
            _messages.Clear();
            HideVoicePanel();
            PaintMessages(null);
            await Ui.Run("chat.unwatch", Json.New(), "could not close the channel");
        }

        private void PaintMessages(ChatState chat)
        {
            var open = chat != null && chat.ChannelId.Length > 0;

            ChannelTitle.Text = open
                ? "#" + (chat.ChannelName.Length > 0 ? chat.ChannelName : chat.ChannelId)
                : "No channel open";
            if (!open)
            {
                ChannelIcon.Text = IconText;
            }

            LoadingPill.Visibility = chat != null && chat.Loading
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (!open)
            {
                MessagesHint.Text = _guildId.Length == 0
                    ? "Pick an account and a server, then open a channel to read it here."
                    : "Pick a channel on the left to read it here.";
                MessagesHint.Visibility = Visibility.Visible;
                ReadOnlyPill.Visibility = Visibility.Collapsed;
                PrivatePill.Visibility = Visibility.Collapsed;
                PaintComposerState();
                return;
            }

            // Keep what has been read here, so reopening this channel paints
            // at once instead of starting over.
            if (chat.Messages.Count > 0)
            {
                _cache[MessageCacheKey(chat.AccountId, chat.GuildId, chat.ChannelId)] = chat.Messages;
            }

            if (chat.Error.Length > 0)
            {
                MessagesHint.Text = chat.Error;
                MessagesHint.Visibility = _messages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            var stick = AtBottom();
            var fresh = new List<ChatMessageRow>();
            foreach (var message in chat.Messages)
            {
                var row = new ChatMessageRow(message.Id);
                row.Copy(message);
                fresh.Add(row);
            }

            RowSync.Apply(_messages, fresh, row => row.Id, (current, next) => current.Absorb(next));
            ApplyMessageGrouping();

            MessagesHint.Visibility = _messages.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;

            if (_messages.Count == 0)
            {
                MessagesHint.Text = chat.Error.Length > 0
                    ? chat.Error
                    : chat.Loading
                        ? "Reading the channel…"
                        : "Nothing has been said here yet.";
            }

            PaintComposerState();

            if (stick)
            {
                // One turn of the dispatcher later, so the list has its new
                // height and ScrollToEnd lands at the real bottom.
                Dispatcher.BeginInvoke(new Action(delegate { MessageScroll.ScrollToEnd(); }));
            }
        }

        private bool AtBottom()
        {
            // Within a message or so of the end counts as "following along".
            return MessageScroll.VerticalOffset >= MessageScroll.ScrollableHeight - 60;
        }

        /// <summary>
        /// Whether the composer can be used at all.  A channel this account
        /// cannot write in is still listed and still readable - the box simply
        /// says why it is quiet.
        /// </summary>
        private void PaintComposerState()
        {
            var selectedChannel = _channelId.Length > 0 &&
                                  VoicePanel.Visibility != Visibility.Visible;
            var canWrite = selectedChannel && _canSend;
            SetComposerEnabled(canWrite);

            ComposerBox.Placeholder = selectedChannel && !_canSend
                ? "No permission to write in this channel"
                : "Write a message…";

            PaintSendNote();
        }

        /// <summary>
        /// Whatever went wrong with the last thing that was sent, said out
        /// loud just under the box.  Without this a channel that already has
        /// messages in it swallows the reason and the send simply "does
        /// nothing", which is the worst thing a button can do.
        /// </summary>
        private void PaintSendNote()
        {
            var chat = _state == null ? null : _state.Chat;
            if (chat != null && chat.Error.Length > 0 && _messages.Count > 0)
            {
                SendNote.Text = chat.Error;
                SendNote.Visibility = Visibility.Visible;
            }
            else
            {
                SendNote.Text = "";
                SendNote.Visibility = Visibility.Collapsed;
            }
        }

        private void SetComposerEnabled(bool on)
        {
            ComposerBox.Writable = on;
            SendButton.IsEnabled = on;
        }

        // -- writing -----------------------------------------------------

        private async void OnSend(object sender, RoutedEventArgs e)
        {
            await Send();
        }

        private async void OnComposerSend()
        {
            await Send();
        }

        /// <summary>
        /// The upload button.  The file is chosen with the ordinary Windows
        /// picker and then handed to the engine, which sends it as the
        /// account - and, before any of that, the file is measured against
        /// the server's own upload limit so a doomed upload is stopped here
        /// rather than at Discord's end.
        /// </summary>
        private async void OnAttach()
        {
            if (_channelId.Length == 0)
            {
                Ui.Tell("Open a channel first.", true);
                return;
            }
            if (!_canSend)
            {
                Ui.Tell("This channel does not allow writing from this account.");
                return;
            }

            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Upload to " + (ChannelTitle.Text.StartsWith("#") ? ChannelTitle.Text.Substring(1) : ChannelTitle.Text),
                CheckFileExists = true,
                Multiselect = false
            };
            if (picker.ShowDialog() != true)
            {
                return;
            }

            var limit = _state == null || _state.Chat == null
                ? 0.0
                : _state.Chat.UploadLimit;
            long size = 0;
            try
            {
                size = new System.IO.FileInfo(picker.FileName).Length;
            }
            catch (Exception)
            {
                // Not being able to measure it is Discord's problem, not ours.
            }
            if (limit > 0.0 && size > limit)
            {
                Ui.Tell("That file is " + Handy(size) + " and this server takes up to " +
                        Handy((long)limit) + ".", true);
                return;
            }

            var reply = await Ui.Run("chat.upload", Json.New(new object[]
            {
                "path", picker.FileName,
                "text", ComposerBox.Text.Trim(),
                "reply_to", _replyingTo
            }), "could not upload that file");

            if (reply != null)
            {
                ComposerBox.Clear();
                ClearReply();
            }
        }

        /// <summary>A file size the way a person says it.</summary>
        private static string Handy(long bytes)
        {
            if (bytes >= 1024L * 1024L)
            {
                return (bytes / (1024.0 * 1024.0)).ToString("0.#") + " MB";
            }
            if (bytes >= 1024L)
            {
                return (bytes / 1024.0).ToString("0") + " KB";
            }
            return bytes + " bytes";
        }

        private async System.Threading.Tasks.Task Send()
        {
            if (!_canSend)
            {
                Ui.Tell("This channel does not allow writing from this account.");
                return;
            }

            var text = ComposerBox.Text.Trim();
            if (text.Length == 0)
            {
                return;
            }

            if (_editing.Length > 0)
            {
                var saved = await Ui.Run("chat.edit", Json.New(new object[]
                {
                    "message_id", _editing,
                    "text", text
                }), "could not save the message");

                if (saved != null)
                {
                    ComposerBox.Clear();
                    ClearEdit();
                    Ui.Tell("Message updated.");
                }
                return;
            }

            var reply = await Ui.Run("chat.send",
                Json.New(new object[] { "text", text, "reply_to", _replyingTo }), "could not send");

            // The text is only thrown away once the engine has taken it.  A
            // send that Discord refuses puts it straight back, so a long
            // message is never lost to a failed send.
            if (reply != null)
            {
                ComposerBox.Clear();
                ClearReply();
            }
        }

        // -- reactions and edits -----------------------------------------

        private async void OnReact(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var row = RowOf<ChatMessageRow>(sender);
            if (button == null || row == null)
            {
                return;
            }

            var emoji = Convert.ToString(button.Content);
            if (string.IsNullOrEmpty(emoji))
            {
                return;
            }

            await Ui.Run("chat.react", Json.New(new object[]
            {
                "message_id", row.Id,
                "emoji", emoji
            }), "could not add that reaction");
        }

        private void OnEdit(object sender, RoutedEventArgs e)
        {
            var row = RowOf<ChatMessageRow>(sender);
            if (row == null)
            {
                return;
            }

            _editing = row.Id;
            ComposerBox.Text = row.Body;
            ComposerBox.FocusBox();
            ComposerBox.CaretToEnd();

            EditingText.Text = "Editing your message";
            EditingBar.Visibility = Visibility.Visible;
            SendButton.Content = "Save";
        }

        private void OnCancelEdit(object sender, RoutedEventArgs e)
        {
            ClearEdit();
            ComposerBox.Clear();
        }

        private void ClearEdit()
        {
            _editing = "";
            EditingBar.Visibility = Visibility.Collapsed;
            SendButton.Content = "Send";
            ComposerBox.Writable = _channelId.Length > 0 && _canSend;
            ComposerBox.CloseEmoji();
            ComposerBox.Clear();
            ClearReply();
        }

        private void OnCancelReply(object sender, RoutedEventArgs e)
        {
            ClearReply();
        }

        private void ClearReply()
        {
            _replyingTo = "";
            if (ReplyingBar != null)
            {
                ReplyingBar.Visibility = Visibility.Collapsed;
            }
        }

        private async void OnDelete(object sender, RoutedEventArgs e)
        {
            var row = RowOf<ChatMessageRow>(sender);
            if (row == null)
            {
                return;
            }

            var preview = row.Body.Length > 90 ? row.Body.Substring(0, 90) + "…" : row.Body;
            if (!Ui.Ask("Delete message", "Delete \"" + preview + "\"? This cannot be undone.",
                        "Delete", "Keep it"))
            {
                return;
            }

            if (_editing == row.Id)
            {
                ClearEdit();
                ComposerBox.Clear();
            }

            await Ui.Run("chat.delete", Json.New(new object[] { "message_id", row.Id }),
                         "could not delete that message");
        }

        // -- emoji -------------------------------------------------------

        /// <summary>
        /// The shared picker handed over an emoji: put it where the cursor is.
        /// A custom emoji goes in as its own markup, and comes back as a real
        /// picture in the message.
        /// </summary>
        private void OnEmojiPicked(string insert)
        {
        }


        private async void OnReactQuick(object sender, RoutedEventArgs e)
        {
            var row = RowOf<ChatMessageRow>(sender);
            if (row == null) return;
            var btn = sender as Button;
            var emoji = btn != null && btn.Content != null ? btn.Content.ToString() : "\U0001F44D";
            await ReactTo(row, emoji);
        }

        private async Task ReactTo(ChatMessageRow row, string emoji)
        {
            if (row == null || string.IsNullOrEmpty(emoji))
            {
                return;
            }
            await Ui.Run("chat.react", Json.New(new object[]
            {
                "message_id", row.Id,
                "emoji", emoji
            }), "could not react");
        }

        /// <summary>A small emoji menu for reacting to one message.</summary>
        private void OpenReactionMenu(object target, ChatMessageRow row)
        {
            if (row == null)
            {
                return;
            }
            var menu = new ContextMenu();
            var common = new[]
            {
                "\U0001F44D", "\u2764\uFE0F", "\U0001F602", "\U0001F62E",
                "\U0001F622", "\U0001F525", "\U0001F389", "\U0001F440"
            };
            foreach (var emoji in common)
            {
                var item = new MenuItem { Header = emoji, FontSize = 15 };
                var picked = emoji;
                item.Click += async delegate { await ReactTo(row, picked); };
                menu.Items.Add(item);
            }
            menu.PlacementTarget = target as UIElement;
            menu.IsOpen = true;
        }

        private void OnOpenEmojiForMsg(object sender, RoutedEventArgs e)
        {
            OpenReactionMenu(sender, RowOf<ChatMessageRow>(sender));
        }

        private void OnReplyMsg(object sender, RoutedEventArgs e)
        {
            var row = RowOf<ChatMessageRow>(sender);
            if (row == null)
            {
                return;
            }
            if (_editing.Length > 0)
            {
                ClearEdit();
            }
            _replyingTo = row.Id ?? "";
            var snippet = (row.Body ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            if (snippet.Length > 60)
            {
                snippet = snippet.Substring(0, 57) + "...";
            }
            ReplyingText.Text = snippet.Length > 0
                ? "Replying to @" + row.Author + ": " + snippet
                : "Replying to @" + row.Author;
            ReplyingBar.Visibility = Visibility.Visible;
            ComposerBox.FocusBox();
            ComposerBox.CaretToEnd();
        }

        private void OnMsgMore(object sender, RoutedEventArgs e)
        {
            var row = RowOf<ChatMessageRow>(sender);
            if (row == null) return;
            var m = new ContextMenu();
            var a1 = new MenuItem { Header = "Add Reaction" };
            a1.Click += (ss, ee) => OpenReactionMenu(sender, row);
            var a2 = new MenuItem { Header = "Forward (copy the text)" };
            a2.Click += (ss, ee) =>
            {
                try
                {
                    System.Windows.Clipboard.SetText(row.Body ?? "");
                    Ui.Tell("Copied — paste it into the channel you want to forward it to.");
                }
                catch { }
            };
            var a3 = new MenuItem { Header = "Copy Text" };
            a3.Click += (ss, ee) => { try { System.Windows.Clipboard.SetText(row.Body ?? ""); Ui.Tell("Copied."); } catch { } };
            var a5 = new MenuItem { Header = "Copy Message Link" };
            a5.Click += (ss, ee) =>
            {
                try
                {
                    var link = "https://discord.com/channels/" + _guildId + "/" +
                               _channelId + "/" + row.Id;
                    System.Windows.Clipboard.SetText(link);
                    Ui.Tell("Message link copied.");
                }
                catch { }
            };
            var a6 = new MenuItem { Header = "Speak Message" };
            a6.Click += (ss, ee) => { try { var syn = new System.Speech.Synthesis.SpeechSynthesizer(); syn.SpeakAsync(row.Body ?? ""); } catch { } };
            var a7 = new MenuItem { Header = "Copy Message ID" };
            a7.Click += (ss, ee) => { try { System.Windows.Clipboard.SetText(row.Id ?? ""); Ui.Tell("Copied ID."); } catch { } };
            m.Items.Add(a1); m.Items.Add(a2); m.Items.Add(a3);
            m.Items.Add(new Separator());
            m.Items.Add(a5); m.Items.Add(a6); m.Items.Add(a7);
            m.PlacementTarget = sender as UIElement;
            m.IsOpen = true;
        }

        private static T RowOf<T>(object sender) where T : class
        {
            var element = sender as FrameworkElement;
            return element == null ? null : element.DataContext as T;
        }
    }
}
