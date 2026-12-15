using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Alvoxa
{
    /// <summary>
    /// Voice: pick a server, pick a voice channel, see who is already inside
    /// it, then send accounts in and play one file through them.
    ///
    /// The page is laid out the way the question is asked: server, then
    /// channel (with a search box, because a server can hold a hundred), then
    /// who is already there, then which accounts go.  Every account carries a
    /// little box over its picture saying whether it is in the picked server,
    /// so an account that cannot even see the channel does not get sent.
    ///
    /// The sliders only send a command once you stop dragging them; the engine
    /// is polled every few hundred milliseconds, so a slider that fired on
    /// every pixel would be a hundred commands for one gesture.
    /// </summary>
    public partial class VoiceView : UserControl, IPage
    {
        private readonly ObservableCollection<GuildTileRow> _servers =
            new ObservableCollection<GuildTileRow>();
        private readonly ObservableCollection<ChannelRow> _channels =
            new ObservableCollection<ChannelRow>();
        private readonly ObservableCollection<VoiceAccountRow> _accounts =
            new ObservableCollection<VoiceAccountRow>();
        private readonly ObservableCollection<VoiceMemberRow> _members =
            new ObservableCollection<VoiceMemberRow>();
        private readonly HashSet<string> _pendingSliders = new HashSet<string>();

        private EngineState _state = new EngineState();
        private string _guildId = "";
        private string _channelId = "";
        private string _channelName = "";
        private string _serverTerm = "";
        private string _channelTerm = "";
        private string _accountTerm = "";
        private string _pendingFocusAccountId = "";

        private long _channelsRequestVersion;
        private long _membersRequestVersion;
        private long _channelSearchVersion;
        private string _pendingChannelId = "";
        private System.Windows.Threading.DispatcherTimer _channelSearchTimer;
        private bool _loadedOnce;

        private bool _syncing;
        private System.Windows.Threading.DispatcherTimer _settle;

        // False until the constructor has finished. A Slider raises ValueChanged
        // while the XAML is still being read - the debounce timer does not exist
        // yet, so anything touching it has to be skipped.
        private bool _ready;

        public VoiceView()
        {
            InitializeComponent();

            ServerList.ItemsSource = _servers;
            ChannelList.ItemsSource = _channels;
            AccountList.ItemsSource = _accounts;
            MemberList.ItemsSource = _members;

            ServerSearch.TextChanged += delegate
            {
                _serverTerm = ServerSearch.Text.Trim();
                PaintServers();
            };
            ChannelSearch.TextChanged += delegate
            {
                _channelTerm = ChannelSearch.Text.Trim();
                PaintChannels();
                QueueChannelIdSearch();
            };
            AccountSearch.TextChanged += delegate
            {
                _accountTerm = AccountSearch.Text.Trim();
                PaintAccountFilter();
            };

            _settle = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _settle.Tick += OnSettle;
            _channelSearchTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _channelSearchTimer.Tick += delegate
            {
                _channelSearchTimer.Stop();
                SearchChannelId();
            };
            _ready = true;

        }

        private void OnVoiceScrollSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateVoiceRootHeight();
        }

        private void UpdateVoiceRootHeight()
        {
            if (VoiceScroll == null || VoiceRoot == null)
            {
                return;
            }
            double width = VoiceRoot.ActualWidth > 0 ? VoiceRoot.ActualWidth : VoiceScroll.ViewportWidth;
            if (width > 0 && width < 720)
            {
                VoiceRoot.Height = double.NaN;
                return;
            }
            double vh = VoiceScroll.ViewportHeight;
            if (vh > 0)
            {
                VoiceRoot.Height = Math.Max(640, vh - 48);
            }
        }

        private void OnVoiceRootSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ServerPanel == null || ChannelPanel == null || AccountsPanel == null ||
                ServerColumn == null || ChannelColumn == null || AccountsColumn == null ||
                PanelRow0 == null || PanelRow1 == null || PanelRow2 == null)
            {
                return;
            }

            double width = e.NewSize.Width;
            ServerPanel.Visibility = Visibility.Visible;
            ChannelPanel.Visibility = Visibility.Visible;
            AccountsPanel.Visibility = Visibility.Visible;

            if (width < 720)
            {
                PanelRow0.Height = GridLength.Auto;
                PanelRow1.Height = GridLength.Auto;
                PanelRow2.Height = GridLength.Auto;

                ServerColumn.Width = new GridLength(1, GridUnitType.Star);
                ChannelColumn.Width = new GridLength(0);
                AccountsColumn.Width = new GridLength(0);
                AccountsColumn.MinWidth = 0;

                Grid.SetColumn(ServerPanel, 0);
                Grid.SetRow(ServerPanel, 0);
                ServerPanel.Margin = new Thickness(0, 0, 0, 12);
                ServerPanel.MaxHeight = 260;

                Grid.SetColumn(ChannelPanel, 0);
                Grid.SetRow(ChannelPanel, 1);
                ChannelPanel.Margin = new Thickness(0, 0, 0, 12);
                ChannelPanel.MaxHeight = 300;

                Grid.SetColumn(AccountsPanel, 0);
                Grid.SetRow(AccountsPanel, 2);
                AccountsPanel.MaxHeight = 420;
            }
            else
            {
                PanelRow0.Height = new GridLength(1, GridUnitType.Star);
                PanelRow1.Height = GridLength.Auto;
                PanelRow2.Height = GridLength.Auto;

                Grid.SetColumn(ServerPanel, 0);
                Grid.SetRow(ServerPanel, 0);
                ServerPanel.Margin = new Thickness(0, 0, 12, 0);
                ServerPanel.MaxHeight = double.PositiveInfinity;

                Grid.SetColumn(ChannelPanel, 1);
                Grid.SetRow(ChannelPanel, 0);
                ChannelPanel.Margin = new Thickness(0, 0, 12, 0);
                ChannelPanel.MaxHeight = double.PositiveInfinity;

                Grid.SetColumn(AccountsPanel, 2);
                Grid.SetRow(AccountsPanel, 0);
                AccountsPanel.MaxHeight = double.PositiveInfinity;

                ServerColumn.Width = new GridLength(Math.Max(175, Math.Min(220, width * 0.23)));
                ChannelColumn.Width = new GridLength(Math.Max(220, Math.Min(300, width * 0.32)));
                AccountsColumn.Width = new GridLength(1, GridUnitType.Star);
                AccountsColumn.MinWidth = 220;
            }
            UpdateVoiceRootHeight();
        }

        // -- state -------------------------------------------------------

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;

            PaintServers();
            PaintAccounts();
            PaintBulk();

            if (!_loadedOnce && _guildId.Length == 0)
            {
                // First snapshot: pick the server the most accounts are in, so
                // the page has something sensible on it rather than empty lists.
                _loadedOnce = true;
                var guess = BestServer();
                if (guess != null)
                {
                    PickServer(guess.Id, guess.Name, false);
                }
            }

            var playback = state.Playback;
            _syncing = true;
            try
            {
                PlaybackStatus.Text = playback.Playing > 0
                    ? "NOW PLAYING"
                    : playback.Running
                        ? "STARTING"
                        : playback.Path.Length > 0
                            ? "STOPPED"
                            : "NOT PLAYING";
                if (playback.Path.Length > 0)
                {
                    TrackName.Text = playback.Name.Length > 0 ? playback.Name : playback.Path;
                }
                else
                {
                    TrackName.Text = "nothing loaded";
                }

                TrackClock.Text = Clock(playback.Position) + " / " + Clock(playback.Duration);

                var duration = playback.Duration;
                if (!_pendingSliders.Contains("seek"))
                {
                    TrackSlider.Maximum = Math.Max(0.0, duration);
                    TrackSlider.Value = Math.Max(0.0,
                        Math.Min(playback.Position, TrackSlider.Maximum));
                }
                TrackSlider.IsEnabled = duration > 0.0 && playback.Path.Length > 0;
                BackButton.IsEnabled = playback.Path.Length > 0;
                ForwardButton.IsEnabled = playback.Path.Length > 0;

                // The engine's own value wins unless the user is mid-drag, or
                // their slider would snap back under the cursor.
                if (_settle != null && !_settle.IsEnabled)
                {
                    if (!_pendingSliders.Contains("volume"))
                    {
                        VolumeSlider.Value = playback.Volume * 100.0;
                    }
                    if (!_pendingSliders.Contains("boost"))
                    {
                        BoostSlider.Value = playback.Boost * 100.0;
                    }
                    LoopBox.IsChecked = playback.Loop;
                }
            }
            finally
            {
                _syncing = false;
            }

            VolumeLabel.Text = "Volume  " + (int)Math.Round(VolumeSlider.Value) + "%";
            BoostLabel.Text = "Boost  " + (int)Math.Round(BoostSlider.Value) + "%";
            UpdateSubtitle();
        }

        private void UpdateSubtitle()
        {
            var where = _channelId.Length > 0
                ? "#" + (_channelName.Length > 0 ? _channelName : _channelId)
                : "no channel picked yet";
            var server = _guildId.Length > 0
                ? (GuildName(_guildId).Length > 0 ? GuildName(_guildId) : "this server")
                : "no server picked";

            Subtitle.Text = server + "  ·  " + where +
                            ".  Choose account(s), then Join / move selected. " +
                            "Playing accounts keep their shared position when you add them.";
        }

        // -- servers -----------------------------------------------------

        /// <summary>
        /// Every server the accounts know about, with a line saying how many
        /// of them are in it.  The same list the engine hands the window, so
        /// it agrees with the Servers page.
        /// </summary>
        private void PaintServers()
        {
            var fresh = new List<GuildTileRow>();
            var seen = new HashSet<string>();

            Action<GuildRef> add = delegate(GuildRef guild)
            {
                if (guild == null || guild.Id.Length == 0 || !seen.Add(guild.Id))
                {
                    return;
                }
                var row = new GuildTileRow(guild.Id, guild.Name);
                row.Icon = guild.Icon;
                var here = AccountsIn(guild.Id);
                row.Sub = here == 0
                    ? "no account in it"
                    : here + " account" + (here == 1 ? "" : "s") + " in it";
                row.Selected = guild.Id == _guildId;
                fresh.Add(row);
            };

            foreach (var guild in _state.Guilds)
            {
                add(guild);
            }
            foreach (var account in _state.Accounts)
            {
                foreach (var guild in account.Guilds)
                {
                    add(guild);
                }
            }

            fresh.Sort(delegate(GuildTileRow a, GuildTileRow b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            RowSync.Apply(_servers, fresh, row => row.Id, delegate(GuildTileRow row, GuildTileRow other)
            {
                row.Name = other.Name;
                row.Sub = other.Sub;
                row.Selected = other.Selected;
                row.Icon = other.Icon;
            });

            foreach (var row in _servers)
            {
                row.Visible = Matches(row.Name, _serverTerm)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private static bool Matches(string text, string term)
        {
            return term.Length == 0 ||
                   (text ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>How many accounts are in a server, by its own guild list.</summary>
        private int AccountsIn(string guildId)
        {
            var count = 0;
            foreach (var account in _state.Accounts)
            {
                if (InServer(account, guildId))
                {
                    count++;
                }
            }
            return count;
        }

        private static bool InServer(AccountState account, string guildId)
        {
            if (guildId.Length == 0 || account == null || account.Guilds == null)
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

        private string GuildName(string guildId)
        {
            foreach (var guild in _state.Guilds)
            {
                if (guild.Id == guildId)
                {
                    return guild.Name;
                }
            }
            foreach (var account in _state.Accounts)
            {
                if (InServer(account, guildId))
                {
                    foreach (var guild in account.Guilds)
                    {
                        if (guild.Id == guildId)
                        {
                            return guild.Name;
                        }
                    }
                }
            }
            return "";
        }

        /// <summary>The server most accounts are in: a sensible first pick.</summary>
        private GuildRef BestServer()
        {
            GuildRef best = null;
            var bestCount = -1;
            var seen = new HashSet<string>();
            foreach (var account in _state.Accounts)
            {
                foreach (var guild in account.Guilds)
                {
                    if (!seen.Add(guild.Id))
                    {
                        continue;
                    }
                    var count = AccountsIn(guild.Id);
                    if (count > bestCount)
                    {
                        bestCount = count;
                        best = guild;
                    }
                }
            }
            return best;
        }

        private void OnPickServer(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<GuildTileRow>(sender);
            if (row == null)
            {
                return;
            }
            PickServer(row.Id, row.Name, true);
        }

        private void PickServer(string id, string name, bool tell)
        {
            if (id == _guildId)
            {
                return;
            }

            _guildId = id;
            _channelId = "";
            _channelName = "";
            _membersRequestVersion++;
            _channels.Clear();
            _members.Clear();
            InsideTitle.Text = "Inside the channel";
            InsideHint.Text = "Pick a voice channel to see who is in it.";
            MemberList.Visibility = Visibility.Collapsed;

            foreach (var row in _servers)
            {
                row.Selected = row.Id == _guildId;
            }

            PaintAccounts();
            UpdateSubtitle();
            LoadChannels();

            if (tell)
            {
                Ui.Tell("Looking at " + (name.Length > 0 ? name : id) + ".");
            }
        }

        // -- channels ----------------------------------------------------

        /// <summary>
        /// Land on one channel from Mini Discord and select the account that
        /// was driving that page.
        /// </summary>
        public void Focus(string guildId, string guildName, string channelId,
                          string channelName, string accountId = "")
        {
            if (guildId.Length == 0)
            {
                return;
            }
            if (guildId != _guildId)
            {
                PickServer(guildId, guildName, false);
            }
            if (channelId.Length == 0)
            {
                return;
            }

            _pendingFocusAccountId = accountId;
            ApplyFocusedAccount();
            _channelId = channelId;
            _channelName = channelName;
            foreach (var row in _channels)
            {
                row.Selected = row.Id == _channelId;
            }
            PaintAccounts();
            UpdateSubtitle();
            LoadMembers();
        }

        /// <summary>
        /// The voice channels of the picked server, read with an account that
        /// is actually in it.  Each carries the names of the people already
        /// sitting inside, which is the whole point of the top of the page.
        /// </summary>
        private async void LoadChannels()
        {
            var version = ++_channelsRequestVersion;
            var guildId = _guildId;
            if (guildId.Length == 0)
            {
                return;
            }

            var account = AccountForGuild(guildId);
            if (account == null)
            {
                if (version == _channelsRequestVersion && guildId == _guildId)
                {
                    InsideHint.Text = "No connected account is in that server, so its channels cannot be read.";
                }
                return;
            }

            try
            {
                var reply = await App.Client.Send("chat.channels", Json.New(new object[]
                {
                    "id", account.Id,
                    "guild_id", guildId,
                    "kinds", Ui.ToArrayList(new List<string> { "voice", "stage" })
                }));

                if (version != _channelsRequestVersion || guildId != _guildId)
                {
                    return;
                }

                var fresh = new List<ChannelRow>();
                var items = Json.Arr(Json.Obj(reply), "channels");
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

                        var kind = Json.Get(map, "type", "voice");
                        var row = new ChannelRow(id, guildId);
                        row.Name = Json.Get(map, "name");
                        row.Guild = guildId;
                        row.Kind = kind;
                        row.IsVoice = true;
                        row.Selected = id == _channelId;

                        // A channel this account cannot see is still listed so
                        // it can be picked with an account that can.
                        row.Hidden = !Json.GetFlag(map, "can_view", true);
                        row.Locked = row.Hidden;
                        row.CanSend = Json.GetFlag(map, "can_send", true);

                        var count = Json.GetInt(map, "members");
                        var limit = Json.GetInt(map, "limit");
                        row.Members = limit > 0
                            ? count + " / " + limit
                            : count.ToString();
                        row.MembersVisible = Visibility.Visible;
                        row.Preview = Preview(Json.Arr(map, "preview"));
                        row.SetPeople(PeopleOf(Json.Arr(map, "preview")));
                        fresh.Add(row);
                    }
                }

                RowSync.Apply(_channels, fresh, row => row.Id, delegate(ChannelRow row, ChannelRow other)
                {
                    row.Name = other.Name;
                    row.Preview = other.Preview;
                    row.Members = other.Members;
                    row.MembersVisible = other.MembersVisible;
                    row.Hidden = other.Hidden;
                    row.Locked = other.Locked;
                    row.CanSend = other.CanSend;
                    row.Selected = other.Selected;
                    row.SetPeople(other.People);
                });

                ApplyPendingChannelId();
                PaintChannels();
                InsideHint.Text = _channels.Count == 0
                    ? "This server has no voice channels this account can see."
                    : "Pick a voice channel to see who is in it.";
            }
            catch (EngineException ex)
            {
                if (version == _channelsRequestVersion && guildId == _guildId)
                {
                    InsideHint.Text = ex.Message;
                }
            }
            catch (Exception ex)
            {
                if (version == _channelsRequestVersion && guildId == _guildId)
                {
                    InsideHint.Text = "Could not read the channels: " + ex.Message;
                }
            }
        }

        private void PaintChannels()
        {
            foreach (var row in _channels)
            {
                row.Visible = Matches(row.Name, _channelTerm) ||
                              row.Id.IndexOf(_channelTerm, StringComparison.OrdinalIgnoreCase) >= 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void QueueChannelIdSearch()
        {
            _channelSearchVersion++;
            _pendingChannelId = "";
            if (_channelSearchTimer == null)
            {
                return;
            }

            var query = _channelTerm;
            if (query.Length < 15 || query.Any(character => !char.IsDigit(character)))
            {
                _channelSearchTimer.Stop();
                return;
            }

            _channelSearchTimer.Stop();
            _channelSearchTimer.Start();
        }

        private async void SearchChannelId()
        {
            var query = _channelTerm;
            if (query.Length < 15 || query.Any(character => !char.IsDigit(character)))
            {
                return;
            }

            var version = _channelSearchVersion;
            try
            {
                var reply = await App.Client.Send("channels.search", Json.New(new object[]
                {
                    "query", query,
                    "limit", 1
                }));
                if (version != _channelSearchVersion || _channelTerm != query)
                {
                    return;
                }

                var items = Json.Arr(Json.Obj(reply), "channels");
                var map = items == null || items.Count == 0
                    ? null
                    : Json.Obj(items[0]);
                var guildId = map == null ? "" : Json.Get(map, "guild_id");
                var channelId = map == null ? "" :
                    Json.Get(map, "channel_id", Json.Get(map, "id"));
                if (guildId.Length == 0 || channelId.Length == 0)
                {
                    InsideHint.Text = "No voice channel was found with that ID.";
                    return;
                }

                _pendingChannelId = channelId;
                var guildName = Json.Get(map, "guild_name");
                if (guildId != _guildId)
                {
                    PickServer(guildId, guildName, false);
                }
                else if (_channels.Count > 0)
                {
                    ApplyPendingChannelId();
                }
                else
                {
                    LoadChannels();
                }
            }
            catch (EngineException ex)
            {
                if (version == _channelSearchVersion)
                {
                    InsideHint.Text = ex.Message;
                }
            }
            catch (Exception ex)
            {
                if (version == _channelSearchVersion)
                {
                    InsideHint.Text = "Could not search for that channel: " + ex.Message;
                }
            }
        }

        private void ApplyPendingChannelId()
        {
            if (_pendingChannelId.Length == 0)
            {
                return;
            }

            var row = _channels.FirstOrDefault(one => one.Id == _pendingChannelId);
            if (row == null)
            {
                return;
            }

            _channelId = row.Id;
            _channelName = row.Name;
            _pendingChannelId = "";
            foreach (var channel in _channels)
            {
                channel.Selected = channel.Id == _channelId;
            }
            PaintAccounts();
            UpdateSubtitle();
            LoadMembers();
        }

        /// <summary>The people inside a channel, as the small avatar rows that
        /// are drawn underneath it.</summary>
        private static List<VoiceMemberRow> PeopleOf(List<object> preview)
        {
            var people = new List<VoiceMemberRow>();
            if (preview == null)
            {
                return people;
            }
            foreach (var raw in preview)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                var member = new VoiceMemberState
                {
                    Id = Json.Get(map, "id"),
                    Name = Json.Get(map, "name"),
                    AvatarHash = Json.Get(map, "avatar")
                };
                if (member.Id.Length == 0 && member.Name.Length == 0)
                {
                    continue;
                }
                people.Add(new VoiceMemberRow(member));
            }
            return people;
        }

        /// <summary>"ana, sam +2" - who is sitting in a voice channel.</summary>
        private static string Preview(List<object> preview)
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

        private void OnPickChannel(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<ChannelRow>(sender);
            if (row == null)
            {
                return;
            }

            _channelId = row.Id;
            _channelName = row.Name;
            foreach (var other in _channels)
            {
                other.Selected = other.Id == _channelId;
            }
            PaintAccounts();
            UpdateSubtitle();
            LoadMembers();
        }

        /// <summary>
        /// One of the small avatars under a voice channel: pick that channel and
        /// show exactly who is inside, so the next click can send accounts in.
        /// </summary>
        private void OnMemberAvatar(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;

            var row = ChannelOf(sender);
            if (row == null)
            {
                return;
            }

            var member = RowOf<VoiceMemberRow>(sender);
            _channelId = row.Id;
            _channelName = row.Name;
            foreach (var other in _channels)
            {
                other.Selected = other.Id == _channelId;
            }
            PaintAccounts();
            UpdateSubtitle();
            LoadMembers();

            var who = member == null || member.Name.Length == 0 ? "Someone" : member.Name;
            Ui.Tell(who + " is in " +
                    (_channelName.Length > 0 ? "#" + _channelName : _channelId) +
                    ". Pick the accounts and press Join voice.");
        }

        /// <summary>The voice channel a control inside its row belongs to.</summary>
        private static ChannelRow ChannelOf(object sender)
        {
            var node = sender as DependencyObject;
            while (node != null)
            {
                var element = node as FrameworkElement;
                if (element != null)
                {
                    var row = element.DataContext as ChannelRow;
                    if (row != null)
                    {
                        return row;
                    }
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        // -- who is inside -----------------------------------------------

        private async void LoadMembers()
        {
            var version = ++_membersRequestVersion;
            var guildId = _guildId;
            var channelId = _channelId;
            var channelName = _channelName;
            if (channelId.Length == 0)
            {
                _members.Clear();
                MemberList.Visibility = Visibility.Collapsed;
                return;
            }

            InsideTitle.Text = "Inside #" + (channelName.Length > 0 ? channelName : channelId);
            InsideHint.Text = "Reading who is inside…";
            MemberList.Visibility = Visibility.Collapsed;

            try
            {
                var account = AccountForGuild(guildId);
                var reply = await App.Client.Send("voice.members", Json.New(new object[]
                {
                    "id", account == null ? "" : account.Id,
                    "guild_id", guildId,
                    "channel_id", channelId
                }));

                if (version != _membersRequestVersion ||
                    guildId != _guildId ||
                    channelId != _channelId)
                {
                    return;
                }

                _members.Clear();
                var items = Json.Arr(Json.Obj(reply), "members");
                if (items != null)
                {
                    foreach (var raw in items)
                    {
                        var member = VoiceMemberState.Read(Json.Obj(raw));
                        if (member != null)
                        {
                            _members.Add(new VoiceMemberRow(member));
                        }
                    }
                }

                InsideHint.Text = _members.Count == 0
                    ? "Nobody is in this channel right now - joining will be first in."
                    : _members.Count + (_members.Count == 1
                        ? " person is already inside.  Joining puts the ticked accounts in with them."
                        : " people are already inside.  Joining puts the ticked accounts in with them.");
                MemberList.Visibility = _members.Count > 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            catch (EngineException ex)
            {
                if (version == _membersRequestVersion &&
                    guildId == _guildId &&
                    channelId == _channelId)
                {
                    InsideHint.Text = ex.Message;
                }
            }
            catch (Exception ex)
            {
                if (version == _membersRequestVersion &&
                    guildId == _guildId &&
                    channelId == _channelId)
                {
                    InsideHint.Text = "Could not read who is inside: " + ex.Message;
                }
            }
        }

        private void OnRefreshMembers(object sender, RoutedEventArgs e)
        {
            LoadMembers();
        }

        // -- accounts ----------------------------------------------------

        private void PaintAccounts()
        {
            var fresh = new List<VoiceAccountRow>();
            foreach (var account in _state.Accounts)
            {
                var row = new VoiceAccountRow(account);
                row.FitInServer(_guildId.Length == 0 ? (bool?)null : InServer(account, _guildId),
                                account, _guildId, _channelId);
                fresh.Add(row);
            }

            RowSync.Apply(_accounts, fresh, row => row.Id, delegate(VoiceAccountRow row, VoiceAccountRow other)
            {
                row.Detail = other.Detail;
                row.RefreshDot(other.Dot);
                var account = _state.FindAccount(row.Id);
                row.FitInServer(_guildId.Length == 0 ? (bool?)null : InServerById(row.Id, _guildId),
                                account, _guildId, _channelId);
            });

            ApplyFocusedAccount();
            PaintAccountFilter();
            PaintFitBox();
        }

        private void ApplyFocusedAccount()
        {
            if (_pendingFocusAccountId.Length == 0)
            {
                return;
            }

            var found = false;
            foreach (var row in _accounts)
            {
                if (row.Id == _pendingFocusAccountId)
                {
                    found = true;
                }
            }
            if (!found)
            {
                return;
            }

            foreach (var row in _accounts)
            {
                row.Checked = row.Id == _pendingFocusAccountId;
            }
            _pendingFocusAccountId = "";
        }

        private bool InServerById(string accountId, string guildId)
        {
            var account = _state.FindAccount(accountId);
            return account != null && InServer(account, guildId);
        }

        private void PaintAccountFilter()
        {
            foreach (var row in _accounts)
            {
                row.Visible = Matches(row.Name, _accountTerm) || Matches(row.Detail, _accountTerm)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        /// <summary>
        /// The box over the account list: who among the ticked (or all) can
        /// act in the picked server.  Green when somebody can, amber when
        /// nobody can.
        /// </summary>
        private void PaintFitBox()
        {
            if (_guildId.Length == 0)
            {
                ServerFit.Background = RowSync.WarnFill;
                ServerFitText.Foreground = RowSync.WarnInk;
                ServerFitText.Text = "No server picked yet.  Every account shows the servers it is in; " +
                                     "pick one and each account says whether it is in it.";
                ServerFit.Visibility = Visibility.Visible;
                return;
            }

            var inside = new List<string>();
            var outside = new List<string>();
            foreach (var account in _state.Accounts)
            {
                var label = account.Name.Length > 0 ? account.Name : account.Id;
                if (InServer(account, _guildId))
                {
                    inside.Add(label);
                }
                else
                {
                    outside.Add(account.Name.Length > 0 ? account.Name : account.Id);
                }
            }

            ServerFit.Visibility = Visibility.Visible;
            if (inside.Count == 0)
            {
                ServerFit.Background = RowSync.WarnFill;
                ServerFitText.Foreground = RowSync.WarnInk;
                ServerFitText.Text = "None of the accounts are in " +
                                     (GuildName(_guildId).Length > 0 ? GuildName(_guildId) : "this server") +
                                     ", so nothing can be read or sent here.";
                return;
            }

            ServerFit.Background = RowSync.GoodFill;
            ServerFitText.Foreground = RowSync.GoodInk;
            var names = string.Join(", ", inside.ToArray());
            ServerFitText.Text = inside.Count == 1
                ? "1 account is in this server: " + names
                : inside.Count + " accounts are in this server: " + names;
        }

        /// <summary>
        /// The account used to read a server: one that is in it and connected,
        /// and preferably one the user ticked.
        /// </summary>
        private AccountState AccountForGuild(string guildId)
        {
            AccountState fallback = null;
            foreach (var account in _state.Accounts)
            {
                if (!InServer(account, guildId))
                {
                    continue;
                }
                if (!account.LoggedIn)
                {
                    continue;
                }
                if (Ticked(account.Id))
                {
                    return account;
                }
                if (fallback == null)
                {
                    fallback = account;
                }
            }
            return fallback;
        }

        private bool Ticked(string accountId)
        {
            foreach (var row in _accounts)
            {
                if (row.Id == accountId)
                {
                    return row.Checked;
                }
            }
            return false;
        }

        private string[] TickedIds()
        {
            var ids = new List<string>();
            foreach (var row in _accounts)
            {
                if (row.Checked)
                {
                    ids.Add(row.Id);
                }
            }
            return ids.ToArray();
        }

        private void OnAccountTicked(object sender, RoutedEventArgs e)
        {
            // The tick is bound two-way, so the state is already there by now;
            // only the summary box needs a nudge.
            PaintFitBox();
            PaintBulk();
            var count = TickedIds().Length;
            Ui.Tell(count == 0
                ? "No account ticked - nothing would be sent."
                : count + " account" + (count == 1 ? "" : "s") + " ticked.");
        }

        /// <summary>
        /// Clicking anywhere on an account card toggles its tick.  The check
        /// box is small, especially on a long list, so the name and the blank
        /// space around it work too.  The box keeps its own Click handler.
        /// </summary>
        private void OnAccountRowClicked(object sender, MouseButtonEventArgs e)
        {
            var element = sender as FrameworkElement;
            var row = element == null ? null : element.DataContext as VoiceAccountRow;
            if (row == null)
            {
                return;
            }
            if (FindRowAncestor<System.Windows.Controls.Primitives.ButtonBase>(
                    e.OriginalSource as DependencyObject) != null)
            {
                return;
            }
            row.Checked = !row.Checked;
            OnAccountTicked(sender, e);
            e.Handled = true;
        }

        private static T FindRowAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                var match = node as T;
                if (match != null)
                {
                    return match;
                }
                node = node is Visual || node is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : (node is ContentElement
                        ? ContentOperations.GetParent((ContentElement)node)
                        : null);
            }
            return null;
        }

        private void OnAllAccounts(object sender, RoutedEventArgs e)
        {
            foreach (var row in _accounts)
            {
                row.Checked = true;
            }
            PaintFitBox();
            PaintBulk();
        }

        private void OnNoAccounts(object sender, RoutedEventArgs e)
        {
            foreach (var row in _accounts)
            {
                row.Checked = false;
            }
            PaintFitBox();
            PaintBulk();
        }

        /// <summary>Tick everyone who is not already sitting in a voice
        /// channel, so a join sends exactly the accounts that can move.</summary>
        private void OnSelectNotInVoice(object sender, RoutedEventArgs e)
        {
            var picked = 0;
            var skipped = 0;
            foreach (var row in _accounts)
            {
                var account = _state.FindAccount(row.Id);
                if (account != null && account.InVoice)
                {
                    row.Checked = false;
                    skipped++;
                    continue;
                }
                row.Checked = true;
                picked++;
            }
            PaintFitBox();
            PaintBulk();
            Ui.Tell(picked + " account" + (picked == 1 ? "" : "s") + " ticked" +
                    (skipped > 0 ? " · " + skipped + " already in voice, left alone." : "."));
        }

        // -- joining and leaving -----------------------------------------

        private async void OnJoin(object sender, RoutedEventArgs e)
        {
            if (_guildId.Length == 0 || _channelId.Length == 0)
            {
                Ui.Tell("Pick a server and a voice channel first.", true);
                return;
            }

            var requested = TickedIds();
            if (requested.Length == 0)
            {
                Ui.Tell("Tick at least one account to send.", true);
                return;
            }

            var ids = new List<string>();
            var offline = 0;
            var notInServer = 0;
            var alreadyThere = 0;
            var inAnotherVoice = 0;
            foreach (var id in requested)
            {
                var account = _state.FindAccount(id);
                if (account == null || !account.LoggedIn)
                {
                    offline++;
                }
                else if (!InServer(account, _guildId))
                {
                    notInServer++;
                }
                else if (account.InVoice &&
                         account.VoiceGuildId == _guildId &&
                         account.VoiceChannelId == _channelId)
                {
                    alreadyThere++;
                }
                else if (account.InVoice && MoveAlreadyInVoiceBox.IsChecked != true)
                {
                    inAnotherVoice++;
                }
                else
                {
                    ids.Add(id);
                }
            }
            if (ids.Count == 0)
            {
                var summary = "Nothing to join.";
                if (alreadyThere > 0)
                {
                    summary += " " + alreadyThere + " already in the selected channel.";
                }
                if (inAnotherVoice > 0)
                {
                    summary += " " + inAnotherVoice + " left in their current voice channel; enable move to send them here.";
                }
                if (offline > 0 || notInServer > 0)
                {
                    summary += " " + offline + " offline; " + notInServer + " not in this server.";
                }
                Ui.Tell(summary, offline > 0 || notInServer > 0);
                return;
            }

            var args = Json.New(new object[]
            {
                "ids", Ui.ToArrayList(ids),
                "guild_id", _guildId,
                "channel_id", _channelId,
                "mute", MuteBox.IsChecked == true,
                "deaf", DeafenBox.IsChecked == true
            });

            var reply = await Ui.Run("voice.join", args, "could not send them");
            if (reply != null)
            {
                var summary = Json.Get(reply, "message", "Sending " + ids.Count + " account(s)…");
                if (alreadyThere > 0)
                {
                    summary += " " + alreadyThere + " already in the selected channel.";
                }
                if (inAnotherVoice > 0)
                {
                    summary += " " + inAnotherVoice + " left in their current voice channel; enable move to send them here.";
                }
                if (offline > 0 || notInServer > 0)
                {
                    summary += " " + offline + " offline; " + notInServer + " not in this server.";
                }
                Ui.Tell(summary);
                LoadMembers();
            }
        }

        private async void OnLeaveSelected(object sender, RoutedEventArgs e)
        {
            var selected = TickedIds();
            if (selected.Length == 0)
            {
                Ui.Tell("Tick the account(s) you want to leave voice.", true);
                return;
            }

            var ids = new List<string>();
            foreach (var id in selected)
            {
                var account = _state.FindAccount(id);
                if (account != null && account.InVoice)
                {
                    ids.Add(id);
                }
            }
            if (ids.Count == 0)
            {
                Ui.Tell("None of the ticked accounts are in voice.", true);
                return;
            }

            var reply = await Ui.Run("voice.leave", Json.New(new object[]
            {
                "ids", Ui.ToArrayList(ids)
            }), "could not leave voice");
            if (reply != null)
            {
                Ui.Tell("Leaving voice for " + ids.Count + " selected account(s)…");
            }
        }

        /// <summary>
        /// Ghost mode for the ticked accounts.  Presence only: Discord has no
        /// invisible voice join, because the join itself is the announcement
        /// that lists the account in the channel.  The page says so instead of
        /// promising something the protocol cannot do.
        /// </summary>
        private async void OnGhostToggle(object sender, RoutedEventArgs e)
        {
            var selected = TickedIds();
            if (selected.Length == 0)
            {
                Ui.Tell("Tick one or more accounts to hide their presence.", true);
                return;
            }

            var connected = selected.Where(id =>
            {
                var account = _state.FindAccount(id);
                return account != null && account.LoggedIn;
            }).ToArray();
            if (connected.Length == 0)
            {
                Ui.Tell("Connect the selected accounts first.", true);
                return;
            }

            var allGhost = connected.All(id =>
            {
                var account = _state.FindAccount(id);
                return account != null && account.Ghost;
            });
            var reply = await Ui.Run("voice.ghost", Json.New(new object[]
            {
                "ids", Ui.ToArrayList(connected),
                "on", !allGhost
            }), allGhost ? "could not show the accounts as online"
                         : "could not hide the accounts' presence");
            if (reply != null)
            {
                Ui.Tell(allGhost
                    ? "Presence visible again for " + connected.Length + " account(s)."
                    : "Presence hidden for " + connected.Length +
                      ". Discord still lists these accounts in the voice channel; an invisible voice join is not possible.");
            }
        }

        private async void OnLeaveAll(object sender, RoutedEventArgs e)
        {
            if (!Ui.Ask("Everyone leave voice?",
                        "Every account currently in a voice channel leaves it.",
                        "All leave", "Stay"))
            {
                return;
            }

            var reply = await Ui.Run("voice.leave", Json.New(), "could not leave");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Leaving voice…"));
            }
        }

        // -- bulk actions ------------------------------------------------

        /// <summary>True when a channel is picked, and says so when it is not.</summary>
        private bool ChannelReady()
        {
            if (_guildId.Length == 0 || _channelId.Length == 0)
            {
                Ui.Tell("Pick a server and a voice channel first.", true);
                return false;
            }
            return true;
        }

        /// <summary>Every account that is in the picked server.</summary>
        private List<string> InServerIds()
        {
            var ids = new List<string>();
            foreach (var account in _state.Accounts)
            {
                if (InServer(account, _guildId))
                {
                    ids.Add(account.Id);
                }
            }
            return ids;
        }

        private static List<object> Intents(List<string> ids, string guildId, string channelId)
        {
            var intents = new List<object>();
            foreach (var id in ids)
            {
                intents.Add(Json.New(new object[]
                {
                    "id", id,
                    "guild_id", guildId,
                    "channel_id", channelId
                }));
            }
            return intents;
        }

        private string ChannelLabel()
        {
            return _channelName.Length > 0 ? "#" + _channelName : _channelId;
        }

        /// <summary>Send every account that can see the picked server into it.</summary>
        private async void OnJoinAll(object sender, RoutedEventArgs e)
        {
            if (!ChannelReady())
            {
                return;
            }

            var ids = InServerIds();
            if (ids.Count == 0)
            {
                Ui.Tell("No account is in that server, so there is nobody to send.", true);
                return;
            }

            var reply = await Ui.Run("voice.route", Json.New(new object[]
            {
                "intents", Intents(ids, _guildId, _channelId)
            }), "could not send them");
            if (reply != null)
            {
                Ui.Tell("Sending " + ids.Count + " account(s) into " + ChannelLabel() + "…");
                LoadMembers();
            }
        }

        /// <summary>Pick up everyone who is playing and put them in the picked
        /// channel - a move keeps the sound going.</summary>
        private async void OnMovePlaying(object sender, RoutedEventArgs e)
        {
            if (!ChannelReady())
            {
                return;
            }

            var ids = new List<string>();
            foreach (var account in _state.Accounts)
            {
                if (account.Playing)
                {
                    ids.Add(account.Id);
                }
            }
            if (ids.Count == 0)
            {
                Ui.Tell("Nobody is playing anything right now.", true);
                return;
            }

            var reply = await Ui.Run("voice.route", Json.New(new object[]
            {
                "intents", Intents(ids, _guildId, _channelId)
            }), "could not move them");
            if (reply != null)
            {
                Ui.Tell("Moving " + ids.Count + " playing account(s) into " +
                        ChannelLabel() + "…");
                LoadMembers();
            }
        }

        private List<AccountState> InVoice()
        {
            var people = new List<AccountState>();
            foreach (var account in _state.Accounts)
            {
                if (account.InVoice)
                {
                    people.Add(account);
                }
            }
            return people;
        }

        private async void OnMuteAll(object sender, RoutedEventArgs e)
        {
            var people = InVoice();
            if (people.Count == 0)
            {
                Ui.Tell("Nobody is in a voice channel right now.", true);
                return;
            }

            var muted = 0;
            var ids = new List<string>();
            foreach (var account in people)
            {
                ids.Add(account.Id);
                if (account.SelfMute)
                {
                    muted++;
                }
            }

            var mute = muted < people.Count;
            var reply = await Ui.Run("voice.state", Json.New(new object[]
            {
                "ids", Ui.ToArrayList(ids),
                "mute", mute
            }), "could not change the mute");
            if (reply != null)
            {
                Ui.Tell(mute ? "Muting everyone in voice…" : "Unmuting everyone in voice…");
            }
        }

        private async void OnDeafenAll(object sender, RoutedEventArgs e)
        {
            var people = InVoice();
            if (people.Count == 0)
            {
                Ui.Tell("Nobody is in a voice channel right now.", true);
                return;
            }

            var deafened = 0;
            var ids = new List<string>();
            foreach (var account in people)
            {
                ids.Add(account.Id);
                if (account.SelfDeaf)
                {
                    deafened++;
                }
            }

            var deaf = deafened < people.Count;
            var reply = await Ui.Run("voice.state", Json.New(new object[]
            {
                "ids", Ui.ToArrayList(ids),
                "deaf", deaf
            }), "could not change the deafen");
            if (reply != null)
            {
                Ui.Tell(deaf ? "Deafening everyone in voice…" : "Undeafening everyone in voice…");
            }
        }

        /// <summary>Keep the bulk row honest: what is enabled, and what the
        /// mute/deafen buttons will do on the next press.</summary>
        private void PaintBulk()
        {
            var channelReady = _guildId.Length > 0 && _channelId.Length > 0;
            JoinAllButton.IsEnabled = channelReady;

            var inVoice = 0;
            var playing = 0;
            var muted = 0;
            var deafened = 0;
            foreach (var account in _state.Accounts)
            {
                if (account.Playing)
                {
                    playing++;
                }
                if (!account.InVoice)
                {
                    continue;
                }
                inVoice++;
                if (account.SelfMute)
                {
                    muted++;
                }
                if (account.SelfDeaf)
                {
                    deafened++;
                }
            }

            var ticked = 0;
            foreach (var row in _accounts)
            {
                if (row.Checked)
                {
                    ticked++;
                }
            }
            if (VoiceSummary != null)
            {
                VoiceSummary.Text = ticked + " ticked  ·  " + inVoice + " in voice";
            }
            if (JoinSelectedButton != null)
            {
                JoinSelectedButton.Content = ticked == 0
                    ? "Join / move selected"
                    : "Join / move " + ticked + " selected";
            }

            MuteAllButton.IsEnabled = inVoice > 0;
            DeafenAllButton.IsEnabled = inVoice > 0;
            MuteAllButton.Content = inVoice > 0 && muted == inVoice ? "Unmute all" : "Mute all";
            DeafenAllButton.Content = inVoice > 0 && deafened == inVoice ? "Undeafen all" : "Deafen all";

            BulkHint.Text = inVoice == 0
                ? "Bulk actions work on every account, not just the ticks."
                : inVoice + " in voice" +
                  (playing > 0 ? " · " + playing + " playing" : "") +
                  " · send all, move playing, all leave, mute or deafen everyone.";

            PaintShareButtons();
        }

        private void PaintShareButtons()
        {
            var selected = TickedIds();
            var ghostAccounts = 0;
            foreach (var id in selected)
            {
                var account = _state.FindAccount(id);
                if (account != null && account.Ghost)
                {
                    ghostAccounts++;
                }
            }

            if (GhostButton != null)
            {
                var allGhost = selected.Length > 0 &&
                               ghostAccounts == selected.Length;
                GhostButton.IsEnabled = selected.Length > 0;
                GhostButton.Content = allGhost ? "Show as online" : "Hide presence";
                GhostButton.ToolTip = allGhost
                    ? "Set the ticked accounts back to online presence"
                    : "Set the ticked accounts to invisible presence. Discord still lists them in the voice channel.";
            }

            if (ShareHint != null)
            {
                ShareHint.Text = selected.Length == 0
                    ? "Tick accounts to join, leave, or hide presence."
                    : selected.Length + " ticked · " + ghostAccounts + " with hidden presence. " +
                      "Discord still lists an account in the voice channel it joins.";
            }
        }

        private void OnFlagsChanged(object sender, RoutedEventArgs e)
        {
            // Nothing to send: mute/deafen only matter at the moment of joining.
        }

        private static T RowOf<T>(object sender) where T : class
        {
            var element = sender as FrameworkElement;
            return element == null ? null : element.DataContext as T;
        }

        // -- playback ----------------------------------------------------
        private void OnChooseFile(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a file to play",
                Filter = "Sound and video|*.mp3;*.wav;*.ogg;*.m4a;*.opus;*.flac;*.mp4;*.webm|All files|*.*"
            };
            if (dialog.ShowDialog() == true)
            {
                _chosen = dialog.FileName;
                TrackName.Text = System.IO.Path.GetFileName(_chosen);
                TrackName.ToolTip = _chosen;
            }
        }

        /// <summary>Take a YouTube / Spotify / Apple / direct link from the
        /// clipboard. The engine resolves it when Play is pressed.</summary>
        private void OnPasteLink(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!Clipboard.ContainsText())
                {
                    Ui.Tell("The clipboard has no link on it.", true);
                    return;
                }
                var text = Clipboard.GetText().Trim();
                if (text.Length == 0)
                {
                    return;
                }
                _chosen = text;
                TrackName.Text = text.Length <= 60 ? text : text.Substring(0, 57) + "…";
                TrackName.ToolTip = text;
                Ui.Tell("Link pasted. Press Sync selected (or Sync all in voice) to play it.");
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not read the clipboard: " + ex.Message, true);
            }
        }

        private void OnOpenListen(object sender, RoutedEventArgs e)
        {
            Ui.ShowPage("Listen");
        }

        private string _chosen = "";

        private async void OnPlay(object sender, RoutedEventArgs e)
        {
            var ids = TickedIds();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick the accounts that should play, or use Play on all.", true);
                return;
            }
            await StartPlayback(ids);
        }

        /// <summary>Ignore the tick boxes and play through every account that
        /// is sitting in a voice channel.</summary>
        private async void OnPlayEveryone(object sender, RoutedEventArgs e)
        {
            await StartPlayback(null);
        }

        /// <summary>Play the track that is already loaded on every account in
        /// voice, at the same second.  One account per channel plays it, so
        /// two accounts sharing a room do not produce an echo.</summary>
        private async void OnPlayEveryoneNow(object sender, RoutedEventArgs e)
        {
            var path = _state.Playback.Path;
            if (path.Length == 0)
            {
                path = _chosen;
            }
            if (path.Length == 0)
            {
                Ui.Tell("Load a track first, then everyone can play it together.", true);
                return;
            }
            await StartPlayback(null, true, path);
        }

        /// <summary>Move the current track onto the one ticked account and
        /// silence everybody else, so it is heard once.</summary>
        private async void OnMoveMusic(object sender, RoutedEventArgs e)
        {
            var ids = TickedIds();
            if (ids.Length != 1)
            {
                Ui.Tell("Tick exactly one account to move the music to.", true);
                return;
            }
            if (_state.Playback.Path.Length == 0)
            {
                Ui.Tell("Nothing is loaded to move. Choose a file and play it first.", true);
                return;
            }

            var account = _state.FindAccount(ids[0]);
            var guildId = "";
            var channelId = "";
            if (account != null && !account.InVoice && _guildId.Length > 0 && _channelId.Length > 0)
            {
                guildId = _guildId;
                channelId = _channelId;
            }

            var reply = await Ui.Run("playback.move", Json.New(new object[]
            {
                "id", ids[0],
                "guild_id", guildId,
                "channel_id", channelId
            }), "could not move the music");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Moving the music to that account."));
            }
        }

        private void OnGoRouting(object sender, RoutedEventArgs e)
        {
            Ui.ShowPage("Routing");
            Ui.Tell("Tick the accounts, point each at a channel, then Send.");
        }

        private async Task StartPlayback(string[] ids, bool onePerChannel = false,
                                         string pathOverride = null)
        {
            var path = !string.IsNullOrEmpty(pathOverride)
                ? pathOverride
                : _chosen.Length > 0 ? _chosen : _state.Playback.Path;
            if (path.Length == 0)
            {
                Ui.Tell("Choose a file first, or load a track before syncing accounts.", true);
                return;
            }

            // No ids at all means "every account that is in a voice
            // channel", which is exactly what the engine does with an
            // empty list.
            var args = Json.New(new object[]
            {
                "path", path,
                "volume", VolumeSlider.Value / 100.0,
                "boost", BoostSlider.Value / 100.0,
                "loop", LoopBox.IsChecked == true,
                "restart", false,
                "one_per_channel", onePerChannel,
                "ids", Ui.ToArrayList(ids ?? new string[0])
            });

            var reply = await Ui.Run("playback.play", args, "could not play");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Playing."));
            }
        }

        private async void OnStop(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("playback.stop", Json.New(), "could not stop");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Stopped."));
            }
        }

        private void OnBack(object sender, RoutedEventArgs e)
        {
            Seek(-10.0);
        }

        private void OnForward(object sender, RoutedEventArgs e)
        {
            Seek(10.0);
        }

        private async void Seek(double seconds)
        {
            await Ui.Run("playback.seek", Json.New(new object[] { "delta", seconds }), "could not seek");
        }

        private async void OnLoopChanged(object sender, RoutedEventArgs e)
        {
            var on = LoopBox.IsChecked == true;
            var path = _state == null ? "" : _state.Playback.Path;
            if (path.Length == 0)
            {
                path = _chosen;
            }
            if (path.Length == 0)
            {
                return;
            }
            // Loop is a property of the current stream, so it only takes
            // effect on the next play. Tell the engine now anyway so the
            // state line stays honest.
            await Ui.Run("playback.play", Json.New(new object[]
            {
                "path", path,
                "volume", VolumeSlider.Value / 100.0,
                "boost", BoostSlider.Value / 100.0,
                "loop", on,
                "restart", false
            }), "could not change looping");
        }

        // -- sliders -----------------------------------------------------

        private void OnVolumeMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready)
            {
                return;
            }
            VolumeLabel.Text = "Volume  " + (int)Math.Round(e.NewValue) + "%";
            if (!_syncing)
            {
                QueueSlider("volume");
            }
        }

        private void OnBoostMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (!_ready)
            {
                return;
            }
            BoostLabel.Text = "Boost  " + (int)Math.Round(e.NewValue) + "%";
            if (!_syncing)
            {
                QueueSlider("boost");
            }
        }

        private void QueueSlider(string which)
        {
            _pendingSliders.Add(which);
            _settle.Stop();
            _settle.Start();
        }

        private void OnSeekMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_ready && !_syncing)
            {
                QueueSlider("seek");
            }
        }

        private async void OnSettle(object sender, EventArgs e)
        {
            _settle.Stop();
            var pending = new List<string>(_pendingSliders);
            _pendingSliders.Clear();
            foreach (var which in pending)
            {
                if (which == "volume")
                {
                    await Ui.Run("playback.volume",
                        Json.New(new object[] { "value", VolumeSlider.Value / 100.0 }),
                        "could not change the volume");
                }
                else if (which == "boost")
                {
                    await Ui.Run("playback.boost",
                        Json.New(new object[] { "value", BoostSlider.Value / 100.0 }),
                        "could not change the boost");
                }
                else if (which == "seek")
                {
                    await Ui.Run("playback.seek",
                        Json.New(new object[] { "position", TrackSlider.Value }),
                        "could not seek");
                }
            }
        }

        private static string Clock(double seconds)
        {
            if (seconds < 0.0 || double.IsNaN(seconds))
            {
                seconds = 0.0;
            }
            var span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1.0
                ? string.Format("{0}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds)
                : string.Format("{0}:{1:00}", span.Minutes, span.Seconds);
        }

        // -- quick bar ----------------------------------------------------

        // The floating Quick Bar in the shell drives the very same handlers
        // as the buttons on this page, so each action exists exactly once.

        public void QuickJoin()
        {
            OnJoin(this, new RoutedEventArgs());
        }

        public void QuickLeaveAll()
        {
            OnLeaveAll(this, new RoutedEventArgs());
        }

        public void QuickMuteAll()
        {
            OnMuteAll(this, new RoutedEventArgs());
        }

        public void QuickDeafenAll()
        {
            OnDeafenAll(this, new RoutedEventArgs());
        }

        public void QuickPlayEveryone()
        {
            OnPlayEveryoneNow(this, new RoutedEventArgs());
        }

        public void QuickStop()
        {
            OnStop(this, new RoutedEventArgs());
        }
    }
}
