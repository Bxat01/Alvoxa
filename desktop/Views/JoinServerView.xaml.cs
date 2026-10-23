using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// Paste an invite, pick who should accept it.
    ///
    /// The invite is read first so the name of the server is on screen
    /// before anything is joined - joining the wrong server with six
    /// accounts at once is not something you can undo in a hurry.
    ///
    /// Each account joins on its own, so each one gets its own answer back:
    /// joined, waiting on a captcha, or the reason it could not.  Silence is
    /// the one thing this page must never do.
    /// </summary>
    public partial class JoinServerView : UserControl, IPage
    {
        private EngineState _state;
        private string _checkedInvite = "";
        private string _checkedGuild = "";

        /// <summary>Who was asked to join, and what should be reported for
        /// them while we wait.</summary>
        private readonly Dictionary<string, string> _watch = new Dictionary<string, string>();
        private DateTime _asked = DateTime.MinValue;
        private DispatcherTimer _ticker;

        public JoinServerView()
        {
            InitializeComponent();
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);

            var ready = 0;
            foreach (var account in state.Accounts)
            {
                if (account.LoggedIn)
                {
                    ready++;
                }
            }
            Picker.SetFilter(account => account.LoggedIn);

            Subtitle.Text = ready == 0
                ? "No account is signed in yet, and an invite can only be used by a signed-in account. Connect some on the Accounts page."
                : "Paste an invite and choose who goes in. " + ready +
                  " account(s) are ready to use it.";

            PaintResults();
        }

        private void OnInviteChanged(object sender, TextChangedEventArgs e)
        {
            // the card describes the invite that was checked, not the text
            // that happens to be in the box now
            if (InviteBox.Text.Trim() != _checkedInvite)
            {
                PreviewCard.Visibility = Visibility.Collapsed;
            }
        }

        private async void OnCheck(object sender, RoutedEventArgs e)
        {
            var invite = InviteBox.Text.Trim();
            if (invite.Length == 0)
            {
                Ui.Tell("Paste an invite link first.", true);
                return;
            }

            PreviewCard.Visibility = Visibility.Collapsed;
            var reply = await Ui.Run(
                "invites.resolve",
                Json.New(new object[] { "invite", invite }),
                "could not read that invite");
            if (reply == null)
            {
                return;
            }

            if (!Json.GetFlag(reply, "ok"))
            {
                Ui.Tell(Json.Get(reply, "error", "That invite could not be read."), true);
                return;
            }

            _checkedInvite = invite;

            PreviewName.Text = Json.Get(reply, "guild_name", "(no name)");
            _checkedGuild = Json.Get(reply, "guild_id");

            var members = Json.GetInt(reply, "members");
            var online = Json.GetInt(reply, "online");
            var channel = Json.Get(reply, "channel_name");

            var meta = members + " members";
            if (online > 0)
            {
                meta += ", " + online + " online";
            }
            if (channel.Length > 0)
            {
                meta += "  ·  lands in #" + channel;
            }
            PreviewMeta.Text = meta;

            var known = Json.GetFlag(reply, "already_in");
            PreviewChip.Text = known ? "ALREADY IN" : "NEW";
            PreviewChipWrap.Visibility = Visibility.Visible;
            PreviewCard.Visibility = Visibility.Visible;
        }

        private void OnTickConnected(object sender, RoutedEventArgs e)
        {
            Picker.TickAll();
        }

        private async void OnJoin(object sender, RoutedEventArgs e)
        {
            var invite = InviteBox.Text.Trim();
            if (invite.Length == 0)
            {
                Ui.Tell("Paste an invite link first.", true);
                return;
            }

            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account to join with.", true);
                return;
            }

            _watch.Clear();
            foreach (var id in ids)
            {
                _watch[id] = "";
            }
            _asked = DateTime.UtcNow;
            PaintResults();
            StartTicker();

            var reply = await Ui.Run(
                "invites.join",
                Json.New(new object[]
                {
                    "ids", Ui.ToArrayList(ids),
                    "invite", invite
                }),
                "could not join");

            if (reply == null)
            {
                return;
            }
            Ui.Tell(Json.Get(reply, "message", "Joining with " + ids.Length + " account(s)…"));
        }

        // -- what happened to each one -------------------------------------

        /// <summary>
        /// How long an account is given before the page admits it has heard
        /// nothing - long enough for Discord to answer a slow accept, short
        /// enough that nobody sits watching a spinner forever.
        /// </summary>
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(25.0);

        private void StartTicker()
        {
            if (_ticker == null)
            {
                _ticker = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
                _ticker.Tick += delegate { Tick(); };
            }
            _ticker.Start();
        }

        private void Tick()
        {
            PaintResults();
            if (DateTime.UtcNow - _asked > Patience + TimeSpan.FromSeconds(5.0))
            {
                _ticker.Stop();
            }
        }

        private void PaintResults()
        {
            if (_watch.Count == 0 || ResultsCard == null)
            {
                return;
            }
            ResultsCard.Visibility = Visibility.Visible;
            Results.Children.Clear();

            foreach (var pair in _watch)
            {
                var account = Find(pair.Key);
                string status;
                Brush ink;

                if (account == null)
                {
                    status = "this account is gone";
                    ink = RowSync.Offline;
                }
                else if (!string.IsNullOrEmpty(account.Error))
                {
                    status = account.Error;
                    ink = RowSync.Broken;
                }
                else if (!string.IsNullOrEmpty(account.Note))
                {
                    status = account.Note;
                    ink = RowSync.Online;
                }
                else if (Landed(account))
                {
                    status = "joined";
                    ink = RowSync.Online;
                }
                else if (DateTime.UtcNow - _asked < Patience)
                {
                    status = account.LoggedIn ? "joining…" : "not connected";
                    ink = RowSync.Offline;
                }
                else
                {
                    status = "no answer from Discord yet";
                    ink = RowSync.Offline;
                }

                var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                row.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1.0, GridUnitType.Star)
                });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var name = new TextBlock
                {
                    Text = account == null ? ("account " + pair.Key) : account.Name,
                    Style = (Style)FindResource("TRow"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var state = new TextBlock
                {
                    Text = status,
                    Style = (Style)FindResource("TCap"),
                    Foreground = ink,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    MaxWidth = 420
                };

                Grid.SetColumn(name, 0);
                Grid.SetColumn(state, 1);
                row.Children.Add(name);
                row.Children.Add(state);
                Results.Children.Add(row);
            }
        }

        /// <summary>True once the account really is in the server being
        /// joined - the surest sign an accept worked, whatever else the
        /// engine happens to be saying at the time.</summary>
        private bool Landed(AccountState account)
        {
            if (_checkedGuild.Length == 0)
            {
                return false;
            }
            foreach (var guild in account.Guilds)
            {
                if (guild.Id == _checkedGuild)
                {
                    return true;
                }
            }
            return false;
        }

        private AccountState Find(string id)
        {
            if (_state == null || string.IsNullOrEmpty(id))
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
    }
}
