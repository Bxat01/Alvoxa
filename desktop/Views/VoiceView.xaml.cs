using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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

        private EngineState _state = new EngineState();
        private string _guildId = "";
        private string _channelId = "";
        private string _channelName = "";
        private string _serverTerm = "";
        private string _channelTerm = "";
        private string _accountTerm = "";

        private bool _channelsBusy;
        private bool _membersBusy;
        private bool _loadedOnce;

        private bool _syncing;
        private System.Windows.Threading.DispatcherTimer _settle;
        private string _pendingSlider = "";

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
            _ready = true;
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
                PlayedColumn.Width = duration > 0.01
                    ? new GridLength(Math.Max(0.0, Math.Min(1.0, playback.Position / duration)), GridUnitType.Star)
                    : new GridLength(0, GridUnitType.Star);

                // The engine's own value wins unless the user is mid-drag, or
                // their slider would snap back under the cursor.
                if (_settle != null && !_settle.IsEnabled)
                {
                    if (_pendingSlider != "volume")
                    {
                        VolumeSlider.Value = playback.Volume * 100.0;
                    }
                    if (_pendingSlider != "boost")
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
                            ".  Pick who goes with the ticks, then Join.  Playback goes to " +
                            "the accounts that are playing.";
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
        /// Land on one channel, called from Mini Discord's voice panel so a
        /// click there is the same as walking here and picking it.
        /// </summary>
        public void Focus(string guildId, string guildName, string channelId, string channelName)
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

            _channelId = channelId;
            _channelName = channelName;
            foreach (var row in _channels)
            {
                row.Selected = row.Id == _channelId;
            }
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
            if (_guildId.Length == 0 || _channelsBusy)
            {
                return;
            }

            var account = AccountForGuild(_guildId);
            if (account == null)
            {
                InsideHint.Text = "No connected account is in that server, so its channels cannot be read.";
                return;
            }

            _channelsBusy = true;
            try
            {
                var reply = await App.Client.Send("chat.channels", Json.New(new object[]
                {
                    "id", account.Id,
                    "guild_id", _guildId,
                    "kinds", Ui.ToArrayList(new List<string> { "voice", "stage" })
                }));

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
                        var row = new ChannelRow(id, _guildId);
                        row.Name = Json.Get(map, "name");
                        row.Guild = _guildId;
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

                PaintChannels();
                InsideHint.Text = _channels.Count == 0
                    ? "This server has no voice channels this account can see."
                    : "Pick a voice channel to see who is in it.";
            }
            catch (EngineException ex)
            {
                InsideHint.Text = ex.Message;
            }
            catch (Exception ex)
            {
                InsideHint.Text = "Could not read the channels: " + ex.Message;
            }
            finally
            {
                _channelsBusy = false;
            }
        }

        private void PaintChannels()
        {
            foreach (var row in _channels)
            {
                row.Visible = Matches(row.Name, _channelTerm)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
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
            if (_channelId.Length == 0 || _membersBusy)
            {
                return;
            }

            _membersBusy = true;
            InsideTitle.Text = "Inside #" + (_channelName.Length > 0 ? _channelName : _channelId);
            InsideHint.Text = "Reading who is inside…";
            MemberList.Visibility = Visibility.Collapsed;

            try
            {
                var account = AccountForGuild(_guildId);
                var reply = await App.Client.Send("voice.members", Json.New(new object[]
                {
                    "id", account == null ? "" : account.Id,
                    "guild_id", _guildId,
                    "channel_id", _channelId
                }));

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
                InsideHint.Text = ex.Message;
            }
            catch (Exception ex)
            {
                InsideHint.Text = "Could not read who is inside: " + ex.Message;
            }
            finally
            {
                _membersBusy = false;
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
                row.FitInServer(_guildId.Length == 0 ? (bool?)null : InServer(account, _guildId));
                fresh.Add(row);
            }

            RowSync.Apply(_accounts, fresh, row => row.Id, delegate(VoiceAccountRow row, VoiceAccountRow other)
            {
                row.Detail = other.Detail;
                row.RefreshDot(other.Dot);
                row.FitInServer(_guildId.Length == 0 ? (bool?)null : InServerById(row.Id, _guildId));
            });

            PaintAccountFilter();
            PaintFitBox();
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
            var count = TickedIds().Length;
            Ui.Tell(count == 0
                ? "No account ticked - nothing would be sent."
                : count + " account" + (count == 1 ? "" : "s") + " ticked.");
        }

        private void OnAllAccounts(object sender, RoutedEventArgs e)
        {
            foreach (var row in _accounts)
            {
                row.Checked = true;
            }
            PaintFitBox();
        }

        private void OnNoAccounts(object sender, RoutedEventArgs e)
        {
            foreach (var row in _accounts)
            {
                row.Checked = false;
            }
            PaintFitBox();
        }

        // -- joining and leaving -----------------------------------------

        private async void OnJoin(object sender, RoutedEventArgs e)
        {
            if (_guildId.Length == 0 || _channelId.Length == 0)
            {
                Ui.Tell("Pick a server and a voice channel first.", true);
                return;
            }

            var ids = TickedIds();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account to send.", true);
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
                Ui.Tell(Json.Get(reply, "message", "Sending…"));
                LoadMembers();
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

            MuteAllButton.IsEnabled = inVoice > 0;
            DeafenAllButton.IsEnabled = inVoice > 0;
            MuteAllButton.Content = inVoice > 0 && muted == inVoice ? "Unmute all" : "Mute all";
            DeafenAllButton.Content = inVoice > 0 && deafened == inVoice ? "Undeafen all" : "Deafen all";

            BulkHint.Text = inVoice == 0
                ? "Bulk actions work on every account, not just the ticks."
                : inVoice + " in voice" +
                  (playing > 0 ? " · " + playing + " playing" : "") +
                  " · send all, move playing, all leave, mute or deafen everyone.";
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

        private void OnGoRouting(object sender, RoutedEventArgs e)
        {
            Ui.ShowPage("Routing");
            Ui.Tell("Tick the accounts, point each at a channel, then Send.");
        }

        private async Task StartPlayback(string[] ids)
        {
            if (_chosen.Length == 0)
            {
                Ui.Tell("Choose a file to play first.", true);
                return;
            }

            // No ids at all means "every account that is in a voice
            // channel", which is exactly what the engine does with an
            // empty list.
            var args = Json.New(new object[]
            {
                "path", _chosen,
                "volume", VolumeSlider.Value / 100.0,
                "boost", BoostSlider.Value / 100.0,
                "loop", LoopBox.IsChecked == true,
                "restart", true,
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
            // Loop is a property of the current stream, so it only takes
            // effect on the next play. Tell the engine now anyway so the
            // state line stays honest.
            await Ui.Run("playback.play", Json.New(new object[]
            {
                "path", _chosen,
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
            _pendingSlider = which;
            _settle.Stop();
            _settle.Start();
        }

        private async void OnSettle(object sender, EventArgs e)
        {
            _settle.Stop();
            var which = _pendingSlider;
            _pendingSlider = "";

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
    }
}
