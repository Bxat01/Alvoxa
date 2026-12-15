using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// Reactions: one emoji, on one message, from several accounts at once.
    ///
    /// The page is walked the same way Discord is: tick the accounts, pick the
    /// server, pick the channel, and the last messages come in with the
    /// reactions that are already on them.  Most of those reactions are custom
    /// emoji that nobody can type, so one click on a pill reuses exactly that
    /// one - which is the only way to reproduce it.
    ///
    /// A message link still works for a message that is not in the list.
    /// </summary>
    public partial class ReactionsView : UserControl, IPage
    {
        private readonly ObservableCollection<GuildTileRow> _servers =
            new ObservableCollection<GuildTileRow>();
        private readonly ObservableCollection<ChannelRow> _channels =
            new ObservableCollection<ChannelRow>();
        private readonly ObservableCollection<ChatMessageRow> _messages =
            new ObservableCollection<ChatMessageRow>();

        private EngineState _state = new EngineState();
        private string _guildId = "";
        private string _guildName = "";
        private string _channelId = "";
        private string _channelName = "";
        private string _messageId = "";
        private string _serverTerm = "";
        private string _channelTerm = "";
        private bool _busy;
        private bool _showHidden;
        private string _linkedId = "";
        private bool _linkedBusy;
        private bool _messagesBusy;
        private string _messagesAccountId = "";
        private readonly DispatcherTimer _messageRefreshTimer;

        public ReactionsView()
        {
            InitializeComponent();

            _messageRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(4)
            };
            _messageRefreshTimer.Tick += delegate { LoadMessages(true); };
            IsVisibleChanged += OnVisibilityChanged;

            ServerList.ItemsSource = _servers;
            ChannelList.ItemsSource = _channels;
            Messages.ItemsSource = _messages;

            ServerSearch.TextChanged += delegate
            {
                _serverTerm = ServerSearch.Text.Trim();
                PaintServers();
            };
            ChannelSearch.TextChanged += delegate
            {
                _channelTerm = ChannelSearch.Text.Trim();
                PaintChannels();
            };
            MessageInput.TextChanged += OnMessageTextChanged;
            ChannelBox.TextChanged += delegate { PaintSummary(); };
            EmojiBox.TextChanged += delegate { PaintSummary(); };
            Picker.SelectionChanged += OnPickerChanged;
            Emojis.Picked += OnEmojiPicked;
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            var account = ReadingAccount();
            if (IsVisible && _channelId.Length > 0 && _linkedId.Length == 0 &&
                account != null && account.Id != _messagesAccountId)
            {
                LoadMessages(true);
            }
            PaintServers();
            PaintSummary();
        }

        private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                if (!_messageRefreshTimer.IsEnabled)
                {
                    _messageRefreshTimer.Start();
                }
                if (_channelId.Length > 0 && _linkedId.Length == 0)
                {
                    LoadMessages(true);
                }
                return;
            }

            _messageRefreshTimer.Stop();
        }

        // -- step one: the server -----------------------------------------

        private void PaintServers()
        {
            var fresh = new List<GuildTileRow>();
            var seen = new HashSet<string>();

            Action<GuildRef> add = delegate(GuildRef guild)
            {
                if (guild == null || guild.Id.Length == 0 || !seen.Add(guild.Id))
                {
                    return;
                }
                var row = new GuildTileRow(guild.Id, guild.Name);
                row.Icon = guild.Icon;
                var picked = Picker.CheckedIdArray();
                var hasAccount = false;
                if (picked.Length == 0)
                {
                    var here = AccountsIn(guild.Id);
                    hasAccount = here > 0;
                    row.Sub = here == 0
                        ? "no account in it"
                        : here + " account" + (here == 1 ? "" : "s") + " in it";
                }
                else
                {
                    var inside = 0;
                    foreach (var id in picked)
                    {
                        var account = _state.FindAccount(id);
                        if (InServer(account, guild.Id))
                        {
                            inside++;
                        }
                    }
                    hasAccount = inside > 0;
                    row.Sub = inside == 0
                        ? "none of the " + picked.Length + " picked are in it"
                        : inside == picked.Length
                            ? "all " + inside + " picked are in it"
                            : inside + " of " + picked.Length + " picked are in it";
                }
                row.Here = hasAccount;
                row.Selected = guild.Id == _guildId;
                fresh.Add(row);
            };

            foreach (var guild in _state.Guilds)
            {
                add(guild);
            }
            foreach (var account in _state.Accounts)
            {
                foreach (var guild in account.Guilds)
                {
                    add(guild);
                }
            }

            fresh.Sort(delegate(GuildTileRow a, GuildTileRow b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            RowSync.Apply(_servers, fresh, row => row.Id, delegate(GuildTileRow row, GuildTileRow other)
            {
                row.Name = other.Name;
                row.Sub = other.Sub;
                row.Selected = other.Selected;
                row.Here = other.Here;
                row.Icon = other.Icon;
            });

            foreach (var row in _servers)
            {
                row.Visible = Matches(row.Name, _serverTerm)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void OnPickerChanged()
        {
            // The account the page talks to the engine with follows the ticks.
            var account = ReadingAccount();
            Emojis.AccountId = account == null ? "" : account.Id;
            PaintServers();
            PaintSummary();
            if (IsVisible && _channelId.Length > 0 && _linkedId.Length == 0 &&
                account != null && account.Id != _messagesAccountId)
            {
                LoadMessages(true);
            }
        }

        private static bool Matches(string text, string term)
        {
            return term.Length == 0 ||
                   (text ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private int AccountsIn(string guildId)
        {
            var count = 0;
            foreach (var account in _state.Accounts)
            {
                if (InServer(account, guildId))
                {
                    count++;
                }
            }
            return count;
        }

        private static bool InServer(AccountState account, string guildId)
        {
            if (guildId.Length == 0 || account == null || account.Guilds == null)
            {
                return false;
            }
            foreach (var guild in account.Guilds)
            {
                if (guild.Id == guildId)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Which account reads Discord for this page: a ticked one that is in
        /// the picked server and connected, else any that is.
        /// </summary>
        private AccountState ReadingAccount()
        {
            AccountState fallback = null;
            var ticks = Picker.CheckedIdArray();
            foreach (var account in _state.Accounts)
            {
                if (_guildId.Length > 0 && !InServer(account, _guildId))
                {
                    continue;
                }
                if (!account.LoggedIn)
                {
                    continue;
                }
                foreach (var id in ticks)
                {
                    if (id == account.Id)
                    {
                        return account;
                    }
                }
                if (fallback == null)
                {
                    fallback = account;
                }
            }
            return fallback;
        }

        // -- channels ----------------------------------------------------

        private void OnPickServer(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<GuildTileRow>(sender);
            if (row == null || row.Id == _guildId)
            {
                return;
            }

            _guildId = row.Id;
            _guildName = row.Name;
            _channelId = "";
            _channelName = "";
            _messageId = "";
            _linkedId = "";
            _messagesAccountId = "";
            _channels.Clear();
            _messages.Clear();
            MessagesHint.Text = "Pick a channel above and the last messages appear here.";
            WhereHint.Text = "Nothing picked yet.";

            foreach (var other in _servers)
            {
                other.Selected = other.Id == _guildId;
            }

            Emojis.GuildId = _guildId;
            LoadChannels();
            PaintSummary();
        }

        private async void LoadChannels()
        {
            if (_guildId.Length == 0 || _busy)
            {
                return;
            }

            var account = ReadingAccount();
            if (account == null)
            {
                MessagesHint.Text = "No connected account is in that server.";
                return;
            }

            _busy = true;
            MessagesHint.Text = "Reading the channels…";
            try
            {
                var reply = await App.Client.Send("chat.channels", Json.New(new object[]
                {
                    "id", account.Id,
                    "guild_id", _guildId,
                    "kinds", Ui.ToArrayList(new List<string> { "text", "announcement", "voice", "stage" })
                }));

                var fresh = new List<ChannelRow>();
                var items = Json.Arr(Json.Obj(reply), "channels");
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

                        var row = new ChannelRow(id, _guildId);
                        row.Name = Json.Get(map, "name");
                        row.Guild = _guildId;
                        row.Kind = Json.Get(map, "type", "text");
                        row.Icon = IconFor(row.Kind);
                        // Listed whatever the permissions are: another account
                        // may well be able to read it.
                        row.Hidden = !Json.GetFlag(map, "can_view", true);
                        row.Locked = row.Hidden;
                        row.CanSend = Json.GetFlag(map, "can_send", true);
                        row.Selected = id == _channelId;
                        fresh.Add(row);
                    }
                }

                RowSync.Apply(_channels, fresh, row => row.Id, delegate(ChannelRow row, ChannelRow other)
                {
                    row.Name = other.Name;
                    row.Hidden = other.Hidden;
                    row.Locked = other.Locked;
                    row.CanSend = other.CanSend;
                    row.Selected = other.Selected;
                });

                PaintChannels();
                MessagesHint.Text = _channels.Count == 0
                    ? "This server has no text channels this account can see."
                    : "Pick a channel above and the last messages appear here.";
            }
            catch (EngineException ex)
            {
                MessagesHint.Text = ex.Message;
            }
            catch (Exception ex)
            {
                MessagesHint.Text = "Could not read the channels: " + ex.Message;
            }
            finally
            {
                _busy = false;
            }
        }

        private void PaintChannels()
        {
            foreach (var row in _channels)
            {
                var matches = Matches(row.Name, _channelTerm);
                if (row.Hidden && !_showHidden)
                {
                    matches = false;
                }
                row.Visible = matches ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void OnToggleHidden(object sender, RoutedEventArgs e)
        {
            _showHidden = ShowHiddenBox.IsChecked == true;
            PaintChannels();
        }

        private static string IconFor(string kind)
        {
            switch ((kind ?? "").ToLowerInvariant())
            {
                case "announcement":
                    return "\U0001F4E2";
                case "forum":
                    return "\U0001F4AC";
                case "media":
                    return "\U0001F4F7";
                case "rules":
                    return "\U0001F4CB";
                case "voice":
                    return "\U0001F50A";
                case "stage":
                    return "\U0001F3A4";
                default:
                    return "#";
            }
        }

        // -- the messages, with what is already on them -------------------

        private void OnPickChannel(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<ChannelRow>(sender);
            if (row == null)
            {
                return;
            }

            _channelId = row.Id;
            _channelName = row.Name;
            _messageId = "";
            _linkedId = "";
            _messagesAccountId = "";
            foreach (var other in _channels)
            {
                other.Selected = other.Id == _channelId;
            }
            ChannelBox.Text = _channelId;
            GuildBox.Text = _guildId;
            LoadMessages();
            PaintSummary();
        }

        private async void LoadMessages(bool quiet = false)
        {
            if (_channelId.Length == 0 || _messagesBusy || _linkedId.Length > 0)
            {
                return;
            }

            var account = ReadingAccount();
            if (account == null)
            {
                MessagesHint.Text = "No connected account can read that channel.";
                return;
            }

            var guildId = _guildId;
            var channelId = _channelId;
            var accountId = account.Id;
            _messagesBusy = true;
            if (!quiet)
            {
                MessagesHint.Text = "Reading the last messages of #" + _channelName + "…";
                _messages.Clear();
            }

            try
            {
                var reply = await App.Client.Send("chat.preview", Json.New(new object[]
                {
                    "id", accountId,
                    "guild_id", guildId,
                    "channel_id", channelId,
                    "limit", 40
                }));

                var currentAccount = ReadingAccount();
                if (_guildId != guildId || _channelId != channelId ||
                    currentAccount == null || currentAccount.Id != accountId ||
                    _linkedId.Length > 0)
                {
                    return;
                }

                var items = Json.Arr(Json.Obj(reply), "messages");
                var fresh = new List<ChatMessageRow>();
                if (items != null)
                {
                    foreach (var raw in items)
                    {
                        var message = ChatMessageState.Read(Json.Obj(raw));
                        if (message == null || message.Id.Length == 0)
                        {
                            continue;
                        }
                        var row = new ChatMessageRow(message.Id);
                        row.Copy(message);
                        row.Selected = row.Id == _messageId;
                        fresh.Add(row);
                    }
                }

                RowSync.Apply(_messages, fresh, row => row.Id, delegate(ChatMessageRow row, ChatMessageRow other)
                {
                    row.Absorb(other);
                    row.Selected = row.Id == _messageId;
                });
                _messagesAccountId = accountId;
                MessagesHint.Text = _messages.Count == 0
                    ? "Nothing has been said in #" + _channelName + " that this account can read."
                    : _messages.Count + " message" + (_messages.Count == 1 ? "" : "s") +
                      " from #" + _channelName + ". Updates automatically.";
            }
            catch (EngineException ex)
            {
                MessagesHint.Text = ex.Message;
            }
            catch (Exception ex)
            {
                MessagesHint.Text = "Could not read the messages: " + ex.Message;
            }
            finally
            {
                _messagesBusy = false;
                var currentAccount = ReadingAccount();
                if (IsVisible && _linkedId.Length == 0 && _channelId.Length > 0 &&
                    (_guildId != guildId || _channelId != channelId ||
                     currentAccount == null || currentAccount.Id != accountId))
                {
                    LoadMessages(true);
                }
            }
        }

        private void OnPickMessage(object sender, MouseButtonEventArgs e)
        {
            var row = RowOf<ChatMessageRow>(sender);
            if (row == null)
            {
                return;
            }
            Select(row.Id);
        }

        private void Select(string messageId)
        {
            _messageId = messageId ?? "";
            foreach (var row in _messages)
            {
                row.Selected = row.Id == _messageId;
            }
            PaintSummary();

            // A message the list does not hold can still be targeted by a link.
            if (_messageId.Length > 0)
            {
                var shown = MessageInput.Text.Trim();
                if (!shown.Contains(_messageId))
                {
                    MessageInput.Text = _messageId;
                }
            }
        }

        /// <summary>
        /// A click on a reaction that is already on the message: that exact
        /// markup - custom emoji included - becomes the one to send.
        /// </summary>
        private void OnUseReaction(object sender, RoutedEventArgs e)
        {
            var button = sender as FrameworkElement;
            if (button == null)
            {
                return;
            }

            var row = MessageOf(button);
            if (row != null)
            {
                Select(row.Id);
            }

            var markup = Convert.ToString(button.Tag);
            if (string.IsNullOrEmpty(markup))
            {
                return;
            }
            AppendEmoji(markup);
            PaintSummary();

            var custom = markup.Length > 0 && markup[0] == '<';
            Ui.Tell(custom
                ? "That custom reaction was added to the queue."
                : "Reaction " + markup + " was added to the queue.");
        }

        /// <summary>The message a control inside the list belongs to.</summary>
        private static ChatMessageRow MessageOf(DependencyObject node)
        {
            while (node != null)
            {
                var element = node as FrameworkElement;
                if (element != null)
                {
                    var row = element.DataContext as ChatMessageRow;
                    if (row != null)
                    {
                        return row;
                    }
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        // -- the emoji ----------------------------------------------------

        private void OnEmojiPicked(string insert)
        {
            if (string.IsNullOrEmpty(insert))
            {
                return;
            }
            AppendEmoji(insert);
            PaintSummary();
        }

        /// <summary>Add one emoji to the queue instead of replacing what is
        /// there, so several reactions can be sent in one go.</summary>
        private void AppendEmoji(string emoji)
        {
            emoji = (emoji ?? "").Trim();
            if (emoji.Length == 0)
            {
                return;
            }
            var current = EmojiBox.Text.Trim();
            if (current.Length == 0)
            {
                EmojiBox.Text = emoji;
            }
            else if (!(" " + current + " ").Contains(" " + emoji + " "))
            {
                EmojiBox.Text = current + " " + emoji;
            }
            EmojiBox.CaretIndex = EmojiBox.Text.Length;
        }

        private void OnClearEmoji(object sender, RoutedEventArgs e)
        {
            EmojiBox.Text = "";
            EmojiBox.Focus();
            PaintSummary();
        }

        // -- reading what was pasted --------------------------------------

        private void OnMessageTextChanged(object sender, TextChangedEventArgs e)
        {
            var parts = LinkParts(MessageInput.Text);
            if (parts == null)
            {
                PaintSummary();
                return;
            }

            // The link already knows everything, so fill in the boxes rather
            // than leaving the person to copy the same three numbers twice.
            if (parts[0].Length > 0 && GuildBox.Text.Trim() != parts[0])
            {
                GuildBox.Text = parts[0];
            }
            if (parts[1].Length > 0 && ChannelBox.Text.Trim() != parts[1])
            {
                ChannelBox.Text = parts[1];
            }
            if (parts[2].Length > 0)
            {
                Select(parts[2]);
                _messagesAccountId = "";
                ShowLinked(parts[0], parts[1], parts[2]);
            }
            PaintSummary();
        }

        /// <summary>
        /// Turn a pasted message link into the message itself: it is fetched by
        /// its id and shown exactly as Discord draws it, reactions and all, so
        /// one of them can be clicked and reused.
        /// </summary>
        private async void ShowLinked(string guild, string channel, string message)
        {
            if (_linkedBusy || message == _linkedId)
            {
                return;
            }

            var account = LinkedAccount(guild);
            if (account == null)
            {
                MessagesHint.Text = "Connect an account that can see that message to read it.";
                return;
            }

            _linkedBusy = true;
            _linkedId = message;
            MessagesHint.Text = "Reading the linked message…";
            try
            {
                if (guild.Length > 0)
                {
                    // The picker should offer the emoji of the server the link
                    // points at, not the one that happened to be open.
                    Emojis.GuildId = guild;
                }

                var reply = await App.Client.Send("chat.message", Json.New(new object[]
                {
                    "id", account.Id,
                    "guild_id", guild,
                    "channel_id", channel,
                    "message_id", message
                }));

                var map = Json.Obj(reply);
                var shaped = map == null ? null : Json.Obj(map, "message_data");
                var parsed = shaped == null ? null : ChatMessageState.Read(shaped);
                if (parsed == null)
                {
                    _linkedId = "";
                    MessagesHint.Text = "That message could not be read.";
                    return;
                }

                _messages.Clear();
                var row = new ChatMessageRow(parsed.Id);
                row.Copy(parsed);
                row.Selected = true;
                _messages.Add(row);
                _messageId = parsed.Id;
                MessagesHint.Text = "The message from the link. Click one of its reactions, " +
                                    "or choose another below.";
            }
            catch (EngineException ex)
            {
                _linkedId = "";
                MessagesHint.Text = ex.Message;
            }
            catch (Exception ex)
            {
                _linkedId = "";
                MessagesHint.Text = "Could not read that message: " + ex.Message;
            }
            finally
            {
                _linkedBusy = false;
            }
        }

        /// <summary>The account that reads a link: a ticked one that is in the
        /// link's server when that is known, else any connected one.</summary>
        private AccountState LinkedAccount(string guildId)
        {
            var ticks = Picker.CheckedIdArray();
            AccountState tickedInGuild = null;
            AccountState tickedAny = null;
            AccountState anyInGuild = null;
            AccountState any = null;
            foreach (var account in _state.Accounts)
            {
                if (!account.LoggedIn)
                {
                    continue;
                }
                var inGuild = guildId.Length == 0 || InServer(account, guildId);
                var isTicked = false;
                foreach (var id in ticks)
                {
                    if (id == account.Id)
                    {
                        isTicked = true;
                        break;
                    }
                }

                if (isTicked && inGuild && tickedInGuild == null)
                {
                    tickedInGuild = account;
                }
                if (isTicked && tickedAny == null)
                {
                    tickedAny = account;
                }
                if (inGuild && anyInGuild == null)
                {
                    anyInGuild = account;
                }
                if (any == null)
                {
                    any = account;
                }
            }
            return tickedInGuild ?? tickedAny ?? anyInGuild ?? any;
        }

        /// <summary>
        /// Pull (server, channel, message) out of a message link, or null when
        /// the text is not a link at all.
        /// </summary>
        private static string[] LinkParts(string text)
        {
            var trimmed = (text ?? "").Trim();
            if (trimmed.Length == 0)
            {
                return null;
            }

            var rest = trimmed;
            var scheme = rest.IndexOf("://", StringComparison.Ordinal);
            if (scheme >= 0)
            {
                rest = rest.Substring(scheme + 3);
            }
            var slash = rest.IndexOf('/');
            if (slash < 0)
            {
                return null;
            }
            rest = rest.Substring(slash + 1);

            var pieces = rest.Split(new[] { '/', '?', '#', '&', ' ' },
                                    StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < pieces.Length; i++)
            {
                if (string.Equals(pieces[i], "channels", StringComparison.OrdinalIgnoreCase) &&
                    i + 3 < pieces.Length)
                {
                    return new[]
                    {
                        IdLike(pieces[i + 1]) ? pieces[i + 1] : "",
                        IdLike(pieces[i + 2]) ? pieces[i + 2] : "",
                        IdLike(pieces[i + 3]) ? pieces[i + 3] : ""
                    };
                }
            }
            return null;
        }

        private static bool IdLike(string value)
        {
            var text = (value ?? "").Trim();
            if (text.Length < 5)
            {
                return false;
            }
            foreach (var c in text)
            {
                if (c < '0' || c > '9')
                {
                    return false;
                }
            }
            return true;
        }

        // -- what it all adds up to ---------------------------------------

        private void PaintSummary()
        {
            var picked = Picker.CheckedIdArray();
            var emoji = EmojiBox.Text.Trim();
            var message = _messageId.Length > 0 ? _messageId : MessageInput.Text.Trim();
            var channel = ChannelBox.Text.Trim().Length > 0 ? ChannelBox.Text.Trim() : _channelId;

            AccountHint.Text = picked.Length == 0
                ? "Tick the accounts that should react."
                : picked.Length + " account" + (picked.Length == 1 ? "" : "s") + " ticked.";
            if (picked.Length > 0 && _guildId.Length > 0)
            {
                var inside = 0;
                foreach (var id in picked)
                {
                    var account = _state.FindAccount(id);
                    if (account != null && InServer(account, _guildId))
                    {
                        inside++;
                    }
                }
                AccountHint.Text += inside == 0
                    ? " · none of them are in this server"
                    : inside == picked.Length
                        ? " · all of them are in this server"
                        : " · " + inside + " of them are in this server";
            }

            if (picked.Length == 0)
            {
                SummaryText.Text = "Tick the accounts that should react.";
            }
            else if (channel.Length == 0 || !IdLike(message))
            {
                SummaryText.Text = picked.Length + " account" + (picked.Length == 1 ? "" : "s") +
                                   " ready - now pick a channel and a message.";
            }
            else if (emoji.Length == 0)
            {
                SummaryText.Text = picked.Length + " account" + (picked.Length == 1 ? "" : "s") +
                                   " will react - pick a reaction first.";
            }
            else
            {
                SummaryText.Text = picked.Length + " account" + (picked.Length == 1 ? "" : "s") +
                                   " will react with " + emoji + ".";
            }

            var bits = new List<string>();
            if (_guildName.Length > 0 || _guildId.Length > 0)
            {
                bits.Add("server " + (_guildName.Length > 0 ? _guildName : _guildId));
            }
            if (_channelName.Length > 0 || _channelId.Length > 0)
            {
                bits.Add("channel " + (_channelName.Length > 0 ? "#" + _channelName : _channelId));
            }
            bits.Add(IdLike(message) ? "message " + message : "no message picked");

            WhereHint.Text = string.Join("  ·  ", bits.ToArray());
        }

        // -- sending ------------------------------------------------------

        private async void OnReact(object sender, RoutedEventArgs e)
        {
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account.", true);
                return;
            }

            var message = _messageId.Length > 0 ? _messageId : MessageInput.Text.Trim();
            var channel = ChannelBox.Text.Trim().Length > 0 ? ChannelBox.Text.Trim() : _channelId;
            var guild = GuildBox.Text.Trim().Length > 0 ? GuildBox.Text.Trim() : _guildId;
            var emoji = EmojiBox.Text.Trim();

            if (emoji.Length == 0)
            {
                Ui.Tell("Pick a reaction first - click one of the pills or use the picker.", true);
                return;
            }
            if (!IdLike(message))
            {
                Ui.Tell("Click a message, or paste its link.", true);
                return;
            }
            if (!IdLike(channel))
            {
                Ui.Tell("I need the channel as well - pick one above, or paste the link.", true);
                return;
            }
            if (!IdLike(guild))
            {
                // Discord can work out the server from the channel, so an empty
                // server is a normal thing rather than a mistake.
                guild = "";
            }

            var reply = await Ui.Run("messages.react", Json.New(new object[]
            {
                "ids", Ui.ToArrayList(ids),
                "guild_id", guild,
                "channel_id", channel,
                "message_id", message,
                "emoji", emoji
            }), "could not react");

            if (reply == null)
            {
                return;
            }

            var count = Json.GetInt(reply, "count", ids.Length);
            Ui.Tell(Json.Get(reply, "message",
                             count + " account" + (count == 1 ? "" : "s") + " reacting…"));
            if (_linkedId.Length == 0)
            {
                LoadMessages(true);
            }
        }

        private static T RowOf<T>(object sender) where T : class
        {
            var element = sender as FrameworkElement;
            return element == null ? null : element.DataContext as T;
        }
    }
}
