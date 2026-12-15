using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Alvoxa
{
    /// <summary>
    /// Friends: look at what each account already has, add one person from
    /// every ticked account at once, remove a friend, and set a status.
    ///
    /// "Add Me" and "My Friends" are the same feature seen from both ends, so
    /// they live on one page: the left is who acts, the right is the list.
    ///
    /// Every ticked account gets its own section on the right, with a heading
    /// that says whose list it is, so ticking three accounts never turns into
    /// one long list nobody can attribute to anyone.
    /// </summary>
    public partial class FriendsView : UserControl, IPage
    {
        private EngineState _state;
        private string _shownKey = "";
        private string _pendingKey = "";
        private bool _busy;
        private bool _autoPicked;

        private sealed class FriendGroup
        {
            public string AccountId = "";
            public string Name = "";
            public string UserId = "";
            public string AvatarHash = "";
            public bool LoggedIn;
            public string Error = "";
            public List<object> Items = new List<object>();
            public int Friends;
            public int Requests;
        }

        public FriendsView()
        {
            InitializeComponent();
            Picker.SelectionChanged += delegate { FollowSelection(); };
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            // Open on the first account, so the page is never an empty shell:
            // ticking one by hand is what the list needs, and this is that
            // tick, once.
            if (!_autoPicked && Picker.CheckedIdArray().Length == 0 &&
                state.Accounts.Count > 0)
            {
                _autoPicked = true;
                Picker.SelectFirst();
            }
            FollowSelection();
        }

        private void PaintWhose()
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                WhoseText.Text = "tick an account on the left";
                return;
            }
            if (ids.Length == 1)
            {
                var account = _state == null ? null : _state.FindAccount(ids[0]);
                WhoseText.Text = account == null
                    ? "one account"
                    : "as " + account.Name;
                return;
            }
            WhoseText.Text = ids.Length + " accounts, grouped below";
        }

        /// <summary>Ticking another account (or unticking one) reloads the
        /// grouped list.  The same selection is left alone, so the regular
        /// state snapshots do not restart the read every second.</summary>
        private void FollowSelection()
        {
            PaintWhose();
            var ids = Picker.CheckedIdArray();
            var key = string.Join(",", ids);
            if (key.Length == 0)
            {
                _shownKey = "";
                ShowHint("Tick one or more accounts on the left to read their friends.");
                return;
            }
            if (key == _shownKey)
            {
                return;
            }
            var ignored = LoadGroups(ids.ToList());
        }

        private async void OnRefresh(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick an account on the left first.", true);
                return;
            }
            _shownKey = "";
            await LoadGroups(ids.ToList());
        }

        private async Task LoadGroups(List<string> ids)
        {
            if (ids == null || ids.Count == 0)
            {
                return;
            }
            // Remember the newest selection even while a load is in flight, so
            // ticking another account mid-read still ends on the right list
            // instead of being silently dropped.
            _pendingKey = string.Join(",", ids);
            if (_busy)
            {
                return;
            }
            _busy = true;
            try
            {
                while (_pendingKey.Length > 0)
                {
                    var key = _pendingKey;
                    _pendingKey = "";
                    var wanted = key
                        .Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                        .ToList();
                    if (wanted.Count == 0)
                    {
                        continue;
                    }
                    ShowHint(wanted.Count == 1
                        ? "Reading the friend list…"
                        : "Reading " + wanted.Count + " friend lists…");

                    var loaded = new List<FriendGroup>();
                    foreach (var id in wanted)
                    {
                        var account = _state == null ? null : _state.FindAccount(id);
                        var group = new FriendGroup
                        {
                            AccountId = id,
                            Name = account == null ? id : account.Name,
                            UserId = account == null ? "" : account.UserId,
                            AvatarHash = account == null ? "" : account.AvatarHash,
                            LoggedIn = account != null && account.LoggedIn
                        };
                        var reply = await Ui.Run("friends.list",
                                                 Json.New(new object[] { "id", id }),
                                                 "could not read the friend list");
                        if (reply == null)
                        {
                            group.Error = "could not be read. Is the account connected?";
                        }
                        else
                        {
                            group.Items = Json.Arr(reply, "friends") ?? new List<object>();
                        }
                        loaded.Add(group);
                    }

                    // A newer tick arrived while this read was running: drop
                    // this answer and take the newer selection instead.
                    if (_pendingKey.Length > 0)
                    {
                        continue;
                    }
                    _shownKey = key;
                    PaintGroups(loaded);
                }
            }
            finally
            {
                _busy = false;
            }
        }

        private void ShowHint(string text)
        {
            FriendList.Children.Clear();
            FriendList.Children.Add(new TextBlock
            {
                Style = Res("TCap"),
                Margin = new Thickness(16, 10, 16, 10),
                TextWrapping = TextWrapping.Wrap,
                Text = text
            });
            CountText.Text = "";
        }

        private void PaintGroups(List<FriendGroup> groups)
        {
            FriendList.Children.Clear();
            if (groups == null || groups.Count == 0)
            {
                ShowHint("No accounts to show.");
                return;
            }

            var friendTotal = 0;
            var requestTotal = 0;
            var multiple = groups.Count > 1;
            for (var index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                if (index > 0)
                {
                    // A clear break between one account's list and the next.
                    FriendList.Children.Add(new Border
                    {
                        Height = 1,
                        Background = Ink("Line"),
                        Margin = new Thickness(16, 12, 16, 0)
                    });
                }
                FriendList.Children.Add(BuildGroupHeader(group, multiple));

                if (group.Error.Length > 0)
                {
                    FriendList.Children.Add(new TextBlock
                    {
                        Style = Res("TCap"),
                        Margin = new Thickness(16, 6, 16, 8),
                        TextWrapping = TextWrapping.Wrap,
                        Text = group.Name + ": " + group.Error
                    });
                    continue;
                }
                if (group.Items.Count == 0)
                {
                    FriendList.Children.Add(new TextBlock
                    {
                        Style = Res("TCap"),
                        Margin = new Thickness(16, 6, 16, 8),
                        TextWrapping = TextWrapping.Wrap,
                        Text = group.Name + " has no friends or requests yet."
                    });
                    continue;
                }

                foreach (var raw in group.Items)
                {
                    var map = Json.Obj(raw);
                    if (map == null)
                    {
                        continue;
                    }
                    var kind = Json.Get(map, "kind", "friend");
                    if (kind == "friend")
                    {
                        group.Friends++;
                        friendTotal++;
                    }
                    else
                    {
                        group.Requests++;
                        requestTotal++;
                    }
                    FriendList.Children.Add(BuildRow(map, kind, group));
                }
            }

            CountText.Text = friendTotal + (friendTotal == 1 ? " friend" : " friends") +
                             (requestTotal > 0
                                 ? " · " + requestTotal + " request" +
                                   (requestTotal == 1 ? "" : "s")
                                 : "");
            PaintWhose();
        }

        /// <summary>The heading of one account's section: whose list this is,
        /// whether the account is connected, and how much is in it.</summary>
        private FrameworkElement BuildGroupHeader(FriendGroup group, bool multiple)
        {
            var shell = new Border
            {
                Background = Bg("Bg1"),
                BorderBrush = Ink("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(16, multiple ? 12 : 2, 16, 6)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = new Border
            {
                Width = 28,
                Height = 28,
                CornerRadius = new CornerRadius(14),
                Background = RowSync.Avatar(group.Name),
                Margin = new Thickness(0, 0, 9, 0)
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(group.Name),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.AvatarInk(group.Name),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            avatarGrid.Children.Add(new AvatarImage
            {
                UserId = group.UserId,
                Hash = group.AvatarHash
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            grid.Children.Add(avatar);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = group.Name,
                Style = Res("TRow"),
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            text.Children.Add(new TextBlock
            {
                Style = Res("TCap"),
                Margin = new Thickness(0, 2, 0, 0),
                Text = group.LoggedIn ? "connected account" : "offline account"
            });
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var count = group.Items.Count + (group.Items.Count == 1 ? " entry" : " entries");
            var tally = new TextBlock
            {
                Style = Res("TCap"),
                Text = count,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tally, 2);
            grid.Children.Add(tally);

            shell.Child = grid;
            return shell;
        }

        private FrameworkElement BuildRow(Dictionary<string, object> map, string kind,
                                          FriendGroup group)
        {
            var userId = Json.Get(map, "id");
            var name = Json.Get(map, "name");
            if (name.Length == 0)
            {
                name = Json.Get(map, "tag");
            }
            var status = Json.Get(map, "status", "offline");
            var pending = kind != "friend";

            var shell = new Border
            {
                Background = Bg("Bg2"),
                BorderBrush = Ink("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 7, 8, 7),
                Margin = new Thickness(16, 2, 16, 2)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Background = RowSync.Avatar(name),
                Margin = new Thickness(0, 0, 10, 0)
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(name),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.AvatarInk(name),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            avatarGrid.Children.Add(new AvatarImage
            {
                UserId = userId,
                Hash = Json.Get(map, "avatar")
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            grid.Children.Add(avatar);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = name,
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 3, 0, 0)
            };
            line.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = RowSync.Status(status),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var tag = Json.Get(map, "tag");
            line.Children.Add(new TextBlock
            {
                Style = Res("TCap"),
                Text = pending
                    ? (kind == "outgoing_request" ? "request sent" : "wants to be friends")
                    : status + (tag.Length > 0 ? " · " + tag : "") +
                      (userId.Length > 0 ? " · " + userId : "")
            });
            text.Children.Add(line);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (kind == "incoming_request")
            {
                var accept = new Button
                {
                    Content = "Accept",
                    Style = Res("BtnPrimary"),
                    Height = 28,
                    Padding = new Thickness(12, 0, 12, 0),
                    Tag = userId,
                    ToolTip = "Accept this request for " + group.Name
                };
                accept.Click += async delegate
                {
                    await Ui.Run("friends.add",
                                 Json.New(new object[]
                                 {
                                     "ids", Ui.ToArrayList(new[] { group.AccountId }),
                                     "user", userId
                                 }), "could not accept that request");
                    await ReloadAccount(group.AccountId);
                };
                actions.Children.Add(accept);
            }

            var remove = new Button
            {
                Content = pending
                    ? (kind == "incoming_request" ? "Ignore" : "Cancel")
                    : "Remove",
                Style = Res("BtnFlat"),
                Height = 28,
                Padding = new Thickness(10, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(kind == "incoming_request" ? 6 : 0, 0, 0, 0),
                Tag = userId,
                ToolTip = kind == "incoming_request"
                    ? "Ignore this request for " + group.Name
                    : (pending ? "Cancel this request" : "Remove this friend")
            };
            remove.Click += async delegate
            {
                if (!Ui.Ask(kind == "incoming_request"
                                ? "Ignore the request?"
                                : (pending ? "Cancel the request?" : "Remove this friend?"),
                            kind == "incoming_request"
                                ? "The request from " + name + " is ignored for " +
                                  group.Name + "."
                                : name + " is removed from " + group.Name + "'s list.",
                            kind == "incoming_request"
                                ? "Ignore"
                                : (pending ? "Cancel it" : "Remove"),
                            "Keep"))
                {
                    return;
                }
                await Ui.Run("friends.remove",
                             Json.New(new object[]
                             {
                                 "id", group.AccountId,
                                 "user_id", userId
                             }), "could not remove that friend");
                await ReloadAccount(group.AccountId);
            };
            actions.Children.Add(remove);

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            shell.Child = grid;
            return shell;
        }

        /// <summary>Reload every ticked list after a row action, so the counts
        /// and the grouped view stay in step with what just happened.</summary>
        private async Task ReloadAccount(string accountId)
        {
            _shownKey = "";
            var ids = Picker.CheckedIdArray().ToList();
            if (!ids.Contains(accountId))
            {
                ids.Insert(0, accountId);
            }
            await LoadGroups(ids);
        }

        // -- adding ------------------------------------------------------

        private async void OnAddRequest(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick the accounts that should send the request.", true);
                return;
            }
            var raw = UserBox.Text.Trim();
            if (raw.Length == 0)
            {
                Ui.Tell("Type the username or the user id to add.", true);
                return;
            }
            var tokens = raw
                .Split(new[] { '\r', '\n', ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(one => one.Trim())
                .Where(one => one.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (tokens.Count == 0)
            {
                Ui.Tell("Type the username or the user id to add.", true);
                return;
            }

            AddButton.IsEnabled = false;
            try
            {
                var sentTotal = 0;
                var totalTotal = 0;
                var problems = new List<string>();
                for (var index = 0; index < tokens.Count; index++)
                {
                    var token = tokens[index];
                    AddHint.Text = tokens.Count == 1
                        ? "Sending from " + ids.Length + " account(s)…"
                        : "Sending " + (index + 1) + "/" + tokens.Count +
                          " from " + ids.Length + " account(s)…";
                    var reply = await Ui.Run("friends.add",
                                             Json.New(new object[]
                                             {
                                                 "ids", Ui.ToArrayList(ids),
                                                 "user", token
                                             }), "could not send the friend request");
                    if (reply == null)
                    {
                        problems.Add(token + ": could not send");
                        continue;
                    }
                    var sent = Json.GetInt(reply, "count");
                    var total = Json.GetInt(reply, "total", ids.Length);
                    sentTotal += sent;
                    totalTotal += total;
                    var results = Json.Arr(reply, "results");
                    if (results != null)
                    {
                        foreach (var entry in results)
                        {
                            var row = Json.Obj(entry);
                            if (row == null || Json.GetFlag(row, "ok"))
                            {
                                continue;
                            }
                            var who = Json.Get(row, "id");
                            var account = _state == null ? null : _state.FindAccount(who);
                            problems.Add(token + " · " + (account == null ? who : account.Name) +
                                         ": " + Json.Get(row, "error", "failed"));
                        }
                    }
                }
                AddHint.Text = "Sent " + sentTotal + "/" + totalTotal + " request(s)." +
                    (problems.Count > 0 ? " " + string.Join(" · ", problems.Take(4)) : "");
                Ui.Tell("Friend requests: " + sentTotal + "/" + totalTotal + " sent.");
                if (sentTotal > 0)
                {
                    UserBox.Text = "";
                }
            }
            finally
            {
                AddButton.IsEnabled = true;
            }
        }

        // -- status ------------------------------------------------------

        private async void OnRemoveEverywhere(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick the accounts that should remove this person.", true);
                return;
            }
            var tokens = (UserBox.Text ?? "")
                .Split(new[] { '\r', '\n', ',', ';' },
                       StringSplitOptions.RemoveEmptyEntries)
                .Select(one => one.Trim())
                .Where(one => one.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (tokens.Count == 0)
            {
                Ui.Tell("Put the person's user id in the box first.", true);
                return;
            }
            if (MessageBox.Show(
                    "Remove " + string.Join(", ", tokens) + " from all " +
                    ids.Length + " ticked account(s)?",
                    "Remove friend", MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning) != MessageBoxResult.OK)
            {
                return;
            }

            RemoveAllButton.IsEnabled = false;
            try
            {
                var removedTotal = 0;
                var totalTotal = 0;
                var problems = new List<string>();
                foreach (var token in tokens)
                {
                    var reply = await Ui.Run("friends.removeAll",
                        Json.New(new object[]
                        {
                            "ids", Ui.ToArrayList(ids),
                            "user_id", token
                        }), "could not remove the friend");
                    if (reply == null)
                    {
                        problems.Add(token + ": could not remove");
                        continue;
                    }
                    var removed = Json.GetInt(reply, "count");
                    var total = Json.GetInt(reply, "total", ids.Length);
                    removedTotal += removed;
                    totalTotal += total;
                    var results = Json.Arr(reply, "results");
                    if (results != null)
                    {
                        foreach (var entry in results)
                        {
                            var row = Json.Obj(entry);
                            if (row == null || Json.GetFlag(row, "ok"))
                            {
                                continue;
                            }
                            var who = Json.Get(row, "id");
                            var account = _state == null ? null : _state.FindAccount(who);
                            problems.Add(token + " · " +
                                (account == null ? who : account.Name) + ": " +
                                Json.Get(row, "error", "failed"));
                        }
                    }
                }
                AddHint.Text = "Removed " + removedTotal + "/" + totalTotal +
                    " friendship(s)." +
                    (problems.Count > 0
                        ? " " + string.Join(" · ", problems.Take(4))
                        : "");
                Ui.Tell("Unfriend: " + removedTotal + "/" + totalTotal + " done.");
            }
            finally
            {
                RemoveAllButton.IsEnabled = true;
            }
        }

        private async void OnPresence(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account first.", true);
                return;
            }
            var status = Convert.ToString((sender as FrameworkElement).Tag);
            if (status.Length == 0)
            {
                return;
            }
            var reply = await Ui.Run("presence.set",
                                     Json.New(new object[]
                                     {
                                         "ids", Ui.ToArrayList(ids),
                                         "status", status
                                     }), "could not change the status");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message",
                    "Status set to " + status + "."));
            }
        }

        // -- helpers -----------------------------------------------------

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
