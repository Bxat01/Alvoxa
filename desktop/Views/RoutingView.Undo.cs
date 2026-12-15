using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// Undo and redo for the blueprint: Ctrl+Z, Ctrl+Shift+Z and Ctrl+Y.
    ///
    /// A history entry is an immutable picture of the board - card positions,
    /// sizes, logic, the channels a server card had, every wire with its
    /// shape, bends and order, plus the camera.  Entries are captured *before*
    /// a change, so an undo restores exactly what the user was looking at a
    /// moment ago.  Channels are kept inside the entry, so an undo never waits
    /// on Discord: no API call, no flicker, no missing lines.
    /// </summary>
    public partial class RoutingView
    {
        private sealed class RouteSnapshot
        {
            public double Zoom = 1.0;
            public double PanX;
            public double PanY;
            public List<NodeSnap> Nodes = new List<NodeSnap>();
            public List<WireSnap> Wires = new List<WireSnap>();
        }

        private sealed class NodeSnap
        {
            public string Id = "";
            public string Kind = "account";
            public string AccountId = "";
            public string GuildId = "";
            public string GuildName = "";
            public string GuildIcon = "";
            public double X;
            public double Y;
            public double Width;
            public double Height;
            public string Mode = "stay";
            public double Interval = 5.0;
            public int Repeat = 1;
            public string Sound = "";
            public bool JoinableOnly;
            public List<ChannelSnap> Channels = new List<ChannelSnap>();

            // logic box
            public string BoxMode = "random";
            public double BoxDelay = 3.0;
            public List<string> Members = new List<string>();
            public string BoxGuildId = "";
            public string BoxGuildName = "";
        }

        private sealed class ChannelSnap
        {
            public string ChannelId = "";
            public string ChannelName = "";
            public int Members;
            public int Limit;
            public bool? CanJoin;
        }

        private sealed class WireSnap
        {
            public string FromId = "";
            public string GuildId = "";
            public string ChannelId = "";
            public string ChannelName = "";
            public int Order;
            public string Style = "curve";
            public List<Point> Bends = new List<Point>();
        }

        private const int UndoLimit = 80;

        private readonly List<RouteSnapshot> _undoStack = new List<RouteSnapshot>();
        private readonly List<RouteSnapshot> _redoStack = new List<RouteSnapshot>();
        private RouteSnapshot _dragSnapshot;
        private RouteSnapshot _resizeSnapshot;
        private bool _restoring;

        // -- capture -----------------------------------------------------

        private RouteSnapshot CaptureSnapshot()
        {
            var snap = new RouteSnapshot
            {
                Zoom = _zoom,
                PanX = BoardPan.X,
                PanY = BoardPan.Y
            };

            foreach (var node in _nodes)
            {
                var entry = new NodeSnap
                {
                    Id = node.Id,
                    Kind = node.Kind,
                    AccountId = node.AccountId,
                    GuildId = node.GuildId,
                    GuildName = node.GuildName,
                    GuildIcon = node.GuildIcon,
                    X = node.X,
                    Y = node.Y,
                    Width = node.Width,
                    Height = node.Height,
                    JoinableOnly = node.JoinableOnly
                };
                if (node.Kind == "account")
                {
                    entry.Mode = node.Mode;
                    entry.Interval = node.Interval;
                    entry.Repeat = node.Repeat;
                    entry.Sound = node.Sound;
                }
                else if (node.Kind == "box")
                {
                    entry.BoxMode = node.BoxMode;
                    entry.BoxDelay = node.BoxDelay;
                    entry.Members = new List<string>(node.Members);
                    entry.BoxGuildId = node.BoxGuildId;
                    entry.BoxGuildName = node.BoxGuildName;
                }
                else
                {
                    foreach (var channel in node.Channels)
                    {
                        entry.Channels.Add(new ChannelSnap
                        {
                            ChannelId = channel.ChannelId,
                            ChannelName = channel.ChannelName,
                            Members = channel.Members,
                            Limit = channel.Limit,
                            CanJoin = channel.CanJoin
                        });
                    }
                }
                snap.Nodes.Add(entry);
            }

            foreach (var node in _nodes.Where(one => one.Kind == "account"))
            {
                foreach (var wire in node.Wires.OrderBy(one => one.Order))
                {
                    if (wire.To == null)
                    {
                        continue;
                    }
                    snap.Wires.Add(new WireSnap
                    {
                        FromId = node.Id,
                        GuildId = wire.To.GuildId,
                        ChannelId = wire.To.ChannelId,
                        ChannelName = wire.To.ChannelName,
                        Order = wire.Order,
                        Style = wire.Style,
                        Bends = new List<Point>(wire.Bends)
                    });
                }
            }
            return snap;
        }

        // -- history -----------------------------------------------------

        private void PushUndo(RouteSnapshot before)
        {
            if (_restoring || before == null)
            {
                return;
            }
            _undoStack.Add(before);
            while (_undoStack.Count > UndoLimit)
            {
                _undoStack.RemoveAt(0);
            }
            _redoStack.Clear();
            MarkRouteDirty();
            UpdateUndoButtons();
        }

        /// <summary>Capture the board as it is now and remember it.  Call this
        /// at the top of any edit, before the change lands.</summary>
        private void PushUndo()
        {
            if (_restoring)
            {
                return;
            }
            PushUndo(CaptureSnapshot());
        }

        private void UndoRoute()
        {
            if (_restoring)
            {
                return;
            }
            if (_undoStack.Count == 0)
            {
                Log("Nothing to undo.", Ink("Text3"));
                UpdateHint();
                return;
            }
            var now = CaptureSnapshot();
            var before = _undoStack[_undoStack.Count - 1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            _redoStack.Add(now);
            RestoreSnapshot(before);
            MarkRouteDirty();
            Log("Undo.", RowSync.Accent);
            Ui.Tell("Undo.");
        }

        private void RedoRoute()
        {
            if (_restoring)
            {
                return;
            }
            if (_redoStack.Count == 0)
            {
                Log("Nothing to redo.", Ink("Text3"));
                return;
            }
            var now = CaptureSnapshot();
            var next = _redoStack[_redoStack.Count - 1];
            _redoStack.RemoveAt(_redoStack.Count - 1);
            _undoStack.Add(now);
            RestoreSnapshot(next);
            MarkRouteDirty();
            Log("Redo.", RowSync.Accent);
            Ui.Tell("Redo.");
        }

        private void ClearHistory()
        {
            _undoStack.Clear();
            _redoStack.Clear();
            UpdateUndoButtons();
        }

        private void UpdateUndoButtons()
        {
            if (UndoButton != null)
            {
                UndoButton.IsEnabled = _undoStack.Count > 0;
                UndoButton.ToolTip = _undoStack.Count > 0
                    ? "Undo the last change (Ctrl+Z) · " + _undoStack.Count + " step(s)"
                    : "Nothing to undo yet";
            }
            if (RedoButton != null)
            {
                RedoButton.IsEnabled = _redoStack.Count > 0;
                RedoButton.ToolTip = _redoStack.Count > 0
                    ? "Redo (Ctrl+Shift+Z) · " + _redoStack.Count + " step(s)"
                    : "Nothing to redo";
            }
        }

        private void OnUndo(object sender, RoutedEventArgs e)
        {
            UndoRoute();
        }

        private void OnRedo(object sender, RoutedEventArgs e)
        {
            RedoRoute();
        }

        // -- restore -----------------------------------------------------

        /// <summary>Rebuild the board from a history entry without asking
        /// Discord for anything.  Servers get their channels back from the
        /// snapshot, so every wire lands on a real row and no line ever
        /// disappears because a fetch is still in flight.</summary>
        private void RestoreSnapshot(RouteSnapshot snap)
        {
            if (snap == null)
            {
                return;
            }
            _restoring = true;
            try
            {
                ClearBoardForLoad();

                var byId = new Dictionary<string, BlueprintNode>();
                foreach (var entry in snap.Nodes)
                {
                    BlueprintNode node;
                    if (entry.Kind == "box")
                    {
                        node = AddLogicNode(entry.X, entry.Y);
                        if (node == null)
                        {
                            continue;
                        }
                        node.BoxMode = entry.BoxMode;
                        node.BoxDelay = entry.BoxDelay;
                        node.Members = new List<string>(entry.Members);
                        node.BoxGuildId = entry.BoxGuildId;
                        node.BoxGuildName = entry.BoxGuildName;
                        RefreshBoxTarget(node);
                        if (node.BoxModeBox != null)
                        {
                            foreach (var item in node.BoxModeBox.Items.OfType<ComboBoxItem>())
                            {
                                if (Convert.ToString(item.Tag) == entry.BoxMode)
                                {
                                    node.BoxModeBox.SelectedItem = item;
                                    break;
                                }
                            }
                        }
                        if (node.BoxDelayBox != null)
                        {
                            node.BoxDelayBox.Text = entry.BoxDelay.ToString("0.#");
                        }
                        RefreshMemberPanel(node);
                    }
                    else if (entry.Kind == "server")
                    {
                        var guild = new GuildTileRow(entry.GuildId, entry.GuildName);
                        guild.Icon = entry.GuildIcon;
                        node = AddServerNode(guild, entry.X, entry.Y);
                        if (node == null)
                        {
                            continue;
                        }
                        node.JoinableOnly = entry.JoinableOnly;
                        if (node.JoinableBox != null)
                        {
                            node.JoinableBox.IsChecked = entry.JoinableOnly;
                        }
                        node.Channels.Clear();
                        foreach (var channel in entry.Channels)
                        {
                            node.Channels.Add(new BlueprintChannel
                            {
                                GuildId = entry.GuildId,
                                GuildName = entry.GuildName,
                                ChannelId = channel.ChannelId,
                                ChannelName = channel.ChannelName,
                                Members = channel.Members,
                                Limit = channel.Limit,
                                CanJoin = channel.CanJoin
                            });
                        }
                    }
                    else
                    {
                        var account = _state == null
                            ? null
                            : _state.FindAccount(entry.AccountId);
                        if (account == null)
                        {
                            continue;
                        }
                        AddAccountNode(account, entry.X, entry.Y);
                        node = _nodes.LastOrDefault(one =>
                            one.Kind == "account" && one.AccountId == account.Id);
                        if (node == null)
                        {
                            continue;
                        }
                        ApplyLogic(node, entry.Mode, entry.Interval,
                                   entry.Repeat, entry.Sound);
                    }

                    node.Id = entry.Id;
                    node.Width = Math.Max(200.0, entry.Width);
                    node.Height = Math.Max(160.0, entry.Height);
                    if (node.View != null)
                    {
                        node.View.Width = node.Width;
                        node.View.Height = node.Height;
                    }
                    byId[entry.Id] = node;
                }

                // Rows first, then the wires, so every input dot exists and is
                // measured when the first line is built.
                foreach (var node in _nodes.Where(one => one.Kind == "server"))
                {
                    RenderChannels(node);
                }
                UpdateLayout();

                foreach (var entry in snap.Wires.OrderBy(one => one.Order))
                {
                    BlueprintNode from;
                    if (!byId.TryGetValue(entry.FromId, out from) || from == null)
                    {
                        continue;
                    }
                    var server = byId.Values.FirstOrDefault(one =>
                        one.Kind == "server" && one.GuildId == entry.GuildId);
                    var channel = server == null
                        ? null
                        : server.Channels.FirstOrDefault(one =>
                            one.ChannelId == entry.ChannelId);
                    if (channel == null || !AddWire(from, channel, true))
                    {
                        continue;
                    }
                    var wire = from.Wires.Last();
                    wire.Style = entry.Style;
                    wire.Bends.Clear();
                    wire.Bends.AddRange(entry.Bends);
                    SyncHandles(wire);
                    DrawWire(wire);
                }

                _zoom = Clamp(snap.Zoom, MinZoom, MaxZoom);
                BoardScale.ScaleX = _zoom;
                BoardScale.ScaleY = _zoom;
                BoardPan.X = snap.PanX;
                BoardPan.Y = snap.PanY;
                UpdateZoomText();
                UpdateGrid();
                GrowBoard();
                UpdateLayout();
                RedrawWires();
                UpdateHint();
                RebuildPreview();
                _selection.Clear();
                _selected = null;
                PaintSelection();
                UpdateOrderBadges();
            }
            finally
            {
                _restoring = false;
                UpdateUndoButtons();
            }
        }
    }
}
