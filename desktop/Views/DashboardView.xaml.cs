using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>The landing page with account status and shortcuts to common tasks.</summary>
    public partial class DashboardView : UserControl, IPage
    {
        private readonly List<string> _pending = new List<string>();
        private bool _requirementsBuilt;
        private bool _flushing;
        private bool _logShown;

        public DashboardView()
        {
            InitializeComponent();
            BuildPendingRequirements();
        }

        /// <summary>
        /// Draw the whole capability strip immediately, with each line saying
        /// it is being checked.  The card then fills in as the engine answers,
        /// instead of being one blank "checking…" sentence for five seconds.
        /// </summary>
        private void BuildPendingRequirements()
        {
            Reqs.Children.Clear();
            foreach (var name in new[]
            {
                "Python", "discord.py-self", "Voice encryption (DAVE)",
                "Opus audio", "Live listen", "Sound output", "ffmpeg",
                "Music links (yt-dlp)"
            })
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 9) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });

                var dot = new Border
                {
                    Width = 8,
                    Height = 8,
                    CornerRadius = new CornerRadius(8),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 10, 0),
                    Background = Theme.Brush("Text3")
                };
                Grid.SetColumn(dot, 0);
                row.Children.Add(dot);

                var label = new TextBlock
                {
                    Text = name + "  ·  checking…",
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Theme.Brush("Text3")
                };
                Grid.SetColumn(label, 1);
                row.Children.Add(label);
                Reqs.Children.Add(row);
            }
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }

            var online = 0;
            var inVoice = 0;
            var playing = 0;
            var needsAttention = 0;
            var accountNotices = new List<string>();
            var servers = new System.Collections.Generic.HashSet<string>();
            foreach (var account in state.Accounts)
            {
                if (!string.IsNullOrEmpty(account.Error))
                {
                    needsAttention++;
                    var name = string.IsNullOrEmpty(account.Name) ? account.Id : account.Name;
                    accountNotices.Add(name + ": " + account.Error);
                }
                if (account.LoggedIn)
                {
                    online++;
                }
                if (account.InVoice)
                {
                    inVoice++;
                }
                if (account.Playing)
                {
                    playing++;
                }
                foreach (var guild in account.Guilds)
                {
                    if (guild.Id.Length > 0)
                    {
                        servers.Add(guild.Id);
                    }
                }
            }

            TileAccounts.Text = state.Accounts.Count.ToString();
            TileOnline.Text = online.ToString();
            TileVoice.Text = inVoice.ToString();
            TilePlaying.Text = playing.ToString();
            TileRouting.Text = Routing(state).ToString();
            TileServers.Text = (servers.Count > 0 ? servers.Count : state.Guilds.Count).ToString();
            TileListen.Text = state.Listen != null && state.Listen.Active ? "1" : "0";

            // The line is about the accounts, not about the engine: this is
            // one program, so there is no "engine connected" banner to show.
            var status = state.Accounts.Count == 0
                ? "no accounts stored yet"
                : online > 0
                    ? online + " of " + state.Accounts.Count + " account(s) online"
                    : state.Accounts.Count + " account(s) stored  ·  none connected";
            if (needsAttention > 0)
            {
                status += "  ·  " + needsAttention +
                    (needsAttention == 1
                        ? " account needs attention"
                        : " accounts need attention");
            }
            EngineStatusText.Text = status;
            EngineStatusDot.Background = Theme.Brush(needsAttention > 0
                ? "Warn"
                : online > 0 ? "Ok" : "Text3");
            QuickAccountsButton.Content = needsAttention > 0
                ? "Review accounts (" + needsAttention + ")"
                : "Add account";
            QuickAccountsButton.ToolTip = needsAttention > 0
                ? "Open Accounts to review the reported account statuses. No account is disconnected automatically."
                : "Open Accounts to add or manage accounts.";
            AccountAttentionCard.Visibility = accountNotices.Count > 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            AccountAttentionDetails.Text = string.Join(Environment.NewLine, accountNotices.ToArray());
            EngineStatusUptime.Text = state.UptimeText.Length == 0 ? "up 0:00" : "up " + state.UptimeText;
            EngineStatusAccounts.Text = ShortPath(state.AccountsFile);

            if (!string.IsNullOrEmpty(state.Version))
            {
                BetaChip.Text = "BETA " + state.Version;
            }

            var capabilitiesPending = state.Capabilities != null &&
                                      state.Capabilities.ContainsKey("_pending");
            if (!_requirementsBuilt && !capabilitiesPending)
            {
                BuildRequirements(state.Capabilities);
                _requirementsBuilt = true;
            }
        }

        /// <summary>The log panel is closed until someone asks for it.</summary>
        private void OnToggleLog(object sender, RoutedEventArgs e)
        {
            _logShown = !_logShown;
            LogCard.Visibility = _logShown ? Visibility.Visible : Visibility.Collapsed;
            LogToggle.Content = _logShown ? "Hide log" : "Show log";
            if (_logShown)
            {
                Log.ScrollToEnd();
            }
        }

        private void OnQuickAccounts(object sender, RoutedEventArgs e)
        {
            Go("Accounts");
        }

        private void OnQuickJoin(object sender, RoutedEventArgs e)
        {
            Go("Join Server");
        }

        private void OnQuickChat(object sender, RoutedEventArgs e)
        {
            Go("Mini Discord");
        }

        private void OnQuickVoice(object sender, RoutedEventArgs e)
        {
            Go("Voice");
        }

        private void OnQuickListen(object sender, RoutedEventArgs e)
        {
            Go("Live Listen");
        }

        private async void OnLeaveAllVoice(object sender, RoutedEventArgs e)
        {
            if (!Ui.Ask("Everyone leave voice?",
                        "Every account currently in a voice channel leaves it. Accounts stay connected.",
                        "All leave", "Stay"))
            {
                return;
            }

            var reply = await Ui.Run("voice.leave", Json.New(), "could not leave voice");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Leaving voice…"));
            }
        }

        private void OnQuickReactions(object sender, RoutedEventArgs e)
        {
            Go("Reactions");
        }

        private void OnQuickCopy(object sender, RoutedEventArgs e)
        {
            Go("Copy Me");
        }

        private void OnQuickPaste(object sender, RoutedEventArgs e)
        {
            Go("Paste Me");
        }

        private void OnQuickRouting(object sender, RoutedEventArgs e)
        {
            Go("Routing");
        }

        private static void Go(string page)
        {
            if (Ui.Shell != null)
            {
                Ui.Shell.ShowPage(page);
            }
        }

        private static string ShortPath(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "accounts.json";
            }
            var name = System.IO.Path.GetFileName(path);
            return string.IsNullOrEmpty(name) ? path : name;
        }

        /// <summary>
        /// Called from the log thread, so the text is parked and put on
        /// screen by the dispatcher instead of being touched here.
        /// </summary>
        public void AddLog(string line)
        {
            if (string.IsNullOrEmpty(line))
            {
                return;
            }
            lock (_pending)
            {
                _pending.Add(line);
                if (_flushing)
                {
                    return;
                }
                _flushing = true;
            }

            var dispatcher = Dispatcher;
            if (dispatcher == null)
            {
                return;
            }
            dispatcher.BeginInvoke(new Action(FlushLog));
        }

        private void FlushLog()
        {
            List<string> lines;
            lock (_pending)
            {
                lines = new List<string>(_pending);
                _pending.Clear();
                _flushing = false;
            }

            if (Log.Text.Length > 60000)
            {
                Log.Text = Log.Text.Substring(Log.Text.Length - 30000);
            }

            foreach (var line in lines)
            {
                Log.AppendText(line + Environment.NewLine);
            }
            Log.ScrollToEnd();
        }

        private void BuildRequirements(Dictionary<string, object> capabilities)
        {
            Reqs.Children.Clear();

            var checkError = Text(capabilities, "_check_error");
            if (checkError.Length > 0)
            {
                AddNote("Could not check installed capabilities: " + checkError);
                return;
            }

            AddRequirement("Python", Text(capabilities, "python"));
            AddRequirement("discord.py-self", Text(capabilities, "discord"));
            AddRequirement("Voice encryption (DAVE)", Text(capabilities, "davey"));
            AddRequirement("Opus audio", Text(capabilities, "opus"));
            AddRequirement("Live listen", Text(capabilities, "listen"));
            AddRequirement("Sound output", Text(capabilities, "speaker"));
            AddRequirement("ffmpeg", Text(capabilities, "ffmpeg").Length > 0
                ? "available"
                : "missing");

            // yt-dlp is optional: without it local files still play, but page
            // links (YouTube, Spotify, Apple) cannot be turned into audio.
            var ytdlp = Text(capabilities, "ytdlp");
            if (ytdlp.Length > 0)
            {
                AddRequirement("Music links (yt-dlp)", ytdlp);
            }
            else
            {
                AddNote("yt-dlp is not installed, so YouTube/Spotify/Apple " +
                        "links are turned away. Local MP3, WAV, OGG, FLAC and " +
                        "MP4 files still play. Run Alvoxa.bat to install it.");
            }

            var missing = new List<string>();
            if (!Healthy(capabilities, "discord"))
            {
                missing.Add("discord.py-self");
            }
            if (!Healthy(capabilities, "opus"))
            {
                missing.Add("the opus library");
            }
            if (Text(capabilities, "ffmpeg").Length == 0)
            {
                missing.Add("ffmpeg");
            }
            if (missing.Count > 0)
            {
                AddNote("Missing: " + string.Join(", ", missing.ToArray()) +
                        ". Accounts can still log in, but voice and music will not work.");
            }
        }

        private void AddRequirement(string name, string value)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 9) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var dot = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(8),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                Background = value.Length == 0 ? Theme.Brush("Bad") : Theme.Brush("Ok")
            };
            Grid.SetColumn(dot, 0);
            row.Children.Add(dot);

            var label = new TextBlock
            {
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                Foreground = value.Length == 0 ? Theme.Brush("Bad") : Theme.Brush("Text")
            };
            label.Text = value.Length == 0 ? name + " - missing" : name;
            if (value.Length > 0 && value != "yes")
            {
                label.Text = name + "  " + value;
            }
            Grid.SetColumn(label, 1);
            row.Children.Add(label);

            Reqs.Children.Add(row);
        }

        private void AddNote(string text)
        {
            var note = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                Foreground = Theme.Brush("Warn")
            };
            Reqs.Children.Add(note);
        }

        private static string Text(Dictionary<string, object> capabilities, string key)
        {
            if (capabilities == null || !capabilities.ContainsKey(key))
            {
                return "";
            }
            var raw = capabilities[key];
            if (raw is bool)
            {
                return (bool)raw ? "yes" : "";
            }
            return Json.Str(raw, "").Trim();
        }

        /// <summary>How many accounts are being driven by a route right now.
        /// The engine writes the step into the account's note, so this is the
        /// same information the routing cards show, counted.</summary>
        private static int Routing(EngineState state)
        {
            var count = 0;
            if (state == null)
            {
                return count;
            }
            foreach (var account in state.Accounts)
            {
                var note = account.Note ?? "";
                if (note.StartsWith("Route ") || note.StartsWith("Spam ") ||
                    note.StartsWith("Play & leave ") ||
                    note.StartsWith("Starting route") ||
                    note.StartsWith("Waiting "))
                {
                    count++;
                }
            }
            return count;
        }

        private static bool Healthy(Dictionary<string, object> capabilities, string key)
        {
            if (capabilities == null || !capabilities.ContainsKey(key))
            {
                return false;
            }
            var raw = capabilities[key];
            if (raw is bool)
            {
                return (bool)raw;
            }
            return Json.Str(raw, "").Length > 0;
        }
    }
}
