using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// Servers: one account's server list, straight out of the engine, with a
    /// Leave button on each row.
    ///
    /// The list comes from the account's own gateway connection rather than
    /// from a fresh request, so it is there the moment the page opens and it
    /// keeps itself right when something changes elsewhere.
    /// </summary>
    public partial class ServersView : UserControl, IPage
    {
        private readonly ObservableCollection<GuildTileRow> _rows = new ObservableCollection<GuildTileRow>();

        private EngineState _state;
        private string _accountId = "";
        private string _term = "";

        public ServersView()
        {
            InitializeComponent();

            Servers.ItemsSource = _rows;
            Filter.TextChanged += delegate { _term = Filter.Text.Trim(); Rebuild(); };
            Picker.SelectionChanged += OnAccountPicked;
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);

            // Follow whichever account is ticked; if none is, fall back to the
            // first one that is actually connected so the page is never blank
            // for no good reason.
            var picked = Picker.SelectedId;
            if (picked.Length == 0)
            {
                picked = FirstOnline(state);
            }
            if (picked != _accountId)
            {
                _accountId = picked;
            }

            Rebuild();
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

        private void OnAccountPicked()
        {
            _accountId = Picker.SelectedId;
            Rebuild();
        }

        private void Rebuild()
        {
            var account = Find(_accountId);

            var fresh = new List<GuildTileRow>();
            if (account != null)
            {
                foreach (var guild in account.Guilds)
                {
                    if (_term.Length > 0 &&
                        (guild.Name ?? "").IndexOf(_term, StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        continue;
                    }
                    var row = new GuildTileRow(guild.Id, guild.Name);
                    row.Icon = guild.Icon;
                    row.Sub = "id " + guild.Id;
                    fresh.Add(row);
                }
            }

            RowSync.Apply(_rows, fresh, row => row.Id, (current, next) => current.Absorb(next));

            CountText.Text = _rows.Count == 1 ? "1 server" : _rows.Count + " servers";
            Subtitle.Text = account == null
                ? "Every server each account is in, with a way out of the ones you are done with."
                : Describe(account, _rows.Count);

            if (_rows.Count == 0)
            {
                Empty.Text = account == null
                    ? "Pick an account on the left to see its servers."
                    : _term.Length > 0
                        ? "Nothing here matches \"" + _term + "\"."
                        : account.LoggedIn
                            ? "This account is not in any servers."
                            : "This account is not connected, so its servers are not known yet.";
                Empty.Visibility = Visibility.Visible;
            }
            else
            {
                Empty.Visibility = Visibility.Collapsed;
            }
        }

        private static string Describe(AccountState account, int shown)
        {
            var total = account.Guilds.Count;
            var note = "Showing " + shown + " of " + total + " server" + (total == 1 ? "" : "s") +
                       " " + (account.Name ?? "this account") + " is in.";
            if (!account.LoggedIn)
            {
                note += " It is not connected right now, so this is the last list the engine saw.";
            }
            return note;
        }

        private AccountState Find(string id)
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

        // -- leaving -----------------------------------------------------

        private async void OnLeave(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null || _accountId.Length == 0)
            {
                return;
            }

            var account = Find(_accountId);
            var who = account == null ? "this account" : account.Name;

            if (!Ui.Ask("Leave server",
                        who + " will leave \"" + row.Name + "\". " +
                        "You would need an invite to get back in. Continue?",
                        "Leave it", "Keep it"))
            {
                return;
            }

            var reply = await Ui.Run("guilds.leave",
                Json.New(new object[] { "ids", Ui.ToArrayList(new[] { _accountId }),
                                        "guild_id", row.Id }),
                "could not leave that server");

            if (reply == null)
            {
                return;
            }
            Ui.Tell(Json.Get(reply, "message", "Left " + row.Name + "."));
        }

        private static GuildTileRow RowOf(object sender)
        {
            var element = sender as FrameworkElement;
            return element == null ? null : element.DataContext as GuildTileRow;
        }
    }
}
