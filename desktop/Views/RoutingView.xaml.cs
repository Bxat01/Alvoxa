using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// Routing: line accounts up against channels and send the whole list in
    /// one go. The plan lives here, in the window, until it is dispatched -
    /// the engine only ever sees finished moves.
    /// </summary>
    public partial class RoutingView : UserControl, IPage
    {
        private readonly ObservableCollection<RouteRow> _routes = new ObservableCollection<RouteRow>();
        private EngineState _state;

        public RoutingView()
        {
            InitializeComponent();
            Routes.ItemsSource = _routes;
            Picker.SelectionChanged += delegate
            {
                Channels.Focus = Picker.CheckedIdArray();
                UpdateHint();
            };
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            Channels.Focus = Picker.CheckedIdArray();
            Channels.Apply(state);

            // A planned move for an account that has since been removed is
            // no longer a move.
            for (var i = _routes.Count - 1; i >= 0; i--)
            {
                if (state.FindAccount(_routes[i].Id) == null)
                {
                    _routes.RemoveAt(i);
                }
            }

            EmptyHint.Visibility = _routes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            UpdateHint();
        }

        private void UpdateHint()
        {
            var ticked = Picker.CheckedIdArray().Length;
            var channel = Channels.HasChannel
                ? "#" + Channels.SelectedChannelName
                : "no channel";

            if (ticked == 0)
            {
                AssignHint.Text = _routes.Count == 0
                    ? "Tick some accounts. The server list then says which of them are in each server."
                    : _routes.Count + " move(s) planned. Press Dispatch all to send them.";
                return;
            }

            AssignHint.Text = ticked + " ticked  ·  " + channel + "  ·  press Assign to add them to the list.";
        }

        private void OnAssign(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick the accounts you want to move.", true);
                return;
            }
            if (!Channels.HasChannel)
            {
                Ui.Tell("Pick a destination channel first.", true);
                return;
            }
            if (_state == null)
            {
                return;
            }

            var placed = 0;
            var skipped = 0;
            foreach (var id in ids)
            {
                var account = _state.FindAccount(id);
                if (account == null)
                {
                    continue;
                }

                // An account that has never joined the server cannot be moved
                // inside it, so it is skipped and counted rather than planned.
                if (!InGuild(account, Channels.SelectedGuildId))
                {
                    skipped++;
                    continue;
                }

                // Re-assigning an account replaces its old destination rather
                // than adding a second move for it.
                RouteRow existing = null;
                foreach (var row in _routes)
                {
                    if (row.Id == id)
                    {
                        existing = row;
                        break;
                    }
                }

                if (existing == null)
                {
                    existing = RouteRow.From(account, "");
                    _routes.Add(existing);
                }

                existing.Place(Channels.SelectedGuildId,
                               Channels.SelectedGuildName,
                               Channels.SelectedChannelId,
                               Channels.SelectedChannelName);
                placed++;
            }

            EmptyHint.Visibility = Visibility.Collapsed;
            UpdateHint();

            if (skipped > 0)
            {
                Ui.Tell(placed + " planned · " + skipped +
                        " skipped, because " + (skipped == 1 ? "it is" : "they are") +
                        " not in " + Channels.SelectedGuildName + ".", true);
            }
        }

        /// <summary>Whether an account is already in a server.</summary>
        private static bool InGuild(AccountState account, string guildId)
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

        private void OnClearRow(object sender, RoutedEventArgs e)
        {
            var button = sender as FrameworkElement;
            var row = button == null ? null : button.Tag as RouteRow;
            if (row != null)
            {
                _routes.Remove(row);
                EmptyHint.Visibility = _routes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                UpdateHint();
            }
        }

        private void OnClearAll(object sender, RoutedEventArgs e)
        {
            if (_routes.Count == 0)
            {
                return;
            }
            if (!Ui.Ask("Clear the list?",
                        "The " + _routes.Count + " planned move(s) are dropped. Nothing is sent, " +
                        "and no account changes channel.",
                        "Clear it", "Keep"))
            {
                return;
            }
            _routes.Clear();
            EmptyHint.Visibility = Visibility.Visible;
            UpdateHint();
        }

        private async void OnDispatch(object sender, RoutedEventArgs e)
        {
            if (_routes.Count == 0)
            {
                Ui.Tell("There is nothing planned to dispatch.", true);
                return;
            }

            var intents = new System.Collections.ArrayList();
            foreach (var row in _routes)
            {
                intents.Add(Json.New(new object[]
                {
                    "id", row.Id,
                    "guild_id", row.GuildId,
                    "channel_id", row.ChannelId
                }));
            }

            var count = _routes.Count;
            var reply = await Ui.Run(
                "voice.route",
                Json.New(new object[] { "intents", intents }),
                "could not dispatch");

            if (reply == null)
            {
                return;
            }

            _routes.Clear();
            EmptyHint.Visibility = Visibility.Visible;
            UpdateHint();
            Ui.Tell(Json.Get(reply, "message", "Sending " + count + " account(s)…"));
        }
    }
}
