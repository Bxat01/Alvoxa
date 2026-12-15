using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// Mass Move: put every ticked account into the same voice channel.
    ///
    /// This is the "everyone to one room" action.  The accounts are moved one
    /// after another with a gap between them: ten joins landing in the same
    /// second look like a raid to Discord and to the people already in the
    /// room, and the gateway can only hand out so many voice servers at once.
    ///
    /// The page is drawn like Routing - header, toolbar, side rail and a
    /// blueprint board - because both pages answer the same kind of question:
    /// "where should these accounts be?".  Ghost mode deliberately lives on
    /// the Voice page instead; it is a presence switch, not a move.
    /// </summary>
    public partial class MassMoveView : UserControl, IPage
    {
        private sealed class ChannelPick
        {
            public string Id { get; set; }
            public string Name { get; set; }
        }

        private readonly List<GuildTileRow> _servers = new List<GuildTileRow>();
        private EngineState _state = new EngineState();
        private int _channelLoadGeneration;
        private bool _paintingServers;
        private bool _loadingOnce;

        public MassMoveView()
        {
            InitializeComponent();
            Picker.SelectionChanged += delegate { PaintStatus(); };
            Picker.SetEmptyWording("Add an account first; the launcher opens the Accounts page.");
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
            PaintServers();

            if (!_loadingOnce && Picker.CheckedIds().Count == 0)
            {
                // Open with everyone connected ticked: "move all" is the usual
                // request, and unticking a few is quicker than ticking thirty.
                var connected = state.Accounts
                    .Where(account => account.LoggedIn)
                    .Select(account => account.Id)
                    .ToList();
                if (connected.Count > 0)
                {
                    _loadingOnce = true;
                    Picker.SetTicked(connected);
                }
            }

            PaintStatus();
        }

        private void PaintServers()
        {
            var fresh = new List<GuildTileRow>();
            var seen = new HashSet<string>();
            foreach (var guild in _state.Guilds)
            {
                if (guild == null || guild.Id.Length == 0 || !seen.Add(guild.Id))
                {
                    continue;
                }
                fresh.Add(new GuildTileRow(guild.Id, guild.Name) { Icon = guild.Icon });
            }
            fresh.Sort((a, b) => string.Compare(a.Name, b.Name,
                                                StringComparison.OrdinalIgnoreCase));

            var signature = string.Join("|", fresh.Select(row => row.Id + ":" + row.Name));
            var current = string.Join("|", _servers.Select(row => row.Id + ":" + row.Name));
            if (signature == current)
            {
                return;
            }

            var picked = ServerBox.SelectedItem as GuildTileRow;
            var pickedId = picked == null ? "" : picked.Id;
            _servers.Clear();
            _servers.AddRange(fresh);

            _paintingServers = true;
            ServerBox.ItemsSource = _servers;
            ServerBox.SelectedItem = pickedId.Length == 0
                ? null
                : _servers.FirstOrDefault(row => row.Id == pickedId);
            if (ServerBox.SelectedItem == null && _servers.Count > 0)
            {
                // Prefer a server the ticked accounts are already in, so the
                // channel list usually has something useful in it.
                GuildTileRow preferred = null;
                foreach (var account in _state.Accounts)
                {
                    if (!Picker.CheckedIds().Contains(account.Id) ||
                        !account.InVoice)
                    {
                        continue;
                    }
                    preferred = _servers.FirstOrDefault(row =>
                        row.Id == account.VoiceGuildId);
                    if (preferred != null)
                    {
                        break;
                    }
                }
                ServerBox.SelectedItem = preferred ?? _servers[0];
            }
            _paintingServers = false;
            var ignored = LoadChannels();
        }

        private void OnServerChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_paintingServers)
            {
                var ignored = LoadChannels();
            }
        }

        private async Task LoadChannels()
        {
            var server = ServerBox.SelectedItem as GuildTileRow;
            var generation = ++_channelLoadGeneration;
            var selected = ChannelBox.SelectedItem as ChannelPick;
            var selectedId = selected == null ? "" : selected.Id;
            ChannelBox.ItemsSource = null;
            ChannelBox.IsEnabled = false;

            if (server == null)
            {
                ChannelStatus.Text = "Choose a server to load its voice channels.";
                return;
            }

            ChannelStatus.Text = "Loading voice channels…";
            // No acc_id: the channel list is gathered from every connected
            // account, so a channel that is only visible to one of the ticked
            // accounts still appears. Trying to join it is what reports a
            // permission problem for the rest.
            var args = Json.New(new object[] { "guild_id", server.Id });
            var reply = await Ui.Run("channels.voice", args,
                                     "could not read the voice channels");
            if (generation != _channelLoadGeneration ||
                !ReferenceEquals(ServerBox.SelectedItem, server))
            {
                return;
            }
            if (reply == null)
            {
                ChannelStatus.Text = "Could not load channels. Check the connected accounts.";
                return;
            }

            var rows = new List<ChannelPick>();
            var items = Json.Arr(reply, "channels");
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
                    rows.Add(new ChannelPick
                    {
                        Id = id,
                        Name = "#" + Json.Get(map, "name")
                    });
                }
            }

            ChannelBox.ItemsSource = rows;
            ChannelBox.IsEnabled = true;
            var previous = rows.FirstOrDefault(row => row.Id == selectedId);
            if (previous != null)
            {
                ChannelBox.SelectedItem = previous;
            }
            else if (rows.Count > 0)
            {
                ChannelBox.SelectedIndex = 0;
            }
            ChannelStatus.Text = rows.Count == 0
                ? "No voice channels in this server, or none of the connected accounts can see them."
                : rows.Count + (rows.Count == 1 ? " voice channel" : " voice channels");
            PaintStatus();
        }

        // -- actions -----------------------------------------------------

        private async void OnMove(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account first.", true);
                return;
            }
            var server = ServerBox.SelectedItem as GuildTileRow;
            var channel = ChannelBox.SelectedItem as ChannelPick;
            if (server == null || channel == null)
            {
                Ui.Tell("Pick a server and a voice channel first.", true);
                return;
            }

            MoveButton.IsEnabled = false;
            StatusText.Text = "Moving " + ids.Length +
                              (ids.Length == 1 ? " account…" : " accounts…");
            try
            {
                await Ui.Run("voice.moveAll", Json.New(new object[]
                {
                    "ids", Ui.ToArrayList(ids),
                    "guild_id", server.Id,
                    "channel_id", channel.Id,
                    "delay", DelaySlider.Value
                }), "could not start the mass move");
                StatusText.Text = "Moving " + ids.Length +
                                  (ids.Length == 1 ? " account to " : " accounts to ") +
                                  channel.Name +
                                  (DelaySlider.Value < 0.05
                                       ? " all at once."
                                       : ", one every " + DelayLabel.Text + ".");
            }
            finally
            {
                MoveButton.IsEnabled = true;
            }
        }

        private async void OnLeave(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account first.", true);
                return;
            }

            LeaveButton.IsEnabled = false;
            StatusText.Text = "Disconnecting " + ids.Length +
                              (ids.Length == 1 ? " account from voice…" :
                                                 " accounts from voice…");
            try
            {
                var reply = await Ui.Run("voice.leave", Json.New(new object[]
                {
                    "ids", Ui.ToArrayList(ids)
                }), "could not leave voice");
                if (reply != null)
                {
                    StatusText.Text = "Left voice for " + ids.Length +
                                      (ids.Length == 1 ? " account." : " accounts.");
                }
            }
            finally
            {
                LeaveButton.IsEnabled = true;
            }
        }

        private void OnTickConnected(object sender, RoutedEventArgs e)
        {
            Picker.SetTicked(_state.Accounts
                .Where(account => account.LoggedIn)
                .Select(account => account.Id));
        }

        private void OnTickNone(object sender, RoutedEventArgs e)
        {
            Picker.SetTicked(new string[0]);
        }

        private void OnDelayChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (DelayLabel == null)
            {
                return;
            }
            DelayLabel.Text = e.NewValue < 0.05
                ? "together"
                : e.NewValue.ToString("0.0") + " s";
        }

        private void PaintStatus()
        {
            var picked = Picker.CheckedIds();
            var count = picked.Count;
            AccountHint.Text = count == 0
                ? "Tick the accounts that should move."
                : count + (count == 1 ? " account ticked." : " accounts ticked.");

            var server = ServerBox == null ? null : ServerBox.SelectedItem as GuildTileRow;
            var channel = ChannelBox == null ? null : ChannelBox.SelectedItem as ChannelPick;

            BoardCountText.Text = count == 0
                ? "0 accounts"
                : count + (count == 1 ? " account" : " accounts");

            if (count == 0)
            {
                BoardSourceHint.Text = "Tick accounts in the rail on the left.";
            }
            else
            {
                var names = picked
                    .Select(id => _state.FindAccount(id))
                    .Where(account => account != null && account.Name.Length > 0)
                    .Select(account => account.Name)
                    .ToList();
                BoardSourceHint.Text = names.Count == 0
                    ? "Ready to move."
                    : string.Join(", ", names.Take(3).ToArray()) +
                      (names.Count > 3 ? " +" + (names.Count - 3) : "");
            }

            BoardTargetText.Text = channel == null ? "No channel yet" : channel.Name;
            BoardGapText.Text = channel == null
                ? "Choose a server and a channel above."
                : (DelaySlider.Value < 0.05
                       ? "All at once."
                       : "One every " + DelayLabel.Text + ".") +
                  (server == null ? "" : "  ·  " + server.Name);

            RunText.Text = count == 0 ? "idle" : count + " ready";
            RunDot.Background = Theme.Brush(count == 0 ? "Text3" : "Ok");
        }
    }
}
