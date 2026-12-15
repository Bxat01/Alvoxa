using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Alvoxa
{
    /// <summary>
    /// The canvas itself: selection, dragging, resizing, zoom and pan,
    /// rubber-band select, keyboard shortcuts, and dropping speakers or
    /// servers onto the paper.
    /// </summary>
    public partial class RoutingView
    {
        // -- selection ---------------------------------------------------

        private void SelectOnly(BlueprintNode node)
        {
            _selection.Clear();
            if (node != null)
            {
                _selection.Add(node);
            }
            SetPrimary(node);
        }

        private void AddToSelection(BlueprintNode node)
        {
            if (node == null)
            {
                return;
            }
            if (!_selection.Contains(node))
            {
                _selection.Add(node);
            }
            SetPrimary(node);
        }

        private void RemoveFromSelection(BlueprintNode node)
        {
            if (node == null)
            {
                return;
            }
            _selection.Remove(node);
            if (ReferenceEquals(_selected, node))
            {
                _selected = _selection.Count > 0
                    ? _selection[_selection.Count - 1]
                    : null;
            }
            PaintSelection();
            UpdateOrderBadges();
            UpdateHint();
        }

        private void ClearSelection()
        {
            _selection.Clear();
            _selected = null;
            PaintSelection();
            UpdateOrderBadges();
            UpdateHint();
        }

        private void SetPrimary(BlueprintNode node)
        {
            _selected = node;
            PaintSelection();
            UpdateOrderBadges();
            UpdateHint();
            if (node != null && node.Kind == "server" && node.Channels.Count == 0)
            {
                var ignored = LoadChannels(node);
            }
        }

        private void PaintSelection()
        {
            foreach (var node in _nodes)
            {
                if (node.Shell == null)
                {
                    continue;
                }
                var chosen = _selection.Contains(node);
                // Only the colour changes.  Thickness stays put so selecting
                // a card never reflows it or nudges what is inside it.
                node.Shell.BorderBrush = chosen ? RowSync.Accent : Ink("Line2");
                node.Shell.BorderThickness = new Thickness(2);
            }
        }

        private void SelectAllNodes()
        {
            _selection.Clear();
            _selection.AddRange(_nodes);
            _selected = _nodes.Count > 0 ? _nodes[_nodes.Count - 1] : null;
            PaintSelection();
            UpdateOrderBadges();
            UpdateHint();
        }

        private void OnSelectAll(object sender, RoutedEventArgs e)
        {
            if (_nodes.Count == 0)
            {
                Ui.Tell("There are no cards to select.");
                return;
            }
            SelectAllNodes();
        }

        // -- deleting ----------------------------------------------------

        private void OnDeleteSelected(object sender, RoutedEventArgs e)
        {
            DeleteSelected(true);
        }

        private void DeleteSelected(bool ask)
        {
            if (_selection.Count == 0)
            {
                if (_selectedWires.Count > 0)
                {
                    var count = _selectedWires.Count;
                    RemoveSelectedWires();
                    Ui.Tell(count == 1 ? "Wire removed."
                        : count + " wires removed.");
                    return;
                }
                Ui.Tell("Select a card first, or click a wire.", true);
                return;
            }

            var nodes = _selection.ToList();
            var wires = nodes.Sum(node => node.Kind == "server"
                ? _nodes.Sum(other => other.Wires.Count(wire =>
                    wire.To != null && wire.To.GuildId == node.GuildId))
                : node.Wires.Count);
            if (ask && wires > 0 &&
                !Ui.Ask("Remove these cards?",
                        "The " + wires + " wire(s) that touch them are removed too.",
                        "Remove", "Keep"))
            {
                return;
            }

            foreach (var node in nodes)
            {
                RemoveNode(node, false);
            }
            _selection.Clear();
            _selected = null;
            PaintSelection();
            UpdateOrderBadges();
            UpdateHint();
            Ui.Tell("Removed " + nodes.Count + " card" + (nodes.Count == 1 ? "" : "s") + ".");
        }

        private void OnDeleteNode(object sender, RoutedEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null)
            {
                return;
            }
            var wires = node.Kind == "server"
                ? _nodes.Sum(other => other.Wires.Count(wire =>
                    wire.To != null && wire.To.GuildId == node.GuildId))
                : node.Wires.Count;
            if (wires > 0 &&
                !Ui.Ask("Remove this card?",
                        "Its " + wires + " wire(s) are removed too.",
                        "Remove", "Keep"))
            {
                return;
            }
            RemoveNode(node, true);
        }

        private void RemoveNode(BlueprintNode node, bool tell)
        {
            if (node == null)
            {
                return;
            }
            PushUndo();

            if (node.Kind == "server")
            {
                foreach (var account in _nodes.ToList())
                {
                    var wires = account.Wires
                        .Where(wire => wire.To != null && wire.To.GuildId == node.GuildId)
                        .ToList();
                    foreach (var wire in wires)
                    {
                        RemoveWireCore(wire);
                    }
                }
            }
            else
            {
                foreach (var wire in node.Wires.ToList())
                {
                    RemoveWireCore(wire);
                }
            }

            if (node.View != null)
            {
                NodeLayer.Children.Remove(node.View);
            }
            _nodes.Remove(node);
            _selection.Remove(node);
            if (ReferenceEquals(_selected, node))
            {
                _selected = _selection.Count > 0
                    ? _selection[_selection.Count - 1]
                    : null;
            }
            if (ReferenceEquals(_wireFrom, node))
            {
                _wireFrom = null;
                _wireDragging = false;
                RemoveLiveWire();
                if (Viewport.IsMouseCaptured)
                {
                    Viewport.ReleaseMouseCapture();
                }
            }
            PaintSelection();
            PaintPorts();
            UpdateOrderBadges();
            RedrawWires();
            UpdateHint();
            GrowBoard();
            RebuildPreview();
            if (tell)
            {
                Ui.Tell("Card removed.");
            }
        }

        // -- moving and sizing -------------------------------------------

        /// <summary>Click anywhere on a card (not on a control inside it) to
        /// select it; Ctrl+click toggles it in a multi-selection.</summary>
        private void OnNodeBodyClick(object sender, MouseButtonEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null || e.ChangedButton != MouseButton.Left)
            {
                return;
            }
            var source = e.OriginalSource as DependencyObject;
            if (FindButton(source) != null ||
                FindAncestor<TextBoxBase>(source) != null ||
                FindAncestor<ComboBox>(source) != null ||
                FindAncestor<Thumb>(source) != null)
            {
                return;
            }

            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if (_selection.Contains(node))
                {
                    RemoveFromSelection(node);
                }
                else
                {
                    AddToSelection(node);
                }
            }
            else if (!_selection.Contains(node))
            {
                SelectOnly(node);
            }
        }

        private void OnNodeDragStart(object sender, MouseButtonEventArgs e)
        {
            var handle = sender as FrameworkElement;
            var node = handle == null ? null : handle.Tag as BlueprintNode;
            if (node == null ||
                (e.ChangedButton != MouseButton.Left &&
                 e.ChangedButton != MouseButton.Right))
            {
                return;
            }

            // Alt (or Space) is the map gesture.  Leave the click unhandled
            // so the viewport starts a pan even when it began on a card.
            if (AltHeld() || _spaceDown)
            {
                return;
            }

            var source = e.OriginalSource as DependencyObject;
            if (FindButton(source) != null ||
                FindAncestor<TextBoxBase>(source) != null ||
                FindAncestor<ComboBox>(source) != null ||
                FindAncestor<Thumb>(source) != null ||
                FindAncestor<CheckBox>(source) != null)
            {
                return;
            }

            var additive = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (additive && _selection.Contains(node))
            {
                RemoveFromSelection(node);
                e.Handled = true;
                return;
            }
            if (additive)
            {
                AddToSelection(node);
            }
            else if (!_selection.Contains(node))
            {
                SelectOnly(node);
            }
            else
            {
                SetPrimary(node);
            }

            if (!_selection.Contains(node))
            {
                return;
            }

            SelectWire(null);
            _dragging = true;
            _dragMoved = false;
            _dragButton = e.ChangedButton;
            _dragNode = node;
            _dragOrigin = e.GetPosition(Board);
            _dragStart.Clear();
            foreach (var one in _selection)
            {
                _dragStart[one] = new Point(one.X, one.Y);
            }
            // Snapshot before the very first pixel moves, so Ctrl+Z puts the
            // card back exactly where it was.
            _dragSnapshot = CaptureSnapshot();
            handle.CaptureMouse();
            e.Handled = true;
        }

        private void OnNodeDragMove(object sender, MouseEventArgs e)
        {
            if (!_dragging || _dragNode == null)
            {
                return;
            }
            var pressed = _dragButton == MouseButton.Right
                ? e.RightButton == MouseButtonState.Pressed
                : e.LeftButton == MouseButtonState.Pressed;
            if (!pressed)
            {
                OnNodeDragEnd(sender, e);
                return;
            }

            var point = e.GetPosition(Board);
            var dx = point.X - _dragOrigin.X;
            var dy = point.Y - _dragOrigin.Y;

            // A click should never nudge a card: wait for a real movement
            // before anything moves, so selection stays reliable.
            if (!_dragMoved)
            {
                var reach = 3.0 / Math.Max(_zoom, MinZoom);
                if (Math.Abs(dx) < reach && Math.Abs(dy) < reach)
                {
                    return;
                }
                _dragMoved = true;
            }

            foreach (var pair in _dragStart)
            {
                var x = pair.Value.X + dx;
                var y = pair.Value.Y + dy;
                if (SnapBox.IsChecked == true)
                {
                    x = Math.Round(x / GridStep) * GridStep;
                    y = Math.Round(y / GridStep) * GridStep;
                }
                MoveNode(pair.Key, x, y);
            }
            // The paper is endless: instead of stopping on an invisible
            // border, slide the whole world right/down when a card crosses
            // the origin.  The pan moves with it, so the card stays exactly
            // under the pointer and nothing ever disappears off the edge.
            KeepOnPaper();
            RedrawWires();
        }

        /// <summary>Shift every node (and the pan) when a drag pushes past
        /// the left or top edge, which keeps the board's coordinates
        /// non-negative and the dragged card under the cursor.</summary>
        private void KeepOnPaper()
        {
            if (_nodes.Count == 0)
            {
                return;
            }
            var minX = _nodes.Min(node => node.X);
            var minY = _nodes.Min(node => node.Y);
            var shiftX = minX < 0.0 ? -minX : 0.0;
            var shiftY = minY < 0.0 ? -minY : 0.0;
            if (shiftX <= 0.0 && shiftY <= 0.0)
            {
                return;
            }
            foreach (var node in _nodes)
            {
                node.X += shiftX;
                node.Y += shiftY;
                Canvas.SetLeft(node.View, node.X);
                Canvas.SetTop(node.View, node.Y);
            }
            foreach (var key in _dragStart.Keys.ToList())
            {
                var start = _dragStart[key];
                _dragStart[key] = new Point(start.X + shiftX,
                                            start.Y + shiftY);
            }
            _dragOrigin = new Point(_dragOrigin.X + shiftX,
                                    _dragOrigin.Y + shiftY);
            BoardPan.X -= shiftX * _zoom;
            BoardPan.Y -= shiftY * _zoom;
            GrowBoard();
        }

        private void OnNodeDragEnd(object sender, MouseEventArgs e)
        {
            if (!_dragging)
            {
                return;
            }
            var handle = sender as FrameworkElement;
            if (handle != null && handle.IsMouseCaptured)
            {
                handle.ReleaseMouseCapture();
            }
            var moved = _dragMoved;
            var node = _dragNode;
            _dragging = false;
            _dragNode = null;
            _dragButton = MouseButton.Left;
            _dragStart.Clear();
            GrowBoard();
            RedrawWires();
            UpdateHint();
            if (moved)
            {
                if (_dragSnapshot != null)
                {
                    PushUndo(_dragSnapshot);
                }
                _dragSnapshot = null;
                // Dropping an account card on a channel (or on a whole
                // server) wires it: no need to select it first and then hunt
                // for the out dot.
                TryConnectDroppedCard(node, e);
            }
            else
            {
                _dragSnapshot = null;
            }
        }

        /// <summary>Wire the card that was just dragged, if it was dropped on
        /// a channel row or on a server card.  Hit testing is done against the
        /// board geometry and skips the dragged card itself, because the card
        /// is always under the pointer while it is being dragged.</summary>
        private void TryConnectDroppedCard(BlueprintNode node, MouseEventArgs e)
        {
            if (node == null || _selection.Count != 1)
            {
                return;
            }

            // A server card dropped on a logic box points the rule at the whole
            // server, so a hundred accounts never have to be added one by one.
            if (node.Kind == "server")
            {
                var logicBox = BoxAtBoardPoint(e.GetPosition(Board), node);
                if (logicBox != null)
                {
                    SetBoxServer(logicBox, node);
                }
                return;
            }

            if (node.Kind != "account" || _state == null)
            {
                return;
            }
            var account = _state.FindAccount(node.AccountId);
            if (account == null)
            {
                return;
            }

            var point = e.GetPosition(Board);
            var channel = ChannelAtBoardPoint(point, node);
            if (channel != null)
            {
                if (!account.Guilds.Any(guild => guild.Id == channel.GuildId))
                {
                    return;
                }
                if (AddWire(node, channel, true))
                {
                    Ui.Tell(account.Name + " wired to #" +
                            (channel.ChannelName.Length > 0
                                ? channel.ChannelName
                                : channel.ChannelId) + ".");
                }
                return;
            }

            // A logic box takes the speaker as a member - the same drop
            // gesture as wiring, so nothing new has to be learned.
            var box = BoxAtBoardPoint(point, node);
            if (box != null)
            {
                AddMemberToBox(box, node.AccountId);
                return;
            }

            var server = ServerAtBoardPoint(point, node);
            if (server == null)
            {
                return;
            }            if (!account.Guilds.Any(guild => guild.Id == server.GuildId))
            {
                Ui.Tell(account.Name + " is not in " + server.GuildName + ".", true);
                return;
            }

            var joinable = server.Channels.Where(ch => ch.Joinable).ToList();
            if (joinable.Count == 0)
            {
                Ui.Tell("No channel in " + server.GuildName +
                        " is open to " + account.Name + ".", true);
                return;
            }
            // Dropping on the card body is a bigger gesture than dropping on
            // one row, so ask before wiring a whole server by accident.
            if (!Ui.Ask("Wire " + account.Name + " to " + server.GuildName + "?",
                        "It is added to all " + joinable.Count +
                        " channel(s) it can join, in the order they are listed.",
                        "Wire them", "Cancel"))
            {
                return;
            }

            var added = 0;
            foreach (var one in joinable)
            {
                if (AddWire(node, one, true))
                {
                    added++;
                }
            }
            Ui.Tell(added == 0
                ? "No new channel to wire in " + server.GuildName + "."
                : "Wired " + account.Name + " to " + added + " channel" +
                  (added == 1 ? "" : "s") + " of " + server.GuildName + ".");
        }

        private BlueprintChannel ChannelAtBoardPoint(Point boardPoint, BlueprintNode skip)
        {
            foreach (var server in _nodes.Where(one => one.Kind == "server"))
            {
                if (ReferenceEquals(server, skip) || server.Shell == null)
                {
                    continue;
                }
                foreach (var channel in server.Channels)
                {
                    if (channel.Row == null || !channel.Row.IsVisible)
                    {
                        continue;
                    }
                    var origin = channel.Row.TranslatePoint(new Point(0, 0), Board);
                    var rect = new Rect(origin.X, origin.Y,
                                        channel.Row.ActualWidth,
                                        channel.Row.ActualHeight);
                    if (rect.Contains(boardPoint))
                    {
                        return channel;
                    }
                }
            }
            return null;
        }

        private BlueprintNode ServerAtBoardPoint(Point boardPoint, BlueprintNode skip)
        {
            foreach (var server in _nodes.Where(one => one.Kind == "server"))
            {
                if (ReferenceEquals(server, skip))
                {
                    continue;
                }
                var rect = new Rect(server.X, server.Y, server.Width, server.Height);
                if (rect.Contains(boardPoint))
                {
                    return server;
                }
            }
            return null;
        }

        private void OnResizeNode(object sender, DragDeltaEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null || node.View == null)
            {
                return;
            }
            // Servers are the thing people make big: a 20-channel list, or a
            // whole server map, needs room.  The old 720x760 ceiling is gone.
            var minWidth = node.Kind == "server" ? 260.0 : 240.0;
            var minHeight = node.Kind == "server" ? 190.0 : 300.0;
            var maxWidth = node.Kind == "server" ? 1600.0 : 760.0;
            var maxHeight = node.Kind == "server" ? 1400.0 : 1100.0;
            node.Width = Math.Min(maxWidth,
                Math.Max(minWidth, node.Width + e.HorizontalChange / _zoom));
            node.Height = Math.Min(maxHeight,
                Math.Max(minHeight, node.Height + e.VerticalChange / _zoom));
            node.View.Width = node.Width;
            node.View.Height = node.Height;
            GrowBoard();
            RedrawWires();
            UpdateHint();
            MarkRouteDirty();
        }

        private void OnResizeStart(object sender, DragStartedEventArgs e)
        {
            _resizeSnapshot = CaptureSnapshot();
        }

        private void OnResizeEnd(object sender, DragCompletedEventArgs e)
        {
            if (_resizeSnapshot != null)
            {
                PushUndo(_resizeSnapshot);
                _resizeSnapshot = null;
            }
            MarkRouteDirty();
        }

        // -- keyboard ----------------------------------------------------

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11 && _bigEditor != null)
            {
                ToggleBigEditorFullscreen();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && _bigEditorFullscreen)
            {
                ToggleBigEditorFullscreen();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.S &&
                (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    SaveRouteAs();
                }
                else
                {
                    SaveRoute(false);
                }
                e.Handled = true;
                return;
            }

            if (Keyboard.FocusedElement is TextBoxBase)
            {
                return;
            }

            // Ctrl+Z / Ctrl+Shift+Z (and Ctrl+Y) walk the edit history, the
            // same as every editor the user already knows.
            if (e.Key == Key.Z &&
                (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
                {
                    RedoRoute();
                }
                else
                {
                    UndoRoute();
                }
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Y &&
                (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                RedoRoute();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (_wireDragging || _wireFrom != null)
                {
                    CancelWire();
                    e.Handled = true;
                }
                else if (_marquee)
                {
                    CancelMarquee();
                    e.Handled = true;
                }
                else if (_selectedWires.Count > 0)
                {
                    SelectWire(null);
                    e.Handled = true;
                }
                else if (_selection.Count > 0)
                {
                    ClearSelection();
                    e.Handled = true;
                }
                else if (_mapOnly)
                {
                    SetMapOnly(false);
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.Delete)
            {
                if (_selectedWires.Count > 0)
                {
                    var count = _selectedWires.Count;
                    RemoveSelectedWires();
                    Ui.Tell(count == 1 ? "Wire removed."
                        : count + " wires removed.");
                    e.Handled = true;
                }
                else if (_selection.Count > 0)
                {
                    DeleteSelected(true);
                    e.Handled = true;
                }
                return;
            }

            if (e.Key == Key.A &&
                (Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                SelectAllNodes();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Space)
            {
                _spaceDown = true;
            }
        }

        private void OnPreviewKeyUp(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space)
            {
                _spaceDown = false;
            }
        }

        // -- pan, marquee and zoom ---------------------------------------

        /// <summary>The map gesture is checked before the click reaches any
        /// control inside a card, so Alt+drag (or Space+drag, middle-drag,
        /// right-drag) pans even when it starts on a button or a picker.</summary>
        private void OnViewportPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_wireDragging || _dragging || _marquee || _panning)
            {
                return;
            }

            var source = e.OriginalSource as DependencyObject;
            var alt = AltHeld();
            var overWire = FindTagged<BlueprintWire>(source) != null;
            var overNode = FindTagged<BlueprintNode>(source) != null;

            // Moving the map is an explicit gesture, so it never gets mixed up
            // with moving a card.  Alt + drag works anywhere - even on top of a
            // button or a picker inside a card - and the whole board (grid,
            // cards and wires) slides under the pointer, exactly like a world
            // editor.  Space + drag and the middle button do the same.
            //
            // The right button is different now: on empty paper it still pans,
            // but on a card it moves *that card*, which is what the blueprint
            // is for.  Right-dragging an account was previously moving the
            // whole map, which looked like the card refused to move.
            var pan = e.ChangedButton == MouseButton.Middle ||
                      (e.ChangedButton == MouseButton.Left && (_spaceDown || alt)) ||
                      (e.ChangedButton == MouseButton.Right && !overWire && !overNode);
            if (!pan)
            {
                return;
            }

            StartPan(e);
            e.Handled = true;
        }

        /// <summary>Alt is also the Windows menu key, so check both the
        /// modifier mask and the physical key state before deciding that the
        /// user is holding it.</summary>
        private static bool AltHeld()
        {
            return (Keyboard.Modifiers & ModifierKeys.Alt) != 0 ||
                   Keyboard.IsKeyDown(Key.LeftAlt) ||
                   Keyboard.IsKeyDown(Key.RightAlt);
        }

        private void OnViewportMouseDown(object sender, MouseButtonEventArgs e)
        {
            var source = e.OriginalSource as DependencyObject;
            var overWire = FindTagged<BlueprintWire>(source) != null;

            // A control inside a card owns its own clicks; let it have them.
            if (FindButton(source) != null ||
                FindAncestor<TextBoxBase>(source) != null ||
                FindAncestor<ComboBox>(source) != null ||
                FindAncestor<Thumb>(source) != null ||
                FindAncestor<CheckBox>(source) != null)
            {
                return;
            }

            if (e.ChangedButton != MouseButton.Left || _wireDragging)
            {
                return;
            }

            // Left drag on the paper draws the blue selection box.  A card
            // under the pointer handles its own left drag (see OnNodeDragStart).
            if (overWire ||
                FindTagged<BlueprintNode>(source) != null ||
                FindTagged<BlueprintChannel>(source) != null ||
                !IsInsideBoard(source))
            {
                return;
            }

            Viewport.Focus();
            if (e.ClickCount >= 2)
            {
                FitBoard();
                e.Handled = true;
                return;
            }
            StartMarquee(e.GetPosition(Board),
                         (Keyboard.Modifiers & ModifierKeys.Control) != 0);
            e.Handled = true;
        }

        private void OnViewportMouseMove(object sender, MouseEventArgs e)
        {
            if (_panning)
            {
                var now = e.GetPosition(Viewport);
                var dx = now.X - _panStart.X;
                var dy = now.Y - _panStart.Y;
                if (!_panMoved &&
                    (Math.Abs(dx) > 3.0 || Math.Abs(dy) > 3.0))
                {
                    _panMoved = true;
                }
                BoardPan.X = _panStartX + dx;
                BoardPan.Y = _panStartY + dy;
                UpdateGrid();
                return;
            }
            if (_marquee)
            {
                UpdateMarquee(e.GetPosition(Board));
                return;
            }
            if (_wireDragging)
            {
                _wireCursor = e.GetPosition(Board);
                UpdateLiveWire();
            }
        }

        private void OnViewportMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_panning)
            {
                _panning = false;
                Viewport.Cursor = Cursors.Arrow;
                if (Viewport.IsMouseCaptured)
                {
                    Viewport.ReleaseMouseCapture();
                }
                // A right click on empty paper that never moved is a deselect,
                // not a pan: it matches what every editor does.
                if (!_panMoved && e.ChangedButton == MouseButton.Right)
                {
                    ClearSelection();
                }
                _panMoved = false;
                e.Handled = true;
                return;
            }
            if (_marquee)
            {
                FinishMarquee();
                e.Handled = true;
                return;
            }
            if (_wireDragging)
            {
                var from = _wireFrom;
                var channel = _snapChannel ?? ChannelUnder(e.GetPosition(Viewport));
                _wireDragging = false;
                RemoveLiveWire();
                if (Viewport.IsMouseCaptured)
                {
                    Viewport.ReleaseMouseCapture();
                }

                if (channel != null && from != null)
                {
                    var account = _state == null ? null : _state.FindAccount(from.AccountId);
                    if (account == null)
                    {
                        Ui.Tell("That account is no longer available.", true);
                        _wireFrom = null;
                    }
                    else if (!account.Guilds.Any(guild => guild.Id == channel.GuildId))
                    {
                        Ui.Tell(account.Name + " is not in that server, so it cannot be wired to its channels.", true);
                        _wireFrom = null;
                    }
                    else
                    {
                        AddWire(from, channel, false);
                        _wireFrom = null;
                    }
                }
                else if (from != null)
                {
                    // Released over a logic box instead of a channel: that is
                    // the account-to-box connection, and it makes the speaker
                    // a member of the rule.
                    var box = BoxAtBoardPoint(ViewportToBoard(e.GetPosition(Viewport)),
                                              from);
                    if (box != null)
                    {
                        AddMemberToBox(box, from.AccountId);
                        _wireFrom = null;
                    }
                }
                PaintPorts();
                UpdateHint();
                e.Handled = true;
            }
        }

        private void StartPan(MouseButtonEventArgs e)
        {
            _panning = true;
            _panMoved = false;
            _panStart = e.GetPosition(Viewport);
            _panStartX = BoardPan.X;
            _panStartY = BoardPan.Y;
            Viewport.Cursor = Cursors.ScrollAll;
            Viewport.CaptureMouse();
        }

        /// <summary>The paper grid slides and scales with the board, so a pan
        /// reads as "moving the map" instead of "dragging cards over a fixed
        /// background".</summary>
        private void UpdateGrid()
        {
            if (_gridBrush == null)
            {
                return;
            }
            var tile = 24.0 * Math.Max(_zoom, MinZoom);
            if (tile < 6.0)
            {
                tile = 6.0;
            }
            var x = BoardPan.X % tile;
            var y = BoardPan.Y % tile;
            if (x < 0.0)
            {
                x += tile;
            }
            if (y < 0.0)
            {
                y += tile;
            }
            // Shifting the tile origin is seamless; transforming the drawing
            // inside the tile would leave a hairline at every tile edge.
            _gridBrush.Viewport = new Rect(x, y, tile, tile);
        }

        private void StartMarquee(Point point, bool additive)
        {
            _marquee = true;
            _marqueeAdditive = additive;
            _marqueeStart = point;
            if (!additive)
            {
                ClearSelection();
            }
            SelectWire(null);

            _marqueeRect = new Rectangle
            {
                Stroke = RowSync.Accent,
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                Fill = MarqueeFill,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(_marqueeRect, point.X);
            Canvas.SetTop(_marqueeRect, point.Y);
            _marqueeRect.Width = 0;
            _marqueeRect.Height = 0;
            OverlayLayer.Children.Add(_marqueeRect);
            Viewport.CaptureMouse();
        }

        private void UpdateMarquee(Point point)
        {
            if (_marqueeRect == null)
            {
                return;
            }
            var x = Math.Min(_marqueeStart.X, point.X);
            var y = Math.Min(_marqueeStart.Y, point.Y);
            Canvas.SetLeft(_marqueeRect, x);
            Canvas.SetTop(_marqueeRect, y);
            _marqueeRect.Width = Math.Abs(point.X - _marqueeStart.X);
            _marqueeRect.Height = Math.Abs(point.Y - _marqueeStart.Y);
        }

        private void FinishMarquee()
        {
            _marquee = false;
            if (Viewport.IsMouseCaptured)
            {
                Viewport.ReleaseMouseCapture();
            }
            if (_marqueeRect == null)
            {
                return;
            }

            var area = new Rect(Canvas.GetLeft(_marqueeRect),
                                Canvas.GetTop(_marqueeRect),
                                _marqueeRect.Width,
                                _marqueeRect.Height);
            OverlayLayer.Children.Remove(_marqueeRect);
            _marqueeRect = null;

            var hits = _nodes
                .Where(node => area.IntersectsWith(
                    new Rect(node.X, node.Y, node.Width, node.Height)))
                .ToList();
            foreach (var node in hits)
            {
                if (!_selection.Contains(node))
                {
                    _selection.Add(node);
                }
            }
            if (hits.Count > 0)
            {
                _selected = hits[hits.Count - 1];
            }
            else if (!_marqueeAdditive)
            {
                _selected = null;
            }
            PaintSelection();
            UpdateOrderBadges();
            UpdateHint();
        }

        private void CancelMarquee()
        {
            _marquee = false;
            if (Viewport.IsMouseCaptured)
            {
                Viewport.ReleaseMouseCapture();
            }
            if (_marqueeRect != null)
            {
                OverlayLayer.Children.Remove(_marqueeRect);
                _marqueeRect = null;
            }
        }

        private void OnViewportWheel(object sender, MouseWheelEventArgs e)
        {
            var factor = e.Delta > 0 ? 1.12 : 1.0 / 1.12;
            SetZoom(_zoom * factor, e.GetPosition(Viewport));
            e.Handled = true;
        }

        private void SetZoom(double zoom, Point anchor)
        {
            zoom = Clamp(zoom, MinZoom, MaxZoom);
            var boardPoint = ViewportToBoard(anchor);
            _zoom = zoom;
            BoardScale.ScaleX = zoom;
            BoardScale.ScaleY = zoom;
            BoardPan.X = anchor.X - boardPoint.X * zoom;
            BoardPan.Y = anchor.Y - boardPoint.Y * zoom;
            UpdateZoomText();
            UpdateGrid();
        }

        private Point ViewportToBoard(Point point)
        {
            return new Point((point.X - BoardPan.X) / _zoom,
                             (point.Y - BoardPan.Y) / _zoom);
        }

        private Point CenterViewport()
        {
            return new Point(Viewport.ActualWidth / 2.0,
                             Viewport.ActualHeight / 2.0);
        }

        private void UpdateZoomText()
        {
            if (ZoomText != null)
            {
                ZoomText.Text = Math.Round(_zoom * 100.0) + "%";
            }
        }

        private void OnZoomIn(object sender, RoutedEventArgs e)
        {
            SetZoom(_zoom * 1.15, CenterViewport());
        }

        private void OnZoomOut(object sender, RoutedEventArgs e)
        {
            SetZoom(_zoom / 1.15, CenterViewport());
        }

        private void OnFit(object sender, RoutedEventArgs e)
        {
            FitBoard();
        }

        /// <summary>Where a new card should land: inside what the user is
        /// actually looking at, and not on top of a card that is already
        /// there.  A fixed board coordinate used to drop new servers off the
        /// right edge on a small window.</summary>
        private Point NextCardSpot(double width, double height)
        {
            var zoom = _zoom <= 0.01 ? 1.0 : _zoom;
            var left = Math.Max(0.0, -BoardPan.X / zoom) + 30.0;
            var top = Math.Max(0.0, -BoardPan.Y / zoom) + 30.0;
            var viewWidth = Viewport.ActualWidth > 10.0
                ? Viewport.ActualWidth / zoom
                : 900.0;
            var viewHeight = Viewport.ActualHeight > 10.0
                ? Viewport.ActualHeight / zoom
                : 600.0;
            var columns = Math.Max(1, (int)((viewWidth - 40.0) / (width + 28.0)));
            var rows = Math.Max(1, (int)((viewHeight - 40.0) / (height + 28.0)));

            for (var row = 0; row < rows; row++)
            {
                for (var column = 0; column < columns; column++)
                {
                    var x = left + column * (width + 28.0);
                    var y = top + row * (height + 28.0);
                    var probe = new Rect(x, y, width, height);
                    if (!_nodes.Any(node => new Rect(node.X, node.Y,
                                                     node.Width, node.Height)
                                               .IntersectsWith(probe)))
                    {
                        return new Point(x, y);
                    }
                }
            }

            // Every visible slot is taken: cascade from the top-left instead
            // of stacking the new card on an old one.
            for (var step = 1; step < 60; step++)
            {
                var x = left + step * 28.0;
                var y = top + step * 28.0;
                var probe = new Rect(x, y, width, height);
                if (!_nodes.Any(node => new Rect(node.X, node.Y,
                                                 node.Width, node.Height)
                                           .IntersectsWith(probe)))
                {
                    return new Point(x, y);
                }
            }
            return new Point(left, top);
        }

        private void FitBoard()
        {
            if (_nodes.Count == 0)
            {
                _zoom = 1.0;
                BoardScale.ScaleX = 1.0;
                BoardScale.ScaleY = 1.0;
                BoardPan.X = 0;
                BoardPan.Y = 0;
                UpdateZoomText();
                UpdateGrid();
                return;
            }

            var viewportWidth = Viewport.ActualWidth;
            var viewportHeight = Viewport.ActualHeight;
            if (viewportWidth < 10.0 || viewportHeight < 10.0)
            {
                return;
            }

            GrowBoard();
            var minX = _nodes.Min(node => node.X);
            var minY = _nodes.Min(node => node.Y);
            var maxX = _nodes.Max(node => node.X + node.Width);
            var maxY = _nodes.Max(node => node.Y + node.Height);
            var width = Math.Max(1.0, maxX - minX);
            var height = Math.Max(1.0, maxY - minY);
            var zoom = Math.Min((viewportWidth - 100.0) / width,
                                (viewportHeight - 100.0) / height);
            zoom = Clamp(zoom, MinZoom, 1.3);
            _zoom = zoom;
            BoardScale.ScaleX = zoom;
            BoardScale.ScaleY = zoom;
            BoardPan.X = (viewportWidth - (minX + maxX) * zoom) / 2.0;
            BoardPan.Y = (viewportHeight - (minY + maxY) * zoom) / 2.0;
            UpdateZoomText();
            UpdateGrid();
        }

        private static double Clamp(double value, double low, double high)
        {
            return value < low ? low : value > high ? high : value;
        }

        // -- dragging from the palette -----------------------------------

        private void HookDragSources()
        {
            Picker.PreviewMouseLeftButtonDown += OnPickerMouseDown;
            Picker.PreviewMouseMove += OnPickerMouseMove;
            Picker.PreviewMouseLeftButtonUp += delegate { _sourceAccountId = ""; };
            ServerList.PreviewMouseLeftButtonDown += OnServerMouseDown;
            ServerList.PreviewMouseMove += OnServerMouseMove;
            ServerList.PreviewMouseLeftButtonUp += delegate { _sourceServerId = ""; };
            // A ListBox swallows the wheel even when it has nothing to scroll,
            // which is why the server list only moved when the pointer was
            // exactly over it - and with a long list, "I don't see all the
            // servers".  Bounce the wheel up to the page's own scroll viewer.
            ServerList.PreviewMouseWheel += OnServerListWheel;
        }

        private void OnServerListWheel(object sender, MouseWheelEventArgs e)
        {
            var viewer = ScrollParentBelow(ServerList, this);
            if (viewer == null)
            {
                return;
            }
            var atTop = viewer.VerticalOffset <= 0.5 && e.Delta > 0;
            var atBottom = viewer.VerticalOffset >=
                           viewer.ScrollableHeight - 0.5 && e.Delta < 0;
            if (atTop || atBottom)
            {
                return;
            }
            e.Handled = true;
            viewer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = viewer
            });
        }

        /// <summary>The nearest ScrollViewer between an element and the page,
        /// never one belonging to the page's own chrome.</summary>
        private static ScrollViewer ScrollParentBelow(DependencyObject start,
                                                      DependencyObject limit)
        {
            var node = start;
            while (node != null && !ReferenceEquals(node, limit))
            {
                var viewer = node as ScrollViewer;
                if (viewer != null)
                {
                    return viewer;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        // -- the card that follows the pointer while dragging a list row ---

        /// <summary>A named ghost is drawn under the pointer while an account
        /// or a server is pulled out of the side column.  The system's own
        /// drag image is a faint grey rectangle; this one says what is being
        /// carried so the drop is never a guess.</summary>
        private void ShowDragGhost(FrameworkElement source, string title,
                                   string subtitle)
        {
            HideDragGhost();
            try
            {
                var layer = AdornerLayer.GetAdornerLayer(Viewport);
                if (layer == null || source == null)
                {
                    return;
                }
                _dragGhost = new DragGhostAdorner(Viewport, title, subtitle);
                _dragGhostLayer = layer;
                _dragGhostSource = source;
                layer.Add(_dragGhost);
                source.GiveFeedback += OnDragGhostFeedback;
                _dragGhost.Move(Mouse.GetPosition(Viewport));
            }
            catch (Exception)
            {
                HideDragGhost();
            }
        }

        private void OnDragGhostFeedback(object sender, GiveFeedbackEventArgs e)
        {
            e.UseDefaultCursors = false;
            if (_dragGhost != null)
            {
                _dragGhost.Move(Mouse.GetPosition(Viewport));
            }
        }

        private void HideDragGhost()
        {
            if (_dragGhostSource != null)
            {
                _dragGhostSource.GiveFeedback -= OnDragGhostFeedback;
            }
            if (_dragGhostLayer != null && _dragGhost != null)
            {
                try
                {
                    _dragGhostLayer.Remove(_dragGhost);
                }
                catch (Exception)
                {
                    // The layer may already be gone with its window.
                }
            }
            _dragGhost = null;
            _dragGhostLayer = null;
            _dragGhostSource = null;
        }

        /// <summary>The ghost itself: a small rounded card with a name and a
        /// hint, drawn in screen space so it does not shrink with the map.</summary>
        private sealed class DragGhostAdorner : Adorner
        {
            private readonly string _title;
            private readonly string _subtitle;
            private readonly Brush _bg = Theme.Brush("Bg1");
            private readonly Brush _line = Theme.Brush("Line2");
            private readonly Brush _ink = Theme.Brush("Text");
            private readonly Brush _cap = Theme.Brush("Text3");
            private readonly Brush _accent = RowSync.Accent;
            private Point _point;

            public DragGhostAdorner(UIElement adorned, string title, string subtitle)
                : base(adorned)
            {
                _title = string.IsNullOrEmpty(title) ? "Drag" : title;
                _subtitle = subtitle ?? "";
                IsHitTestVisible = false;
            }

            public void Move(Point point)
            {
                _point = point;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext dc)
            {
                base.OnRender(dc);
                var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var title = new FormattedText(
                    _title, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), 12.0, _ink, dpi);
                var caption = new FormattedText(
                    _subtitle, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), 10.5, _cap, dpi);
                title.MaxTextWidth = 240;
                var width = Math.Max(180.0,
                    Math.Max(title.Width, caption.Width) + 42.0);
                const double height = 46.0;

                var limit = AdornedElement.RenderSize;
                var x = Math.Min(_point.X + 16.0, limit.Width - width - 8.0);
                var y = Math.Min(_point.Y + 18.0, limit.Height - height - 8.0);
                x = Math.Max(8.0, x);
                y = Math.Max(8.0, y);
                var rect = new Rect(x, y, width, height);

                dc.PushOpacity(0.96);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(80, 0, 0, 0)),
                    null, new Rect(rect.X + 2, rect.Y + 3, rect.Width, rect.Height),
                    9, 9);
                dc.DrawRoundedRectangle(_bg, new Pen(_line, 1), rect, 9, 9);
                dc.DrawRoundedRectangle(_accent, null,
                    new Rect(rect.X + 8, rect.Y + 9, 3, rect.Height - 18), 2, 2);
                dc.DrawText(title, new Point(rect.X + 19, rect.Y + 7));
                dc.DrawText(caption, new Point(rect.X + 19, rect.Y + 26));
                dc.Pop();
            }
        }

        private void OnPickerMouseDown(object sender, MouseButtonEventArgs e)
        {
            _sourceAccountId = "";
            if (FindButton(e.OriginalSource as DependencyObject) != null)
            {
                return;
            }
            var row = RowUnder(e.OriginalSource as DependencyObject);
            if (row == null)
            {
                return;
            }
            _sourceAccountId = row.Id;
            _sourceAccountName = row.Name;
            _sourceDragStart = e.GetPosition(this);
        }

        private void OnPickerMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed ||
                _sourceAccountId.Length == 0)
            {
                return;
            }
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - _sourceDragStart.X) < 8.0 &&
                Math.Abs(now.Y - _sourceDragStart.Y) < 8.0)
            {
                return;
            }
            var id = _sourceAccountId;
            var name = _sourceAccountName;
            _sourceAccountId = "";
            ShowDragGhost(Picker, name, "account · drop on the map");
            try
            {
                DragDrop.DoDragDrop(Picker, new DataObject(AccountFormat, id),
                                    DragDropEffects.Copy);
            }
            catch (Exception)
            {
                // A drag that the shell cancels is not an error.
            }
            finally
            {
                HideDragGhost();
            }
        }

        private void OnServerMouseDown(object sender, MouseButtonEventArgs e)
        {
            _sourceServerId = "";
            if (FindButton(e.OriginalSource as DependencyObject) != null)
            {
                return;
            }
            var item = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
            var row = item == null ? null : item.DataContext as GuildTileRow;
            if (row == null)
            {
                return;
            }
            _sourceServerId = row.Id;
            _sourceServerName = row.Name;
            _sourceDragStart = e.GetPosition(this);
        }

        private void OnServerMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed ||
                _sourceServerId.Length == 0)
            {
                return;
            }
            var now = e.GetPosition(this);
            if (Math.Abs(now.X - _sourceDragStart.X) < 8.0 &&
                Math.Abs(now.Y - _sourceDragStart.Y) < 8.0)
            {
                return;
            }
            var id = _sourceServerId;
            var name = _sourceServerName;
            _sourceServerId = "";
            ShowDragGhost(ServerList, name, "server · drop on the map");
            try
            {
                DragDrop.DoDragDrop(ServerList, new DataObject(ServerFormat, id),
                                    DragDropEffects.Copy);
            }
            catch (Exception)
            {
            }
            finally
            {
                HideDragGhost();
            }
        }

        private static AccountRow RowUnder(DependencyObject source)
        {
            var item = FindAncestor<ListBoxItem>(source);
            return item == null ? null : item.DataContext as AccountRow;
        }

        private void OnViewportDragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(AccountFormat) ||
                        e.Data.GetDataPresent(ServerFormat)
                ? DragDropEffects.Copy
                : DragDropEffects.None;
            e.Handled = true;
        }

        private async void OnViewportDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(AccountFormat))
            {
                var id = e.Data.GetData(AccountFormat) as string;
                var account = _state == null ? null : _state.FindAccount(id);
                if (account != null)
                {
                    var existing = _nodes.FirstOrDefault(node =>
                        node.Kind == "account" && node.AccountId == id);
                    if (existing != null)
                    {
                        SelectOnly(existing);
                    }
                    else
                    {
                        var point = e.GetPosition(Board);
                        AddAccountNode(account, point.X - 126.0, point.Y - 40.0);
                        SelectOnly(_nodes[_nodes.Count - 1]);
                        RebuildPreview();
                    }
                }
                e.Handled = true;
                return;
            }

            if (e.Data.GetDataPresent(ServerFormat))
            {
                var id = e.Data.GetData(ServerFormat) as string;
                var row = FindServerRow(id);
                if (row != null)
                {
                    var existing = _nodes.FirstOrDefault(node =>
                        node.Kind == "server" && node.GuildId == id);
                    if (existing != null)
                    {
                        SelectOnly(existing);
                    }
                    else
                    {
                        var point = e.GetPosition(Board);
                        var node = AddServerNode(row, point.X - 150.0, point.Y - 40.0);
                        SelectOnly(node);
                        await LoadChannels(node);
                        RebuildPreview();
                    }
                }
                e.Handled = true;
            }
        }

        // -- small tree helpers ------------------------------------------

        private static T FindAncestor<T>(DependencyObject node) where T : DependencyObject
        {
            while (node != null)
            {
                var found = node as T;
                if (found != null)
                {
                    return found;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        private static T FindTagged<T>(DependencyObject node) where T : class
        {
            while (node != null)
            {
                var element = node as FrameworkElement;
                if (element != null && element.Tag is T)
                {
                    return (T)element.Tag;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        private static ButtonBase FindButton(DependencyObject node)
        {
            while (node != null)
            {
                var button = node as ButtonBase;
                if (button != null)
                {
                    return button;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        private bool IsInsideBoard(DependencyObject source)
        {
            var node = source;
            while (node != null)
            {
                if (ReferenceEquals(node, Board))
                {
                    return true;
                }
                if (node is ButtonBase || node is TextBoxBase || node is ScrollBar)
                {
                    return false;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return false;
        }
    }
}
