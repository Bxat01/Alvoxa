using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Alvoxa
{
    /// <summary>
    /// Direct messages: one account at a time, with its own inbox, a thread and
    /// a Discord-shaped composer.  The account rail on the left and the
    /// switch-accounts popup are the same idea: click a picture, get that
    /// account's conversations, and start writing immediately.
    /// </summary>
    public partial class DmsView : UserControl, IPage
    {
        private EngineState _state;
        private string _accountId = "";
        private string _channelId = "";
        private string _peerName = "";
        private string _peerStatus = "";
        private string _peerUserId = "";
        private string _peerAvatar = "";
        private bool _loadingDms;
        private string _pendingDmsAccount = "";
        private bool _autoPicked;
        private DispatcherTimer _poll;
        private DispatcherTimer _switchTimer;

        public DmsView()
        {
            InitializeComponent();
            Picker.SelectionChanged += delegate { FollowAccount(); };
            Composer.Send += delegate { var ignored = Send(); };
            Composer.Attach += OnAttach;
            Composer.Placeholder = "Message";
            _poll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
            _poll.Tick += delegate { var ignored = LoadMessages(true); };
            _switchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            _switchTimer.Tick += delegate
            {
                _switchTimer.Stop();
                if (!SwitchButton.IsMouseOver && !SwitchShell.IsMouseOver)
                {
                    SwitchPopup.IsOpen = false;
                }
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
            if (!_autoPicked && Picker.SelectedId.Length == 0 &&
                state.Accounts.Count > 0)
            {
                _autoPicked = true;
                Picker.SelectFirst();
            }
            FollowAccount();
            if (SwitchPopup.IsOpen)
            {
                BuildSwitchList();
            }
        }

        private void FollowAccount()
        {
            var id = Picker.SelectedId;
            if (id == _accountId)
            {
                return;
            }
            _accountId = id;
            _channelId = "";
            _peerName = "";
            _peerStatus = "";
            _peerUserId = "";
            _peerAvatar = "";
            _poll.Stop();
            PaintPeer();
            Thread.Children.Clear();
            DmList.Children.Clear();
            if (id.Length == 0)
            {
                _pendingDmsAccount = "";
                ShowHint("Pick an account on the left to see its conversations.");
                CountText.Text = "";
                return;
            }
            var account = _state == null ? null : _state.FindAccount(id);
            AccountHint.Text = account == null
                ? "Open its inbox below."
                : account.Name + " · " + (account.LoggedIn ? "connected" : "offline");
            var ignored = LoadDms();
            Composer.FocusBox();
        }

        // -- switch accounts ---------------------------------------------

        private void OnSwitchClick(object sender, RoutedEventArgs e)
        {
            ToggleSwitch();
        }

        private void OnSwitchEnter(object sender, MouseEventArgs e)
        {
            _switchTimer.Stop();
            if (!SwitchPopup.IsOpen)
            {
                ToggleSwitch(true);
            }
        }

        private void OnSwitchLeave(object sender, MouseEventArgs e)
        {
            _switchTimer.Stop();
            _switchTimer.Start();
        }

        private void ToggleSwitch(bool open = false)
        {
            if (SwitchPopup.IsOpen && !open)
            {
                SwitchPopup.IsOpen = false;
                return;
            }
            BuildSwitchList();
            SwitchPopup.IsOpen = true;
        }

        private void BuildSwitchList()
        {
            SwitchList.Children.Clear();
            if (_state == null || _state.Accounts.Count == 0)
            {
                SwitchList.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    Margin = new Thickness(4, 6, 4, 6),
                    Text = "No accounts yet."
                });
                return;
            }
            foreach (var account in _state.Accounts)
            {
                SwitchList.Children.Add(BuildSwitchRow(account));
            }
        }

        private FrameworkElement BuildSwitchRow(AccountState account)
        {
            var selected = account.Id == _accountId;
            var row = new Border
            {
                Background = selected ? Bg("Bg3") : Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(6, 5, 6, 5),
                Margin = new Thickness(0, 1, 0, 1),
                Cursor = Cursors.Hand,
                Tag = account.Id,
                ToolTip = "Switch to " + account.Name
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
                Background = RowSync.Avatar(account.Name),
                Margin = new Thickness(0, 0, 9, 0)
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(account.Name),
                Foreground = RowSync.AvatarInk(account.Name),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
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
            grid.Children.Add(avatar);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = account.Name,
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var line = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 3, 0, 0)
            };
            var state = account.LoggedIn ? "online" : (account.Error.Length > 0 ? "error" : "offline");
            line.Children.Add(new Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = RowSync.Status(state),
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            line.Children.Add(new TextBlock
            {
                Style = Res("TCap"),
                Text = account.Note.Length > 0 ? account.Note : state
            });
            text.Children.Add(line);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            var copy = new Button
            {
                Content = "ID",
                Style = Res("BtnFlat"),
                MinHeight = 24,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 10.5,
                Tag = account.UserId,
                ToolTip = "Copy this account's user id",
                VerticalAlignment = VerticalAlignment.Center
            };
            copy.Click += delegate
            {
                CopyId(account.UserId, account.Name);
            };
            Grid.SetColumn(copy, 2);
            grid.Children.Add(copy);

            row.Child = grid;
            row.MouseEnter += delegate
            {
                if (account.Id != _accountId)
                {
                    row.Background = Bg("Bg2");
                }
            };
            row.MouseLeave += delegate
            {
                if (account.Id != _accountId)
                {
                    row.Background = Brushes.Transparent;
                }
            };
            row.MouseLeftButtonUp += delegate
            {
                SwitchPopup.IsOpen = false;
                if (account.Id == _accountId)
                {
                    Composer.FocusBox();
                    return;
                }
                Picker.SelectOnly(account.Id);
                FollowAccount();
            };
            return row;
        }

        // -- the conversation list ---------------------------------------

        private async void OnRefresh(object sender, RoutedEventArgs e)
        {
            await LoadDms();
            if (_channelId.Length > 0)
            {
                await LoadMessages(false);
            }
        }

        private async Task LoadDms()
        {
            if (_accountId.Length == 0)
            {
                return;
            }
            _pendingDmsAccount = _accountId;
            if (_loadingDms)
            {
                return;
            }
            _loadingDms = true;
            try
            {
                while (_pendingDmsAccount.Length > 0)
                {
                    var account = _pendingDmsAccount;
                    _pendingDmsAccount = "";
                    if (account != _accountId)
                    {
                        continue;
                    }
                    var selected = _state == null ? null : _state.FindAccount(account);
                    if (selected == null || !selected.LoggedIn)
                    {
                        ShowHint(selected == null
                            ? "This account is no longer available. Refresh the account list and try again."
                            : "This account is offline. Connect it, then refresh its conversations.");
                        continue;
                    }
                    if (DmList.Children.Count == 0)
                    {
                        ShowHint("Reading the conversations…");
                    }
                    var reply = await Ui.Run("dm.list",
                                             Json.New(new object[] { "id", account }),
                                             "could not read the DM list");
                    if (reply != null && account == _accountId)
                    {
                        PaintDms(Json.Arr(reply, "dms"));
                    }
                    else if (reply == null && account == _accountId)
                    {
                        ShowHint("Could not load conversations. Check the account connection, then press Refresh.");
                    }
                }
            }
            finally
            {
                _loadingDms = false;
            }
        }

        private void ShowHint(string text)
        {
            DmList.Children.Clear();
            DmList.Children.Add(new TextBlock
            {
                Style = Res("TCap"),
                Margin = new Thickness(14, 10, 14, 10),
                TextWrapping = TextWrapping.Wrap,
                Text = text
            });
            CountText.Text = "";
        }

        private void PaintDms(List<object> items)
        {
            DmList.Children.Clear();
            if (items == null || items.Count == 0)
            {
                ShowHint("No conversations yet. Type a user id below and press Open.");
                return;
            }
            foreach (var raw in items)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                DmList.Children.Add(BuildDmRow(map));
            }
            CountText.Text = items.Count + (items.Count == 1
                ? " conversation"
                : " conversations");
        }

        private FrameworkElement BuildDmRow(Dictionary<string, object> map)
        {
            var channelId = Json.Get(map, "id");
            var name = Json.Get(map, "name");
            var status = Json.Get(map, "status", "offline");
            var selected = channelId == _channelId;

            var shell = new Border
            {
                Background = selected ? Bg("Bg3") : Brushes.Transparent,
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 7, 10, 7),
                Margin = new Thickness(8, 1, 8, 1),
                Cursor = Cursors.Hand,
                Tag = map
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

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
                UserId = Json.Get(map, "user_id"),
                Hash = Json.Get(map, "avatar")
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            grid.Children.Add(avatar);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock
            {
                Text = name.Length > 0 ? name : "conversation",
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
            line.Children.Add(new TextBlock
            {
                Style = Res("TCap"),
                Text = status
            });
            text.Children.Add(line);
            Grid.SetColumn(text, 1);
            grid.Children.Add(text);

            shell.Child = grid;
            shell.MouseEnter += delegate
            {
                if (channelId != _channelId)
                {
                    shell.Background = Bg("Bg2");
                }
            };
            shell.MouseLeave += delegate
            {
                if (channelId != _channelId)
                {
                    shell.Background = Brushes.Transparent;
                }
            };
            shell.MouseLeftButtonUp += delegate
            {
                var ignored = OpenConversation(channelId, name, status,
                                              Json.Get(map, "user_id"),
                                              Json.Get(map, "avatar"));
            };
            return shell;
        }

        // -- one conversation --------------------------------------------

        private async Task OpenConversation(string channelId, string name,
                                            string status, string userId,
                                            string avatar)
        {
            _channelId = channelId;
            _peerName = name;
            _peerStatus = status;
            _peerUserId = userId;
            _peerAvatar = avatar;
            PaintPeer(userId, avatar);
            if (!string.IsNullOrEmpty(_accountId))
            {
                var list = DmList.Children.OfType<Border>().ToList();
                foreach (var element in list)
                {
                    var map = element.Tag as Dictionary<string, object>;
                    if (map != null)
                    {
                        element.Background = Json.Get(map, "id") == _channelId
                            ? Bg("Bg3")
                            : Brushes.Transparent;
                    }
                }
            }
            await LoadMessages(false);
            _poll.Stop();
            _poll.Start();
            // The whole point of picking a conversation: typing should just
            // work, without another click in the box.
            Composer.FocusBox();
            Composer.CaretToEnd();
        }

        private void PaintPeer(string userId = "", string avatar = "")
        {
            PeerName.Text = _peerName.Length > 0 ? _peerName : "No conversation open";
            PeerStatus.Text = _peerStatus.Length > 0
                ? _peerStatus
                : "pick a conversation on the left";
            PeerInitial.Text = Initials.Of(_peerName.Length > 0 ? _peerName : "?");
            PeerAvatar.Background = RowSync.Avatar(_peerName);
            PeerPicture.UserId = userId;
            PeerPicture.Hash = avatar;
            PeerIdButton.IsEnabled = _peerUserId.Length > 0;
        }

        private async Task LoadMessages(bool quiet)
        {
            if (_accountId.Length == 0 || _channelId.Length == 0)
            {
                return;
            }
            var account = _accountId;
            var channel = _channelId;
            if (!quiet)
            {
                Thread.Children.Clear();
                Thread.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    Margin = new Thickness(18, 12, 18, 12),
                    Text = "Reading the conversation…"
                });
            }
            try
            {
                var reply = await Ui.Run("dm.messages",
                                         Json.New(new object[]
                                         {
                                             "id", account,
                                             "channel_id", channel,
                                             "limit", 60
                                         }), "could not read this conversation");
                if (reply == null || account != _accountId || channel != _channelId)
                {
                    return;
                }
                PaintMessages(Json.Arr(reply, "messages"));
            }
            catch (EngineException)
            {
                // the conversation closed between polls; leave what is shown
            }
        }

        private void PaintMessages(List<object> items)
        {
            var atBottom = ThreadScroll.VerticalOffset >=
                           ThreadScroll.ScrollableHeight - 60;
            Thread.Children.Clear();
            if (items == null || items.Count == 0)
            {
                Thread.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    Margin = new Thickness(18, 12, 18, 12),
                    TextWrapping = TextWrapping.Wrap,
                    Text = "Nothing here yet. Say something below."
                });
                return;
            }
            foreach (var raw in items)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                Thread.Children.Add(BuildMessage(map));
            }
            if (atBottom)
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    ThreadScroll.ScrollToEnd();
                }));
            }
        }

        private FrameworkElement BuildMessage(Dictionary<string, object> map)
        {
            var self = Json.GetFlag(map, "self");
            var author = Json.Get(map, "author");
            var clock = ClockOf(Json.Get(map, "at"));
            var body = Json.Get(map, "content");
            if (body.Length == 0 && Json.GetInt(map, "attachments") > 0)
            {
                var count = Json.GetInt(map, "attachments");
                body = "(" + count + " attachment" + (count == 1 ? "" : "s") + ")";
            }

            var shell = new Border
            {
                Background = Brushes.Transparent,
                Padding = new Thickness(18, 5, 18, 5)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var avatar = new Border
            {
                Width = 36,
                Height = 36,
                CornerRadius = new CornerRadius(18),
                Background = RowSync.Avatar(author),
                Margin = new Thickness(0, 0, 10, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(author),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.AvatarInk(author),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            avatarGrid.Children.Add(new AvatarImage
            {
                UserId = Json.Get(map, "author_id"),
                Hash = Json.Get(map, "author_avatar")
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            grid.Children.Add(avatar);

            var column = new StackPanel();
            var head = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 2)
            };
            head.Children.Add(new TextBlock
            {
                Text = author.Length > 0 ? author : "unknown",
                Style = Res("TRow"),
                FontWeight = FontWeights.SemiBold,
                Foreground = self ? RowSync.Accent : Ink("Text")
            });
            head.Children.Add(new TextBlock
            {
                Text = clock,
                Style = Res("TCap"),
                FontSize = 10.5,
                Margin = new Thickness(8, 3, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            if (Json.GetFlag(map, "edited"))
            {
                head.Children.Add(new TextBlock
                {
                    Text = "(edited)",
                    Style = Res("TCap"),
                    FontSize = 10.5,
                    Margin = new Thickness(6, 3, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            column.Children.Add(head);
            column.Children.Add(new EmojiText
            {
                Body = body,
                FontSize = 12.5,
                Foreground = Ink("Text"),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(column, 1);
            grid.Children.Add(column);

            shell.Child = grid;
            return shell;
        }

        private static string ClockOf(string iso)
        {
            DateTime when;
            if (DateTime.TryParse(iso, CultureInfo.InvariantCulture,
                                  DateTimeStyles.RoundtripKind, out when))
            {
                return when.ToLocalTime().ToString("HH:mm");
            }
            return "";
        }

        // -- sending -----------------------------------------------------

        private async void OnSend(object sender, RoutedEventArgs e)
        {
            await Send();
        }

        private async Task Send()
        {
            if (_accountId.Length == 0 || _channelId.Length == 0)
            {
                Ui.Tell("Open a conversation first.", true);
                return;
            }
            var text = Composer.Text.Trim();
            if (text.Length == 0)
            {
                return;
            }
            Composer.Writable = false;
            SendButton.IsEnabled = false;
            try
            {
                var reply = await Ui.Run("dm.send",
                                         Json.New(new object[]
                                         {
                                             "id", _accountId,
                                             "channel_id", _channelId,
                                             "text", text
                                         }), "could not send the message");
                if (reply != null)
                {
                    Composer.Clear();
                    await LoadMessages(false);
                }
            }
            finally
            {
                Composer.Writable = true;
                SendButton.IsEnabled = true;
                Composer.FocusBox();
            }
        }

        private async void OnAttach()
        {
            if (_accountId.Length == 0 || _channelId.Length == 0)
            {
                Ui.Tell("Open a conversation first.", true);
                return;
            }
            var picker = new OpenFileDialog
            {
                Title = "Upload to this conversation",
                CheckFileExists = true,
                Multiselect = false
            };
            if (picker.ShowDialog() != true)
            {
                return;
            }
            Composer.Writable = false;
            SendButton.IsEnabled = false;
            try
            {
                var reply = await Ui.Run("dm.upload",
                                         Json.New(new object[]
                                         {
                                             "id", _accountId,
                                             "channel_id", _channelId,
                                             "path", picker.FileName,
                                             "text", Composer.Text.Trim()
                                         }), "could not upload that file");
                if (reply != null)
                {
                    Composer.Clear();
                    await LoadMessages(false);
                }
            }
            finally
            {
                Composer.Writable = true;
                SendButton.IsEnabled = true;
                Composer.FocusBox();
            }
        }

        private void OnCopyPeerId(object sender, RoutedEventArgs e)
        {
            CopyId(_peerUserId, _peerName.Length > 0 ? _peerName : "the conversation");
        }

        private void CopyId(string id, string who)
        {
            if (string.IsNullOrEmpty(id))
            {
                Ui.Tell("There is no id to copy yet.", true);
                return;
            }
            try
            {
                Clipboard.SetText(id);
                Ui.Tell("Copied the user id of " + who + ".");
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not copy the id: " + ex.Message, true);
            }
        }

        // -- status ------------------------------------------------------

        private async void OnPresence(object sender, RoutedEventArgs e)
        {
            var id = Picker.SelectedId;
            if (id.Length == 0)
            {
                Ui.Tell("Pick an account first.", true);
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
                                         "ids", Ui.ToArrayList(new[] { id }),
                                         "status", status
                                     }), "could not change the status");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Status set to " + status + "."));
                if (SwitchPopup.IsOpen)
                {
                    BuildSwitchList();
                }
            }
        }

        // -- a new conversation ------------------------------------------

        private async void OnOpenDm(object sender, RoutedEventArgs e)
        {
            if (_accountId.Length == 0)
            {
                Ui.Tell("Pick an account first.", true);
                return;
            }
            var user = UserBox.Text.Trim();
            if (user.Length == 0)
            {
                Ui.Tell("Type the user id to talk to.", true);
                return;
            }
            var reply = await Ui.Run("dm.open",
                                     Json.New(new object[]
                                     {
                                         "id", _accountId,
                                         "user_id", user
                                     }), "could not open that conversation");
            if (reply == null)
            {
                return;
            }
            var channel = Json.Get(reply, "channel_id");
            var name = Json.Get(reply, "name");
            UserBox.Text = "";
            await LoadDms();
            if (channel.Length > 0)
            {
                var map = FindDm(channel);
                await OpenConversation(channel,
                                       name.Length > 0 ? name : "conversation",
                                       map == null ? "" : Json.Get(map, "status"),
                                       map == null ? user : Json.Get(map, "user_id"),
                                       map == null ? "" : Json.Get(map, "avatar"));
            }
        }

        private Dictionary<string, object> FindDm(string channelId)
        {
            foreach (var child in DmList.Children.OfType<FrameworkElement>())
            {
                var map = child.Tag as Dictionary<string, object>;
                if (map != null && Json.Get(map, "id") == channelId)
                {
                    return map;
                }
            }
            return null;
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
