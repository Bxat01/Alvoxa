using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// The shared server / voice-channel picker.
    ///
    /// Typing searches every channel the accounts can see, which is much
    /// quicker than scrolling a dropdown holding every channel of every
    /// server; with an empty box it is a plain two-column browse.
    /// </summary>
    public partial class ChannelPicker : UserControl
    {
        /// <summary>Raised when the user lands on a channel.</summary>
        public event EventHandler Picked;

        private readonly ObservableCollection<GuildRow> _guilds = new ObservableCollection<GuildRow>();
        private readonly ObservableCollection<ChannelRow> _channels = new ObservableCollection<ChannelRow>();
        private readonly List<GuildRef> _known = new List<GuildRef>();

        private System.Threading.Timer _debounce;
        private int _generation;
        private string _term = "";
        private EngineState _state;
        private string[] _focus = new string[0];

        public string SelectedGuildId { get; private set; }
        public string SelectedGuildName { get; private set; }
        public string SelectedChannelId { get; private set; }
        public string SelectedChannelName { get; private set; }

        public ChannelPicker()
        {
            InitializeComponent();
            SelectedGuildId = "";
            SelectedGuildName = "";
            SelectedChannelId = "";
            SelectedChannelName = "";

            Guilds.ItemsSource = _guilds;
            Channels.ItemsSource = _channels;
            Search.TextChanged += OnSearchChanged;
        }

        public bool HasChannel
        {
            get { return SelectedChannelId.Length > 0; }
        }

        public void ClearSelection()
        {
            SelectedChannelId = "";
            SelectedChannelName = "";
            Channels.SelectedIndex = -1;
            foreach (var row in _channels)
            {
                row.Selected = false;
            }
            UpdateEmpty();
        }

        /// <summary>Feed the server list from a state snapshot.</summary>
        public void Apply(EngineState state)
        {
            _state = state;
            _known.Clear();
            if (state != null)
            {
                _known.AddRange(state.Guilds);
            }
            RebuildGuilds();
        }

        /// <summary>
        /// The accounts the caller is placing.  When set, each server says how
        /// many of them are actually in it, so nobody assigns an account to a
        /// server it has never joined.
        /// </summary>
        public string[] Focus
        {
            get { return _focus; }
            set
            {
                var next = value ?? new string[0];
                if (next.Length == _focus.Length)
                {
                    var same = true;
                    for (var i = 0; i < next.Length; i++)
                    {
                        if (next[i] != _focus[i])
                        {
                            same = false;
                            break;
                        }
                    }
                    if (same)
                    {
                        return;
                    }
                }
                _focus = next;
                RebuildGuilds();
            }
        }

        private bool InGuild(AccountState account, string guildId)
        {
            foreach (var guild in account.Guilds)
            {
                if (guild.Id == guildId)
                {
                    return true;
                }
            }
            return false;
        }

        private int InGuildCount(string guildId)
        {
            if (_state == null)
            {
                return 0;
            }
            var count = 0;
            foreach (var id in _focus)
            {
                var account = _state.FindAccount(id);
                if (account != null && InGuild(account, guildId))
                {
                    count++;
                }
            }
            return count;
        }

        private string Fit(string guildId)
        {
            if (_focus.Length == 0 || _state == null)
            {
                return "";
            }
            var count = InGuildCount(guildId);
            if (count == 0)
            {
                return "none of the picked accounts are in it";
            }
            if (count == _focus.Length)
            {
                return _focus.Length == 1
                    ? "the picked account is in it"
                    : "all " + count + " picked accounts are in it";
            }
            return count + " of " + _focus.Length + " picked accounts are in it";
        }

        // -- server list -------------------------------------------------

        private void RebuildGuilds()
        {
            var fresh = new List<GuildRow>();
            foreach (var guild in _known)
            {
                if (_term.Length > 0 &&
                    guild.Name.IndexOf(_term, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }
                var row = new GuildRow(guild.Id);
                row.Name = guild.Name;
                row.Sub = Fit(guild.Id);
                row.Weak = _focus.Length > 0 && InGuildCount(guild.Id) == 0;
                fresh.Add(row);
            }
            RowSync.Apply(_guilds, fresh, row => row.Id, (current, next) => current.Absorb(next));
            UpdateEmpty();
        }

        private void GuildPicked(object sender, SelectionChangedEventArgs e)
        {
            var row = Guilds.SelectedItem as GuildRow;
            if (row == null)
            {
                return;
            }
            SelectedGuildId = row.Id;
            SelectedGuildName = row.Name;
            SelectedChannelId = "";
            SelectedChannelName = "";
            RefreshChannels();
            UpdateEmpty();
        }

        // -- channel list ------------------------------------------------

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            _term = Search.Text.Trim();
            RebuildGuilds();
            if (_debounce == null)
            {
                _debounce = new Timer(delegate { Dispatcher.BeginInvoke(new Action(RefreshChannels)); },
                                      null, Timeout.Infinite, Timeout.Infinite);
            }
            _debounce.Change(350, Timeout.Infinite);
        }

        private async void RefreshChannels()
        {
            var generation = ++_generation;
            try
            {
                object reply;
                if (_term.Length == 0)
                {
                    if (SelectedGuildId.Length == 0)
                    {
                        _channels.Clear();
                        UpdateEmpty();
                        return;
                    }
                    reply = await App.Client.Send("channels.voice",
                        Json.New(new object[] { "guild_id", SelectedGuildId }));
                }
                else
                {
                    reply = await App.Client.Send("channels.search",
                        Json.New(new object[]
                        {
                            "query", _term,
                            "guild_id", "",
                            "limit", 250
                        }));
                }

                if (generation != _generation)
                {
                    return;
                }
                SetChannels(Json.Arr(Json.Obj(reply), "channels"), _term.Length > 0);
            }
            catch (EngineException ex)
            {
                if (generation == _generation)
                {
                    ChannelHint.Text = ex.Message;
                    ChannelHint.Visibility = Visibility.Visible;
                    Channels.Visibility = Visibility.Collapsed;
                }
            }
            catch (Exception)
            {
                // a fresh state will come along and sort the list out
            }
        }

        private void SetChannels(List<object> items, bool showServer)
        {
            var fresh = new List<ChannelRow>();
            if (items != null)
            {
                foreach (var raw in items)
                {
                    var map = Json.Obj(raw);
                    if (map == null)
                    {
                        continue;
                    }
                    var id = Json.Get(map, "channel_id", Json.Get(map, "id"));
                    if (id.Length == 0)
                    {
                        continue;
                    }
                    var row = new ChannelRow(id, Json.Get(map, "guild_id", SelectedGuildId));
                    row.Name = Json.Get(map, "channel_name", Json.Get(map, "name"));
                    row.Guild = showServer ? Json.Get(map, "guild_name") : "";
                    row.Sub = Occupancy(map) + row.Guild;
                    row.Selected = id == SelectedChannelId;
                    fresh.Add(row);
                }
            }
            RowSync.Apply(_channels, fresh, row => row.Id, (current, next) => current.Absorb(next));
            UpdateEmpty();
        }

        private static string Occupancy(Dictionary<string, object> map)
        {
            var members = Json.GetInt(map, "members");
            var limit = Json.GetInt(map, "limit");
            if (limit > 0)
            {
                return members + " / " + limit + " here";
            }
            return members > 0 ? members + " here" : "empty";
        }

        private void ChannelPicked(object sender, SelectionChangedEventArgs e)
        {
            var row = Channels.SelectedItem as ChannelRow;
            if (row == null)
            {
                return;
            }

            foreach (var other in _channels)
            {
                other.Selected = ReferenceEquals(other, row);
            }

            SelectedChannelId = row.Id;
            SelectedChannelName = row.Name;

            if (row.GuildId != SelectedGuildId)
            {
                SelectedGuildId = row.GuildId;
                SelectedGuildName = row.Guild;
            }

            var handler = Picked;
            if (handler != null)
            {
                handler(this, EventArgs.Empty);
            }
            UpdateEmpty();
        }

        private void UpdateEmpty()
        {
            GuildEmpty.Visibility = _guilds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var nothing = _channels.Count == 0;
            Channels.Visibility = nothing ? Visibility.Collapsed : Visibility.Visible;
            if (nothing)
            {
                ChannelHint.Text = SelectedGuildId.Length == 0
                    ? "Pick a server on the left."
                    : "No voice channels here.";
                ChannelHint.Visibility = Visibility.Visible;
            }
            else
            {
                ChannelHint.Visibility = Visibility.Collapsed;
            }
        }
    }
}
