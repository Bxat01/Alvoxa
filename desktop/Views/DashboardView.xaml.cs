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
            var servers = new System.Collections.Generic.HashSet<string>();
            foreach (var account in state.Accounts)
            {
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
            TileServers.Text = (servers.Count > 0 ? servers.Count : state.Guilds.Count).ToString();
            TileListen.Text = state.Listen != null && state.Listen.Active ? "1" : "0";

            // The line is about the accounts, not about the engine: this is
            // one program, so there is no "engine connected" banner to show.
            EngineStatusText.Text = state.Accounts.Count == 0
                ? "no accounts stored yet"
                : online > 0
                    ? online + " of " + state.Accounts.Count + " account(s) online"
                    : state.Accounts.Count + " account(s) stored  ·  none connected";
            EngineStatusDot.Background = Theme.Brush(online > 0 ? "Ok" : "Text3");
            EngineStatusUptime.Text = state.UptimeText.Length == 0 ? "up 0:00" : "up " + state.UptimeText;
            EngineStatusAccounts.Text = ShortPath(state.AccountsFile);

            if (!string.IsNullOrEmpty(state.Version))
            {
                BetaChip.Text = "BETA " + state.Version;
            }

            if (!_requirementsBuilt)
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

            AddRequirement("Python", Text(capabilities, "python"));
            AddRequirement("discord.py-self", Text(capabilities, "discord"));
            AddRequirement("Voice encryption (DAVE)", Text(capabilities, "davey"));
            AddRequirement("Opus audio", Text(capabilities, "opus"));
            AddRequirement("Live listen", Text(capabilities, "listen"));
            AddRequirement("Sound output", Text(capabilities, "speaker"));
            AddRequirement("ffmpeg", Text(capabilities, "ffmpeg").Length > 0
                ? "available"
                : "missing");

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
