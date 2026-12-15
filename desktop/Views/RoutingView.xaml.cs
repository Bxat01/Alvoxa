using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ShapePath = System.Windows.Shapes.Path;

namespace Alvoxa
{
    /// <summary>
    /// Routing as a blueprint: speaker cards on the left, server cards with
    /// voice-channel ports on the canvas, and wires that say "this account
    /// goes to this channel, in this order".  Each account card carries its
    /// own Scratch-like logic: stay, move once, cycle, spam join/leave, or
    /// play a sound and leave.
    ///
    /// The canvas behaves like a small world editor: wheel to zoom, middle
    /// drag (or Space + drag) to pan, drag on empty paper to rubber-band
    /// select, Ctrl + click to add to the selection, and Delete to remove.
    /// Wires are objects too: click one to select it, right-click it to
    /// change its shape or remove it, and drag the point in the middle to
    /// bend it by hand.
    /// </summary>
    public partial class RoutingView : UserControl, IPage
    {
        private const double GridStep = 16.0;
        private const double MinZoom = 0.15;
        private const double MaxZoom = 2.5;
        private const string AccountFormat = "Alvoxa.RouteAccount";
        private const string ServerFormat = "Alvoxa.RouteServer";

        private static readonly Brush MarqueeFill =
            new SolidColorBrush(Color.FromArgb(0x22, 0x6C, 0x7B, 0xFF));
        private static readonly Brush WiredFill =
            new SolidColorBrush(Color.FromArgb(0x1E, 0x6C, 0x7B, 0xFF));
        private static readonly Brush PreviewFill =
            new SolidColorBrush(Color.FromArgb(0x44, 0x6C, 0x7B, 0xFF));

        private readonly ObservableCollection<GuildTileRow> _serverChoices =
            new ObservableCollection<GuildTileRow>();
        private readonly List<BlueprintNode> _nodes = new List<BlueprintNode>();
        private readonly List<BlueprintNode> _selection = new List<BlueprintNode>();
        private readonly Dictionary<string, string> _lastNotes =
            new Dictionary<string, string>();
        private readonly Dictionary<BlueprintNode, Point> _dragStart =
            new Dictionary<BlueprintNode, Point>();
        private readonly List<PreviewStep> _previewSteps = new List<PreviewStep>();
        private readonly List<string> _history = new List<string>();
        private readonly MediaPlayer _soundPreview = new MediaPlayer();

        private EngineState _state;
        private BlueprintNode _selected;
        private BlueprintNode _wireFrom;
        private ShapePath _liveWire;
        private Point _wireCursor;
        private bool _wireDragging;
        private BlueprintWire _selectedWire;
        private BlueprintNode _dragNode;
        private Point _dragOrigin;
        private bool _dragging;
        private bool _dragMoved;
        private MouseButton _dragButton = MouseButton.Left;
        private readonly List<BlueprintWire> _selectedWires =
            new List<BlueprintWire>();
        private bool _marquee;
        private bool _marqueeAdditive;
        private Point _marqueeStart;
        private Rectangle _marqueeRect;
        private bool _panning;
        private bool _panMoved;
        private Point _panStart;
        private double _panStartX;
        private double _panStartY;
        private bool _spaceDown;
        private double _zoom = 1.0;
        private DrawingBrush _gridBrush;
        private bool _busy;
        private DispatcherTimer _previewTimer;
        private int _previewIndex;
        private Border _previewLast;
        private int _historyIndex;
        private string _sourceAccountId = "";
        private string _sourceAccountName = "";
        private string _sourceServerId = "";
        private string _sourceServerName = "";
        private Point _sourceDragStart;
        private DragGhostAdorner _dragGhost;
        private AdornerLayer _dragGhostLayer;
        private FrameworkElement _dragGhostSource;

        public RoutingView()
        {
            InitializeComponent();
            ServerList.ItemsSource = _serverChoices;
            ServerPick.ItemsSource = _serverChoices;
            Picker.SelectionChanged += delegate { UpdateHint(); };
            ServerList.SelectionChanged += delegate
            {
                if (ServerList.SelectedItem != null)
                {
                    ServerPick.SelectedItem = ServerList.SelectedItem;
                }
            };
            PreviewKeyDown += OnPreviewKeyDown;
            PreviewKeyUp += OnPreviewKeyUp;
            if (TerminalInput != null)
            {
                TerminalInput.TextChanged += OnTerminalTextChanged;
            }

            // If focus leaves while Space is held, the key-up never arrives;
            // clear it so the next plain click is not mistaken for a pan.
            LostKeyboardFocus += delegate { _spaceDown = false; };
            Viewport.LostMouseCapture += delegate
            {
                if (_panning)
                {
                    _panning = false;
                    Viewport.Cursor = Cursors.Arrow;
                }
            };
            Loaded += delegate
            {
                RedrawWires();
                QueueWireRepaint();
                UpdateZoomText();
                UpdateGrid();
                UpdateHint();
            };
            NodeLayer.SizeChanged += delegate { QueueWireRepaint(); };
            HookDragSources();
            Viewport.PreviewMouseDown += OnViewportPreviewMouseDown;
            Viewport.DragOver += OnViewportDragOver;
            Viewport.Drop += OnViewportDrop;
            // Opening the terminal, the docs panel or the preview changes the
            // size of the viewport, and every wire is anchored to a port that
            // was measured at the old size.  Redraw them once the new layout
            // settles, so no line is ever left pointing at a stale dot.
            Viewport.SizeChanged += delegate { QueueWireRepaint(); };

            // Take the paper grid so it can slide with the map instead of
            // sitting still under moving cards.  It carries DynamicResource
            // colours, so it cannot be frozen; only clone if it somehow is.
            var paper = Viewport.Background as DrawingBrush;
            if (paper != null)
            {
                _gridBrush = paper.IsFrozen ? (DrawingBrush)paper.Clone() : paper;
                if (!ReferenceEquals(_gridBrush, paper))
                {
                    Viewport.Background = _gridBrush;
                }
                UpdateGrid();
            }
            UpdateHint();
            Log("Route terminal ready. Type help for the command list.", Ink("Text2"));
            StartRouteAutosave();
        }

        // -- state -------------------------------------------------------

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);
            UpdateServerChoices(state);
            UpdateAccountNodes(state);
            RestoreAutosaveIfNeeded();
            UpdateHint();
            RefreshBigEditorRail();
        }

        private void UpdateServerChoices(EngineState state)
        {
            var fresh = new List<GuildTileRow>();
            var seen = new HashSet<string>();
            var counts = new Dictionary<string, int>();

            foreach (var account in state.Accounts)
            {
                foreach (var guild in account.Guilds)
                {
                    int count;
                    counts.TryGetValue(guild.Id, out count);
                    counts[guild.Id] = count + 1;
                }
            }

            foreach (var guild in state.Guilds)
            {
                if (guild == null || guild.Id.Length == 0 || !seen.Add(guild.Id))
                {
                    continue;
                }
                var row = new GuildTileRow(guild.Id, guild.Name);
                row.Icon = guild.Icon;
                int count;
                counts.TryGetValue(guild.Id, out count);
                row.Sub = count == 1 ? "1 account inside" : count + " accounts inside";
                fresh.Add(row);
            }

            foreach (var account in state.Accounts)
            {
                foreach (var guild in account.Guilds)
                {
                    if (guild == null || guild.Id.Length == 0 || !seen.Add(guild.Id))
                    {
                        continue;
                    }
                    var row = new GuildTileRow(guild.Id, guild.Name);
                    row.Icon = guild.Icon;
                    int count;
                    counts.TryGetValue(guild.Id, out count);
                    row.Sub = count == 1 ? "1 account inside" : count + " accounts inside";
                    fresh.Add(row);
                }
            }

            fresh.Sort(delegate(GuildTileRow a, GuildTileRow b)
            {
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });

            var pickedId = ServerPick.SelectedItem is GuildTileRow
                ? ((GuildTileRow)ServerPick.SelectedItem).Id
                : "";
            RowSync.Apply(_serverChoices, fresh, row => row.Id,
                          delegate(GuildTileRow row, GuildTileRow other) { row.Absorb(other); });
            if (pickedId.Length > 0)
            {
                ServerPick.SelectedItem = _serverChoices.FirstOrDefault(row => row.Id == pickedId);
            }
        }

        private void UpdateAccountNodes(EngineState state)
        {
            var gone = new List<BlueprintNode>();
            foreach (var node in _nodes)
            {
                if (node.Kind != "account")
                {
                    continue;
                }
                var account = state.FindAccount(node.AccountId);
                if (account == null)
                {
                    gone.Add(node);
                    continue;
                }
                if (node.Picture != null)
                {
                    node.Picture.UserId = account.UserId;
                    node.Picture.Hash = account.AvatarHash;
                }
                if (node.Status == null)
                {
                    continue;
                }
                if (!account.LoggedIn)
                {
                    node.Status.Text = "offline";
                    node.Status.Foreground = RowSync.Offline;
                }
                else if (account.InVoice)
                {
                    node.Status.Text = "in #" + (account.VoiceChannelName.Length > 0
                        ? account.VoiceChannelName
                        : account.VoiceChannelId);
                    node.Status.Foreground = RowSync.GoodInk;
                }
                else
                {
                    node.Status.Text = "online";
                    node.Status.Foreground = RowSync.Online;
                }
                RefreshCheck(node);
                // Normal mode: the card follows the account instead of the
                // router pulling the account back to a fixed wire.
                FollowNormalAccount(node, account);
            }

            foreach (var node in gone)
            {
                RemoveNode(node, false);
            }

            LogNotes(state);
        }

        /// <summary>The engine writes progress into each account's note; the
        /// terminal mirrors those changes so Discord's own answers are visible
        /// while a route runs.</summary>
        private void LogNotes(EngineState state)
        {
            foreach (var node in _nodes)
            {
                if (node.Kind != "account")
                {
                    continue;
                }
                var account = state.FindAccount(node.AccountId);
                if (account == null)
                {
                    continue;
                }
                string last;
                if (!_lastNotes.TryGetValue(account.Id, out last))
                {
                    _lastNotes[account.Id] = account.Note;
                    continue;
                }
                if (last != account.Note && !string.IsNullOrEmpty(account.Note))
                {
                    Log(account.Name + ": " + account.Note, NoteColor(account.Note));
                }
                _lastNotes[account.Id] = account.Note;
            }
        }

        private static Brush NoteColor(string note)
        {
            var text = (note ?? "").ToLowerInvariant();
            if (text.Contains("error") || text.Contains("failed") ||
                text.Contains("could not") || text.Contains("rate"))
            {
                return RowSync.Broken;
            }
            if (text.Contains("pause") || text.Contains("wait") ||
                text.Contains("limit"))
            {
                return RowSync.WarnInk;
            }
            if (text.Contains("in #") || text.Contains("join") ||
                text.Contains("play") || text.Contains("route"))
            {
                return RowSync.GoodInk;
            }
            return Ink("Text2");
        }

        private bool _wireRepaintQueued;

        /// <summary>Redraw every wire after the next layout pass, at most once
        /// per pass, so a resize cannot leave a line detached from its ports.</summary>
        private void QueueWireRepaint()
        {
            if (_wireRepaintQueued)
            {
                return;
            }
            _wireRepaintQueued = true;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                _wireRepaintQueued = false;
                UpdateLayout();
                RedrawWires();
            }), System.Windows.Threading.DispatcherPriority.ContextIdle);
        }

        private void UpdateHint()
        {
            if (Hint == null)
            {
                return;
            }
            var accounts = _nodes.Count(node => node.Kind == "account");
            var servers = _nodes.Count(node => node.Kind == "server");
            var boxes = _nodes.Count(node => node.Kind == "box");
            var wires = _nodes.Sum(node => node.Wires.Count);
            if (accounts == 0 && servers == 0 && boxes == 0)
            {
                Hint.Text = "Drag a speaker or a server from the left onto the paper, then drag an account's out dot to a channel's in dot.";
            }
            else
            {
                Hint.Text = accounts + (accounts == 1 ? " speaker" : " speakers") +
                            "  ·  " + servers + (servers == 1 ? " server" : " servers") +
                            (boxes > 0 ? "  ·  " + boxes + (boxes == 1 ? " logic box" : " logic boxes") : "") +
                            "  ·  " + wires + (wires == 1 ? " wire" : " wires") +
                            (_selection.Count > 1 ? "  ·  " + _selection.Count + " selected" : "") +
                            ".  Alt + drag moves the map, drag a card with either button to move it, drop a card on a channel to wire it, Ctrl+Z undoes.";
            }

            if (WireHint == null)
            {
                return;
            }
            if (_wireDragging)
            {
                WireHint.Text = "Release on a channel's in dot to wire it.";
                WireHint.Foreground = RowSync.Busy;
            }
            else if (_wireFrom != null)
            {
                var account = _state == null ? null : _state.FindAccount(_wireFrom.AccountId);
                WireHint.Text = "Wiring " + (account == null ? "account" : account.Name) +
                                " - click a channel's in dot, or press Esc.";
                WireHint.Foreground = RowSync.Accent;
            }
            else if (_selectedWires.Count > 0)
            {
                WireHint.Text = _selectedWires.Count == 1
                    ? "Wire selected: Shift+click other wires to add them, or press Delete."
                    : _selectedWires.Count + " wires selected: press Delete to remove them together.";
                WireHint.Foreground = RowSync.Busy;
            }
            else
            {
                WireHint.Text = "Drag an account's out dot to a channel's in dot.";
                WireHint.Foreground = Ink("Text3");
            }
        }

        // -- adding cards ------------------------------------------------

        private void OnAddAccounts(object sender, RoutedEventArgs e)
        {
            if (_state == null)
            {
                return;
            }
            var ids = Picker.CheckedIdArray();
            if (ids.Length == 0)
            {
                Ui.Tell("Tick at least one account in the popup first, or drag a card already on the paper.", true);
                return;
            }

            var added = 0;
            foreach (var id in ids)
            {
                if (_nodes.Any(node => node.Kind == "account" && node.AccountId == id))
                {
                    continue;
                }
                var account = _state.FindAccount(id);
                if (account != null)
                {
                    AddAccountNode(account, null, null);
                    added++;
                }
            }
            UpdateHint();
            RebuildPreview();
            PickerPopup.IsOpen = false;
            Ui.Tell(added == 0
                ? "Those accounts are already on the canvas."
                : "Added " + added + " account card" + (added == 1 ? "" : "s") + ".");
        }

        private void OnPickAccounts(object sender, RoutedEventArgs e)
        {
            PickerPopup.IsOpen = !PickerPopup.IsOpen;
        }

        private void OnRefreshWires(object sender, RoutedEventArgs e)
        {
            RedrawWires();
            UpdateHint();
            Ui.Tell("Wires redrawn.");
        }

        private bool _mapOnly;

        /// <summary>A map-only view: the canvas fills the page and every other
        /// panel steps out of the way.  Esc (or the button in the corner)
        /// brings the page back.</summary>
        private void OnToggleMapOnly(object sender, RoutedEventArgs e)
        {
            SetMapOnly(!_mapOnly);
        }

        private void SetMapOnly(bool on)
        {
            // The studio window has its own top bar and rail; map-only belongs
            // to the small page, so it is ignored while the studio is open.
            if (_bigEditor != null)
            {
                return;
            }
            _mapOnly = on;
            TopHeader.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            ToolbarPanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            FooterPanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            SidePanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            SideColumn.Width = new GridLength(on ? 0 : 288);
            SideGap.Width = new GridLength(on ? 0 : 14);
            RootGrid.Margin = on
                ? new Thickness(0)
                : new Thickness(28, 24, 28, 24);
            BoardGrid.Margin = on
                ? new Thickness(0)
                : new Thickness(0, 14, 0, 0);
            ExitMapOnlyButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            if (on)
            {
                var window = Window.GetWindow(this);
                if (window != null && window.WindowState == WindowState.Normal)
                {
                    window.WindowState = WindowState.Maximized;
                }
            }
        }

        private void AddAccountNode(AccountState account, double? atX, double? atY)
        {
            if (account == null)
            {
                return;
            }
            PushUndo();
            var spot = NextCardSpot(268, 360);
            var node = new BlueprintNode
            {
                Id = "acc:" + account.Id,
                Kind = "account",
                AccountId = account.Id,
                Width = 268,
                Height = 360,
                X = atX.HasValue ? Math.Max(0.0, atX.Value) : spot.X,
                Y = atY.HasValue ? Math.Max(0.0, atY.Value) : spot.Y
            };
            if (SnapBox.IsChecked == true && atX.HasValue && atY.HasValue)
            {
                node.X = Math.Round(node.X / GridStep) * GridStep;
                node.Y = Math.Round(node.Y / GridStep) * GridStep;
            }
            node.View = BuildAccountView(node, account);
            node.View.Width = node.Width;
            node.View.Height = node.Height;
            Canvas.SetLeft(node.View, node.X);
            Canvas.SetTop(node.View, node.Y);
            NodeLayer.Children.Add(node.View);
            _nodes.Add(node);
            GrowBoard();
            UpdateHint();
        }

        private FrameworkElement BuildAccountView(BlueprintNode node, AccountState account)
        {
            var shell = new Border
            {
                Background = Bg("Bg1"),
                BorderBrush = Ink("Line2"),
                // Constant thickness: changing it on selection would reflow
                // the card and make a plain click look like a tiny drag.
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(12),
                Tag = node
            };
            node.Shell = shell;
            // Anywhere on the card drags it.  The six-dot grip is a hint, not
            // a requirement - grabbing the card itself must just work.
            shell.Cursor = Cursors.SizeAll;
            shell.MouseLeftButtonDown += OnNodeDragStart;
            shell.MouseMove += OnNodeDragMove;
            shell.MouseLeftButtonUp += OnNodeDragEnd;
            // The right button drags the card too.  Right-dragging an account
            // used to pan the whole map, which felt like the card was stuck.
            shell.MouseRightButtonDown += OnNodeDragStart;
            shell.MouseRightButtonUp += OnNodeDragEnd;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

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

            var avatar = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = RowSync.Avatar(account.Name),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = Initials.Of(account.Name),
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.AvatarInk(account.Name),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            node.Picture = new AvatarImage
            {
                UserId = account.UserId,
                Hash = account.AvatarHash
            };
            avatarGrid.Children.Add(node.Picture);
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            headerGrid.Children.Add(avatar);

            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            // Same rule as the account list: show the Discord name once it is
            // known, and keep the user's label underneath.
            var shown = string.IsNullOrEmpty(account.Tag) ? account.Name : account.Tag;
            names.Children.Add(new TextBlock
            {
                Text = shown,
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            node.Status = new TextBlock
            {
                Style = Res("TCap"),
                Text = account.LoggedIn ? "online" : "offline",
                Foreground = account.LoggedIn ? RowSync.Online : RowSync.Offline,
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            names.Children.Add(node.Status);
            Grid.SetColumn(names, 1);
            headerGrid.Children.Add(names);

            var moveGrip = BuildMoveGrip(node);
            Grid.SetColumn(moveGrip, 2);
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
                ToolTip = "Remove this card"
            };
            close.Click += OnDeleteNode;
            Grid.SetColumn(close, 3);
            headerGrid.Children.Add(close);

            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var body = new StackPanel
            {
                Margin = new Thickness(10, 8, 10, 8)
            };
            node.Body = body;

            var logicRow = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            logicRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            logicRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            logicRow.Children.Add(new TextBlock
            {
                Text = "Logic",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center
            });
            // The out socket lives right beside its label, so it can never be
            // mistaken for a loose wire end floating on the card edge.
            var outGroup = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };
            outGroup.Children.Add(new TextBlock
            {
                Text = "out",
                Style = Res("TCap"),
                Foreground = RowSync.Accent,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            });
            node.OutputPort = new Ellipse
            {
                Width = 14,
                Height = 14,
                Fill = Bg("Bg1"),
                Stroke = RowSync.Accent,
                StrokeThickness = 2,
                Cursor = Cursors.Cross,
                Tag = node,
                ToolTip = "Drag this ring to a channel's in dot"
            };
            node.OutputPort.Loaded += delegate { QueueWireRepaint(); };
            node.OutputPort.SizeChanged += delegate { QueueWireRepaint(); };
            node.OutputDot = new Ellipse
            {
                Width = 4,
                Height = 4,
                Fill = RowSync.Accent,
                IsHitTestVisible = false
            };
            var portGrid = new Grid
            {
                Width = 22,
                Height = 22,
                Cursor = Cursors.Cross,
                Tag = node,
                ToolTip = "Drag this ring to a channel's in dot"
            };
            portGrid.Children.Add(node.OutputPort);
            portGrid.Children.Add(node.OutputDot);
            // A larger invisible grab area: 14px is a hard target.
            var outHalo = new Ellipse
            {
                Width = 32,
                Height = 32,
                Fill = Brushes.Transparent,
                Cursor = Cursors.Cross,
                Tag = node,
                ToolTip = "Drag this ring to a channel's in dot"
            };
            outHalo.MouseLeftButtonDown += OnOutputPort;
            node.OutputPort.MouseLeftButtonDown += OnOutputPort;
            portGrid.Children.Add(outHalo);
            outGroup.Children.Add(portGrid);
            Grid.SetColumn(outGroup, 1);
            logicRow.Children.Add(outGroup);
            body.Children.Add(logicRow);

            node.ModeBox = new ComboBox
            {
                Height = 27,
                Tag = node,
                ToolTip = "What this account does after it reaches a channel"
            };
            node.ModeBox.Items.Add(ModeItem("Stay in the first channel", "stay"));
            node.ModeBox.Items.Add(ModeItem("Normal - follow where you move it", "normal"));
            node.ModeBox.Items.Add(ModeItem("Move once through every wire", "sequence_once"));
            node.ModeBox.Items.Add(ModeItem("Cycle through every wire", "cycle"));
            node.ModeBox.Items.Add(ModeItem("Spam join / leave every wire", "spam"));
            node.ModeBox.Items.Add(ModeItem("Play a sound, then leave", "play_then_leave"));
            node.ModeBox.SelectedIndex = 0;
            node.ModeBox.SelectionChanged += OnModeChanged;
            body.Children.Add(node.ModeBox);

            node.Explain = new TextBlock
            {
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Ink("Text3"),
                Margin = new Thickness(0, 5, 0, 0),
                Text = ExplainMode("stay")
            };
            body.Children.Add(node.Explain);

            node.RouteSummary = new TextBlock
            {
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = RowSync.Accent,
                Margin = new Thickness(0, 5, 0, 0),
                Text = "No channels wired yet."
            };
            body.Children.Add(node.RouteSummary);

            var timing = new Grid { Margin = new Thickness(0, 6, 0, 0) };
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            timing.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            timing.Children.Add(new TextBlock
            {
                Text = "Every",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center
            });
            node.IntervalBox = new TextBox
            {
                Text = "5",
                Height = 28,
                MinHeight = 28,
                FontSize = 12,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(5, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = node,
                ToolTip = "Seconds between actions (0.5 to 3600)"
            };
            node.IntervalBox.TextChanged += OnTimingChanged;
            Grid.SetColumn(node.IntervalBox, 1);
            timing.Children.Add(node.IntervalBox);
            var sec = new TextBlock
            {
                Text = "sec",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(sec, 2);
            timing.Children.Add(sec);
            var repeatLabel = new TextBlock
            {
                Text = "Repeat",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(repeatLabel, 3);
            timing.Children.Add(repeatLabel);
            node.RepeatBox = new TextBox
            {
                Text = "1",
                Height = 28,
                MinHeight = 28,
                FontSize = 12,
                Padding = new Thickness(6, 0, 6, 0),
                Margin = new Thickness(5, 0, 4, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Tag = node,
                ToolTip = "0 means forever (spam / play then leave)",
                IsEnabled = false
            };
            node.RepeatBox.TextChanged += OnTimingChanged;
            Grid.SetColumn(node.RepeatBox, 4);
            timing.Children.Add(node.RepeatBox);
            var forever = new TextBlock
            {
                Text = "0 = forever",
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(forever, 5);
            timing.Children.Add(forever);
            body.Children.Add(timing);

            // A plain check line, so the card says whether the route can run
            // and why not - instead of leaving the user to guess.
            node.Check = new TextBlock
            {
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0),
                Text = "! No channels wired yet."
            };
            body.Children.Add(node.Check);

            node.SoundRow = new Grid
            {
                Margin = new Thickness(0, 6, 0, 0),
                Visibility = Visibility.Collapsed
            };
            node.SoundRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            node.SoundRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            node.SoundRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            node.SoundBox = new TextBox
            {
                Height = 26,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = "Sound to play before leaving"
            };
            node.SoundRow.Children.Add(node.SoundBox);
            var pick = new Button
            {
                Content = "...",
                Style = Res("BtnFlat"),
                Width = 30,
                Height = 26,
                Margin = new Thickness(5, 0, 0, 0),
                Tag = node,
                ToolTip = "Choose a sound"
            };
            pick.Click += OnPickSound;
            Grid.SetColumn(pick, 1);
            node.SoundRow.Children.Add(pick);
            var hear = new Button
            {
                Content = "Play",
                Style = Res("BtnFlat"),
                Height = 26,
                Padding = new Thickness(8, 0, 8, 0),
                Margin = new Thickness(5, 0, 0, 0),
                Tag = node,
                ToolTip = "Play the chosen sound here so you can hear it"
            };
            hear.Click += OnPreviewSound;
            Grid.SetColumn(hear, 2);
            node.SoundRow.Children.Add(hear);
            body.Children.Add(node.SoundRow);

            // The body scrolls when the card is made small; nothing gets cut
            // off at the bottom edge any more.
            var bodyScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = body
            };
            Grid.SetRow(bodyScroll, 1);
            root.Children.Add(bodyScroll);

            var grip = BuildResizeGrip(node);
            Grid.SetRowSpan(grip, 2);
            root.Children.Add(grip);

            shell.Child = root;
            RefreshCheck(node);
            return shell;
        }

        private static string ExplainMode(string mode)
        {
            switch (mode)
            {
                case "normal":
                    return "The router does not move this account. Its wire follows its live voice channel.";
                case "sequence_once":
                    return "Joins every wired channel once, in the order of the numbers, then stops.";
                case "cycle":
                    return "Joins every wired channel in order, then starts again at wire 1, forever.";
                case "spam":
                    return "Joins every wired channel in order, waits, leaves, then the next. Repeats forever when Repeat is 0. Paced so Discord does not rate-limit the account.";
                case "play_then_leave":
                    return "Joins each wired channel, plays the chosen sound, leaves, then goes to the next one.";
                default:
                    return "Joins wire 1 only and stays there. The other wires wait until you change the logic or press Stop.";
            }
        }

        private static ComboBoxItem ModeItem(string text, string tag)
        {
            return new ComboBoxItem { Content = text, Tag = tag };
        }

        /// <summary>The little six-dot handle in the header.  Cards only move
        /// when this is dragged; a drag anywhere else pans the map.</summary>
        private FrameworkElement BuildMoveGrip(BlueprintNode node)
        {
            var grip = new Border
            {
                Width = 22,
                Height = 24,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeAll,
                Tag = node,
                ToolTip = "Drag this handle to move the card"
            };
            grip.Child = new TextBlock
            {
                Text = "\u283F",
                FontSize = 14,
                Foreground = Ink("Text3"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            grip.MouseLeftButtonDown += OnNodeDragStart;
            grip.MouseMove += OnNodeDragMove;
            grip.MouseLeftButtonUp += OnNodeDragEnd;
            grip.MouseRightButtonDown += OnNodeDragStart;
            grip.MouseRightButtonUp += OnNodeDragEnd;
            return grip;
        }

        private void OnTimingChanged(object sender, TextChangedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node != null)
            {
                RefreshCheck(node);
            }
        }

        /// <summary>One visible verdict per card: a green check when the route
        /// is ready, or the exact reason it is not.  The engine's pacing note
        /// is appended while a spam route is running.</summary>
        private void RefreshCheck(BlueprintNode node)
        {
            if (node == null || node.Check == null || node.Kind != "account")
            {
                return;
            }

            var wires = node.Wires.Count(wire => wire.To != null);
            var problems = new List<string>();
            if (wires == 0)
            {
                problems.Add("no channels wired");
            }

            var intervalText = node.IntervalBox == null ? "" : node.IntervalBox.Text.Trim();
            double interval;
            if (!double.TryParse(intervalText, out interval) ||
                double.IsNaN(interval) || double.IsInfinity(interval) ||
                interval < 0.5 || interval > 3600.0)
            {
                problems.Add("every must be 0.5-3600 sec");
            }

            var repeatText = node.RepeatBox == null ? "" : node.RepeatBox.Text.Trim();
            int repeat;
            if (!int.TryParse(repeatText, out repeat) || repeat < 0 || repeat > 100000)
            {
                problems.Add("repeat must be 0 or more");
            }

            if (node.Mode == "play_then_leave" && node.Sound.Trim().Length == 0)
            {
                problems.Add("choose a sound first");
            }

            var account = _state == null ? null : _state.FindAccount(node.AccountId);
            if (account != null && !account.LoggedIn)
            {
                problems.Add("account is offline");
            }

            var text = new System.Text.StringBuilder();
            if (problems.Count > 0)
            {
                text.Append("! ").Append(string.Join("  \u00B7  ", problems.ToArray()));
                node.Check.Foreground = RowSync.WarnInk;
            }
            else
            {
                text.Append("\u2713 Ready \u2014 ")
                    .Append(wires)
                    .Append(wires == 1 ? " channel" : " channels")
                    .Append(" in order");
                if (node.Mode == "spam")
                {
                    text.Append("  \u00B7  paced \u22653s, \u226412 joins/min");
                }
                else if (node.Mode == "stay")
                {
                    text.Append("  \u00B7  only wire 1 is used");
                }
                node.Check.Foreground = RowSync.GoodInk;
            }

            if (account != null && !string.IsNullOrEmpty(account.Note) &&
                (account.Note.StartsWith("Spam pacing") ||
                 account.Note.StartsWith("Discord rate-limited")))
            {
                text.Append("\n").Append(account.Note);
                node.Check.Foreground = RowSync.WarnInk;
            }

            node.Check.Text = text.ToString();
        }

        // -- server cards ------------------------------------------------

        private async void OnAddServer(object sender, RoutedEventArgs e)
        {
            var guild = ServerPick.SelectedItem as GuildTileRow ??
                        ServerList.SelectedItem as GuildTileRow;
            if (guild == null)
            {
                Ui.Tell("Pick a server in the list or the picker first, or drag one onto the paper.", true);
                return;
            }

            var existing = _nodes.FirstOrDefault(node => node.Kind == "server" &&
                                                         node.GuildId == guild.Id);
            if (existing != null)
            {
                SelectOnly(existing);
                Ui.Tell("That server is already on the canvas.");
                return;
            }

            var added = AddServerNode(guild, null, null);
            SelectOnly(added);
            await LoadChannels(added);
            UpdateHint();
            RebuildPreview();
        }

        private void OnServerDoubleClick(object sender, MouseButtonEventArgs e)
        {
            OnAddServer(sender, new RoutedEventArgs());
        }

        private BlueprintNode AddServerNode(GuildTileRow guild, double? atX, double? atY)
        {
            if (guild == null)
            {
                return null;
            }
            PushUndo();
            var spot = NextCardSpot(300, 310);
            var node = new BlueprintNode
            {
                Id = "srv:" + guild.Id,
                Kind = "server",
                GuildId = guild.Id,
                GuildName = guild.Name,
                GuildIcon = guild.Icon,
                Width = 300,
                Height = 310,
                X = atX.HasValue ? Math.Max(0.0, atX.Value) : spot.X,
                Y = atY.HasValue ? Math.Max(0.0, atY.Value) : spot.Y
            };
            if (SnapBox.IsChecked == true && atX.HasValue && atY.HasValue)
            {
                node.X = Math.Round(node.X / GridStep) * GridStep;
                node.Y = Math.Round(node.Y / GridStep) * GridStep;
            }
            node.View = BuildServerView(node, guild);
            node.View.Width = node.Width;
            node.View.Height = node.Height;
            Canvas.SetLeft(node.View, node.X);
            Canvas.SetTop(node.View, node.Y);
            NodeLayer.Children.Add(node.View);
            _nodes.Add(node);
            GrowBoard();
            UpdateHint();
            return node;
        }

        private FrameworkElement BuildServerView(BlueprintNode node, GuildTileRow guild)
        {
            var shell = new Border
            {
                Background = Bg("Bg1"),
                BorderBrush = Ink("Line2"),
                // Constant thickness: changing it on selection would reflow
                // the card and make a plain click look like a tiny drag.
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(12),
                Tag = node
            };
            node.Shell = shell;
            shell.Cursor = Cursors.SizeAll;
            shell.MouseLeftButtonDown += OnNodeDragStart;
            shell.MouseMove += OnNodeDragMove;
            shell.MouseLeftButtonUp += OnNodeDragEnd;
            // The right button drags the card too.  Right-dragging an account
            // used to pan the whole map, which felt like the card was stuck.
            shell.MouseRightButtonDown += OnNodeDragStart;
            shell.MouseRightButtonUp += OnNodeDragEnd;

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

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

            var avatar = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(8),
                Background = RowSync.Avatar(guild.Name),
                Margin = new Thickness(0, 0, 9, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var avatarGrid = new Grid();
            avatarGrid.Children.Add(new TextBlock
            {
                Text = guild.Initial,
                FontSize = 10.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = guild.InitialInk,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            avatarGrid.Children.Add(new AvatarImage
            {
                UserId = guild.Id,
                Hash = guild.Icon,
                Guild = true,
                Round = false
            });
            avatar.Child = avatarGrid;
            Grid.SetColumn(avatar, 0);
            headerGrid.Children.Add(avatar);

            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            names.Children.Add(new TextBlock
            {
                Text = guild.Name,
                Style = Res("TRow"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            names.Children.Add(new TextBlock
            {
                Text = "voice channels",
                Style = Res("TCap"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            Grid.SetColumn(names, 1);
            headerGrid.Children.Add(names);

            var moveGrip = BuildMoveGrip(node);
            Grid.SetColumn(moveGrip, 2);
            headerGrid.Children.Add(moveGrip);

            var reload = new Button
            {
                Content = "\u21BB",
                Style = Res("BtnFlat"),
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Tag = node,
                ToolTip = "Reload the channel list"
            };
            reload.Click += OnReloadChannels;
            Grid.SetColumn(reload, 3);
            headerGrid.Children.Add(reload);

            var close = new Button
            {
                Content = "\u00D7",
                Style = Res("BtnFlat"),
                Width = 24,
                Height = 24,
                Padding = new Thickness(0),
                Margin = new Thickness(3, 0, 0, 0),
                Tag = node,
                ToolTip = "Remove this card"
            };
            close.Click += OnDeleteNode;
            Grid.SetColumn(close, 4);
            headerGrid.Children.Add(close);

            header.Child = headerGrid;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var filterRow = new Grid { Margin = new Thickness(10, 6, 10, 2) };
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            filterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            node.JoinableBox = new CheckBox
            {
                Content = "Only channels I can join",
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center,
                Tag = node,
                ToolTip = "Ask the selected account's own permissions and hide the rooms it cannot enter"
            };
            node.JoinableBox.Checked += OnJoinableChanged;
            node.JoinableBox.Unchecked += OnJoinableChanged;
            filterRow.Children.Add(node.JoinableBox);
            node.ChannelSummary = new TextBlock
            {
                Style = Res("TCap"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Text = "channels"
            };
            Grid.SetColumn(node.ChannelSummary, 1);
            filterRow.Children.Add(node.ChannelSummary);
            Grid.SetRow(filterRow, 1);
            root.Children.Add(filterRow);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(8, 2, 8, 8)
            };
            node.ChannelScroll = scroll;
            node.ChannelPanel = new StackPanel();
            node.ChannelPanel.Children.Add(new TextBlock
            {
                Text = "Select this server to load its voice channels.",
                Style = Res("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(2, 4, 2, 4)
            });
            scroll.Content = node.ChannelPanel;
            Grid.SetRow(scroll, 2);
            root.Children.Add(scroll);

            var grip = BuildResizeGrip(node);
            Grid.SetRowSpan(grip, 3);
            root.Children.Add(grip);

            shell.Child = root;
            return shell;
        }

        private FrameworkElement BuildResizeGrip(BlueprintNode node)
        {
            var grip = new Thumb
            {
                Width = 24,
                Height = 24,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Cursor = Cursors.SizeNWSE,
                Background = Brushes.Transparent,
                Style = Res("GripThumb"),
                Tag = node,
                ToolTip = "Drag to make this card bigger or smaller"
            };
            grip.DragDelta += OnResizeNode;
            grip.DragStarted += OnResizeStart;
            grip.DragCompleted += OnResizeEnd;
            var mark = new TextBlock
            {
                Text = "\u25E2",
                FontSize = 10,
                Foreground = Ink("Text3"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 2, 1),
                IsHitTestVisible = false
            };
            var host = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            host.Children.Add(grip);
            host.Children.Add(mark);
            return host;
        }

        // -- channels ----------------------------------------------------

        private void OnReloadChannels(object sender, RoutedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node != null)
            {
                var ignored = LoadChannels(node);
            }
        }

        private void OnJoinableChanged(object sender, RoutedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null)
            {
                return;
            }
            node.JoinableOnly = node.JoinableBox != null && node.JoinableBox.IsChecked == true;
            var ignored = LoadChannels(node);
        }

        private async Task LoadChannels(BlueprintNode node)
        {
            if (node == null || node.Kind != "server" || node.ChannelPanel == null ||
                node.Loading || !_nodes.Contains(node))
            {
                return;
            }
            node.Loading = true;
            node.ChannelPanel.Children.Clear();
            node.ChannelPanel.Children.Add(new TextBlock
            {
                Text = "Loading voice channels...",
                Style = Res("TCap"),
                Margin = new Thickness(2, 4, 2, 4)
            });
            if (node.ChannelSummary != null)
            {
                node.ChannelSummary.Text = "loading...";
            }

            try
            {
                var args = Json.New(new object[] { "guild_id", node.GuildId });
                var reply = await Ui.Run("channels.voice", args,
                                         "could not read channels");
                if (!_nodes.Contains(node))
                {
                    return;
                }
                if (reply == null)
                {
                    node.ChannelPanel.Children.Clear();
                    var retry = new Button
                    {
                        Content = "Retry",
                        Style = Res("BtnFlat"),
                        Height = 26,
                        Margin = new Thickness(2, 4, 2, 4),
                        Tag = node
                    };
                    retry.Click += OnReloadChannels;
                    node.ChannelPanel.Children.Add(new TextBlock
                    {
                        Text = "The channels could not be read. Is an account in this server connected?",
                        Style = Res("TCap"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 4, 2, 2)
                    });
                    node.ChannelPanel.Children.Add(retry);
                    if (node.ChannelSummary != null)
                    {
                        node.ChannelSummary.Text = "unavailable";
                    }
                    return;
                }

                // Keep existing wires pointing at the same channel ids while
                // the rows themselves are rebuilt.
                var previous = new Dictionary<BlueprintWire, string>();
                var wiredIds = new HashSet<string>();
                foreach (var account in _nodes)
                {
                    foreach (var wire in account.Wires)
                    {
                        if (wire.To != null && wire.To.GuildId == node.GuildId)
                        {
                            previous[wire] = wire.To.ChannelId;
                            wiredIds.Add(wire.To.ChannelId);
                        }
                    }
                }

                node.Channels.Clear();
                node.ChannelPanel.Children.Clear();
                var items = Json.Arr(reply, "channels");
                if (items == null || items.Count == 0)
                {
                    node.ChannelPanel.Children.Add(new TextBlock
                    {
                        Text = "No voice channels in this server.",
                        Style = Res("TCap"),
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(2, 4, 2, 4)
                    });
                    if (node.ChannelSummary != null)
                    {
                        node.ChannelSummary.Text = "0 channels";
                    }
                    return;
                }

                foreach (var raw in items)
                {
                    var map = Json.Obj(raw);
                    if (map == null)
                    {
                        continue;
                    }
                    node.Channels.Add(new BlueprintChannel
                    {
                        GuildId = node.GuildId,
                        GuildName = node.GuildName,
                        ChannelId = Json.Get(map, "id"),
                        ChannelName = Json.Get(map, "name"),
                        Members = Json.GetInt(map, "members"),
                        Limit = Json.GetInt(map, "limit"),
                        CanJoin = map.ContainsKey("can_join") && map["can_join"] != null
                            ? (bool?)Json.Flag(map["can_join"])
                            : null
                    });
                }

                foreach (var pair in previous)
                {
                    var match = node.Channels.FirstOrDefault(channel =>
                        channel.ChannelId == pair.Value);
                    if (match != null)
                    {
                        pair.Key.To = match;
                    }
                    // A channel that is missing from one reply is not proof
                    // that it was deleted.  Keep the wire and its last drawn
                    // geometry; removing it here is what made lines vanish
                    // when a channel list was rebuilt or briefly incomplete.
                }

                RenderChannels(node);
            }
            finally
            {
                node.Loading = false;
            }
        }

        /// <summary>
        /// Draw the channel rows for whatever is already in
        /// <c>node.Channels</c>.  Kept separate from the Discord fetch so a
        /// board can be rebuilt (undo, opening a save) without going back to
        /// the API, and so the rows and the wires always agree.
        /// </summary>
        private void RenderChannels(BlueprintNode node)
        {
            if (node == null || node.ChannelPanel == null)
            {
                return;
            }

            var wiredIds = new HashSet<string>();
            foreach (var other in _nodes)
            {
                foreach (var wire in other.Wires)
                {
                    if (wire.To != null && wire.To.GuildId == node.GuildId)
                    {
                        wiredIds.Add(wire.To.ChannelId);
                    }
                }
            }

            node.ChannelPanel.Children.Clear();
            var shown = 0;
            foreach (var channel in node.Channels)
            {
                // Never hide a channel that already has a wire: doing so used
                // to make the line vanish the moment the "only channels I can
                // join" filter was ticked.
                if (node.JoinableOnly && !channel.Joinable &&
                    !wiredIds.Contains(channel.ChannelId))
                {
                    continue;
                }
                node.ChannelPanel.Children.Add(BuildChannelRow(node, channel));
                shown++;
            }

            if (_state != null)
            {
                foreach (var accountNode in _nodes.Where(one =>
                    one.Kind == "account" && one.Mode == "normal"))
                {
                    var account = _state.FindAccount(accountNode.AccountId);
                    if (account != null && account.InVoice &&
                        account.VoiceGuildId == node.GuildId)
                    {
                        FollowNormalAccount(accountNode, account);
                    }
                }
            }

            if (node.Channels.Count == 0)
            {
                node.ChannelPanel.Children.Add(new TextBlock
                {
                    Text = "No voice channels in this server.",
                    Style = Res("TCap"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(2, 4, 2, 4)
                });
            }
            else if (shown == 0)
            {
                node.ChannelPanel.Children.Add(new TextBlock
                {
                    Text = "No channel here is open to this account. Untick the filter to see every channel.",
                    Style = Res("TCap"),
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = RowSync.WarnInk,
                    Margin = new Thickness(2, 4, 2, 4)
                });
            }

            var accId = PreferredAccountIdFor(node);
            var total = node.Channels.Count;
            var joinable = node.Channels.Count(channel => channel.Joinable);            if (node.ChannelSummary != null)
            {
                node.ChannelSummary.Text = total +
                    (total == 1 ? " channel" : " channels") +
                    (accId.Length == 0
                        ? " · no speaker here to check"
                        : (joinable < total ? " · " + joinable + " joinable" : "")) +
                    (node.JoinableOnly ? " · " + shown + " shown" : "");
            }

            // Showing the private channels makes the list longer than the card.
            // Without this the rows overflow the bottom edge and the wires end
            // up looking like they float in the air beside the card.
            var wanted = 118.0 + shown * 30.0;
            if (shown > 0 && node.Height < wanted && wanted <= 1400.0)
            {
                node.Height = Math.Min(1400.0, wanted);
                if (node.View != null)
                {
                    node.View.Height = node.Height;
                }
                GrowBoard();
            }

            UpdateOrderBadges();
            RedrawWires();
            // The new input ports are measured a layout pass later; draw once
            // more then so no wire is left pointing at a stale dot.
            Dispatcher.BeginInvoke(
                new Action(delegate
                {
                    UpdateLayout();
                    RedrawWires();
                }),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private FrameworkElement BuildChannelRow(BlueprintNode node,
                                                 BlueprintChannel channel)
        {
            var row = new Border
            {
                Background = Bg("Bg2"),
                BorderBrush = Ink("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 3, 6, 3),
                Margin = new Thickness(0, 2, 0, 2),
                Tag = channel,
                ToolTip = channel.ChannelName + (channel.CanJoin == false
                    ? " - this account cannot connect"
                    : channel.Limit > 0 && channel.Members >= channel.Limit
                        ? " - full"
                        : "")
            };
            channel.Row = row;

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            channel.InputPort = new Ellipse
            {
                Width = 12,
                Height = 12,
                Fill = RowSync.Accent,
                Stroke = Bg("Bg1"),
                StrokeThickness = 2,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Cross,
                Tag = channel,
                ToolTip = "Click after choosing an account's out dot, or drop a wire here"
            };
            channel.InputPort.Loaded += delegate { QueueWireRepaint(); };
            channel.InputPort.SizeChanged += delegate { QueueWireRepaint(); };
            channel.InputPort.MouseLeftButtonDown += OnInputPort;
            Grid.SetColumn(channel.InputPort, 0);
            grid.Children.Add(channel.InputPort);

            channel.OrderBadge = new TextBlock
            {
                Text = "",
                Width = 16,
                FontSize = 9,
                FontWeight = FontWeights.SemiBold,
                Foreground = RowSync.Accent,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 3, 0)
            };
            Grid.SetColumn(channel.OrderBadge, 1);
            grid.Children.Add(channel.OrderBadge);

            var name = new TextBlock
            {
                Text = channel.ChannelName.Length > 0
                    ? channel.ChannelName
                    : channel.ChannelId,
                Style = Res("TCap"),
                Foreground = Ink("Text2"),
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(name, 2);
            grid.Children.Add(name);

            channel.Detail = new TextBlock
            {
                Style = Res("TCap"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(5, 0, 0, 0),
                Foreground = channel.CanJoin == false
                    ? RowSync.WarnInk
                    : Ink("Text3"),
                Text = channel.Members + (channel.Limit > 0 ? "/" + channel.Limit : "") +
                       (channel.CanJoin == false ? " \u00B7 locked"
                        : channel.Limit > 0 && channel.Members >= channel.Limit
                            ? " \u00B7 full"
                            : "")
            };
            Grid.SetColumn(channel.Detail, 3);
            grid.Children.Add(channel.Detail);

            row.Child = grid;
            return row;
        }

        private string PreferredAccountIdFor(BlueprintNode server)
        {
            var ordered = _selection.Where(node => node.Kind == "account")
                .Concat(_nodes.Where(node => node.Kind == "account"));
            foreach (var node in ordered)
            {
                var account = _state == null ? null : _state.FindAccount(node.AccountId);
                if (account != null &&
                    account.Guilds.Any(guild => guild.Id == server.GuildId))
                {
                    return account.Id;
                }
            }
            return "";
        }

        private GuildTileRow FindServerRow(string guildId)
        {
            var row = _serverChoices.FirstOrDefault(one => one.Id == guildId);
            if (row != null)
            {
                return row;
            }
            var guild = _state == null
                ? null
                : _state.Guilds.FirstOrDefault(one => one.Id == guildId);
            if (guild == null)
            {
                return null;
            }
            var made = new GuildTileRow(guild.Id, guild.Name);
            made.Icon = guild.Icon;
            made.Sub = "server";
            return made;
        }

        // -- logic controls ----------------------------------------------

        private void OnModeChanged(object sender, SelectionChangedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null || node.SoundRow == null)
            {
                return;
            }
            var previousMode = node.LastMode;
            PushUndoForAccountMode(node, previousMode);
            var mode = node.Mode;
            node.SoundRow.Visibility = mode == "play_then_leave"
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (node.RepeatBox != null)
            {
                node.RepeatBox.IsEnabled = mode == "spam" || mode == "play_then_leave";
                // Spam and play-then-leave are continuous by nature; keep
                // going until Stop unless the user typed a round count.
                if (node.RepeatBox.IsEnabled && node.RepeatBox.Text.Trim() == "1")
                {
                    node.RepeatBox.Text = "0";
                }
            }
            if (node.Explain != null)
            {
                node.Explain.Text = ExplainMode(mode);
            }
            node.LastMode = mode;
            RefreshCheck(node);
        }

        private void OnPickSound(object sender, RoutedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null)
            {
                return;
            }
            var dialog = new OpenFileDialog
            {
                Title = "Choose a sound to play before leaving",
                Filter = "Sound and video|*.mp3;*.wav;*.ogg;*.m4a;*.opus;*.flac;*.mp4;*.webm|All files|*.*"
            };
            if (dialog.ShowDialog() == true)
            {
                node.SoundBox.Text = dialog.FileName;
            }
        }

        private void OnPreviewSound(object sender, RoutedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null)
            {
                return;
            }
            var path = node.Sound;
            if (path.Length == 0 || !File.Exists(path))
            {
                Ui.Tell("Choose a sound first, then press Play to hear it here.", true);
                return;
            }
            try
            {
                _soundPreview.Stop();
                _soundPreview.Close();
                _soundPreview.Open(new Uri(path, UriKind.Absolute));
                _soundPreview.Play();
                Ui.Tell("Playing " + System.IO.Path.GetFileName(path) + " here.");
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not play that sound: " + ex.Message, true);
            }
        }

        // -- layout helpers ----------------------------------------------

        private void OnTidy(object sender, RoutedEventArgs e)
        {
            PushUndo();
            var accounts = _nodes.Where(node => node.Kind == "account").ToList();
            for (var i = 0; i < accounts.Count; i++)
            {
                MoveNode(accounts[i], 30 + (i % 2) * 300, 30 + (i / 2) * 390);
            }
            var servers = _nodes.Where(node => node.Kind == "server").ToList();
            for (var i = 0; i < servers.Count; i++)
            {
                MoveNode(servers[i], 640 + (i % 2) * 340, 30 + (i / 2) * 350);
            }
            GrowBoard();
            RedrawWires();
            UpdateHint();
            RebuildPreview();
        }

        private static void MoveNode(BlueprintNode node, double x, double y)
        {
            node.X = x;
            node.Y = y;
            Canvas.SetLeft(node.View, x);
            Canvas.SetTop(node.View, y);
        }

        private void GrowBoard()
        {
            var width = 1600.0;
            var height = 1100.0;
            foreach (var node in _nodes)
            {
                width = Math.Max(width, node.X + node.Width + 160.0);
                height = Math.Max(height, node.Y + node.Height + 160.0);
            }
            Board.Width = width;
            Board.Height = height;
            WireLayer.Width = width;
            WireLayer.Height = height;
            NodeLayer.Width = width;
            NodeLayer.Height = height;
            OverlayLayer.Width = width;
            OverlayLayer.Height = height;
        }

        // -- start and stop ----------------------------------------------

        private async void OnStartRoutes(object sender, RoutedEventArgs e)
        {
            await StartRoutes();
        }

        private async Task<bool> StartRoutes()
        {
            if (_busy || _state == null)
            {
                return false;
            }

            var plans = new ArrayList();
            var overrides = CollectBoxOverrides();
            var music = LoadMusicSettings();
            foreach (var node in _nodes.Where(one => one.Kind == "account"))
            {
                var mode = node.Mode;
                var account = _state.FindAccount(node.AccountId);
                if (node.Wires.Count == 0)
                {
                    if (mode == "normal")
                    {
                        if (account == null || !account.LoggedIn)
                        {
                            Ui.Tell((account == null ? "This account" : account.Name) +
                                    " is offline. Connect it before starting its route.", true);
                            return false;
                        }
                    }
                    else
                    {
                        continue;
                    }
                }

                if (account == null || !account.LoggedIn)
                {
                    Ui.Tell((account == null ? "An account" : account.Name) +
                            " is offline. Connect it before starting its route.", true);
                    return false;
                }

                var interval = node.Interval;
                var repeat = node.Repeat;
                if (mode != "normal")
                {
                    if (interval < 0.5 || interval > 3600.0)
                    {
                        Ui.Tell(account.Name + ": the interval must be between 0.5 and 3600 seconds.", true);
                        return false;
                    }
                    if (repeat < 0 || repeat > 100000)
                    {
                        Ui.Tell(account.Name + ": repeat must be between 0 and 100000.", true);
                        return false;
                    }
                    if ((mode == "sequence_once" || mode == "cycle") && node.Wires.Count < 2)
                    {
                        Ui.Tell(account.Name + " needs at least two channels for Move once or Cycle.", true);
                        return false;
                    }
                    if (mode == "play_then_leave" && node.Sound.Length > 0 &&
                        !File.Exists(node.Sound))
                    {
                        Ui.Tell(account.Name + ": the chosen sound no longer exists.", true);
                        return false;
                    }
                }

                var steps = new ArrayList();
                foreach (var wire in node.Wires.OrderBy(one => one.Order))
                {
                    if (wire.To == null)
                    {
                        continue;
                    }
                    steps.Add(Json.New(new object[]
                    {
                        "guild_id", wire.To.GuildId,
                        "channel_id", wire.To.ChannelId,
                        "channel_name", wire.To.ChannelName
                    }));
                }
                if (steps.Count == 0 && mode == "normal" &&
                    account.InVoice && account.VoiceGuildId.Length > 0 &&
                    account.VoiceChannelId.Length > 0)
                {
                    steps.Add(Json.New(new object[]
                    {
                        "guild_id", account.VoiceGuildId,
                        "channel_id", account.VoiceChannelId,
                        "channel_name", account.VoiceChannelName
                    }));
                }
                if (steps.Count == 0)
                {
                    if (mode != "normal")
                    {
                        continue;
                    }
                }

                // A logic box decides how this account starts: staggered,
                // rotated to a random channel, or playing its own music.
                BoxOverride rule;
                overrides.TryGetValue(node.AccountId, out rule);
                var offset = 0.0;
                var startIndex = 0;
                if (rule != null && mode != "normal")
                {
                    if (rule.Mode == "stagger")
                    {
                        offset = rule.MemberIndex * Math.Max(0.0, rule.Delay);
                    }
                    else if (rule.Mode == "random" && steps.Count > 1)
                    {
                        startIndex = _boxRandom.Next(0, steps.Count);
                    }
                }

                var musicPath = "";
                var musicVolume = 1.0;
                var musicBoost = 1.0;
                var musicLoop = false;
                Dictionary<string, object> track;
                if (rule != null && mode != "normal" && rule.Mode == "music" &&
                    music.TryGetValue(node.AccountId, out track) && track != null)
                {
                    musicPath = Json.Get(track, "path");
                    musicVolume = Json.GetNum(track, "volume", 100.0) / 100.0;
                    musicBoost = Json.GetNum(track, "boost", 100.0) / 100.0;
                    musicLoop = Json.GetFlag(track, "loop");
                }

                plans.Add(Json.New(new object[]
                {
                    "id", node.AccountId,
                    "mode", mode,
                    "interval", interval,
                    "repeat", repeat,
                    "sound", node.Sound,
                    "steps", steps,
                    "offset", offset,
                    "start_index", startIndex,
                    "music_path", musicPath,
                    "music_volume", musicVolume,
                    "music_boost", musicBoost,
                    "music_loop", musicLoop
                }));
                Log("route: " + account.Name + " · " + mode +
                    (mode == "normal" ? " · following its live voice channel" :
                    " · " + steps.Count + " stop(s)") +
                    (offset > 0 ? " · starts in " + Math.Round(offset) + "s" : "") +
                    (startIndex > 0 ? " · begins at #" + (startIndex + 1) : "") +
                    (musicPath.Length > 0 ? " · music" : ""), RowSync.Accent);
            }

            if (plans.Count == 0)
            {
                Ui.Tell("Wire at least one account to a channel first.", true);
                return false;
            }

            _busy = true;
            try
            {
                var reply = await Ui.Run("voice.route",
                                         Json.New(new object[] { "plans", plans }),
                                         "could not start routes");
                if (reply == null)
                {
                    return false;
                }
                var message = Json.Get(reply, "message", "Starting " + plans.Count + " route(s)...");
                Ui.Tell(message);
                Log(message, RowSync.GoodInk);
                SetRunState(true, plans.Count);
                return true;
            }
            finally
            {
                _busy = false;
            }
        }

        private async void OnStopRoutes(object sender, RoutedEventArgs e)
        {
            await StopRoutes(true);
        }

        private async Task<bool> StopRoutes(bool leave)
        {
            if (_busy)
            {
                return false;
            }
            StopPreview();
            _busy = true;
            try
            {
                var reply = await Ui.Run("voice.routeStop",
                                         Json.New(new object[] { "leave", leave }),
                                         "could not stop routes");
                if (reply == null)
                {
                    return false;
                }
                var message = Json.Get(reply, "message", "Route plans stopped.");
                Ui.Tell(message);
                Log(message, RowSync.GoodInk);
                SetRunState(false, 0);
                return true;
            }
            finally
            {
                _busy = false;
            }
        }

        private void SetRunState(bool running, int count)
        {
            if (RunText != null)
            {
                RunText.Text = running ? count + " running" : "idle";
            }
            if (RunDot != null)
            {
                RunDot.Background = running ? RowSync.GoodInk : Ink("Text3");
            }
        }

        // -- tiny helpers ------------------------------------------------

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
