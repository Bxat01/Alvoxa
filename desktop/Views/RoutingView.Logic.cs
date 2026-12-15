using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShapePath = System.Windows.Shapes.Path;

namespace Alvoxa
{
    /// <summary>
    /// The logic box: a third-party card on the blueprint.
    ///
    /// It is not wired between an account and a channel.  It is a *rule* that
    /// applies to the accounts dropped onto it, and the rule is resolved when
    /// the routes are started:
    ///   Together - every member starts at once, in step.
    ///   Random start - each member begins at a different channel of its route,
    ///                  so the map does not move as one block.
    ///   Stagger - member N waits N x delay seconds before it starts.
    ///   Music - the members play their own track from the Music page while
    ///           they route.
    ///
    /// Dropping a speaker card on a logic box adds it as a member, which is the
    /// same gesture as dropping one on a server, so nothing new has to be
    /// learned.
    /// </summary>
    public partial class RoutingView
    {
        private readonly Random _boxRandom = new Random();

        /// <summary>A picture of a logic box taken when its gap box got the
        /// focus, so leaving the box records one undo step instead of one per
        /// typed character.</summary>
        private readonly Dictionary<string, RouteSnapshot> _boxDelaySnapshots =
            new Dictionary<string, RouteSnapshot>();

        private sealed class BoxOverride
        {
            public string Mode = "together";
            public double Delay;
            public int MemberIndex;
            public int MemberCount = 1;
        }

        // -- building ----------------------------------------------------

        private void OnAddLogic(object sender, RoutedEventArgs e)
        {
            var node = AddLogicNode(null, null);
            if (node != null)
            {
                SelectOnly(node);
                Ui.Tell("Logic box added. Drop account cards on it, or drop a whole server card to rule every account wired into that server.");
            }
        }

        private BlueprintNode AddLogicNode(double? atX, double? atY)
        {
            PushUndo();
            var spot = NextCardSpot(286, 300);
            var node = new BlueprintNode
            {
                Id = "box:" + Guid.NewGuid().ToString("N").Substring(0, 8),
                Kind = "box",
                Width = 286,
                Height = 300,
                X = atX.HasValue ? Math.Max(0.0, atX.Value) : spot.X,
                Y = atY.HasValue ? Math.Max(0.0, atY.Value) : spot.Y,
                BoxMode = "random",
                BoxDelay = 3.0
            };
            node.View = BuildBoxView(node);
            node.View.Width = node.Width;
            node.View.Height = node.Height;
            Canvas.SetLeft(node.View, node.X);
            Canvas.SetTop(node.View, node.Y);
            NodeLayer.Children.Add(node.View);
            _nodes.Add(node);
            GrowBoard();
            RefreshMemberPanel(node);
            UpdateHint();
            return node;
        }

        private FrameworkElement BuildBoxView(BlueprintNode node)
        {
            var shell = new Border
            {
                Background = Bg("Bg1"),
                BorderBrush = Ink("Line2"),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(12),
                Tag = node
            };
            node.Shell = shell;
            shell.Cursor = Cursors.SizeAll;
            shell.MouseLeftButtonDown += OnNodeDragStart;
            shell.MouseMove += OnNodeDragMove;
            shell.MouseLeftButtonUp += OnNodeDragEnd;
            shell.MouseRightButtonDown += OnNodeDragStart;
            shell.MouseRightButtonUp += OnNodeDragEnd;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });

            // -- header
            var header = new Border
            {
                Background = Bg("Bg2"),
                CornerRadius = new CornerRadius(11, 11, 0, 0),
                Padding = new Thickness(10),
                Cursor = Cursors.SizeAll,
                Tag = node
            };
            node.Header = header;

            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var glyph = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = RowSync.Accent,
                Opacity = 0.9,
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            glyph.Child = new TextBlock
            {
                Text = "\u2699",
                FontSize = 15,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(glyph, 0);
            headerGrid.Children.Add(glyph);

            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock
            {
                Text = "Logic",
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            var subtitle = new TextBlock
            {
                Text = "third-party rule",
                Style = Res("TCap"),
                Margin = new Thickness(0, 2, 0, 0)
            };
            names.Children.Add(subtitle);
            Grid.SetColumn(names, 1);
            headerGrid.Children.Add(names);

            // The "in" ring: a wire dragged from a speaker's out dot lands
            // here and makes that speaker a member, which is how a logic box
            // is connected.
            var inGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Drop a wire here to make that speaker a member"
            };
            inGroup.Children.Add(new TextBlock
            {
                Text = "in",
                Style = Res("TCap"),
                Foreground = RowSync.Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            var inRing = new Grid { Width = 20, Height = 20 };
            inRing.Children.Add(new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = Bg("Bg1"),
                Stroke = RowSync.Accent,
                StrokeThickness = 2
            });
            inRing.Children.Add(new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = RowSync.Accent
            });
            inGroup.Children.Add(inRing);
            Grid.SetColumn(inGroup, 2);
            headerGrid.Children.Add(inGroup);

            var moveGrip = BuildMoveGrip(node);
            Grid.SetColumn(moveGrip, 3);
            headerGrid.Children.Add(moveGrip);

            var close = new Button
            {
                Content = "\u00D7",
                Style = Res("BtnFlat"),
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Margin = new Thickness(3, 0, 0, 0),
                Tag = node,
                ToolTip = "Remove this logic box"
            };
            close.Click += OnDeleteNode;
            Grid.SetColumn(close, 4);
            headerGrid.Children.Add(close);

            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // -- body
            var body = new StackPanel { Margin = new Thickness(10, 8, 10, 8) };

            node.BoxModeBox = new ComboBox
            {
                Height = 28,
                Tag = node,
                ToolTip = "How the accounts dropped on this box start their routes"
            };
            node.BoxModeBox.Items.Add(new ComboBoxItem
            {
                Content = "Start together",
                Tag = "together"
            });
            node.BoxModeBox.Items.Add(new ComboBoxItem
            {
                Content = "Random start point",
                Tag = "random"
            });
            node.BoxModeBox.Items.Add(new ComboBoxItem
            {
                Content = "Stagger the start",
                Tag = "stagger"
            });
            node.BoxModeBox.Items.Add(new ComboBoxItem
            {
                Content = "Play per-account music",
                Tag = "music"
            });
            node.BoxModeBox.SelectedIndex = 1;
            node.BoxModeBox.SelectionChanged += OnBoxModeChanged;
            body.Children.Add(node.BoxModeBox);

            node.BoxSummary = new TextBlock
            {
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Ink("Text3"),
                Margin = new Thickness(0, 6, 0, 0),
                Text = "Each member begins at a different channel on its route."
            };
            body.Children.Add(node.BoxSummary);

            node.BoxTargetText = new TextBlock
            {
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = RowSync.Accent,
                Margin = new Thickness(0, 4, 0, 0),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(node.BoxTargetText);

            var delayRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            delayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            delayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            delayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            delayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            delayRow.Children.Add(new TextBlock
            {
                Text = "Gap",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center
            });
            node.BoxDelayBox = new TextBox
            {
                Text = "3",
                Height = 28,
                MinHeight = 28,
                FontSize = 12,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(6, 0, 6, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = node,
                ToolTip = "Seconds between one member starting and the next"
            };
            node.BoxDelayBox.TextChanged += OnBoxDelayChanged;
            node.BoxDelayBox.GotKeyboardFocus += OnBoxDelayFocus;
            node.BoxDelayBox.LostKeyboardFocus += OnBoxDelayBlur;
            Grid.SetColumn(node.BoxDelayBox, 1);
            delayRow.Children.Add(node.BoxDelayBox);
            var gapUnit = new TextBlock
            {
                Text = "sec apart",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(gapUnit, 2);
            delayRow.Children.Add(gapUnit);
            body.Children.Add(delayRow);

            var memberHead = new Grid { Margin = new Thickness(0, 10, 0, 4) };
            memberHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            memberHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            memberHead.Children.Add(new TextBlock
            {
                Text = "Members",
                Style = Res("TSection")
            });
            var clear = new Button
            {
                Content = "Clear",
                Style = Res("BtnFlat"),
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                Tag = node,
                ToolTip = "Take every speaker off this box"
            };
            clear.Click += delegate
            {
                PushUndo();
                node.Members.Clear();
                RefreshMemberPanel(node);
                MarkRouteDirty();
            };
            Grid.SetColumn(clear, 1);
            memberHead.Children.Add(clear);
            body.Children.Add(memberHead);

            node.MemberPanel = new StackPanel();
            body.Children.Add(node.MemberPanel);

            var hint = new TextBlock
            {
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Ink("Text3"),
                Margin = new Thickness(0, 6, 0, 0),
                Text = "Drop account cards on this box to add them, or drop a server card on it to rule every account wired into that server - no per-account logic needed."
            };
            body.Children.Add(hint);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = body
            };
            Grid.SetRow(scroll, 1);
            root.Children.Add(scroll);

            var grip = BuildResizeGrip(node);
            Grid.SetRowSpan(grip, 2);
            root.Children.Add(grip);

            shell.Child = root;
            return shell;
        }

        private void OnBoxModeChanged(object sender, SelectionChangedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null || node.BoxModeBox == null)
            {
                return;
            }
            var item = node.BoxModeBox.SelectedItem as ComboBoxItem;
            var next = item == null ? "random" : Convert.ToString(item.Tag);
            var previous = node.BoxMode;
            node.BoxMode = next;
            if (node.BoxSummary != null)
            {
                node.BoxSummary.Text = ExplainBox(node.BoxMode);
            }
            if (node.BoxDelayBox != null)
            {
                node.BoxDelayBox.IsEnabled = node.BoxMode == "stagger";
            }
            PushUndoForBoxMode(node, previous);
            MarkRouteDirty();
        }

        /// <summary>The combo box has already changed by the time its event
        /// runs, so the history entry is corrected to the previous value;
        /// otherwise Ctrl+Z would "restore" the change it was meant to undo.</summary>
        private void PushUndoForBoxMode(BlueprintNode node, string previous)
        {
            if (_restoring || node == null)
            {
                return;
            }
            var snap = CaptureSnapshot();
            var entry = snap.Nodes.FirstOrDefault(one => one.Id == node.Id);
            if (entry != null)
            {
                entry.BoxMode = previous;
            }
            PushUndo(snap);
        }

        /// <summary>Same correction for an account card's logic combo.</summary>
        private void PushUndoForAccountMode(BlueprintNode node, string previous)
        {
            if (_restoring || node == null)
            {
                return;
            }
            var snap = CaptureSnapshot();
            var entry = snap.Nodes.FirstOrDefault(one => one.Id == node.Id);
            if (entry != null)
            {
                entry.Mode = previous;
            }
            PushUndo(snap);
        }

        private void OnBoxDelayChanged(object sender, TextChangedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node != null && node.BoxDelayBox != null)
            {
                double value;
                if (double.TryParse(node.BoxDelayBox.Text, out value) &&
                    value >= 0.0 && value <= 600.0)
                {
                    node.BoxDelay = value;
                    MarkRouteDirty();
                }
            }
        }

        private void OnBoxDelayFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_restoring)
            {
                return;
            }
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null)
            {
                return;
            }
            _boxDelaySnapshots[node.Id] = CaptureSnapshot();
        }

        /// <summary>Leaving the gap box records the whole edit as one undo
        /// step, and only when the number actually changed.</summary>
        private void OnBoxDelayBlur(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (_restoring)
            {
                return;
            }
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null || node.Id.Length == 0)
            {
                return;
            }
            RouteSnapshot before;
            if (!_boxDelaySnapshots.TryGetValue(node.Id, out before))
            {
                return;
            }
            _boxDelaySnapshots.Remove(node.Id);
            var entry = before == null
                ? null
                : before.Nodes.FirstOrDefault(one => one.Id == node.Id);
            if (entry != null && Math.Abs(entry.BoxDelay - node.BoxDelay) < 0.001)
            {
                return;
            }
            PushUndo(before);
            MarkRouteDirty();
        }

        private static string ExplainBox(string mode)
        {
            switch (mode)
            {
                case "together":
                    return "Every member starts at the same moment and walks its route in lockstep.";
                case "stagger":
                    return "Member 1 starts now, member 2 after the gap, member 3 after twice the gap, and so on.";
                case "music":
                    return "Every member plays the music set for it on the Music page while it routes.";
                default:
                    return "Each member begins at a different channel on its route, so the map does not move as one block.";
            }
        }

        // -- members -----------------------------------------------------

        private void AddMemberToBox(BlueprintNode box, string accountId)
        {
            if (box == null || accountId.Length == 0)
            {
                return;
            }
            if (box.Members.Contains(accountId))
            {
                Ui.Tell("That speaker is already a member of this box.");
                return;
            }
            PushUndo();
            box.Members.Add(accountId);
            RefreshMemberPanel(box);
            MarkRouteDirty();
        }

        private void RefreshMemberPanel(BlueprintNode box)
        {
            if (box == null || box.MemberPanel == null)
            {
                return;
            }
            box.MemberPanel.Children.Clear();
            if (box.Members.Count == 0)
            {
                box.MemberPanel.Children.Add(new TextBlock
                {
                    Style = Res("TCap"),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = RowSync.WarnInk,
                    Text = "No members yet."
                });
                return;
            }
            foreach (var id in box.Members.ToList())
            {
                var account = _state == null ? null : _state.FindAccount(id);
                var row = new Border
                {
                    Background = Bg("Bg2"),
                    BorderBrush = Ink("Line"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(6, 3, 4, 3),
                    Margin = new Thickness(0, 2, 0, 2)
                };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(new TextBlock
                {
                    Text = account == null ? id : account.Name,
                    Style = Res("TCap"),
                    Foreground = Ink("Text2"),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var remove = new Button
                {
                    Content = "\u00D7",
                    Style = Res("BtnFlat"),
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    Tag = id,
                    ToolTip = "Take this speaker off the box"
                };
                var target = box;
                var memberId = id;
                remove.Click += delegate
                {
                    PushUndo();
                    target.Members.Remove(memberId);
                    RefreshMemberPanel(target);
                    MarkRouteDirty();
                };
                Grid.SetColumn(remove, 1);
                grid.Children.Add(remove);
                row.Child = grid;
                box.MemberPanel.Children.Add(row);
            }
        }

        /// <summary>Say whether this box rules a whole server or only the
        /// speakers dropped on it.</summary>
        private void RefreshBoxTarget(BlueprintNode box)
        {
            if (box == null || box.BoxTargetText == null)
            {
                return;
            }
            if (box.BoxGuildId.Length == 0)
            {
                box.BoxTargetText.Visibility = Visibility.Collapsed;
                return;
            }
            box.BoxTargetText.Text = "Applies to every account in " +
                                     (box.BoxGuildName.Length > 0
                                         ? box.BoxGuildName
                                         : box.BoxGuildId);
            box.BoxTargetText.Visibility = Visibility.Visible;
        }

        /// <summary>A server card dropped on a logic box points the rule at the
        /// whole server, so a hundred accounts do not have to be added one by
        /// one.</summary>
        private void SetBoxServer(BlueprintNode box, BlueprintNode server)
        {
            if (box == null || server == null || box.Kind != "box")
            {
                return;
            }
            PushUndo();
            box.BoxGuildId = server.GuildId;
            box.BoxGuildName = server.GuildName;
            RefreshBoxTarget(box);
            MarkRouteDirty();
            var count = CountAccountsForServer(server.GuildId);
            Ui.Tell("This logic box now rules every account wired into " +
                    (server.GuildName.Length > 0 ? server.GuildName : server.GuildId) +
                    " (" + count + " account(s)).");
        }

        private int CountAccountsForServer(string guildId)
        {
            if (guildId.Length == 0)
            {
                return 0;
            }
            return _nodes.Count(node => node.Kind == "account" &&
                node.Wires.Any(wire => wire.To != null &&
                                       wire.To.GuildId == guildId));
        }

        private BlueprintNode BoxAtBoardPoint(Point boardPoint, BlueprintNode skip)
        {
            foreach (var box in _nodes.Where(one => one.Kind == "box"))
            {
                if (ReferenceEquals(box, skip))
                {
                    continue;
                }
                if (new Rect(box.X, box.Y, box.Width, box.Height).Contains(boardPoint))
                {
                    return box;
                }
            }
            return null;
        }

        /// <summary>
        /// Normal mode joins the first wire on Start, then follows the live
        /// account state without pulling it back to a saved channel.
        /// </summary>
        private void FollowNormalAccount(BlueprintNode node, AccountState account)
        {
            if (node == null || account == null || node.Mode != "normal" ||
                !account.InVoice || account.VoiceChannelId.Length == 0)
            {
                return;
            }
            var server = _nodes.FirstOrDefault(one => one.Kind == "server" &&
                (one.GuildId == account.VoiceGuildId ||
                 (account.VoiceGuildId.Length == 0 &&
                  one.Channels.Any(c => c.ChannelId == account.VoiceChannelId))));
            if (server == null)
            {
                return;
            }
            var channel = server.Channels.FirstOrDefault(one =>
                one.ChannelId == account.VoiceChannelId);
            if (channel == null || channel.InputPort == null)
            {
                return;
            }
            var wire = node.Wires.FirstOrDefault();
            if (wire != null && wire.To != null &&
                wire.To.ChannelId == account.VoiceChannelId)
            {
                return;
            }
            foreach (var old in node.Wires.ToList())
            {
                RemoveWire(old);
            }
            if (AddWire(node, channel, true))
            {
                MarkRouteDirty();
                Log("normal: " + account.Name + " now follows #" +
                    (channel.ChannelName.Length > 0
                        ? channel.ChannelName
                        : channel.ChannelId), RowSync.Accent);
            }
        }

        /// <summary>The faint dashed lines from a logic box to the speakers it
        /// rules, so membership is visible on the map and not only in a list.</summary>
        private void RedrawBoxLinks()
        {
            if (LinkLayer == null)
            {
                return;
            }
            LinkLayer.Children.Clear();
            foreach (var box in _nodes.Where(one => one.Kind == "box"))
            {
                foreach (var id in box.Members)
                {
                    var account = _nodes.FirstOrDefault(one =>
                        one.Kind == "account" && one.AccountId == id);
                    if (account == null)
                    {
                        continue;
                    }
                    var start = new Point(box.X, box.Y + box.Height / 2.0);
                    var end = new Point(account.X + account.Width,
                                        account.Y + account.Height / 2.0);
                    if (account.X > box.X)
                    {
                        start = new Point(box.X + box.Width, box.Y + box.Height / 2.0);
                        end = new Point(account.X, account.Y + account.Height / 2.0);
                    }
                    LinkLayer.Children.Add(new ShapePath
                    {
                        Data = new LineGeometry(start, end),
                        Stroke = RowSync.Accent,
                        StrokeThickness = 1.6,
                        StrokeDashArray = new DoubleCollection { 3, 3 },
                        Opacity = 0.6,
                        IsHitTestVisible = false
                    });
                }
            }
        }

        // -- planning ----------------------------------------------------

        /// <summary>Resolve every logic box into a per-account rule.  When two
        /// boxes touch the same account the later one wins, which is what the
        /// last card the user dropped means.</summary>
        private Dictionary<string, BoxOverride> CollectBoxOverrides()
        {
            var map = new Dictionary<string, BoxOverride>();
            foreach (var box in _nodes.Where(one => one.Kind == "box"))
            {
                var members = box.Members
                    .Where(id => _nodes.Any(one => one.Kind == "account" &&
                                                    one.AccountId == id))
                    .ToList();
                // A box pointed at a server rules every account that has a wire
                // into that server, in addition to its hand-picked members.
                if (box.BoxGuildId.Length > 0)
                {
                    foreach (var node in _nodes.Where(one => one.Kind == "account"))
                    {
                        if (members.Contains(node.AccountId))
                        {
                            continue;
                        }
                        if (node.Wires.Any(wire => wire.To != null &&
                                                   wire.To.GuildId == box.BoxGuildId))
                        {
                            members.Add(node.AccountId);
                        }
                    }
                }
                for (var i = 0; i < members.Count; i++)
                {
                    map[members[i]] = new BoxOverride
                    {
                        Mode = box.BoxMode,
                        Delay = box.BoxDelay,
                        MemberIndex = i,
                        MemberCount = members.Count
                    };
                }
            }
            return map;
        }

        /// <summary>Start every "play per-account music" member with the track
        /// it was given on the Music page.</summary>
        private async System.Threading.Tasks.Task PlayBoxMusic(
            Dictionary<string, BoxOverride> overrides)
        {
            var members = overrides
                .Where(pair => pair.Value.Mode == "music")
                .Select(pair => pair.Key)
                .ToList();
            if (members.Count == 0)
            {
                return;
            }

            var settings = LoadMusicSettings();
            var tracks = new ArrayList();
            foreach (var id in members)
            {
                Dictionary<string, object> entry;
                if (!settings.TryGetValue(id, out entry) || entry == null)
                {
                    continue;
                }
                var path = Json.Get(entry, "path");
                if (path.Length == 0)
                {
                    continue;
                }
                var link = path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                           path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (!link && !File.Exists(path))
                {
                    continue;
                }
                tracks.Add(Json.New(new object[]
                {
                    "id", id,
                    "path", path,
                    "volume", Json.GetNum(entry, "volume", 100.0) / 100.0,
                    "boost", Json.GetNum(entry, "boost", 100.0) / 100.0,
                    "loop", Json.GetFlag(entry, "loop")
                }));
            }
            if (tracks.Count == 0)
            {
                Log("Logic box: no member has a music file on the Music page.",
                    RowSync.WarnInk);
                return;
            }
            var reply = await Ui.Run("playback.tracks",
                                     Json.New(new object[] { "tracks", tracks }),
                                     "could not start the music");
            if (reply != null)
            {
                Log("Logic box: " + Json.Get(reply, "message", "music started"),
                    RowSync.GoodInk);
            }
        }

        private static Dictionary<string, Dictionary<string, object>> LoadMusicSettings()
        {
            var result = new Dictionary<string, Dictionary<string, object>>();
            try
            {
                var path = MusicView.SettingsPath;
                if (!File.Exists(path))
                {
                    return result;
                }
                var document = Json.Obj(Json.Parse(File.ReadAllText(path)));
                var accounts = document == null ? null : Json.Obj(document, "accounts");
                if (accounts == null)
                {
                    return result;
                }
                foreach (var pair in accounts)
                {
                    var entry = Json.Obj(pair.Value);
                    if (entry != null)
                    {
                        result[pair.Key] = entry;
                    }
                }
            }
            catch
            {
                // A broken music file must not stop a route from starting.
            }
            return result;
        }
    }
}
