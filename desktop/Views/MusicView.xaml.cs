using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Alvoxa
{
    /// <summary>
    /// Music by account: every account on the stage keeps its own file, its
    /// own volume, its own boost and its own loop, and they all play at the
    /// same time.  The engine plays each account through its own worker, so
    /// this is not the shared "one song everywhere" player on the Voice page.
    ///
    /// The settings are written to
    /// <c>%APPDATA%\Alvoxa\music-by-account.json</c> as they change, so an
    /// account comes back with the same music the next time the app opens.
    /// </summary>
    public partial class MusicView : UserControl, IPage
    {
        private sealed class TrackRow
        {
            public string AccountId = "";
            public string Path = "";
            public double Volume = 100.0;
            public double Boost = 100.0;
            public bool Loop;

            public Border Shell;
            public TextBlock NameText;
            public TextBlock StatusText;
            public TextBox PathBox;
            public Slider VolumeSlider;
            public Slider BoostSlider;
            public TextBlock VolumeValue;
            public TextBlock BoostValue;
            public CheckBox LoopBox;
            public Button PlayButton;
            public Button StopButton;
        }

        private readonly List<TrackRow> _rows = new List<TrackRow>();
        private EngineState _state;
        private bool _loadedSettings;
        private bool _stageRestored;
        private DispatcherTimer _saveTimer;
        private DispatcherTimer _levelTimer;
        private string _levelAccount = "";

        public static string SettingsPath
        {
            get
            {
                var root = Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData);
                var folder = System.IO.Path.Combine(root, "Alvoxa");
                Directory.CreateDirectory(folder);
                return System.IO.Path.Combine(folder, "music-by-account.json");
            }
        }

        public MusicView()
        {
            InitializeComponent();
            Picker.SelectionChanged += delegate { };
            _saveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(600)
            };
            _saveTimer.Tick += delegate
            {
                _saveTimer.Stop();
                SaveSettings();
            };
            _levelTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(260)
            };
            _levelTimer.Tick += delegate
            {
                _levelTimer.Stop();
                PushLevels(_levelAccount);
            };
            LoadSettings();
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
            RestoreStageOnce();
            foreach (var row in _rows)
            {
                PaintRowStatus(row);
            }
            UpdateCount();
        }

        /// <summary>The stage comes back with the app: every account that has
        /// settings saved is put back on it once, as soon as the accounts are
        /// known.  Removing a row writes the file again, so the choice sticks.</summary>
        private void RestoreStageOnce()
        {
            if (_stageRestored || _state == null || _saved.Count == 0)
            {
                return;
            }
            // The engine pushes a state before the accounts have been read, and
            // FindAccount answers null for every id then.  Marking the stage as
            // restored at that point used to leave it empty for the whole
            // session, so wait for a real account list first.
            if (_state.Accounts.Count == 0)
            {
                return;
            }
            _stageRestored = true;
            foreach (var id in _saved.Keys.ToList())
            {
                if (_rows.Any(row => row.AccountId == id))
                {
                    continue;
                }
                var account = _state.FindAccount(id);
                if (account != null)
                {
                    AddRow(account);
                }
            }
            UpdateCount();
        }

        private void PaintRowStatus(TrackRow row)
        {
            var account = _state == null ? null : _state.FindAccount(row.AccountId);
            if (row.NameText != null)
            {
                row.NameText.Text = account == null ? row.AccountId : account.Name;
            }
            if (row.StatusText == null)
            {
                return;
            }
            if (account == null)
            {
                row.StatusText.Text = "account not connected";
                row.StatusText.Foreground = RowSync.Offline;
                return;
            }
            if (account.Playing)
            {
                row.StatusText.Text = account.InVoice
                    ? "playing in #" + Short(account.VoiceChannelName, account.VoiceChannelId)
                    : "playing";
                row.StatusText.Foreground = RowSync.GoodInk;
            }
            else if (!account.LoggedIn)
            {
                row.StatusText.Text = "offline";
                row.StatusText.Foreground = RowSync.Offline;
            }
            else if (account.InVoice)
            {
                row.StatusText.Text = "in #" + Short(account.VoiceChannelName, account.VoiceChannelId);
                row.StatusText.Foreground = RowSync.Online;
            }
            else
            {
                row.StatusText.Text = "connected · not in a voice channel";
                row.StatusText.Foreground = Ink("Text3");
            }
            if (row.PlayButton != null)
            {
                row.PlayButton.Content = account.Playing ? "Restart" : "Play";
            }
            if (row.StopButton != null)
            {
                row.StopButton.IsEnabled = account.Playing;
            }
        }

        private static string Short(string name, string id)
        {
            if (!string.IsNullOrEmpty(name))
            {
                return name;
            }
            return string.IsNullOrEmpty(id) ? "voice" : id;
        }

        private void UpdateCount()
        {
            if (CountText == null)
            {
                return;
            }
            if (_rows.Count == 0)
            {
                CountText.Text = "no account on the stage";
                return;
            }
            var playing = _rows.Count(row =>
            {
                var account = _state == null ? null : _state.FindAccount(row.AccountId);
                return account != null && account.Playing;
            });
            CountText.Text = _rows.Count + (_rows.Count == 1 ? " account" : " accounts") +
                             (playing > 0 ? " · " + playing + " playing" : "");
        }

        // -- adding and removing ----------------------------------------

        private void OnAddTicked(object sender, RoutedEventArgs e)
        {
            if (_state == null)
            {
                return;
            }
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one speaker on the left first.", true);
                return;
            }
            var added = 0;
            foreach (var id in ids)
            {
                if (_rows.Any(row => row.AccountId == id))
                {
                    continue;
                }
                var account = _state.FindAccount(id);
                if (account == null)
                {
                    continue;
                }
                AddRow(account);
                added++;
            }
            UpdateCount();
            SaveSettingsSoon();
            Ui.Tell(added == 0
                ? "Those speakers are already on the stage."
                : "Added " + added + " speaker" + (added == 1 ? "" : "s") + ".");
        }

        private void AddRow(AccountState account)
        {
            if (account == null || _rows.Any(one => one.AccountId == account.Id))
            {
                return;
            }
            if (TrackList.Children.Count == 1 && _rows.Count == 0)
            {
                TrackList.Children.Clear();
            }

            var row = new TrackRow { AccountId = account.Id };

            var shell = new Border
            {
                Background = Bg("Bg2"),
                BorderBrush = Ink("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 12),
                Margin = new Thickness(16, 0, 16, 10)
            };
            row.Shell = shell;

            var root = new StackPanel();

            // -- header: who, and play / stop / remove
            var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Background = RowSync.Avatar(account.Name),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(account.Name),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.AvatarInk(account.Name),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            avatarGrid.Children.Add(new AvatarImage
            {
                UserId = account.UserId,
                Hash = account.AvatarHash
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            header.Children.Add(avatar);

            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            row.NameText = new TextBlock
            {
                Text = account.Name,
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            names.Children.Add(row.NameText);
            row.StatusText = new TextBlock
            {
                Style = Res("TCap"),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Text = "connected"
            };
            names.Children.Add(row.StatusText);
            Grid.SetColumn(names, 1);
            header.Children.Add(names);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            row.PlayButton = new Button
            {
                Content = "Play",
                Style = Res("Btn"),
                MinHeight = 28,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 11.5,
                ToolTip = "Play this account's own track"
            };
            row.PlayButton.Click += delegate { var ignored = PlayRow(row); };
            buttons.Children.Add(row.PlayButton);

            row.StopButton = new Button
            {
                Content = "Stop",
                Style = Res("BtnFlat"),
                MinHeight = 28,
                Padding = new Thickness(10, 0, 10, 0),
                FontSize = 11.5,
                Margin = new Thickness(6, 0, 0, 0),
                IsEnabled = false,
                ToolTip = "Stop this account only"
            };
            row.StopButton.Click += delegate { var ignored = StopRow(row); };
            buttons.Children.Add(row.StopButton);

            var remove = new Button
            {
                Content = "\u00D7",
                Style = Res("BtnFlat"),
                Width = 28,
                Height = 28,
                Padding = new Thickness(0),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Take this account off the stage (its settings are kept)"
            };
            remove.Click += delegate
            {
                _rows.Remove(row);
                TrackList.Children.Remove(shell);
                if (_rows.Count == 0)
                {
                    TrackList.Children.Add(new TextBlock
                    {
                        Style = Res("TCap"),
                        Margin = new Thickness(16, 8, 16, 8),
                        TextWrapping = TextWrapping.Wrap,
                        Text = "Tick an account on the left and press Add ticked speakers. Each row here keeps its own file, volume, boost and loop."
                    });
                }
                UpdateCount();
                SaveSettingsSoon();
            };
            buttons.Children.Add(remove);
            Grid.SetColumn(buttons, 2);
            header.Children.Add(buttons);
            root.Children.Add(header);

            // -- the file or link
            var fileRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            fileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.PathBox = new TextBox
            {
                Height = 30,
                MinHeight = 30,
                FontSize = 11.5,
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = "a file or a YouTube / Spotify / Apple / direct link",
                ToolTip = "A music file on this PC, or a link (YouTube, Spotify, Apple Music, or a direct media URL)"
            };
            row.PathBox.TextChanged += delegate
            {
                row.Path = row.PathBox.Text.Trim();
                SaveSettingsSoon();
            };
            fileRow.Children.Add(row.PathBox);

            var pick = new Button
            {
                Content = "...",
                Style = Res("BtnFlat"),
                Width = 34,
                Height = 30,
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Choose a file"
            };
            pick.Click += delegate
            {
                var dialog = new OpenFileDialog
                {
                    Title = "Music for " + account.Name,
                    Filter = "Audio and video|*.mp3;*.wav;*.ogg;*.opus;*.m4a;*.flac;*.mp4;*.webm|All files|*.*"
                };
                if (dialog.ShowDialog() == true)
                {
                    row.PathBox.Text = dialog.FileName;
                }
            };
            Grid.SetColumn(pick, 1);
            fileRow.Children.Add(pick);

            var paste = new Button
            {
                Content = "Paste",
                Style = Res("BtnFlat"),
                Height = 30,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Paste a link from the clipboard (YouTube, Spotify, Apple Music, direct URL)"
            };
            paste.Click += delegate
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
                    row.PathBox.Text = text;
                    Ui.Tell("Link pasted for " + account.Name + ".");
                }
                catch (Exception ex)
                {
                    Ui.Tell("Could not read the clipboard: " + ex.Message, true);
                }
            };
            Grid.SetColumn(paste, 2);
            fileRow.Children.Add(paste);

            var hear = new Button
            {
                Content = "Hear",
                Style = Res("BtnFlat"),
                Height = 30,
                Padding = new Thickness(9, 0, 9, 0),
                Margin = new Thickness(6, 0, 0, 0),
                ToolTip = "Play the file here, on this PC, to check it"
            };
            hear.Click += delegate
            {
                var path = row.Path;
                if (path.Length == 0)
                {
                    Ui.Tell("Choose a music file first.", true);
                    return;
                }
                if (!IsLink(path) && !File.Exists(path))
                {
                    Ui.Tell("That file does not exist. Browse for it again.", true);
                    return;
                }
                try
                {
                    _preview.Stop();
                    _preview.Close();
                    _preview.Open(new Uri(path, UriKind.Absolute));
                    _preview.Play();
                    Ui.Tell("Playing " + DisplayName(path) + " here.");
                }
                catch (Exception ex)
                {
                    Ui.Tell("Could not play that here (links are downloaded by the engine): " +
                            ex.Message, true);
                }
            };
            Grid.SetColumn(hear, 3);
            fileRow.Children.Add(hear);
            root.Children.Add(fileRow);

            // -- volume, boost, loop
            var levels = new Grid();
            levels.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            levels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            levels.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            levels.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            levels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            levels.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var volumeLabel = new TextBlock
            {
                Text = "Volume",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            levels.Children.Add(volumeLabel);

            row.VolumeSlider = new Slider
            {
                Minimum = 0,
                Maximum = 200,
                Value = 100,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "How loud this account is in the channel (100% = the file as recorded)"
            };
            row.VolumeSlider.ValueChanged += delegate
            {
                row.Volume = row.VolumeSlider.Value;
                if (row.VolumeValue != null)
                {
                    row.VolumeValue.Text = Math.Round(row.Volume) + "%";
                }
                SaveSettingsSoon();
                QueueLevels(row);
            };
            Grid.SetColumn(row.VolumeSlider, 1);
            levels.Children.Add(row.VolumeSlider);

            row.VolumeValue = new TextBlock
            {
                Text = "100%",
                Style = Res("TCap"),
                Width = 40,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 12, 0)
            };
            Grid.SetColumn(row.VolumeValue, 2);
            levels.Children.Add(row.VolumeValue);

            var boostLabel = new TextBlock
            {
                Text = "Boost",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            Grid.SetColumn(boostLabel, 3);
            levels.Children.Add(boostLabel);

            row.BoostSlider = new Slider
            {
                Minimum = 0,
                Maximum = 300,
                Value = 100,
                Height = 24,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Extra gain on top of the volume, for a quiet file (300% is the ceiling)"
            };
            row.BoostSlider.ValueChanged += delegate
            {
                row.Boost = row.BoostSlider.Value;
                if (row.BoostValue != null)
                {
                    row.BoostValue.Text = Math.Round(row.Boost) + "%";
                }
                SaveSettingsSoon();
                QueueLevels(row);
            };
            Grid.SetColumn(row.BoostSlider, 4);
            levels.Children.Add(row.BoostSlider);

            row.BoostValue = new TextBlock
            {
                Text = "100%",
                Style = Res("TCap"),
                Width = 40,
                TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0)
            };
            Grid.SetColumn(row.BoostValue, 5);
            levels.Children.Add(row.BoostValue);
            root.Children.Add(levels);

            row.LoopBox = new CheckBox
            {
                Content = "Loop forever",
                FontSize = 11.5,
                Margin = new Thickness(0, 8, 0, 0),
                ToolTip = "When the file ends, start it again — and keep doing that"
            };
            row.LoopBox.Checked += delegate { row.Loop = true; SaveSettingsSoon(); };
            row.LoopBox.Unchecked += delegate { row.Loop = false; SaveSettingsSoon(); };
            root.Children.Add(row.LoopBox);

            shell.Child = root;
            TrackList.Children.Add(shell);
            _rows.Add(row);

            var saved = FindSaved(account.Id);
            if (saved != null)
            {
                ApplySettings(row, saved);
            }
            PaintRowStatus(row);
            UpdateCount();
        }

        private readonly MediaPlayer _preview = new MediaPlayer();

        // -- playing -----------------------------------------------------

        private async void OnPlayAll(object sender, RoutedEventArgs e)
        {
            await PlayAll();
        }

        private async Task PlayAll()
        {
            var tracks = new ArrayList();
            var skipped = 0;
            var outside = new List<string>();
            foreach (var row in _rows)
            {
                if (row.Path.Length == 0 || (!IsLink(row.Path) && !File.Exists(row.Path)))
                {
                    skipped++;
                    continue;
                }
                // A stream can only start once the account is in a channel;
                // saying which ones are not is better than a silent failure.
                var account = _state == null ? null : _state.FindAccount(row.AccountId);
                if (account != null && !account.InVoice)
                {
                    outside.Add(account.Name);
                }
                tracks.Add(TrackJson(row));
            }
            if (tracks.Count == 0)
            {
                Ui.Tell("Choose a music file for at least one account first.", true);
                return;
            }
            var reply = await Ui.Run("playback.tracks",
                                     Json.New(new object[] { "tracks", tracks }),
                                     "could not start the music");
            if (reply == null)
            {
                return;
            }
            var message = Json.Get(reply, "message", "Playing.");
            if (skipped > 0)
            {
                message += " " + skipped + " account(s) have no file yet.";
            }
            if (outside.Count > 0)
            {
                var names = outside.Count <= 3
                    ? string.Join(", ", outside.ToArray())
                    : string.Join(", ", outside.GetRange(0, 3).ToArray()) +
                      " +" + (outside.Count - 3);
                message += " " + (outside.Count == 1 ? "This account is" : "These accounts are") +
                           " not in a voice channel yet, so nothing is heard there: " +
                           names + ".";
            }
            Ui.Tell(message);
        }

        private async Task PlayRow(TrackRow row)
        {
            if (row == null)
            {
                return;
            }
            if (row.Path.Length == 0 || (!IsLink(row.Path) && !File.Exists(row.Path)))
            {
                Ui.Tell("Choose a music file or paste a link for this account first.", true);
                return;
            }
            var tracks = new ArrayList { TrackJson(row) };
            var reply = await Ui.Run("playback.tracks",
                                     Json.New(new object[] { "tracks", tracks }),
                                     "could not start the music");
            if (reply == null)
            {
                return;
            }
            var account = _state == null ? null : _state.FindAccount(row.AccountId);
            if (account != null && !account.InVoice)
            {
                Ui.Tell("Started — " + account.Name +
                        " joins a voice channel before it is heard.");
            }
        }

        private async Task StopRow(TrackRow row)
        {
            if (row == null)
            {
                return;
            }
            await Ui.Run("playback.stop",
                         Json.New(new object[]
                         {
                             "ids", Ui.ToArrayList(new[] { row.AccountId })
                         }),
                         "could not stop the music");
        }

        private async void OnStopAll(object sender, RoutedEventArgs e)
        {
            var ids = _rows.Select(row => row.AccountId).ToArray();
            if (ids.Length == 0)
            {
                await Ui.Run("playback.stop", Json.New(new object[0]),
                             "could not stop the music");
                return;
            }
            await Ui.Run("playback.stop",
                         Json.New(new object[] { "ids", Ui.ToArrayList(ids) }),
                         "could not stop the music");
            Ui.Tell("Music stopped on every account on the stage.");
        }

        private static Dictionary<string, object> TrackJson(TrackRow row)
        {
            return Json.New(new object[]
            {
                "id", row.AccountId,
                "path", row.Path,
                "volume", row.Volume / 100.0,
                "boost", row.Boost / 100.0,
                "loop", row.Loop
            });
        }

        private void QueueLevels(TrackRow row)
        {
            _levelAccount = row == null ? "" : row.AccountId;
            if (_levelTimer == null)
            {
                return;
            }
            _levelTimer.Stop();
            _levelTimer.Start();
        }

        private async void PushLevels(string accountId)
        {
            var row = _rows.FirstOrDefault(one => one.AccountId == accountId);
            if (row == null) { return; }
            var account = _state == null ? null : _state.FindAccount(accountId);
            if (account == null || !account.Playing)
            {
                return;
            }
            try
            {
                await Ui.Run("playback.trackLevel", Json.New(new object[]
                {
                    "id", row.AccountId,
                    "volume", row.Volume / 100.0,
                    "boost", row.Boost / 100.0
                }), "could not change the level");
            }
            catch (EngineException)
            {
                // The account stopped between the slider move and the send.
            }
        }

        private void OnOpenVoice(object sender, RoutedEventArgs e)
        {
            Ui.ShowPage("Voice");
        }

        // -- settings ----------------------------------------------------

        private Dictionary<string, object> _saved = new Dictionary<string, object>();

        private Dictionary<string, object> FindSaved(string accountId)
        {
            if (_saved == null || !_saved.ContainsKey(accountId))
            {
                return null;
            }
            return Json.Obj(_saved[accountId]);
        }

        private void LoadSettings()
        {
            _loadedSettings = true;
            try
            {
                if (!File.Exists(SettingsPath))
                {
                    return;
                }
                var document = Json.Obj(Json.Parse(File.ReadAllText(SettingsPath)));
                var accounts = document == null ? null : Json.Obj(document, "accounts");
                if (accounts != null)
                {
                    _saved = accounts;
                }
            }
            catch
            {
                // A broken settings file must never stop the page opening.
            }
        }

        private void ApplySettings(TrackRow row, Dictionary<string, object> settings)
        {
            if (row == null || settings == null)
            {
                return;
            }
            var path = Json.Get(settings, "path");
            if (path.Length > 0 && row.PathBox != null)
            {
                row.PathBox.Text = path;
            }
            var volume = Json.GetNum(settings, "volume", 100.0);
            var boost = Json.GetNum(settings, "boost", 100.0);
            if (row.VolumeSlider != null)
            {
                row.VolumeSlider.Value = Math.Max(0, Math.Min(200, volume));
            }
            if (row.BoostSlider != null)
            {
                row.BoostSlider.Value = Math.Max(0, Math.Min(300, boost));
            }
            var loop = Json.GetFlag(settings, "loop");
            if (row.LoopBox != null)
            {
                row.LoopBox.IsChecked = loop;
            }
        }

        private void SaveSettingsSoon()
        {
            if (!_loadedSettings || _saveTimer == null)
            {
                return;
            }
            _saveTimer.Stop();
            _saveTimer.Start();
        }

        private void SaveSettings()
        {
            try
            {
                var accounts = new Dictionary<string, object>();
                foreach (var row in _rows)
                {
                    accounts[row.AccountId] = Json.New(new object[]
                    {
                        "path", row.Path,
                        "volume", row.Volume,
                        "boost", row.Boost,
                        "loop", row.Loop
                    });
                }
                var document = Json.New(new object[]
                {
                    "format", 1,
                    "savedUtc", DateTime.UtcNow.ToString("o"),
                    "accounts", accounts
                });
                File.WriteAllText(SettingsPath, Json.Write(document));
                _saved = accounts;
            }
            catch
            {
                // Never interrupt playing music because a save failed.
            }
        }

        // -- tiny helpers ------------------------------------------------

        /// <summary>A link is anything the engine can resolve: a direct media
        /// URL, YouTube, Spotify or Apple Music. Everything else must be a
        /// real file on this PC.</summary>
        private static bool IsLink(string path)
        {
            return path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                   path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        }

        private static string DisplayName(string path)
        {
            if (IsLink(path))
            {
                return path.Length <= 60 ? path : path.Substring(0, 57) + "…";
            }
            return System.IO.Path.GetFileName(path);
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
