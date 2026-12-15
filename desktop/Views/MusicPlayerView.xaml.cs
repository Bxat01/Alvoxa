using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Alvoxa
{
    /// <summary>
    /// The shared player: pick accounts, a server, a voice channel and a
    /// source (a file on this PC or a direct media link), press Play.
    ///
    /// "Music by account" is the other page: there every account has its own
    /// permanent track.  This one is for "play this, here, now", with a
    /// remembered default and a short history so the same thing is one click
    /// away next time.
    /// </summary>
    public partial class MusicPlayerView : UserControl, IPage
    {
        private EngineState _state;
        private bool _paintingServers;
        private bool _busy;
        private bool _wasPlaying;
        private bool _userSelectedAccounts;
        private bool _userSelectedServer;
        private bool _settingAccountSelection;
        private bool _settingServerSelection;
        private bool _settingLoop;

        // Library tabs and the profile currently open inside them.
        private string _libraryTab = "tracks";
        private string _profileKind = "";
        private string _profileName = "";
        private string _libraryMetadataSource = "";
        private string _libraryMetadataSignature = "";

        /// <summary>One artist, album or playlist in the library: a name, a
        /// cover grabbed from the first track, and the sources it contains.</summary>
        private sealed class LibraryGroup
        {
            public string Kind = "";
            public string Name = "";
            public string Cover = "";
            public readonly List<string> Sources = new List<string>();
        }
        private int _channelLoadGeneration;
        private int _playAttempt;
        private string _serverSignature = "";
        private string _activeSource = "";
        private string _libraryCurrentSource = "";
        private string _coverUrl = "";
        private string _preferredVoiceChannelId = "";
        private string _alignedVoiceTarget = "";
        private string _defaultServer = "";
        private string _defaultChannel = "";
        private readonly MediaPlayer _preview = new MediaPlayer();
        private System.Windows.Threading.DispatcherTimer _seekTimer;
        private bool _syncingSeek;

        private const string HistoryKey = "music_history";
        private const string FavoritesKey = "music_favorites";
        private const string MetadataKey = "music_metadata";

        public MusicPlayerView()
        {
            InitializeComponent();
            Picker.SelectionChanged += OnAccountsSelectionChanged;
            _seekTimer = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _seekTimer.Tick += async delegate
            {
                _seekTimer.Stop();
                if (_state == null || _state.Playback == null ||
                    _state.Playback.Duration <= 0.0)
                {
                    return;
                }
                await Ui.Run("playback.seek", Json.New(new object[]
                {
                    "position", SeekSlider.Value
                }), "could not seek");
            };
            LoadHistory();
            RestoreDefault();
            ApplyLibraryVisibility();
        }
        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            if (!_userSelectedAccounts && state.Accounts.Count > 0)
            {
                _settingAccountSelection = true;
                Picker.SelectPreferredVoiceAccount(true);
                _settingAccountSelection = false;
            }
            PaintServers();
            AlignTargetToSelectedAccount(false);
            PaintPlayback();
        }

        private async void OnAccountsSelectionChanged()
        {
            if (_settingAccountSelection)
            {
                return;
            }
            _userSelectedAccounts = true;
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 1 && _state != null)
            {
                var account = _state.FindAccount(ids[0]);
                if (account != null && account.InVoice)
                {
                    AlignTargetToSelectedAccount(true);
                    return;
                }
            }
            await LoadChannels();
        }

        private void AlignTargetToSelectedAccount(bool refreshChannels)
        {
            if (_state == null || Picker.CheckedIdArray().Length != 1)
            {
                return;
            }
            var account = _state.FindAccount(Picker.SelectedId);
            if (account == null || !account.InVoice)
            {
                return;
            }
            var target = account.Id + "|" + account.VoiceGuildId + "|" +
                         account.VoiceChannelId;
            if (!refreshChannels && target == _alignedVoiceTarget)
            {
                return;
            }
            _alignedVoiceTarget = target;

            var servers = ServerBox.ItemsSource as IEnumerable<GuildTileRow>;
            var matchingServer = servers == null
                ? null
                : servers.FirstOrDefault(row => row.Id == account.VoiceGuildId);
            var selectedServer = ServerBox.SelectedItem as GuildTileRow;
            if (matchingServer == null ||
                (_userSelectedServer && selectedServer != matchingServer))
            {
                _preferredVoiceChannelId = "";
                if (refreshChannels)
                {
                    var ignored = LoadChannels();
                }
                return;
            }

            _preferredVoiceChannelId = account.VoiceChannelId;
            if (!_userSelectedServer && matchingServer != null &&
                !ReferenceEquals(ServerBox.SelectedItem, matchingServer))
            {
                _settingServerSelection = true;
                ServerBox.SelectedItem = matchingServer;
                _settingServerSelection = false;
                return;
            }

            var selectedChannel = ChannelBox.SelectedItem as ChannelPick;
            if (refreshChannels || selectedChannel == null ||
                selectedChannel.Id != account.VoiceChannelId)
            {
                var ignored = LoadChannels();
            }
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
            if (signature == _serverSignature)
            {
                return;
            }
            _serverSignature = signature;
            var picked = ServerBox.SelectedItem as GuildTileRow;
            var pickedId = picked == null ? "" : picked.Id;
            _paintingServers = true;
            ServerBox.ItemsSource = fresh;
            if (pickedId.Length > 0)
            {
                ServerBox.SelectedItem = fresh.FirstOrDefault(row => row.Id == pickedId);
            }
            if (ServerBox.SelectedItem == null && fresh.Count > 0)
            {
                var selected = _state.FindAccount(Picker.SelectedId);
                var preferred = selected != null && selected.InVoice
                    ? fresh.FirstOrDefault(row => row.Id == selected.VoiceGuildId)
                    : null;
                if (preferred == null)
                {
                    preferred = fresh.FirstOrDefault(row => row.Id == _defaultServer);
                }
                ServerBox.SelectedItem = preferred ?? fresh[0];
            }
            _paintingServers = false;
            var ignored = LoadChannels();
        }

        private async void OnServerChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_paintingServers)
            {
                if (!_settingServerSelection)
                {
                    _userSelectedServer = true;
                    _preferredVoiceChannelId = "";
                }
                await LoadChannels();
            }
        }

        private async Task LoadChannels()
        {
            var server = ServerBox.SelectedItem as GuildTileRow;
            var generation = ++_channelLoadGeneration;
            var selectedChannel = ChannelBox.SelectedItem as ChannelPick;
            var selectedChannelId = selectedChannel == null ? "" : selectedChannel.Id;
            ChannelBox.ItemsSource = null;
            ChannelBox.IsEnabled = false;
            if (server == null)
            {
                ChannelStatus.Text = "Choose a server to load its voice channels.";
                return;
            }
            var ids = Picker.CheckedIdArray();
            ChannelStatus.Text = ids.Length == 0
                ? "Loading voice channels…"
                : "Loading channels for " + AccountName(ids[0]) + "…";
            var args = Json.New(new object[] { "guild_id", server.Id });
            var reply = await Ui.Run("channels.voice", args,
                                     "could not read the voice channels");
            if (generation != _channelLoadGeneration ||
                !ReferenceEquals(ServerBox.SelectedItem, server) ||
                !Picker.CheckedIdArray().SequenceEqual(ids))
            {
                return;
            }
            if (reply == null)
            {
                ChannelStatus.Text = "Could not load channels. Check the selected account's connection.";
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
                    rows.Add(new ChannelPick
                    {
                        Id = Json.Get(map, "id"),
                        Name = "#" + Json.Get(map, "name")
                    });
                }
            }
            ChannelBox.ItemsSource = rows;
            var previous = rows.FirstOrDefault(row =>
                row.Id == _preferredVoiceChannelId);
            if (previous != null)
            {
                _preferredVoiceChannelId = "";
            }
            if (previous == null)
            {
                previous = rows.FirstOrDefault(row => row.Id == selectedChannelId);
            }
            if (previous == null && selectedChannelId.Length == 0)
            {
                foreach (var id in ids)
                {
                    var account = _state == null ? null : _state.FindAccount(id);
                    if (account == null || !account.InVoice ||
                        account.VoiceGuildId != server.Id)
                    {
                        continue;
                    }
                    previous = rows.FirstOrDefault(row =>
                        row.Id == account.VoiceChannelId);
                    if (previous != null)
                    {
                        break;
                    }
                }
                if (previous == null)
                {
                    previous = rows.FirstOrDefault(row => row.Id == _defaultChannel);
                }
            }
            if (previous != null)
            {
                ChannelBox.SelectedItem = previous;
            }
            else if (rows.Count > 0)
            {
                ChannelBox.SelectedIndex = 0;
            }
            ChannelBox.IsEnabled = rows.Count > 0;
            ChannelStatus.Text = rows.Count == 0
                ? "No voice channels are visible in this server."
                : rows.Count + " voice channel" + (rows.Count == 1 ? "" : "s") + " available.";
        }

        private string AccountName(string id)
        {
            var account = _state == null ? null : _state.FindAccount(id);
            return account == null ? "selected account" : account.Name;
        }

        private sealed class ChannelPick
        {
            public string Id { get; set; }
            public string Name { get; set; }
        }

        // -- playing -----------------------------------------------------

        private async void OnPlay(object sender, RoutedEventArgs e)
        {
            await PlaySourceAsync(SourceBox.Text.Trim());
        }

        private async Task PlaySourceAsync(string source)
        {
            if (_busy)
            {
                return;
            }
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account first.", true);
                return;
            }
            if (source.Length == 0)
            {
                Ui.Tell("Pick a file or paste a link first.", true);
                return;
            }
            var server = ServerBox.SelectedItem as GuildTileRow;
            if (server == null)
            {
                Ui.Tell("Choose a server first.", true);
                return;
            }
            var channel = ChannelBox.SelectedItem as ChannelPick;
            if (channel == null || channel.Id.Length == 0)
            {
                Ui.Tell("Choose a voice channel first.", true);
                return;
            }
            var selectedAccounts = ids.Select(id =>
                    _state == null ? null : _state.FindAccount(id))
                .ToList();
            if (selectedAccounts.Any(account => account == null ||
                !account.Guilds.Any(guild => guild.Id == server.Id)))
            {
                var names = string.Join(", ", selectedAccounts
                    .Where(account => account == null ||
                        !account.Guilds.Any(guild => guild.Id == server.Id))
                    .Select(account => account == null
                        ? "a selected account"
                        : account.Name));
                Ui.Tell(names + " cannot access the selected server. " +
                        "Choose accounts that are members of that server.", true);
                return;
            }

            _busy = true;
            var attempt = ++_playAttempt;
            PlayButton.IsEnabled = false;
            PlayButton.Content = "Preparing…";
            LoadProgress.Visibility = Visibility.Visible;
            PlaybackStatus.Text = "Joining #" + channel.Name.TrimStart('#') + "…";
            var toJoin = ids.Where(id =>
            {
                var account = _state == null ? null : _state.FindAccount(id);
                return account == null || !account.InVoice ||
                       account.VoiceGuildId != server.Id ||
                       account.VoiceChannelId != channel.Id;
            }).ToArray();
            if (toJoin.Length > 0)
            {
                var joined = await Ui.Run("voice.join",
                                          Json.New(new object[]
                                          {
                                              "ids", Ui.ToArrayList(toJoin),
                                              "guild_id", server.Id,
                                              "channel_id", channel.Id,
                                              "auto_rejoin", true
                                          }), "could not join the selected voice channel");
                if (attempt != _playAttempt || joined == null)
                {
                    FinishPlayAttempt();
                    return;
                }
            }
            var voiceReady = await WaitForVoiceAsync(ids, server.Id, channel.Id, attempt);
            if (attempt != _playAttempt)
            {
                FinishPlayAttempt();
                return;
            }
            if (!voiceReady)
            {
                FinishPlayAttempt();
                Ui.Tell("The selected accounts did not reach that voice channel. Check their connection and permissions.", true);
                return;
            }

            var playlist = IsPlaylistLink(source);
            PlaybackStatus.Text = playlist
                ? "Preparing the full playlist…"
                : "Preparing " + Shorten(source) + "…";
            var args = playlist
                ? Json.New(new object[]
                  {
                      "ids", Ui.ToArrayList(ids),
                      "url", source,
                      "volume", _state == null ? 1.0 : _state.Playback.Volume,
                      "boost", _state == null ? 1.0 : _state.Playback.Boost,
                      "loop", LoopBox.IsChecked == true
                  })
                : Json.New(new object[]
                  {
                      "ids", Ui.ToArrayList(ids),
                      "path", source,
                      "volume", _state == null ? 1.0 : _state.Playback.Volume,
                      "boost", _state == null ? 1.0 : _state.Playback.Boost,
                      "loop", LoopBox.IsChecked == true,
                      "restart", true,
                      "one_per_channel", true
                  });
            var reply = await Ui.Run(playlist ? "playback.playlist" : "playback.play",
                                     args, "could not start the music");
            if (reply == null)
            {
                FinishPlayAttempt();
                return;
            }
            _activeSource = source;
            var started = await WaitForPlaybackAsync(ids, attempt, playlist);
            if (attempt != _playAttempt)
            {
                return;
            }
            FinishPlayAttempt();
            if (started)
            {
                PaintPlayback();
                PlaybackStatus.ToolTip = source;
                Hint.Text = playlist ? "Playlist started." : "Track started.";
                AddHistory(source);
            }
            else if (_state != null && _state.Playback.PlaylistStatus == "error")
            {
                PlaybackStatus.Text = _state.Playback.PlaylistError;
                Ui.Tell(_state.Playback.PlaylistError, true);
            }
            else if (!PlaybackStatus.Text.StartsWith("Play:",
                          StringComparison.OrdinalIgnoreCase))
            {
                PlaybackStatus.Text = "Still preparing. A large link can take a while; check the status here.";
            }
        }

        private async void OnStop(object sender, RoutedEventArgs e)
        {
            _playAttempt++;
            FinishPlayAttempt();
            var reply = await Ui.Run("playback.stop", Json.New(new object[0]),
                                     "could not stop the music");
            if (reply != null)
            {
                Hint.Text = "Stopped.";
                PlaybackStatus.Text = "Playback stopped.";
            }
        }

        /// <summary>The middle transport button: stop when something is
        /// running, otherwise play the source that is typed in.</summary>
        private async void OnPlayStop(object sender, RoutedEventArgs e)
        {
            var playing = _state != null && _state.Playback != null &&
                          (_state.Playback.Playing > 0 || _state.Playback.Running);
            if (playing)
            {
                OnStop(sender, e);
                return;
            }
            await PlaySourceAsync((SourceBox.Text ?? "").Trim());
        }

        private async void OnPrevious(object sender, RoutedEventArgs e)
        {
            await Skip(-1);
        }

        private async void OnNext(object sender, RoutedEventArgs e)
        {
            await Skip(1);
        }

        /// <summary>
        /// Walk the library (favorites, then recent) without needing a new
        /// engine command.  The engine plays one source at a time, so the
        /// desktop moves to the adjacent entry and starts it the same way
        /// the Play button does.
        /// </summary>
        private async Task Skip(int direction)
        {
            var sources = AllLibrarySources();
            if (sources.Count == 0)
            {
                Ui.Tell("Nothing in the library yet. Play a track once, then next and previous can walk it.",
                        true);
                return;
            }

            var current = _state != null && _state.Playback != null &&
                          _state.Playback.Path.Length > 0
                ? _state.Playback.Path
                : (SourceBox.Text ?? "").Trim();
            var index = sources.FindIndex(item => string.Equals(
                item, current, StringComparison.OrdinalIgnoreCase));
            var next = index < 0
                ? (direction > 0 ? 0 : sources.Count - 1)
                : (index + direction + sources.Count) % sources.Count;

            var source = sources[next];
            SourceBox.Text = source;
            Hint.Text = direction > 0 ? "Next track." : "Previous track.";
            await PlaySourceAsync(source);
        }

        /// <summary>Seek while dragging, then send one command once the
        /// pointer settles.  Firing on every pixel would flood the engine.</summary>
        private void OnSeekMoved(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_syncingSeek)
            {
                return;
            }
            if (SeekElapsed != null)
            {
                SeekElapsed.Text = Clock(e.NewValue);
            }
            if (_seekTimer == null)
            {
                return;
            }
            _seekTimer.Stop();
            _seekTimer.Start();
        }

        private static string Clock(double seconds)
        {
            if (seconds < 0.0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
            {
                seconds = 0.0;
            }
            var span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1.0
                ? string.Format("{0}:{1:00}:{2:00}", (int)span.TotalHours,
                                span.Minutes, span.Seconds)
                : string.Format("{0}:{1:00}", span.Minutes, span.Seconds);
        }

        private async Task<bool> WaitForVoiceAsync(string[] ids, string guildId,
                                                    string channelId, int attempt)
        {
            for (var i = 0; i < 60 && attempt == _playAttempt; i++)
            {
                if (_state != null && ids.All(id =>
                {
                    var account = _state.FindAccount(id);
                    return account != null && account.InVoice &&
                           account.VoiceGuildId == guildId &&
                           account.VoiceChannelId == channelId;
                }))
                {
                    return true;
                }
                PlaybackStatus.Text = "Waiting for selected accounts to join voice…";
                await Task.Delay(500);
            }
            return false;
        }

        private async Task<bool> WaitForPlaybackAsync(string[] ids, int attempt,
                                                       bool playlist)
        {
            while (attempt == _playAttempt)
            {
                var playback = _state == null ? null : _state.Playback;
                var started = _state != null && ids.Any(id =>
                {
                    var account = _state.FindAccount(id);
                    return account != null && account.Playing;
                });
                if (started)
                {
                    return true;
                }
                if (playlist && playback != null)
                {
                    if (playback.PlaylistStatus == "error")
                    {
                        return false;
                    }
                    if (playback.PlaylistStatus == "downloading")
                    {
                        var count = playback.PlaylistCount > 0
                            ? " (" + playback.PlaylistDownloaded + "/" + playback.PlaylistCount + ")"
                            : "";
                        PlaybackStatus.Text = "Downloading " + playback.PlaylistCurrent + count;
                    }
                    else if (playback.PlaylistStatus == "preparing")
                    {
                        PlaybackStatus.Text = playback.PlaylistCurrent.Length == 0
                            ? "Reading playlist…"
                            : playback.PlaylistCurrent;
                    }
                    else if (playback.PlaylistStatus == "starting")
                    {
                        PlaybackStatus.Text = "Starting " + playback.PlaylistCount + " tracks…";
                    }
                }
                else
                {
                    var failed = _state == null ? new List<AccountState>() :
                        ids.Select(id => _state.FindAccount(id))
                           .Where(account => account != null).ToList();
                    if (failed.Count > 0 &&
                        failed.All(account => !string.IsNullOrEmpty(account.Error) &&
                            account.Error.StartsWith("Play:",
                                StringComparison.OrdinalIgnoreCase)))
                    {
                        PlaybackStatus.Text = failed[0].Error;
                        Ui.Tell(failed[0].Error, true);
                        return false;
                    }
                    PlaybackStatus.Text = "Loading audio…";
                }
                await Task.Delay(500);
            }
            return false;
        }

        private void FinishPlayAttempt()
        {
            _busy = false;
            PlayButton.IsEnabled = true;
            PlayButton.Content = "▶  Play here";
            LoadProgress.Visibility = Visibility.Collapsed;
        }

        private void PaintPlayback()
        {
            if (_busy || _state == null || _state.Playback == null)
            {
                return;
            }
            var playback = _state.Playback;
            var playingSource = playback.Playing > 0
                ? (playback.PlaylistStatus == "playing" &&
                   playback.PlaylistUrl.Length > 0
                    ? playback.PlaylistUrl
                    : playback.Path)
                : "";
            if (!string.Equals(_libraryCurrentSource, playingSource,
                               StringComparison.OrdinalIgnoreCase))
            {
                _libraryCurrentSource = playingSource;
                PaintLibrary();
            }

            // The engine resolves the artist, album and cover a moment after
            // playback starts.  AddHistory saved the entry when Play was
            // pressed, so without this second write a link's entry would stay
            // anonymous and never appear under Artists or Albums.
            var metadataSignature = string.Join("\u001f", new[]
            {
                playback.Name ?? "",
                playback.Thumbnail ?? "",
                playback.Artist ?? "",
                playback.Album ?? ""
            });
            if (playingSource.Length > 0 && playback.Playing > 0 &&
                (metadataSignature != _libraryMetadataSignature ||
                 !string.Equals(playingSource, _libraryMetadataSource,
                                StringComparison.OrdinalIgnoreCase)))
            {
                _libraryMetadataSource = playingSource;
                _libraryMetadataSignature = metadataSignature;
                SaveMetadata(playingSource);
                PaintLibrary();
            }
            SetCover(playback.Thumbnail);

            // The now-playing card is deliberately sparse: cover, song, artist.
            var title = string.IsNullOrEmpty(playback.Name)
                ? (playback.PlaylistStatus == "playing" &&
                   playback.PlaylistTitle.Length > 0
                    ? playback.PlaylistTitle
                    : Shorten(_activeSource))
                : playback.Name;
            NowTitle.Text = title.Length == 0 ? "Nothing playing" : title;
            NowTitle.ToolTip = _activeSource.Length == 0 ? title : _activeSource;

            var artist = (playback.Artist ?? "").Trim();
            if (artist.Length == 0)
            {
                artist = (playback.Album ?? "").Trim();
            }
            if (artist.Length == 0 && playback.PlaylistStatus == "playing")
            {
                artist = "Playlist · " + playback.PlaylistCount + " tracks";
            }
            NowArtist.Text = artist.Length == 0 ? "Unknown artist" : artist;
            NowArtist.ToolTip = artist.Length == 0 ? null : artist;

            // Spotify-style transport: keep the seek bar honest while the
            // engine reports its position, but never fight a drag.
            var duration = Math.Max(0.0, playback.Duration);
            var position = Math.Max(0.0, Math.Min(playback.Position, duration));
            var seekIdle = _seekTimer == null || !_seekTimer.IsEnabled;
            _syncingSeek = true;
            try
            {
                SeekSlider.IsEnabled = duration > 0.0;
                if (seekIdle)
                {
                    SeekSlider.Maximum = duration;
                    SeekSlider.Value = position;
                    SeekElapsed.Text = Clock(position);
                }
                SeekTotal.Text = Clock(duration);
            }
            finally
            {
                _syncingSeek = false;
            }

            var active = playback.Playing > 0 || playback.Running;
            PlayStopButton.Content = active ? "\uE769" : "\uE768";
            PlayStopButton.ToolTip = active
                ? "Stop every account"
                : "Play the selected source";
            var transportCount = AllLibrarySources().Count;
            PreviousButton.IsEnabled = transportCount > 1;
            NextButton.IsEnabled = transportCount > 1;

            if (playback.PlaylistStatus == "playing")
            {
                PlaybackStatus.Text = "Playing playlist: " + playback.PlaylistTitle +
                    " (" + playback.PlaylistCount + " tracks)" +
                    (playback.PlaylistLoop ? " · looping" : "");
                PlaybackStatus.ToolTip = playback.PlaylistTitle + " — " + _activeSource;
            }
            else if (playback.PlaylistStatus == "completed")
            {
                PlaybackStatus.Text = "Playlist finished: " + playback.PlaylistTitle;
            }
            else if (playback.PlaylistStatus == "stopped")
            {
                PlaybackStatus.Text = "Playlist stopped.";
            }
            else if (playback.PlaylistStatus == "error")
            {
                PlaybackStatus.Text = playback.PlaylistError;
            }
            else if (playback.PlaylistStatus == "downloading")
            {
                var count = playback.PlaylistCount > 0
                    ? " (" + playback.PlaylistDownloaded + "/" + playback.PlaylistCount + ")"
                    : "";
                PlaybackStatus.Text = "Downloading " + playback.PlaylistCurrent + count;
            }
            else if (playback.PlaylistStatus == "preparing" ||
                     playback.PlaylistStatus == "starting")
            {
                PlaybackStatus.Text = string.IsNullOrEmpty(playback.PlaylistCurrent)
                    ? "Preparing playlist…"
                    : playback.PlaylistCurrent;
            }
            else if (playback.Playing > 0)
            {
                _wasPlaying = true;
                var playingTitle = string.IsNullOrEmpty(playback.Name)
                    ? Shorten(_activeSource)
                    : playback.Name;
                PlaybackStatus.Text = (_activeSource.Length == 0
                    ? "Music playing"
                    : "Playing " + playingTitle) +
                    " · " + playback.Playing + " account(s)" +
                    (playback.Loop ? " · looping" : "");
                PlaybackStatus.ToolTip = _activeSource;
            }
            else if (_wasPlaying)
            {
                _wasPlaying = false;
                PlaybackStatus.Text = "Finished: " + Shorten(_activeSource);
            }
        }

        private static string Shorten(string source)
        {
            var name = source.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? source
                : System.IO.Path.GetFileName(source);
            return name.Length <= 48 ? name : name.Substring(0, 45) + "…";
        }

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Choose a track",
                Filter = "Audio and video|*.mp3;*.wav;*.ogg;*.opus;*.m4a;*.flac;*.aac;*.wma;*.mp4;*.webm;*.mkv|All files|*.*"
            };
            if (dialog.ShowDialog() == true)
            {
                SourceBox.Text = dialog.FileName;
                Hint.Text = "";
            }
        }

        private void OnSourceChanged(object sender, TextChangedEventArgs e)
        {
            var source = SourceBox.Text.Trim();
            if (source.Length == 0)
            {
                PlaybackStatus.Text = "Choose a source, account, server and channel.";
            }
            else
            {
                PlaybackStatus.Text = "Selected: " + Shorten(source) +
                    (IsPlaylistLink(source) ? " · full playlist" : "");
                PlaybackStatus.ToolTip = source;
            }
        }

        private void OnClearSource(object sender, RoutedEventArgs e)
        {
            SourceBox.Clear();
            Hint.Text = "";
            PlaybackStatus.Text = "Source cleared.";
            PlaybackStatus.ToolTip = null;
        }

        private void OnAddSong(object sender, RoutedEventArgs e)
        {
            var chosen = SongDialog.Ask(Window.GetWindow(this), SourceBox.Text);
            if (chosen == null)
            {
                return;
            }
            SourceBox.Text = chosen;
            Hint.Text = IsPlaylistLink(chosen)
                ? "A whole playlist is ready. Press Play here."
                : "Song selected. Press Play here.";
        }

        private void OnHear(object sender, RoutedEventArgs e)
        {
            var source = SourceBox.Text.Trim();
            var link = source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                       source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            if (source.Length == 0 || (!link && !File.Exists(source)))
            {
                Ui.Tell("Pick a local file to preview it here. Links and song-title searches play in the selected voice channel.",
                        true);
                return;
            }
            if (link && !LooksLikeDirectMedia(source))
            {
                Ui.Tell("YouTube, Spotify and Apple links are streamed by the engine — " +
                        "press Play to hear them in Discord.", true);
                return;
            }
            try
            {
                _preview.Stop();
                _preview.Close();
                _preview.Open(new Uri(source, UriKind.Absolute));
                _preview.Play();
                Hint.Text = "Playing here: " + Shorten(source);
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not play that file: " + ex.Message, true);
            }
        }

        /// <summary>True when a URL already points at a media file, so the
        /// desktop MediaPlayer can stream it directly.</summary>
        private static bool LooksLikeDirectMedia(string url)
        {
            var clean = url;
            var cut = clean.IndexOfAny(new[] { '?', '#' });
            if (cut >= 0)
            {
                clean = clean.Substring(0, cut);
            }
            return clean.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".opus", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".aac", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".webm", StringComparison.OrdinalIgnoreCase) ||
                   clean.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPlaylistLink(string source)
        {
            if (!source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return source.IndexOf("list=", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   source.IndexOf("/playlist/", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // -- default and history -----------------------------------------

        private void OnSaveDefault(object sender, RoutedEventArgs e)
        {
            var source = SourceBox.Text.Trim();
            if (source.Length == 0)
            {
                Ui.Tell("There is nothing to save yet.", true);
                return;
            }
            UiSettings.Set("music_default_source", source);
            var server = ServerBox.SelectedItem as GuildTileRow;
            var channel = ChannelBox.SelectedItem as ChannelPick;
            _defaultServer = server == null ? "" : server.Id;
            _defaultChannel = channel == null ? "" : channel.Id;
            UiSettings.Set("music_default_server", _defaultServer);
            UiSettings.Set("music_default_channel", _defaultChannel);
            UiSettings.Set("music_default_loop", LoopBox.IsChecked == true);
            Hint.Text = "Saved as the default.";
            Ui.Tell("This source, server and channel are now the default.");
        }

        private void RestoreDefault()
        {
            var source = UiSettings.Get("music_default_source", "");
            if (source.Length > 0)
            {
                SourceBox.Text = source;
            }
            _defaultServer = UiSettings.Get("music_default_server", "");
            _defaultChannel = UiSettings.Get("music_default_channel", "");
            _settingLoop = true;
            LoopBox.IsChecked = UiSettings.GetFlag("music_default_loop", false);
            _settingLoop = false;
        }

        /// <summary>The loop checkbox changes the track that is already
        /// playing, not just the next one.</summary>
        private async void OnLoopChanged(object sender, RoutedEventArgs e)
        {
            if (_settingLoop || _state == null)
            {
                return;
            }
            var on = LoopBox.IsChecked == true;
            UiSettings.Set("music_default_loop", on);
            var reply = await Ui.Run("playback.loop",
                Json.New(new object[] { "value", on }),
                "could not change looping");
            if (reply != null)
            {
                Hint.Text = on
                    ? "Looping is on for this track."
                    : "Looping is off.";
            }
        }

        private void AddHistory(string source)
        {
            var list = ReadHistory();
            list.RemoveAll(one => string.Equals(one, source,
                                                 StringComparison.OrdinalIgnoreCase));
            list.Insert(0, source);
            while (list.Count > 12)
            {
                list.RemoveAt(list.Count - 1);
            }
            UiSettings.Set(HistoryKey, Json.Write(list));
            SaveMetadata(source);
            PaintLibrary();
        }

        private List<string> ReadHistory()
        {
            return ReadListSetting(HistoryKey);
        }

        private static List<string> ReadListSetting(string key)
        {
            var raw = UiSettings.Get(key, "");
            if (raw.Length == 0)
            {
                return new List<string>();
            }
            try
            {
                var parsed = Json.Arr(Json.Parse(raw));
                if (parsed != null)
                {
                    return parsed.Select(item => Json.Str(item))
                                 .Where(item => item.Length > 0)
                                 .ToList();
                }
            }
            catch
            {
            }
            return new List<string>();
        }

        private void LoadHistory()
        {
            PaintLibrary();
        }

        private void OnClearHistory(object sender, RoutedEventArgs e)
        {
            UiSettings.Set(HistoryKey, "[]");
            PaintLibrary();
        }

        private void PaintLibrary()
        {
            PaintTracks();
            if (_profileKind.Length > 0)
            {
                PaintProfile();
            }
            else if (_libraryTab != "tracks")
            {
                PaintGroups();
            }
        }

        private void PaintTracks()
        {
            var favorites = ReadListSetting(FavoritesKey);
            PaintLibraryList(FavoritesList, favorites, true);
            var recent = ReadHistory().Where(item => !favorites.Any(favorite =>
                string.Equals(item, favorite, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            PaintLibraryList(HistoryList, recent, false);
        }

        // -- library tabs: artists, albums, playlists ---------------------

        private void OnLibraryTab(object sender, RoutedEventArgs e)
        {
            var tag = (sender as FrameworkElement) == null
                ? "tracks"
                : Convert.ToString((sender as FrameworkElement).Tag);
            _profileKind = "";
            _profileName = "";
            _libraryTab = string.IsNullOrEmpty(tag) ? "tracks" : tag;
            ApplyLibraryVisibility();
            PaintLibrary();
        }

        /// <summary>Exactly one of the three panes is visible: the flat
        /// track list, the grouped cards, or one group's profile.</summary>
        private void ApplyLibraryVisibility()
        {
            var profile = _profileKind.Length > 0;
            var grouped = !profile && _libraryTab != "tracks";
            ProfilePane.Visibility = profile ? Visibility.Visible : Visibility.Collapsed;
            GroupPane.Visibility = grouped ? Visibility.Visible : Visibility.Collapsed;
            TracksPane.Visibility = !profile && !grouped
                ? Visibility.Visible
                : Visibility.Collapsed;
            PaintTabs();
        }

        private void PaintTabs()
        {
            var tabs = new[]
            {
                new { Button = TracksTab, Key = "tracks" },
                new { Button = ArtistsTab, Key = "artists" },
                new { Button = AlbumsTab, Key = "albums" },
                new { Button = PlaylistsTab, Key = "playlists" }
            };
            foreach (var tab in tabs)
            {
                var active = _profileKind.Length == 0 && _libraryTab == tab.Key;
                tab.Button.Background = active ? Theme.Brush("Acc") : Brushes.Transparent;
                tab.Button.Foreground = active ? Theme.Brush("OnAcc") : Theme.Brush("Text3");
                tab.Button.FontWeight = active
                    ? FontWeights.SemiBold
                    : FontWeights.Normal;
            }
        }

        private List<string> AllLibrarySources()
        {
            var sources = new List<string>();
            foreach (var item in ReadListSetting(FavoritesKey))
            {
                if (!sources.Any(one => string.Equals(one, item,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    sources.Add(item);
                }
            }
            foreach (var item in ReadHistory())
            {
                if (!sources.Any(one => string.Equals(one, item,
                        StringComparison.OrdinalIgnoreCase)))
                {
                    sources.Add(item);
                }
            }
            return sources;
        }

        private LibraryGroup GroupFor(Dictionary<string, LibraryGroup> groups,
                                      string name, string kind)
        {
            LibraryGroup group;
            if (!groups.TryGetValue(name, out group))
            {
                group = new LibraryGroup { Name = name, Kind = kind };
                groups[name] = group;
            }
            return group;
        }

        private List<LibraryGroup> BuildGroups()
        {
            var metadata = ReadMetadata();
            var groups = new Dictionary<string, LibraryGroup>(
                StringComparer.OrdinalIgnoreCase);

            if (_libraryTab == "playlists")
            {
                foreach (var source in ReadHistory())
                {
                    if (!IsPlaylistLink(source))
                    {
                        continue;
                    }
                    var saved = Json.Obj(metadata.ContainsKey(source)
                        ? metadata[source] : null);
                    var name = saved == null ? "" : Json.Get(saved, "album");
                    if (name.Length == 0)
                    {
                        name = saved == null ? "" : Json.Get(saved, "name");
                    }
                    if (name.Length == 0)
                    {
                        name = Shorten(source);
                    }
                    var group = GroupFor(groups, name, "playlist");
                    if (!group.Sources.Contains(source))
                    {
                        group.Sources.Add(source);
                    }
                    if (group.Cover.Length == 0 && saved != null)
                    {
                        group.Cover = Json.Get(saved, "thumbnail");
                    }
                }
                return groups.Values
                    .OrderBy(group => group.Name,
                             StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }

            var key = _libraryTab == "artists" ? "artist" : "album";
            foreach (var source in AllLibrarySources())
            {
                var saved = Json.Obj(metadata.ContainsKey(source)
                    ? metadata[source] : null);
                if (saved == null)
                {
                    continue;
                }
                var name = Json.Get(saved, key).Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                var group = GroupFor(groups, name,
                                     _libraryTab == "artists" ? "artist" : "album");
                if (!group.Sources.Contains(source))
                {
                    group.Sources.Add(source);
                }
                if (group.Cover.Length == 0)
                {
                    group.Cover = Json.Get(saved, "thumbnail");
                }
            }
            return groups.Values
                .OrderBy(group => group.Name,
                         StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        private void PaintGroups()
        {
            GroupList.Children.Clear();
            var groups = BuildGroups();
            if (groups.Count == 0)
            {
                GroupList.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0),
                    Text = _libraryTab == "playlists"
                        ? "No playlist links yet. Play a YouTube or Spotify playlist and it appears here with its own profile."
                        : "Nothing grouped yet. Play a link from YouTube, Spotify or Apple Music: its artist and album are read from the metadata and collected here."
                });
                return;
            }

            var wrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            foreach (var group in groups)
            {
                wrap.Children.Add(BuildGroupCard(group));
            }
            GroupList.Children.Add(wrap);
        }

        private FrameworkElement BuildGroupCard(LibraryGroup group)
        {
            var card = new Border
            {
                Width = 148,
                Margin = new Thickness(0, 3, 8, 3),
                Padding = new Thickness(8),
                CornerRadius = new CornerRadius(9),
                Background = Bg("Bg2"),
                BorderBrush = Ink("Line"),
                BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "Open the " + group.Kind + " profile for " + group.Name
            };
            var stack = new StackPanel();
            var cover = new Grid
            {
                Width = 76,
                Height = 76,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            cover.Children.Add(new Border
            {
                Background = Bg("Bg1"),
                CornerRadius = new CornerRadius(7),
                Child = new TextBlock
                {
                    Text = group.Kind == "playlist" ? "≡" : group.Kind == "artist" ? "☺" : "♫",
                    FontSize = 22,
                    Foreground = Ink("Text3"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            var art = new Image { Stretch = Stretch.UniformToFill };
            cover.Children.Add(art);
            PutRemote(art, group.Cover);
            stack.Children.Add(cover);
            stack.Children.Add(new TextBlock
            {
                Text = group.Name,
                Style = Res("TRow"),
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 7, 0, 0)
            });
            stack.Children.Add(new TextBlock
            {
                Text = group.Sources.Count + (group.Sources.Count == 1 ? " track" : " tracks"),
                Style = Res("TCap")
            });
            card.Child = stack;
            card.MouseLeftButtonUp += delegate
            {
                OpenProfile(group.Kind, group.Name);
            };
            return card;
        }

        private void OpenProfile(string kind, string name)
        {
            _profileKind = kind;
            _profileName = name;
            ApplyLibraryVisibility();
            PaintProfile();
        }

        private void CloseProfile()
        {
            _profileKind = "";
            _profileName = "";
            ApplyLibraryVisibility();
            PaintLibrary();
        }

        private void PaintProfile()
        {
            ProfileBody.Children.Clear();
            var group = BuildGroups().FirstOrDefault(one =>
                string.Equals(one.Name, _profileName,
                              StringComparison.OrdinalIgnoreCase));
            if (group == null)
            {
                CloseProfile();
                return;
            }

            var back = new Button
            {
                Content = "← Back",
                Style = Res("BtnFlat"),
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                ToolTip = "Back to the " + _libraryTab
            };
            back.Click += delegate { CloseProfile(); };
            ProfileBody.Children.Add(back);

            var banner = new Border
            {
                Height = 116,
                Margin = new Thickness(0, 8, 0, 10),
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                Background = Bg("Bg1")
            };
            var bannerGrid = new Grid();
            var bannerImage = new Image
            {
                Stretch = Stretch.UniformToFill,
                Opacity = 0.55
            };
            PutRemote(bannerImage, group.Cover);
            bannerGrid.Children.Add(bannerImage);
            bannerGrid.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0))
            });
            var head = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(14, 0, 14, 12)
            };
            head.Children.Add(new TextBlock
            {
                Text = group.Kind.ToUpperInvariant(),
                Style = Res("TCap"),
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White
            });
            head.Children.Add(new TextBlock
            {
                Text = group.Name,
                FontSize = 24,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            head.Children.Add(new TextBlock
            {
                Text = group.Sources.Count +
                       (group.Sources.Count == 1 ? " track" : " tracks"),
                Style = Res("TCap"),
                Foreground = Brushes.White
            });
            bannerGrid.Children.Add(head);
            banner.Child = bannerGrid;
            ProfileBody.Children.Add(banner);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8)
            };
            var first = group.Sources[0];
            var play = new Button
            {
                Content = group.Kind == "playlist" ? "▶  Play playlist" : "▶  Play first",
                Style = Res("BtnPrimary"),
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                ToolTip = "Start this with the selected accounts and channel"
            };
            play.Click += async delegate
            {
                SourceBox.Text = first;
                await PlaySourceAsync(first);
            };
            actions.Children.Add(play);

            var select = new Button
            {
                Content = "Select",
                Style = Res("BtnFlat"),
                Height = 30,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Put the first source in the box without starting playback"
            };
            select.Click += delegate { SelectSource(first); };
            actions.Children.Add(select);
            ProfileBody.Children.Add(actions);

            foreach (var source in group.Sources)
            {
                ProfileBody.Children.Add(BuildProfileRow(source));
            }
        }

        private FrameworkElement BuildProfileRow(string source)
        {
            var metadata = ReadMetadata();
            var saved = Json.Obj(metadata.ContainsKey(source)
                ? metadata[source] : null);
            var active = IsPlayingSource(source);
            var title = saved == null ? "" : Json.Get(saved, "name");
            if (title.Length == 0)
            {
                title = active && _state != null && _state.Playback != null
                    ? _state.Playback.Name
                    : Shorten(source);
            }
            var subtitle = saved == null ? "" : Json.Get(saved, "artist");
            if (subtitle.Length == 0 && saved != null)
            {
                subtitle = Json.Get(saved, "album");
            }
            if (subtitle.Length == 0)
            {
                subtitle = source;
            }

            var row = new Border
            {
                Background = active
                    ? new SolidColorBrush(Color.FromArgb(32, 46, 204, 113))
                    : Bg("Bg2"),
                BorderBrush = active
                    ? new SolidColorBrush(Color.FromRgb(46, 204, 113))
                    : Ink("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(7),
                Margin = new Thickness(0, 2, 0, 2),
                ToolTip = source
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var cover = new Grid { Width = 32, Height = 32 };
            cover.Children.Add(new Border
            {
                Background = Bg("Bg1"),
                CornerRadius = new CornerRadius(4),
                Child = new TextBlock
                {
                    Text = active ? "▶" : "♫",
                    Foreground = active
                        ? new SolidColorBrush(Color.FromRgb(46, 204, 113))
                        : Ink("Text"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            });
            var art = new Image { Stretch = Stretch.UniformToFill };
            cover.Children.Add(art);
            PutRemote(art, saved == null ? "" : Json.Get(saved, "thumbnail"));
            grid.Children.Add(cover);

            var labels = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 6, 0)
            };
            labels.Children.Add(new TextBlock
            {
                Text = title,
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = active
                    ? new SolidColorBrush(Color.FromRgb(46, 204, 113))
                    : Ink("Text")
            });
            labels.Children.Add(new TextBlock
            {
                Text = subtitle,
                Style = Res("TCap"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(labels, 1);
            grid.Children.Add(labels);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal
            };
            var play = new Button
            {
                Content = "▶",
                Style = Res("BtnFlat"),
                Height = 24,
                Width = 28,
                Padding = new Thickness(0),
                ToolTip = "Play this source now"
            };
            play.Click += async delegate
            {
                SourceBox.Text = source;
                await PlaySourceAsync(source);
            };
            buttons.Children.Add(play);

            var favorite = new Button
            {
                Content = ReadListSetting(FavoritesKey).Any(one =>
                    string.Equals(one, source, StringComparison.OrdinalIgnoreCase))
                    ? "★" : "☆",
                Style = Res("BtnFlat"),
                Height = 24,
                Width = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = "Add or remove this track from favorites"
            };
            favorite.Click += delegate { ToggleFavorite(source); };
            buttons.Children.Add(favorite);
            Grid.SetColumn(buttons, 2);
            grid.Children.Add(buttons);

            row.Child = grid;
            return row;
        }

        /// <summary>Load a cover straight from the image cache, or fetch it
        /// once and fill the element when it arrives.</summary>
        private static void PutRemote(Image target, string url)
        {
            if (string.IsNullOrEmpty(url))
            {
                return;
            }
            target.Source = RemoteImages.Cached(url);
            if (target.Source == null)
            {
                RemoteImages.Fetch(url, image => target.Source = image, 260);
            }
        }

        private void PaintLibraryList(StackPanel panel, List<string> items,
                                      bool favorites)
        {
            panel.Children.Clear();
            if (items == null || items.Count == 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    TextWrapping = TextWrapping.Wrap,
                    Text = favorites ? "Click ☆ on a recent item to save it here."
                                     : "Nothing played yet."
                });
                return;
            }
            var metadata = ReadMetadata();
            foreach (var item in items)
            {
                var path = item;
                var active = IsPlayingSource(path);
                var saved = Json.Obj(metadata.ContainsKey(path)
                    ? metadata[path] : null);
                var row = new Border
                {
                    Background = active
                        ? new SolidColorBrush(Color.FromArgb(32, 46, 204, 113))
                        : Bg("Bg2"),
                    BorderBrush = active
                        ? new SolidColorBrush(Color.FromRgb(46, 204, 113))
                        : Ink("Line"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(7),
                    Margin = new Thickness(0, 2, 0, 2),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = item
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(46)
                });
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });
                grid.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = GridLength.Auto
                });

                var cover = new Grid { Width = 40, Height = 40 };
                cover.Children.Add(new Border
                {
                    Background = Bg("Bg1"),
                    CornerRadius = new CornerRadius(4),
                    Child = new TextBlock
                    {
                        Text = active ? "▶" : "♫",
                        Foreground = active
                            ? new SolidColorBrush(Color.FromRgb(46, 204, 113))
                            : Ink("Text"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                });
                var art = new Image { Stretch = System.Windows.Media.Stretch.UniformToFill };
                cover.Children.Add(art);
                var thumbnail = active && _state != null &&
                    _state.Playback != null ? _state.Playback.Thumbnail : "";
                if (string.IsNullOrEmpty(thumbnail) && saved != null)
                {
                    thumbnail = Json.Get(saved, "thumbnail");
                }
                if (!string.IsNullOrEmpty(thumbnail))
                {
                    art.Source = RemoteImages.Cached(thumbnail);
                    if (art.Source == null)
                    {
                        RemoteImages.Fetch(thumbnail, image => art.Source = image,
                                            240);
                    }
                }
                grid.Children.Add(cover);

                var labels = new StackPanel
                {
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(5, 0, 5, 0)
                };
                var title = active && _state != null && _state.Playback != null &&
                    !string.IsNullOrEmpty(_state.Playback.Name)
                    ? _state.Playback.Name
                    : saved != null && !string.IsNullOrEmpty(
                        Json.Get(saved, "name"))
                        ? Json.Get(saved, "name")
                        : Shorten(item);
                labels.Children.Add(new TextBlock
                {
                    Text = (active ? "▶  " : "") + title,
                    Style = Res("TRow"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = active
                        ? new SolidColorBrush(Color.FromRgb(46, 204, 113))
                        : Ink("Text")
                });
                labels.Children.Add(new TextBlock
                {
                    Text = item,
                    Style = Res("TCap"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(labels, 1);
                grid.Children.Add(labels);
                var actions = new StackPanel
                {
                    Orientation = Orientation.Horizontal
                };
                var select = new Button
                {
                    Content = "Select",
                    Style = Res("BtnFlat"),
                    Height = 24,
                    Padding = new Thickness(8, 0, 8, 0),
                    ToolTip = "Put this source in the box without starting playback"
                };
                select.Click += delegate { SelectSource(path); };
                actions.Children.Add(select);

                var play = new Button
                {
                    Content = "▶",
                    Style = Res("BtnFlat"),
                    Height = 24,
                    Width = 28,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 0, 0),
                    ToolTip = "Play this source now using the selected accounts and channel"
                };
                play.Click += async delegate
                {
                    SourceBox.Text = path;
                    await PlaySourceAsync(path);
                };
                actions.Children.Add(play);

                var favorite = new Button
                {
                    Content = favorites ? "★" : "☆",
                    Style = Res("BtnFlat"),
                    Height = 24,
                    Width = 28,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 0, 0),
                    ToolTip = favorites ? "Remove from favorites" : "Add to favorites"
                };
                favorite.Click += delegate { ToggleFavorite(path); };
                actions.Children.Add(favorite);

                var remove = new Button
                {
                    Content = "×",
                    Style = Res("BtnFlat"),
                    Height = 24,
                    Width = 26,
                    Padding = new Thickness(0),
                    Margin = new Thickness(4, 0, 0, 0),
                    ToolTip = favorites ? "Remove from favorites" : "Remove from recent"
                };
                remove.Click += delegate
                {
                    RemoveLibraryItem(path, favorites);
                };
                actions.Children.Add(remove);
                Grid.SetColumn(actions, 2);
                grid.Children.Add(actions);
                row.Child = grid;
                panel.Children.Add(row);
            }
        }

        private void SelectSource(string path)
        {
            SourceBox.Text = path;
            Hint.Text = "Selected. Press Play here to start.";
        }

        private void ToggleFavorite(string source)
        {
            var favorites = ReadListSetting(FavoritesKey);
            var existing = favorites.FirstOrDefault(item =>
                string.Equals(item, source, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                favorites.Insert(0, source);
                var history = ReadHistory();
                history.RemoveAll(item => string.Equals(item, source,
                    StringComparison.OrdinalIgnoreCase));
                UiSettings.Set(HistoryKey, Json.Write(history));
            }
            else
            {
                favorites.Remove(existing);
            }
            UiSettings.Set(FavoritesKey, Json.Write(favorites));
            PaintLibrary();
        }

        private Dictionary<string, object> ReadMetadata()
        {
            var raw = UiSettings.Get(MetadataKey, "");
            if (raw.Length == 0)
            {
                return new Dictionary<string, object>();
            }
            try
            {
                return Json.Obj(Json.Parse(raw)) ??
                       new Dictionary<string, object>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning(
                    "Could not read saved music metadata: " + ex.Message);
                return new Dictionary<string, object>();
            }
        }

        private void SaveMetadata(string source)
        {
            var playback = _state == null ? null : _state.Playback;
            if (playback == null)
            {
                return;
            }
            var metadata = ReadMetadata();
            metadata[source] = new Dictionary<string, object>
            {
                { "name", playback.Name ?? "" },
                { "thumbnail", playback.Thumbnail ?? "" },
                { "artist", playback.Artist ?? "" },
                { "album", playback.Album ?? "" }
            };
            UiSettings.Set(MetadataKey, Json.Write(metadata));
        }

        private bool IsPlayingSource(string source)
        {
            var playback = _state == null ? null : _state.Playback;
            return playback != null &&
                ((playback.Playing > 0 &&
                  string.Equals(playback.Path, source,
                                StringComparison.OrdinalIgnoreCase)) ||
                 (playback.PlaylistStatus == "playing" &&
                  string.Equals(playback.PlaylistUrl, source,
                                StringComparison.OrdinalIgnoreCase)));
        }

        private void SetCover(string url)
        {
            if (string.Equals(_coverUrl, url, StringComparison.Ordinal))
            {
                return;
            }
            _coverUrl = url ?? "";
            NowPlayingCover.Source = null;
            NowPlayingBanner.Source = null;
            if (_coverUrl.Length == 0)
            {
                return;
            }
            NowPlayingCover.Source = RemoteImages.Cached(_coverUrl);
            NowPlayingBanner.Source = NowPlayingCover.Source;
            if (NowPlayingCover.Source == null)
            {
                RemoteImages.Fetch(_coverUrl, image =>
                {
                    NowPlayingCover.Source = image;
                    NowPlayingBanner.Source = image;
                }, 320);
            }
        }

        private void RemoveLibraryItem(string source, bool favorite)
        {
            var key = favorite ? FavoritesKey : HistoryKey;
            var items = ReadListSetting(key);
            items.RemoveAll(item => string.Equals(item, source,
                StringComparison.OrdinalIgnoreCase));
            UiSettings.Set(key, Json.Write(items));
            PaintLibrary();
        }

        private Style Res(string key)
        {
            return (Style)FindResource(key);
        }

        private static Brush Ink(string key)
        {
            return Theme.Brush(key) ?? Brushes.White;
        }

        private static Brush Bg(string key)
        {
            return Theme.Brush(key) ?? Brushes.Transparent;
        }
    }
}
