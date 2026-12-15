using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// The route terminal, the docs panel and the dry-run preview.  The
    /// terminal accepts the same actions as the buttons, so it is a shortcut
    /// rather than a second way of doing things, and it mirrors the notes the
    /// engine writes while a route runs.
    /// </summary>
    public partial class RoutingView
    {
        private sealed class PreviewStep
        {
            public BlueprintNode Node;
            public BlueprintWire Wire;
            public Border Row;
            public string AccountName;
        }

        // -- terminal chrome ---------------------------------------------

        private void OnToggleTerminal(object sender, RoutedEventArgs e)
        {
            var show = TerminalPanel.Visibility != Visibility.Visible;
            TerminalPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show && TerminalInput != null)
            {
                TerminalInput.Focus();
                TerminalStatus.Text = "ready";
            }
        }

        private void OnClearTerminal(object sender, RoutedEventArgs e)
        {
            if (TerminalLog == null)
            {
                return;
            }
            TerminalLog.Document.Blocks.Clear();
            Log("Log cleared.", Ink("Text3"));
        }

        private void OnToggleDocs(object sender, RoutedEventArgs e)
        {
            ShowDocs(DocsPanel.Visibility != Visibility.Visible);
        }

        private void ShowDocs(bool show)
        {
            if (show)
            {
                HidePreview();
            }
            DocsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void OnTerminalKey(object sender, KeyEventArgs e)
        {
            if (SuggestionsOpen)
            {
                if (e.Key == Key.Up)
                {
                    MoveSuggestion(-1);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Down)
                {
                    MoveSuggestion(1);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Escape)
                {
                    HideSuggestions();
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Tab || e.Key == Key.Enter)
                {
                    e.Handled = true;
                    AcceptSuggestion();
                    return;
                }
            }

            if (e.Key == Key.Tab)
            {
                e.Handled = true;
                await CompleteTerminal();
                return;
            }

            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var text = TerminalInput.Text;
                TerminalInput.Text = "";
                HideSuggestions();
                if (text.Trim().Length > 0)
                {
                    _history.Add(text.Trim());
                    _historyIndex = _history.Count;
                }
                await RunCommand(text);
                return;
            }

            if (e.Key == Key.Up && _history.Count > 0)
            {
                _historyIndex = Math.Max(0, Math.Min(_history.Count, _historyIndex) - 1);
                TerminalInput.Text = _history[_historyIndex];
                TerminalInput.CaretIndex = TerminalInput.Text.Length;
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Down && _history.Count > 0)
            {
                _historyIndex = Math.Min(_history.Count, _historyIndex + 1);
                TerminalInput.Text = _historyIndex >= _history.Count
                    ? ""
                    : _history[_historyIndex];
                TerminalInput.CaretIndex = TerminalInput.Text.Length;
                e.Handled = true;
            }
        }

        // -- suggestion popup --------------------------------------------

        private List<string> _suggestions = new List<string>();
        private string _suggestPrefix = "";

        private bool SuggestionsOpen
        {
            get { return TerminalSuggest != null && TerminalSuggest.IsOpen; }
        }

        private void ShowSuggestions(List<string> items, string prefix)
        {
            if (TerminalSuggest == null || TerminalSuggestList == null)
            {
                return;
            }
            _suggestions = items ?? new List<string>();
            _suggestPrefix = prefix ?? "";
            if (_suggestions.Count == 0)
            {
                HideSuggestions();
                return;
            }
            TerminalSuggestList.ItemsSource = null;
            TerminalSuggestList.ItemsSource = _suggestions;
            TerminalSuggestList.SelectedIndex = 0;
            TerminalSuggest.IsOpen = true;
        }

        private void HideSuggestions()
        {
            if (TerminalSuggest != null)
            {
                TerminalSuggest.IsOpen = false;
            }
            _suggestions = new List<string>();
            _suggestPrefix = "";
            if (TerminalSuggestList != null)
            {
                TerminalSuggestList.ItemsSource = null;
            }
        }

        private void MoveSuggestion(int delta)
        {
            if (_suggestions.Count == 0)
            {
                return;
            }
            var index = TerminalSuggestList.SelectedIndex + delta;
            if (index < 0)
            {
                index = _suggestions.Count - 1;
            }
            if (index >= _suggestions.Count)
            {
                index = 0;
            }
            TerminalSuggestList.SelectedIndex = index;
            TerminalSuggestList.ScrollIntoView(_suggestions[index]);
        }

        private void AcceptSuggestion()
        {
            var chosen = TerminalSuggestList == null
                ? null
                : TerminalSuggestList.SelectedItem as string;
            if (chosen == null)
            {
                HideSuggestions();
                return;
            }
            var text = TerminalInput.Text ?? "";
            var cut = text.LastIndexOfAny(new[] { ' ', '\t' });
            var baseText = _suggestPrefix.Length == 0
                ? text
                : (cut >= 0 ? text.Substring(0, cut + 1) : "");
            TerminalInput.Text = baseText + Quote(chosen) + " ";
            TerminalInput.CaretIndex = TerminalInput.Text.Length;
            HideSuggestions();
            TerminalInput.Focus();
        }

        private void OnSuggestPick(object sender, MouseButtonEventArgs e)
        {
            if (SuggestionsOpen)
            {
                AcceptSuggestion();
                e.Handled = true;
            }
        }

        private bool _terminalAutoOpening;

        /// <summary>
        /// Typing "#" or "@" in the terminal opens the picker by itself: "#"
        /// lists the channels of the servers on the board, "@" lists the
        /// speakers.  A lone "#" becomes "link #" so the command never has to
        /// be typed first.
        /// </summary>
        private async void OnTerminalTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_terminalAutoOpening || TerminalInput == null || SuggestionsOpen)
            {
                return;
            }
            var text = TerminalInput.Text ?? "";
            if (text.Length == 0)
            {
                HideSuggestions();
                return;
            }

            var cut = text.LastIndexOfAny(new[] { ' ', '\t' });
            var token = cut < 0 ? text : text.Substring(cut + 1);
            if (token.Length == 0 || (token[0] != '#' && token[0] != '@'))
            {
                return;
            }

            if (cut < 0)
            {
                // Just "#" or "@": make it a link command.
                _terminalAutoOpening = true;
                try
                {
                    TerminalInput.Text = "link " + text;
                    TerminalInput.CaretIndex = TerminalInput.Text.Length;
                }
                finally
                {
                    _terminalAutoOpening = false;
                }
            }
            await CompleteTerminal();
        }

        private static readonly string[] TerminalCommands =
        {
            "help", "docs", "link", "unlink", "connect", "join", "leave", "channels",
            "start", "stop", "select", "delete", "clear", "zoom", "fit", "list",
            "logic", "interval", "repeat"
        };

        /// <summary>
        /// Tab opens the suggestion list: first the speakers on the board,
        /// then the real voice channels of every server card - the ones the
        /// account is allowed to enter, marked so a locked room is obvious.
        /// Nothing here needs a channel id typed from memory.
        /// </summary>
        private async Task CompleteTerminal()
        {
            var text = TerminalInput.Text ?? "";
            var parts = Tokenize(text);
            var command = parts.Count > 0 ? parts[0].ToLowerInvariant() : "";
            var trailing = text.Length > 0 && char.IsWhiteSpace(text[text.Length - 1]);
            var cut = text.LastIndexOfAny(new[] { ' ', '\t' });
            var prefix = trailing || cut < 0 ? "" : text.Substring(cut + 1);

            if (command.Length == 0)
            {
                ShowSuggestions(TerminalCommands.ToList(), "");
                return;
            }

            // "connect" takes one channel and points every account at it.
            if (command == "connect" || command == "allto" || command == "onechannel")
            {
                var connectNames = await ChannelNamesForCompletion();
                var connectHits = connectNames
                    .Where(name => prefix.Length == 0 ||
                                   name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (connectHits.Count == 0)
                {
                    connectHits = connectNames;
                }
                if (connectHits.Count == 0)
                {
                    Log("No voice channels found. Add a server card first, then try again.",
                        RowSync.WarnInk);
                    HideSuggestions();
                    return;
                }
                ShowSuggestions(connectHits, prefix);
                return;
            }

            if (command != "link" && command != "join")
            {
                var matches = TerminalCommands
                    .Where(one => one.StartsWith(command,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (matches.Count == 1)
                {
                    TerminalInput.Text = matches[0] + " ";
                    TerminalInput.CaretIndex = TerminalInput.Text.Length;
                    HideSuggestions();
                    return;
                }
                ShowSuggestions(matches, prefix);
                return;
            }

            if (parts.Count == 1 || (parts.Count == 2 && !trailing))
            {
                var speakers = SpeakersForCompletion();
                if (parts.Count == 2 && !trailing)
                {
                    // "@name" is how people type a mention; the "@" is not part
                    // of the account's name.
                    var speakerPrefix = prefix.TrimStart('@');
                    var matched = speakers.FirstOrDefault(name =>
                        name.StartsWith(speakerPrefix, StringComparison.OrdinalIgnoreCase));
                    if (matched != null)
                    {
                        TerminalInput.Text = command + " " + Quote(matched) + " ";
                        TerminalInput.CaretIndex = TerminalInput.Text.Length;
                        HideSuggestions();
                        return;
                    }
                }
                if (speakers.Count == 0)
                {
                    Log("No speaker is on the board yet. Drag one from the left first.",
                        RowSync.WarnInk);
                }
                ShowSuggestions(speakers, prefix);
                return;
            }

            var channelNames = await ChannelNamesForCompletion();
            var hits = channelNames
                .Where(name => prefix.Length == 0 ||
                               name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (hits.Count == 0)
            {
                hits = channelNames;
            }
            if (hits.Count == 0)
            {
                Log("No voice channels found. Add a server card first, then try again.",
                    RowSync.WarnInk);
                HideSuggestions();
                return;
            }
            Log("Channels: " + string.Join(" · ", channelNames.Take(24)), Ink("Text2"));
            ShowSuggestions(hits, prefix);
        }

        private List<string> SpeakersForCompletion()
        {
            var names = new List<string>();
            foreach (var node in _nodes.Where(one => one.Kind == "account"))
            {
                var account = _state == null ? null : _state.FindAccount(node.AccountId);
                if (account != null && !names.Contains(account.Name,
                        StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(account.Name);
                }
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names;
        }

        private async Task<List<string>> ChannelNamesForCompletion()
        {
            var names = new List<string>();
            foreach (var node in _nodes.Where(one => one.Kind == "server"))
            {
                foreach (var channel in node.Channels)
                {
                    if (channel.ChannelName.Length > 0)
                    {
                        names.Add("#" + channel.ChannelName);
                    }
                }
            }
            if (names.Count == 0)
            {
                var guild = ServerPick.SelectedItem as GuildTileRow ??
                            ServerList.SelectedItem as GuildTileRow;
                if (guild != null)
                {
                    try
                    {
                        var reply = await Ui.Run("channels.voice",
                            Json.New(new object[] { "guild_id", guild.Id }),
                            "could not read channels");
                        var items = Json.Arr(reply, "channels");
                        if (items != null)
                        {
                            foreach (var raw in items)
                            {
                                var map = Json.Obj(raw);
                                if (map != null)
                                {
                                    var name = Json.Get(map, "name");
                                    if (name.Length > 0)
                                    {
                                        names.Add("#" + name);
                                    }
                                }
                            }
                        }
                    }
                    catch (EngineException)
                    {
                    }
                }
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                        .ToList();
        }

        private static string Quote(string value)
        {
            return value.IndexOf(' ') >= 0 ? "\"" + value + "\"" : value;
        }

        private async void OnTerminalRun(object sender, RoutedEventArgs e)
        {
            var text = TerminalInput.Text;
            TerminalInput.Text = "";
            if (text.Trim().Length > 0)
            {
                _history.Add(text.Trim());
                _historyIndex = _history.Count;
            }
            await RunCommand(text);
        }

        private void Log(string text, Brush color)
        {
            if (TerminalLog == null)
            {
                return;
            }
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 2) };
            paragraph.Inlines.Add(new Run(DateTime.Now.ToString("HH:mm:ss") + "  ")
            {
                Foreground = Ink("Text3")
            });
            paragraph.Inlines.Add(new Run(text ?? "")
            {
                Foreground = color ?? Ink("Text2")
            });
            TerminalLog.Document.Blocks.Add(paragraph);
            while (TerminalLog.Document.Blocks.Count > 600)
            {
                TerminalLog.Document.Blocks.Remove(TerminalLog.Document.Blocks.FirstBlock);
            }
            TerminalLog.ScrollToEnd();
        }

        // -- commands ----------------------------------------------------

        private async Task RunCommand(string raw)
        {
            var line = (raw ?? "").Trim();
            if (line.Length == 0)
            {
                return;
            }
            Log("> " + line, RowSync.Accent);
            var parts = Tokenize(line);
            var command = parts[0].ToLowerInvariant();
            switch (command)
            {
                case "help":
                case "?":
                case "docs":
                    ShowDocs(true);
                    LogHelp();
                    break;

                case "clear":
                    if (parts.Count >= 2 &&
                        parts[1].Equals("selection", StringComparison.OrdinalIgnoreCase))
                    {
                        ClearSelection();
                        Log("Selection cleared.", RowSync.GoodInk);
                    }
                    else if (TerminalLog != null)
                    {
                        TerminalLog.Document.Blocks.Clear();
                        Log("Log cleared.", Ink("Text3"));
                    }
                    break;

                case "link":
                    if (parts.Count >= 2 &&
                        parts[1].Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        await LinkAll();
                    }
                    else if (parts.Count >= 3)
                    {
                        LinkOne(parts[1], parts[2]);
                    }
                    else
                    {
                        Log("Usage: link all   |   link <speaker> <#channel>", RowSync.WarnInk);
                    }
                    break;

                case "unlink":
                    if (parts.Count >= 2 &&
                        parts[1].Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        UnlinkAll();
                    }
                    else
                    {
                        Log("Usage: unlink all", RowSync.WarnInk);
                    }
                    break;

                case "join":
                    if (parts.Count >= 3)
                    {
                        await JoinOne(parts[1], parts[2]);
                    }
                    else
                    {
                        Log("Usage: join <speaker> <#channel>", RowSync.WarnInk);
                    }
                    break;

                case "connect":
                case "allto":
                case "onechannel":
                    if (parts.Count >= 2)
                    {
                        ConnectAllTo(parts.Skip(1).ToList());
                    }
                    else
                    {
                        Log("Usage: connect \"#channel 1\" \"#channel 2\" - connect every account card to one or more channels",
                            RowSync.WarnInk);
                    }
                    break;

                case "leave":
                    if (parts.Count >= 2 &&
                        parts[1].Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        await LeaveAll();
                    }
                    else
                    {
                        Log("Usage: leave all", RowSync.WarnInk);
                    }
                    break;

                case "start":
                    await StartRoutes();
                    break;

                case "stop":
                    await StopRoutes(true);
                    break;

                case "select":
                    if (parts.Count >= 2 &&
                        parts[1].Equals("all", StringComparison.OrdinalIgnoreCase))
                    {
                        SelectAllNodes();
                        Log("Selected every card.", RowSync.GoodInk);
                    }
                    else
                    {
                        Log("Usage: select all", RowSync.WarnInk);
                    }
                    break;

                case "delete":
                    if (parts.Count >= 2 &&
                        parts[1].Equals("selected", StringComparison.OrdinalIgnoreCase))
                    {
                        DeleteSelected(false);
                    }
                    else
                    {
                        Log("Usage: delete selected", RowSync.WarnInk);
                    }
                    break;

                case "zoom":
                    double zoom;
                    if (parts.Count >= 2 &&
                        double.TryParse(parts[1], NumberStyles.Float,
                                        CultureInfo.InvariantCulture, out zoom))
                    {
                        SetZoom(zoom, CenterViewport());
                        Log("Zoom " + Math.Round(_zoom * 100.0) + "%.", RowSync.GoodInk);
                    }
                    else
                    {
                        Log("Usage: zoom 1.5", RowSync.WarnInk);
                    }
                    break;

                case "fit":
                    FitBoard();
                    Log("Fitted every card.", RowSync.GoodInk);
                    break;

                case "list":
                    ListBoard();
                    break;

                case "channels":
                    ListChannels();
                    break;

                case "logic":
                    ApplyLogicCommand(line, parts);
                    break;

                case "interval":
                case "repeat":
                    ApplyTimingCommand(command, line, parts);
                    break;

                default:
                    Log("Unknown command: " + command + ". Type help.", RowSync.Broken);
                    break;
            }
            if (TerminalStatus != null)
            {
                TerminalStatus.Text = "ready";
            }
        }

        private static List<string> Tokenize(string line)
        {
            var words = new List<string>();
            var current = new StringBuilder();
            var quoted = false;
            foreach (var character in line)
            {
                if (character == '"')
                {
                    quoted = !quoted;
                    continue;
                }
                if (!quoted && char.IsWhiteSpace(character))
                {
                    if (current.Length > 0)
                    {
                        words.Add(current.ToString());
                        current.Clear();
                    }
                    continue;
                }
                current.Append(character);
            }
            if (current.Length > 0)
            {
                words.Add(current.ToString());
            }
            return words;
        }

        private void LogHelp()
        {
            Log("help / docs - this panel", Ink("Text2"));
            Log("link all - wire every speaker to every channel it can join", Ink("Text2"));
            Log("link <speaker> <#channel> - one wire", Ink("Text2"));
            Log("connect \"#channel 1\" \"#channel 2\" - point every account at one or more channels (alias: allto)", Ink("Text2"));
            Log("unlink all - remove every wire", Ink("Text2"));
            Log("join <speaker> <#channel> - join now", Ink("Text2"));
            Log("leave all - every account leaves voice", Ink("Text2"));
            Log("start / stop - run or stop the routes (stop also leaves)", Ink("Text2"));
            Log("select all / delete selected / clear selection - selection commands", Ink("Text2"));
            Log("zoom 1.5 / fit - camera", Ink("Text2"));
            Log("channels - every voice channel on the board, and whether the account can join it", Ink("Text2"));
            Log("logic all cycle | logic server <name> normal | logic <speaker> spam - set the card logic in bulk", Ink("Text2"));
            Log("interval all 6 | repeat <speaker> 0 - timing in bulk (0 = forever)", Ink("Text2"));
            Log("Tab - pick a speaker or a channel from a list", Ink("Text2"));
            Log("list - what is on the board", Ink("Text2"));
            Log("clear - empty this log (use clear selection to deselect cards)", Ink("Text2"));
        }

        // -- bulk logic from the keyboard ---------------------------------
        //
        // With a hundred accounts, setting the mode card by card is not a
        // workflow.  These three commands do it from the terminal:
        //
        //   logic all cycle
        //   logic server My Server normal
        //   logic "Some Name" spam
        //   interval all 6
        //   repeat "Some Name" 0

        private void ApplyLogicCommand(string line, List<string> parts)
        {
            if (parts.Count < 3)
            {
                Log("Usage: logic all <mode>  ·  logic server <server> <mode>  ·  " +
                    "logic <speaker> <mode>", RowSync.WarnInk);
                Log("Modes: stay · normal · once · cycle · spam · play", RowSync.WarnInk);
                return;
            }
            var modeText = parts[parts.Count - 1];
            var target = string.Join(" ", parts.Skip(1).Take(parts.Count - 2).ToArray());
            var mode = NormalizeMode(modeText);
            if (mode.Length == 0)
            {
                Log("Unknown logic \u201c" + modeText + "\u201d. Use stay, normal, " +
                    "once, cycle, spam or play.", RowSync.WarnInk);
                return;
            }
            var nodes = SelectTargets(target);
            if (nodes.Count == 0)
            {
                Log("No account card matched \u201c" + target + "\u201d.",
                    RowSync.WarnInk);
                return;
            }
            PushUndo();
            var changed = 0;
            foreach (var node in nodes)
            {
                if (SetNodeMode(node, mode))
                {
                    changed++;
                }
            }
            Log("Logic \u201c" + mode + "\u201d set on " + changed +
                " account(s).", RowSync.GoodInk);
            Ui.Tell(changed + " account(s) now use " + mode + ".");
        }

        private void ApplyTimingCommand(string command, string line, List<string> parts)
        {
            if (parts.Count < 3)
            {
                Log("Usage: " + command + " all 6   |   " + command +
                    " <speaker> 0", RowSync.WarnInk);
                return;
            }
            var valueText = parts[parts.Count - 1];
            var target = string.Join(" ", parts.Skip(1).Take(parts.Count - 2).ToArray());
            var nodes = SelectTargets(target);
            if (nodes.Count == 0)
            {
                Log("No account card matched \u201c" + target + "\u201d.", RowSync.WarnInk);
                return;
            }

            if (command == "interval")
            {
                double seconds;
                if (!double.TryParse(valueText, out seconds) ||
                    seconds < 0.5 || seconds > 3600.0)
                {
                    Log("Interval must be between 0.5 and 3600 seconds.",
                        RowSync.WarnInk);
                    return;
                }
                PushUndo();
                foreach (var node in nodes)
                {
                    if (node.IntervalBox != null)
                    {
                        node.IntervalBox.Text = seconds.ToString("0.#");
                    }
                }
                Log("Interval " + seconds.ToString("0.#") + "s on " + nodes.Count +
                    " account(s).", RowSync.GoodInk);
            }
            else
            {
                int repeat;
                if (!int.TryParse(valueText, out repeat) || repeat < 0 ||
                    repeat > 100000)
                {
                    Log("Repeat must be 0 or more (0 = forever).", RowSync.WarnInk);
                    return;
                }
                PushUndo();
                foreach (var node in nodes)
                {
                    if (node.RepeatBox != null)
                    {
                        node.RepeatBox.Text = repeat.ToString();
                    }
                }
                Log("Repeat " + repeat + " on " + nodes.Count + " account(s).",
                    RowSync.GoodInk);
            }
        }

        /// <summary>all · server &lt;name&gt; · a speaker name (or part of one).</summary>
        private List<BlueprintNode> SelectTargets(string target)
        {
            var wanted = (target ?? "").Trim();
            var accounts = _nodes.Where(node => node.Kind == "account").ToList();
            if (wanted.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                return accounts;
            }

            if (wanted.StartsWith("server ", StringComparison.OrdinalIgnoreCase))
            {
                var name = wanted.Substring(7).Trim().Trim('"');
                var server = _nodes.FirstOrDefault(node => node.Kind == "server" &&
                    (node.GuildId == name ||
                     string.Equals(node.GuildName, name,
                                   StringComparison.OrdinalIgnoreCase) ||
                     node.GuildName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0));
                if (server == null)
                {
                    return new List<BlueprintNode>();
                }
                return accounts.Where(node => node.Wires.Any(wire => wire.To != null &&
                        wire.To.GuildId == server.GuildId)).ToList();
            }

            var one = FindAccountNode(wanted);
            return one == null
                ? new List<BlueprintNode>()
                : new List<BlueprintNode> { one };
        }

        private static string NormalizeMode(string text)
        {
            switch ((text ?? "").Trim().ToLowerInvariant())
            {
                case "stay":
                case "first":
                    return "stay";
                case "normal":
                case "follow":
                    return "normal";
                case "once":
                case "move":
                case "sequence":
                case "sequence_once":
                    return "sequence_once";
                case "cycle":
                case "loop":
                    return "cycle";
                case "spam":
                case "join":
                    return "spam";
                case "play":
                case "play_then_leave":
                case "sound":
                    return "play_then_leave";
                default:
                    return "";
            }
        }

        private static bool SetNodeMode(BlueprintNode node, string mode)
        {
            if (node == null || node.ModeBox == null || node.Mode == mode)
            {
                return false;
            }
            foreach (var item in node.ModeBox.Items.OfType<ComboBoxItem>())
            {
                if (Convert.ToString(item.Tag) == mode)
                {
                    node.ModeBox.SelectedItem = item;
                    return true;
                }
            }
            return false;
        }

        private void ListChannels()
        {
            var servers = _nodes.Where(node => node.Kind == "server").ToList();
            if (servers.Count == 0)
            {
                Log("No server card on the board yet. Drag one from the left.",
                    RowSync.WarnInk);
                return;
            }
            foreach (var server in servers)
            {
                Log(server.GuildName + "  (" + server.Channels.Count + " voice)",
                    Ink("Text2"));
                if (server.Channels.Count == 0)
                {
                    Log("   channels are not loaded - select the card to load them",
                        RowSync.WarnInk);
                    continue;
                }
                foreach (var channel in server.Channels)
                {
                    var full = channel.Limit > 0 && channel.Members >= channel.Limit;
                    var locked = channel.CanJoin == false;
                    var name = "#" + (channel.ChannelName.Length > 0
                        ? channel.ChannelName
                        : channel.ChannelId);
                    var marks = "";
                    if (locked)
                    {
                        marks = "  · no permission";
                    }
                    else if (full)
                    {
                        marks = "  · full";
                    }
                    Log("   " + name + "  · " + channel.Members +
                        (channel.Limit > 0 ? "/" + channel.Limit : "") + marks,
                        locked || full ? RowSync.WarnInk : RowSync.GoodInk);
                }
            }
        }

        private void ListBoard()
        {
            var accounts = _nodes.Count(node => node.Kind == "account");
            var servers = _nodes.Count(node => node.Kind == "server");
            var wires = _nodes.Sum(node => node.Wires.Count);
            Log(accounts + " speaker(s), " + servers + " server(s), " + wires + " wire(s).",
                Ink("Text2"));
            foreach (var node in _nodes.Where(one => one.Kind == "account"))
            {
                var account = _state == null ? null : _state.FindAccount(node.AccountId);
                var name = account == null ? node.AccountId : account.Name;
                Log("  " + name + " - " + node.Mode + ", " + node.Wires.Count + " step(s)",
                    Ink("Text2"));
            }
        }

        private async Task LinkAll()
        {
            if (_state == null)
            {
                Log("No accounts are connected yet.", RowSync.WarnInk);
                return;
            }
            foreach (var server in _nodes.Where(node => node.Kind == "server").ToList())
            {
                if (server.Channels.Count == 0)
                {
                    await LoadChannels(server);
                }
            }

            var added = 0;
            var skipped = 0;
            var blocked = 0;
            foreach (var accountNode in _nodes.Where(node => node.Kind == "account").ToList())
            {
                var account = _state.FindAccount(accountNode.AccountId);
                if (account == null)
                {
                    continue;
                }
                foreach (var server in _nodes.Where(node => node.Kind == "server").ToList())
                {
                    if (!account.Guilds.Any(guild => guild.Id == server.GuildId))
                    {
                        continue;
                    }
                    foreach (var channel in server.Channels)
                    {
                        if (!channel.Joinable)
                        {
                            blocked++;
                            continue;
                        }
                        if (AddWire(accountNode, channel, true))
                        {
                            added++;
                        }
                        else
                        {
                            skipped++;
                        }
                    }
                }
            }
            var message = "Linked " + added + " wire(s)" +
                          (skipped > 0 ? " · " + skipped + " already there" : "") + ".";
            if (added == 0 && blocked > 0)
            {
                message += " " + blocked +
                    " channel(s) are locked for this speaker - no permission, or the room is full.";
            }
            Log(message, added > 0 ? RowSync.GoodInk : RowSync.WarnInk);
            Ui.Tell(message);
            RebuildPreview();
        }

        /// <summary>Point every account card at one channel: one clean wire
        /// each, in the order the cards appear.  This is the hundred-account
        /// case - no card-by-card wiring.</summary>
        private void ConnectAllTo(IList<string> channelTokens)
        {
            var channels = new List<BlueprintChannel>();
            foreach (var channelToken in channelTokens)
            {
                var channel = FindChannel(channelToken);
                if (channel == null)
                {
                    Log("No loaded channel named " + channelToken +
                        ". Open that server card first, then try again.", RowSync.WarnInk);
                    return;
                }
                if (!channels.Any(one => one.ChannelId == channel.ChannelId))
                    channels.Add(channel);
            }
            var accounts = _nodes.Where(node => node.Kind == "account").ToList();
            if (accounts.Count == 0)
            {
                Log("No account cards on the board yet.", RowSync.WarnInk);
                return;
            }

            PushUndo();
            var connected = 0;
            var skipped = 0;
            foreach (var node in accounts)
            {
                var account = _state == null ? null : _state.FindAccount(node.AccountId);
                var readableChannels = channels.Where(channel =>
                    account == null || account.Guilds.Any(guild => guild.Id == channel.GuildId)).ToList();
                if (account != null && readableChannels.Count == 0)
                {
                    skipped++;
                    continue;
                }
                foreach (var old in node.Wires.ToList())
                {
                    RemoveWire(old);
                }
                var accountConnected = false;
                foreach (var channel in readableChannels)
                {
                    if (AddWire(node, channel, true))
                        accountConnected = true;
                }
                if (accountConnected)
                    connected++;
            }
            MarkRouteDirty();
            RebuildPreview();
            var name = string.Join(", ", channels.Select(channel =>
                "#" + (channel.ChannelName.Length > 0 ? channel.ChannelName : channel.ChannelId)));
            var message = "Connected " + connected + " account(s) to " + name + "." +
                          (skipped > 0
                              ? " " + skipped + " account(s) are not in that server."
                              : "");
            Log(message, connected > 0 ? RowSync.GoodInk : RowSync.WarnInk);
            Ui.Tell(message);
        }

        private void UnlinkAll()
        {
            var count = _nodes.Sum(node => node.Wires.Count);
            RemoveAllWires();
            Log("Removed " + count + " wire(s).", RowSync.GoodInk);
            Ui.Tell("Every wire was removed.");
        }

        private void LinkOne(string speaker, string channelToken)
        {
            var node = FindAccountNode(speaker);
            if (node == null)
            {
                Log("No speaker named " + speaker + " is on the canvas.", RowSync.WarnInk);
                return;
            }
            var channel = FindChannel(channelToken);
            if (channel == null)
            {
                Log("No loaded channel named " + channelToken +
                    ". Open that server card first.", RowSync.WarnInk);
                return;
            }
            var account = _state == null ? null : _state.FindAccount(node.AccountId);
            if (account != null &&
                !account.Guilds.Any(guild => guild.Id == channel.GuildId))
            {
                Log(account.Name + " is not in that server.", RowSync.WarnInk);
                return;
            }
            if (AddWire(node, channel, true))
            {
                Log("Linked " + speaker + " to #" +
                    (channel.ChannelName.Length > 0 ? channel.ChannelName : channel.ChannelId) +
                    " as step " + node.Wires.Count + ".", RowSync.GoodInk);
            }
            else
            {
                Log("That wire is already there.", RowSync.WarnInk);
            }
        }

        private async Task JoinOne(string speaker, string channelToken)
        {
            var node = FindAccountNode(speaker);
            var channel = FindChannel(channelToken);
            if (node == null || channel == null)
            {
                Log("Usage: join <speaker> <#channel> - both must be on the canvas.", RowSync.WarnInk);
                return;
            }
            var reply = await Ui.Run("voice.join", Json.New(new object[]
            {
                "ids", Ui.ToArrayList(new string[] { node.AccountId }),
                "guild_id", channel.GuildId,
                "channel_id", channel.ChannelId
            }), "could not join voice");
            if (reply != null)
            {
                Log(Json.Get(reply, "message", "Joining."), RowSync.GoodInk);
            }
        }

        private async Task LeaveAll()
        {
            var reply = await Ui.Run("voice.leave", Json.New(new object[0]),
                                     "could not leave voice");
            if (reply != null)
            {
                Log(Json.Get(reply, "message", "Leaving voice."), RowSync.GoodInk);
            }
        }

        private BlueprintNode FindAccountNode(string token)
        {
            if (_state == null)
            {
                return null;
            }
            var wanted = (token ?? "").Trim();
            foreach (var node in _nodes.Where(one => one.Kind == "account"))
            {
                var account = _state.FindAccount(node.AccountId);
                if (account == null)
                {
                    continue;
                }
                if (account.Id == wanted ||
                    string.Equals(account.Name, wanted, StringComparison.OrdinalIgnoreCase))
                {
                    return node;
                }
            }
            foreach (var node in _nodes.Where(one => one.Kind == "account"))
            {
                var account = _state.FindAccount(node.AccountId);
                if (account != null &&
                    account.Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return node;
                }
            }
            return null;
        }

        private BlueprintChannel FindChannel(string token)
        {
            var wanted = (token ?? "").Trim().TrimStart('#');
            foreach (var server in _nodes.Where(node => node.Kind == "server"))
            {
                foreach (var channel in server.Channels)
                {
                    if (channel.ChannelId == wanted ||
                        string.Equals(channel.ChannelName, wanted,
                                      StringComparison.OrdinalIgnoreCase))
                    {
                        return channel;
                    }
                }
            }
            return null;
        }

        private async void OnLinkAll(object sender, RoutedEventArgs e)
        {
            await RunCommand("link all");
        }

        private async void OnUnlinkAll(object sender, RoutedEventArgs e)
        {
            await RunCommand("unlink all");
        }

        private async void OnLeaveAll(object sender, RoutedEventArgs e)
        {
            await RunCommand("leave all");
        }

        // -- preview -----------------------------------------------------

        private void OnTogglePreview(object sender, RoutedEventArgs e)
        {
            if (PreviewPanel.Visibility == Visibility.Visible)
            {
                HidePreview();
            }
            else
            {
                ShowPreview();
            }
        }

        private void ShowPreview()
        {
            if (DocsPanel != null)
            {
                DocsPanel.Visibility = Visibility.Collapsed;
            }
            PreviewPanel.Visibility = Visibility.Visible;
            RebuildPreview();
        }

        private void HidePreview()
        {
            StopPreview();
            if (PreviewPanel != null)
            {
                PreviewPanel.Visibility = Visibility.Collapsed;
            }
        }

        private void RebuildPreview()
        {
            if (PreviewPanel == null || PreviewPanel.Visibility != Visibility.Visible ||
                PreviewList == null)
            {
                return;
            }

            PreviewList.Children.Clear();
            _previewSteps.Clear();
            var servers = _nodes.Where(node => node.Kind == "server").ToList();
            if (servers.Count == 0)
            {
                PreviewList.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 4),
                    Text = "Drag a server onto the paper, then wire a speaker to its channels."
                });
                return;
            }

            var rows = new Dictionary<string, Border>();
            foreach (var server in servers)
            {
                var card = new Border
                {
                    Background = Bg("Bg2"),
                    BorderBrush = Ink("Line"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 10)
                };
                var stack = new StackPanel();

                var head = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 0, 0, 6)
                };
                var avatar = new Border
                {
                    Width = 26,
                    Height = 26,
                    CornerRadius = new CornerRadius(7),
                    Background = RowSync.Avatar(server.GuildName),
                    Margin = new Thickness(0, 0, 8, 0)
                };
                var avatarGrid = new Grid();
                avatarGrid.Children.Add(new TextBlock
                {
                    Text = Initials.Of(server.GuildName),
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = RowSync.AvatarInk(server.GuildName),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
                avatarGrid.Children.Add(new AvatarImage
                {
                    UserId = server.GuildId,
                    Hash = server.GuildIcon,
                    Guild = true,
                    Round = false
                });
                avatar.Child = avatarGrid;
                head.Children.Add(avatar);
                head.Children.Add(new TextBlock
                {
                    Text = server.GuildName,
                    Style = Res("TRow"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                stack.Children.Add(head);

                if (server.Channels.Count == 0)
                {
                    stack.Children.Add(new TextBlock
                    {
                        Style = Res("TCap"),
                        TextWrapping = TextWrapping.Wrap,
                        Text = "Channels are not loaded. Select the server card to load them."
                    });
                }
                else
                {
                    foreach (var channel in server.Channels)
                    {
                        var wires = new List<BlueprintWire>();
                        foreach (var accountNode in _nodes.Where(node => node.Kind == "account"))
                        {
                            foreach (var wire in accountNode.Wires)
                            {
                                if (wire.To != null &&
                                    wire.To.GuildId == channel.GuildId &&
                                    wire.To.ChannelId == channel.ChannelId)
                                {
                                    wires.Add(wire);
                                }
                            }
                        }
                        wires = wires.OrderBy(one => one.Order).ToList();
                        var row = BuildPreviewRow(channel, wires);
                        rows[server.GuildId + ":" + channel.ChannelId] = row;
                        stack.Children.Add(row);
                    }
                }

                card.Child = stack;
                PreviewList.Children.Add(card);
            }

            foreach (var accountNode in _nodes.Where(node => node.Kind == "account"))
            {
                var account = _state == null ? null : _state.FindAccount(accountNode.AccountId);
                foreach (var wire in accountNode.Wires.OrderBy(one => one.Order))
                {
                    if (wire.To == null)
                    {
                        continue;
                    }
                    Border row;
                    rows.TryGetValue(wire.To.GuildId + ":" + wire.To.ChannelId, out row);
                    _previewSteps.Add(new PreviewStep
                    {
                        Node = accountNode,
                        Wire = wire,
                        Row = row,
                        AccountName = account == null ? accountNode.AccountId : account.Name
                    });
                }
            }
        }

        private Border BuildPreviewRow(BlueprintChannel channel,
                                       List<BlueprintWire> wires)
        {
            var row = new Border
            {
                Background = Bg("Bg2"),
                BorderBrush = Ink("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 2, 0, 2)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var name = new TextBlock
            {
                Text = "#" + (channel.ChannelName.Length > 0
                    ? channel.ChannelName
                    : channel.ChannelId),
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = channel.CanJoin == false ? RowSync.WarnInk : Ink("Text2")
            };
            grid.Children.Add(name);

            var chips = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (wires.Count == 0)
            {
                chips.Children.Add(new TextBlock
                {
                    Text = "no one",
                    Style = Res("TCap"),
                    Foreground = Ink("Text3")
                });
            }
            else
            {
                foreach (var wire in wires)
                {
                    var account = _state == null
                        ? null
                        : _state.FindAccount(wire.From.AccountId);
                    var accountName = account == null ? wire.From.AccountId : account.Name;
                    var chip = new Border
                    {
                        Width = 20,
                        Height = 20,
                        CornerRadius = new CornerRadius(10),
                        Background = RowSync.Avatar(accountName),
                        Margin = new Thickness(3, 0, 0, 0),
                        ToolTip = accountName + " · step " + wire.Order
                    };
                    var chipGrid = new Grid();
                    chipGrid.Children.Add(new TextBlock
                    {
                        Text = Initials.Of(accountName),
                        FontSize = 8,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = RowSync.AvatarInk(accountName),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    });
                    if (account != null)
                    {
                        chipGrid.Children.Add(new AvatarImage
                        {
                            UserId = account.UserId,
                            Hash = account.AvatarHash
                        });
                    }
                    chip.Child = chipGrid;
                    chips.Children.Add(chip);
                }
            }
            Grid.SetColumn(chips, 1);
            grid.Children.Add(chips);
            row.Child = grid;
            return row;
        }

        private void OnPlayPreview(object sender, RoutedEventArgs e)
        {
            if (PreviewPanel.Visibility != Visibility.Visible)
            {
                ShowPreview();
            }
            else
            {
                RebuildPreview();
            }
            if (_previewSteps.Count == 0)
            {
                PreviewHint.Text = "Wire at least one account to a channel first.";
                return;
            }

            StopPreview();
            _previewIndex = 0;
            _previewLast = null;
            _previewTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(900)
            };
            _previewTimer.Tick += delegate { PreviewTick(); };
            PreviewTick();
            _previewTimer.Start();
        }

        private void PreviewTick()
        {
            if (_previewTimer == null)
            {
                return;
            }
            if (_previewLast != null)
            {
                _previewLast.Background = Bg("Bg2");
                _previewLast = null;
            }
            if (_previewIndex >= _previewSteps.Count)
            {
                _previewTimer.Stop();
                PreviewHint.Text = "Preview finished. Press Start routes to run it for real.";
                return;
            }

            var step = _previewSteps[_previewIndex];
            if (step.Row != null)
            {
                step.Row.Background = PreviewFill;
                _previewLast = step.Row;
            }
            var channelName = step.Wire.To == null
                ? "channel"
                : (step.Wire.To.ChannelName.Length > 0
                    ? step.Wire.To.ChannelName
                    : step.Wire.To.ChannelId);
            PreviewHint.Text = "Step " + (_previewIndex + 1) + "/" +
                               _previewSteps.Count + " · " + step.AccountName +
                               " \u2192 #" + channelName;
            Log("preview: " + step.AccountName + " \u2192 #" + channelName,
                RowSync.Accent);
            _previewIndex++;
        }

        private void OnStopPreview(object sender, RoutedEventArgs e)
        {
            StopPreview();
            if (PreviewHint != null)
            {
                PreviewHint.Text = "Preview stopped. Nothing joined Discord.";
            }
        }

        private void StopPreview()
        {
            if (_previewTimer != null)
            {
                _previewTimer.Stop();
                _previewTimer = null;
            }
            if (_previewLast != null)
            {
                _previewLast.Background = Bg("Bg2");
                _previewLast = null;
            }
            _previewIndex = 0;
        }

        private void OnOpenVoice(object sender, RoutedEventArgs e)
        {
            Ui.ShowPage("Voice");
        }
    }
}
