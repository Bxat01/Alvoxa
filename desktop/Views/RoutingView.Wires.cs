using System;
using System.Collections.Generic;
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
    /// Wires: the live line that follows the mouse, the drawn routes, the
    /// draggable bend point, and the menu that changes a line's shape.
    /// </summary>
    public partial class RoutingView
    {
        private BlueprintWire _handleWire;
        private int _handleIndex = -1;
        private RouteSnapshot _handleSnapshot;
        private BlueprintChannel _snapChannel;
        private Border _snapPill;

        // -- starting and finishing a wire -------------------------------

        private void OnOutputPort(object sender, MouseButtonEventArgs e)
        {
            var node = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintNode;
            if (node == null || e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            if (ReferenceEquals(_wireFrom, node))
            {
                CancelWire();
                e.Handled = true;
                return;
            }

            _wireFrom = node;
            _wireDragging = true;
            _wireCursor = e.GetPosition(Board);
            SetSnapChannel(null);
            EnsureLiveWire();
            UpdateLiveWire();
            PaintPorts();
            UpdateHint();
            Viewport.CaptureMouse();
            e.Handled = true;
        }

        private void OnInputPort(object sender, MouseButtonEventArgs e)
        {
            var channel = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintChannel;
            if (channel == null || e.ChangedButton != MouseButton.Left)
            {
                return;
            }
            if (_wireDragging)
            {
                return;
            }

            if (_wireFrom == null)
            {
                Ui.Tell("Drag an account's out dot here, or click the out dot first.", true);
                e.Handled = true;
                return;
            }

            var account = _state == null ? null : _state.FindAccount(_wireFrom.AccountId);
            if (account == null)
            {
                Ui.Tell("That account is no longer available.", true);
                _wireFrom = null;
                PaintPorts();
                UpdateHint();
                e.Handled = true;
                return;
            }

            if (!account.Guilds.Any(guild => guild.Id == channel.GuildId))
            {
                Ui.Tell(account.Name + " is not in that server, so it cannot be wired to its channels.", true);
                e.Handled = true;
                return;
            }

            AddWire(_wireFrom, channel, false);
            _wireFrom = null;
            PaintPorts();
            UpdateHint();
            e.Handled = true;
        }

        private void CancelWire()
        {
            _wireDragging = false;
            _wireFrom = null;
            RemoveLiveWire();
            if (Viewport.IsMouseCaptured)
            {
                Viewport.ReleaseMouseCapture();
            }
            PaintPorts();
            UpdateHint();
        }

        private void EnsureLiveWire()
        {
            if (_liveWire != null)
            {
                return;
            }
            _liveWire = new ShapePath
            {
                Stroke = RowSync.Busy,
                StrokeThickness = 2.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Fill = null,
                IsHitTestVisible = false
            };
            // The live wire goes on the overlay, above every card: it used to
            // live in the wire layer, which is *under* the cards, so the line
            // vanished the moment the pointer crossed a speaker or a server
            // and the drag looked dead even though it was working.
            OverlayLayer.Children.Add(_liveWire);
        }

        private void UpdateLiveWire()
        {
            if (_liveWire == null || _wireFrom == null)
            {
                return;
            }
            var start = CenterOf(_wireFrom.OutputPort, Board);
            if (double.IsNaN(start.X))
            {
                return;
            }

            // Magnetic snapping: as the line gets close to a channel's in
            // dot, it latches onto that dot so the drop is never a few pixels
            // off.  The dot grows a bright ring while it is the target.
            var snap = FindSnapChannel(_wireCursor);
            SetSnapChannel(snap);
            var end = _wireCursor;
            if (snap != null)
            {
                var center = CenterOf(snap.InputPort, Board);
                if (!double.IsNaN(center.X))
                {
                    end = center;
                }
            }

            var dx = Math.Max(50.0, Math.Abs(end.X - start.X) * 0.45);
            var figure = new PathFigure { StartPoint = start };
            figure.Segments.Add(new BezierSegment(
                new Point(start.X + dx, start.Y),
                new Point(end.X - dx, end.Y),
                end,
                true));
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            _liveWire.Data = geometry;
        }

        private BlueprintChannel FindSnapChannel(Point boardPoint)
        {
            if (SnapWiresBox == null || SnapWiresBox.IsChecked != true ||
                _wireFrom == null)
            {
                return null;
            }
            var account = _state == null ? null : _state.FindAccount(_wireFrom.AccountId);
            var allowed = account == null
                ? null
                : new HashSet<string>(account.Guilds.Select(guild => guild.Id));
            // The radius is in screen pixels, so it feels the same at every
            // zoom level.
            var reach = 42.0 / Math.Max(_zoom, MinZoom);
            BlueprintChannel best = null;
            var bestDistance = reach;
            foreach (var server in _nodes.Where(node => node.Kind == "server"))
            {
                if (allowed != null && !allowed.Contains(server.GuildId))
                {
                    continue;
                }
                foreach (var channel in server.Channels)
                {
                    if (channel.InputPort == null)
                    {
                        continue;
                    }
                    if (_wireFrom.Wires.Any(wire => wire.To != null &&
                            wire.To.GuildId == channel.GuildId &&
                            wire.To.ChannelId == channel.ChannelId))
                    {
                        continue;
                    }
                    var center = CenterOf(channel.InputPort, Board);
                    if (double.IsNaN(center.X))
                    {
                        continue;
                    }
                    var dx = center.X - boardPoint.X;
                    var dy = center.Y - boardPoint.Y;
                    var distance = Math.Sqrt(dx * dx + dy * dy);
                    // Hovering anywhere on the channel row is close enough;
                    // the line jumps to that row's dot even if the cursor is
                    // a little off the dot itself.
                    if (channel.Row != null && channel.Row.IsVisible &&
                        channel.Row.ActualWidth > 0 && channel.Row.ActualHeight > 0)
                    {
                        var origin = channel.Row.TranslatePoint(new Point(0, 0), Board);
                        if (new Rect(origin.X, origin.Y,
                                channel.Row.ActualWidth,
                                channel.Row.ActualHeight).Contains(boardPoint))
                        {
                            distance = 0.0;
                        }
                    }
                    if (distance < bestDistance)
                    {
                        best = channel;
                        bestDistance = distance;
                    }
                }
            }
            return best;
        }

        private void SetSnapChannel(BlueprintChannel channel)
        {
            if (ReferenceEquals(channel, _snapChannel))
            {
                return;
            }
            if (_snapChannel != null && _snapChannel.InputPort != null)
            {
                _snapChannel.InputPort.Stroke = Bg("Bg1");
                _snapChannel.InputPort.StrokeThickness = 2.0;
            }
            _snapChannel = channel;
            if (_snapChannel != null && _snapChannel.InputPort != null)
            {
                _snapChannel.InputPort.Stroke = RowSync.Busy;
                _snapChannel.InputPort.StrokeThickness = 3.4;
                ShowSnapPill(_snapChannel);
                if (_liveWire != null)
                {
                    _liveWire.Stroke = RowSync.Accent;
                    _liveWire.StrokeThickness = 3.0;
                    _liveWire.StrokeDashArray = new DoubleCollection();
                }
            }
            else
            {
                HideSnapPill();
                if (_liveWire != null)
                {
                    _liveWire.Stroke = RowSync.Busy;
                    _liveWire.StrokeThickness = 2.2;
                    _liveWire.StrokeDashArray = new DoubleCollection { 4, 3 };
                }
            }
        }

        private void ShowSnapPill(BlueprintChannel channel)
        {
            var center = CenterOf(channel.InputPort, Board);
            if (double.IsNaN(center.X))
            {
                return;
            }
            if (_snapPill == null)
            {
                _snapPill = new Border
                {
                    Background = Bg("Bg1"),
                    BorderBrush = RowSync.Accent,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(8, 3, 8, 3),
                    IsHitTestVisible = false,
                    Child = new TextBlock
                    {
                        Text = "Release to connect",
                        FontSize = 10.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = RowSync.Accent
                    }
                };
                OverlayLayer.Children.Add(_snapPill);
            }
            _snapPill.Visibility = Visibility.Visible;
            _snapPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(_snapPill, Math.Max(0.0,
                center.X - _snapPill.DesiredSize.Width - 18.0));
            Canvas.SetTop(_snapPill, center.Y - 12.0);
        }

        private void HideSnapPill()
        {
            if (_snapPill != null)
            {
                _snapPill.Visibility = Visibility.Collapsed;
            }
        }

        private void RemoveLiveWire()
        {
            SetSnapChannel(null);
            if (_liveWire == null)
            {
                return;
            }
            OverlayLayer.Children.Remove(_liveWire);
            _liveWire = null;
        }

        private BlueprintChannel ChannelUnder(Point viewportPoint)
        {
            var hit = Viewport.InputHitTest(viewportPoint) as DependencyObject;
            return hit == null ? null : FindTagged<BlueprintChannel>(hit);
        }

        // -- creating and removing wires ---------------------------------

        private bool AddWire(BlueprintNode from, BlueprintChannel channel, bool silent = false)
        {
            if (from == null || channel == null)
            {
                return false;
            }
            if (channel.InputPort == null)
            {
                if (!silent)
                {
                    Ui.Tell("That channel is hidden by the joinable filter. " +
                            "Untick it, or pick a channel that is shown.", true);
                }
                return false;
            }
            if (from.Wires.Count >= 32)
            {
                if (!silent)
                {
                    Ui.Tell("A route can hold at most 32 channels.", true);
                }
                return false;
            }
            if (from.Wires.Any(one => one.To != null &&
                                      one.To.GuildId == channel.GuildId &&
                                      one.To.ChannelId == channel.ChannelId))
            {
                if (!silent)
                {
                    Ui.Tell("That channel is already on this account's route.", true);
                }
                return false;
            }

            PushUndo();
            var wire = new BlueprintWire
            {
                From = from,
                To = channel,
                Order = from.Wires.Count + 1,
                Style = "curve"
            };

            wire.Line = new ShapePath
            {
                Stroke = RowSync.Accent,
                StrokeThickness = 2.2,
                Fill = null,
                Opacity = 0.9,
                IsHitTestVisible = false,
                Tag = wire
            };

            wire.Hit = new ShapePath
            {
                Stroke = Brushes.Transparent,
                StrokeThickness = 14,
                Fill = null,
                Tag = wire,
                Cursor = Cursors.Hand,
                ToolTip = "Click to select. Double-click to add a bend point. " +
                          "Right-click to change the shape or remove."
            };
            wire.Hit.MouseLeftButtonDown += OnWireClick;

            BuildWireMenu(wire);
            WireLayer.Children.Add(wire.Line);
            WireLayer.Children.Add(wire.Hit);
            SyncHandles(wire);
            from.Wires.Add(wire);

            UpdateOrderBadges();
            RedrawWires();
            RebuildPreview();
            if (!silent)
            {
                Ui.Tell("Wired " + (channel.ChannelName.Length > 0
                    ? channel.ChannelName
                    : channel.ChannelId) + " as step " + wire.Order + ".");
            }
            return true;
        }

        private void RemoveWire(BlueprintWire wire)
        {
            if (wire == null)
            {
                return;
            }
            PushUndo();
            RemoveWireCore(wire);
            UpdateOrderBadges();
            RedrawWires();
            RebuildPreview();
            UpdateHint();
        }

        private void RemoveWireCore(BlueprintWire wire)
        {
            if (wire == null)
            {
                return;
            }
            if (wire.Line != null)
            {
                WireLayer.Children.Remove(wire.Line);
            }
            if (wire.Hit != null)
            {
                WireLayer.Children.Remove(wire.Hit);
            }
            if (wire.Handles != null)
            {
                foreach (var handle in wire.Handles.ToList())
                {
                    WireLayer.Children.Remove(handle);
                }
                wire.Handles.Clear();
            }
            if (wire.Handle != null)
            {
                WireLayer.Children.Remove(wire.Handle);
                wire.Handle = null;
            }
            if (wire.From != null)
            {
                wire.From.Wires.Remove(wire);
                for (var i = 0; i < wire.From.Wires.Count; i++)
                {
                    wire.From.Wires[i].Order = i + 1;
                }
            }
            if (ReferenceEquals(_selectedWire, wire))
            {
                _selectedWire = null;
            }
            _selectedWires.Remove(wire);
            if (_selectedWire == null && _selectedWires.Count > 0)
            {
                _selectedWire = _selectedWires[_selectedWires.Count - 1];
            }
        }

        private void RemoveSelectedWires()
        {
            var wires = _selectedWires.ToList();
            if (wires.Count == 0)
            {
                return;
            }
            PushUndo();
            foreach (var wire in wires)
            {
                RemoveWireCore(wire);
            }
            _selectedWires.Clear();
            _selectedWire = null;
            UpdateOrderBadges();
            RedrawWires();
            RebuildPreview();
            UpdateHint();
        }

        private void RemoveAllWires()
        {
            PushUndo();
            RemoveLiveWire();
            foreach (var node in _nodes)
            {
                node.Wires.Clear();
            }
            WireLayer.Children.Clear();
            _liveWire = null;
            _selectedWire = null;
            _selectedWires.Clear();
            _wireFrom = null;
            _wireDragging = false;
            PaintPorts();
            UpdateOrderBadges();
            UpdateHint();
            RebuildPreview();
        }

        private void OnClearWires(object sender, RoutedEventArgs e)
        {
            var count = _nodes.Sum(node => node.Wires.Count);
            if (count == 0)
            {
                Ui.Tell("There are no wires to clear.");
                return;
            }
            if (!Ui.Ask("Clear every wire?",
                        "The " + count + " wire(s) are removed. The cards stay where they are.",
                        "Clear wires", "Keep"))
            {
                return;
            }

            RemoveAllWires();
            Ui.Tell("Every wire was cleared.");
        }

        // -- selecting and editing a wire --------------------------------

        private void OnWireClick(object sender, MouseButtonEventArgs e)
        {
            var wire = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as BlueprintWire;
            if (wire == null)
            {
                return;
            }
            if (e.ClickCount >= 2)
            {
                // Double-click adds a bend point.  It used to delete the wire,
                // which is how wires disappeared "by accident" while shaping
                // one; removing is still on the right-click menu and Delete.
                PushUndo();
                wire.Bends.Add(e.GetPosition(Board));
                SyncHandles(wire);
                SelectWire(wire);
                DrawWire(wire);
                Ui.Tell("Bend point added. Drag it to shape the line; " +
                        "right-click the point to remove it.");
            }
            else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            {
                // Ctrl+click on the line drops another bend point exactly
                // where the pointer is, so a route can snake around cards.
                PushUndo();
                wire.Bends.Add(e.GetPosition(Board));
                SyncHandles(wire);
                SelectWire(wire);
                DrawWire(wire);
                Ui.Tell("Added a bend point. Drag it to shape the line.");
            }
            else
            {
                SelectWire(wire, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            }
            e.Handled = true;
        }

        private void SelectWire(BlueprintWire wire, bool extend = false)
        {
            if (wire == null)
            {
                _selectedWires.Clear();
                _selectedWire = null;
            }
            else if (extend)
            {
                if (_selectedWires.Remove(wire))
                {
                    if (ReferenceEquals(_selectedWire, wire))
                    {
                        _selectedWire = _selectedWires.Count > 0
                            ? _selectedWires[_selectedWires.Count - 1]
                            : null;
                    }
                }
                else
                {
                    _selectedWires.Add(wire);
                    _selectedWire = wire;
                }
            }
            else
            {
                _selectedWires.Clear();
                _selectedWires.Add(wire);
                _selectedWire = wire;
            }

            if (wire != null && _selection.Count > 0)
            {
                _selection.Clear();
                _selected = null;
                PaintSelection();
                UpdateOrderBadges();
            }
            foreach (var node in _nodes)
            {
                foreach (var one in node.Wires)
                {
                    PaintWire(one);
                }
            }
            UpdateHint();
        }

        private void PaintWire(BlueprintWire wire)
        {
            if (wire == null || wire.Line == null)
            {
                return;
            }
            var chosen = _selectedWires.Contains(wire);
            wire.Line.Stroke = chosen ? RowSync.Busy : RowSync.Accent;
            wire.Line.StrokeThickness = chosen ? 3.2 : 2.2;
            var show = ReferenceEquals(wire, _selectedWire) &&
                       wire.Style != "straight" &&
                       wire.Line.Visibility == Visibility.Visible;
            foreach (var handle in wire.Handles)
            {
                handle.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void BuildWireMenu(BlueprintWire wire)
        {
            if (wire == null || wire.Hit == null)
            {
                return;
            }

            var menu = new ContextMenu();
            var remove = new MenuItem { Header = "Remove this wire" };
            remove.Click += delegate
            {
                RemoveWire(wire);
                Ui.Tell("Wire removed.");
            };
            menu.Items.Add(remove);
            menu.Items.Add(new Separator());

            var curve = new MenuItem { Header = "Curve (default)", IsCheckable = true };
            curve.Click += delegate { SetWireStyle(wire, "curve"); };
            var straight = new MenuItem { Header = "Straight line", IsCheckable = true };
            straight.Click += delegate { SetWireStyle(wire, "straight"); };
            var elbow = new MenuItem { Header = "Elbow (right angles)", IsCheckable = true };
            elbow.Click += delegate { SetWireStyle(wire, "elbow"); };
            menu.Items.Add(curve);
            menu.Items.Add(straight);
            menu.Items.Add(elbow);
            menu.Items.Add(new Separator());

            var addPoint = new MenuItem { Header = "Add a bend point" };
            addPoint.Click += delegate
            {
                var start = CenterOf(wire.From == null ? null : wire.From.OutputPort, Board);
                var end = CenterOf(wire.To == null ? null : wire.To.InputPort, Board);
                if (double.IsNaN(start.X) || double.IsNaN(end.X))
                {
                    return;
                }
                PushUndo();
                wire.Bends.Add(CurveMidpoint(start, end, wire.BendX, wire.BendY));
                SyncHandles(wire);
                SelectWire(wire);
                DrawWire(wire);
            };
            menu.Items.Add(addPoint);

            var reset = new MenuItem { Header = "Reset the bend" };
            reset.Click += delegate
            {
                if (wire.Bends.Count == 0 && wire.BendX == 0 && wire.BendY == 0)
                {
                    return;
                }
                PushUndo();
                wire.Bends.Clear();
                wire.BendX = 0;
                wire.BendY = 0;
                SyncHandles(wire);
                DrawWire(wire);
            };
            menu.Items.Add(reset);

            menu.Opened += delegate
            {
                curve.IsChecked = wire.Style == "curve";
                straight.IsChecked = wire.Style == "straight";
                elbow.IsChecked = wire.Style == "elbow";
            };
            wire.Hit.ContextMenu = menu;
        }

        private void SetWireStyle(BlueprintWire wire, string style)
        {
            if (wire == null)
            {
                return;
            }
            PushUndo();
            wire.Style = style;
            if (style == "straight")
            {
                wire.BendX = 0;
                wire.BendY = 0;
                wire.Bends.Clear();
                SyncHandles(wire);
            }
            DrawWire(wire);
            PaintWire(wire);
        }

        /// <summary>One draggable circle per bend point, plus the natural
        /// middle handle when the line has none yet.  Handles are created on
        /// demand and reused, so adding a point never rebuilds the line.</summary>
        private void SyncHandles(BlueprintWire wire)
        {
            if (wire == null)
            {
                return;
            }
            var wanted = wire.Style == "straight"
                ? 0
                : Math.Max(1, wire.Bends.Count);
            while (wire.Handles.Count > wanted)
            {
                var extra = wire.Handles[wire.Handles.Count - 1];
                wire.Handles.RemoveAt(wire.Handles.Count - 1);
                WireLayer.Children.Remove(extra);
            }
            while (wire.Handles.Count < wanted)
            {
                var handle = new Ellipse
                {
                    Width = 14,
                    Height = 14,
                    Fill = Bg("Bg1"),
                    Stroke = RowSync.Busy,
                    StrokeThickness = 2,
                    Cursor = Cursors.SizeAll,
                    Visibility = Visibility.Collapsed,
                    ToolTip = "Drag to bend. Right-click to remove this point."
                };
                handle.MouseLeftButtonDown += OnHandleDown;
                handle.MouseMove += OnHandleMove;
                handle.MouseLeftButtonUp += OnHandleUp;
                handle.MouseRightButtonDown += OnHandleRemove;
                wire.Handles.Add(handle);
                WireLayer.Children.Add(handle);
            }
            for (var i = 0; i < wire.Handles.Count; i++)
            {
                wire.Handles[i].Tag = new WireHandleRef { Wire = wire, Index = i };
            }
            wire.Handle = wire.Handles.Count > 0 ? wire.Handles[0] : null;
        }

        private void OnHandleDown(object sender, MouseButtonEventArgs e)
        {
            var reference = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as WireHandleRef;
            if (reference == null || reference.Wire == null)
            {
                return;
            }
            _handleWire = reference.Wire;
            _handleIndex = reference.Index;
            _handleSnapshot = CaptureSnapshot();
            (sender as FrameworkElement).CaptureMouse();
            e.Handled = true;
        }

        private void OnHandleMove(object sender, MouseEventArgs e)
        {
            if (_handleWire == null || e.LeftButton != MouseButtonState.Pressed)
            {
                return;
            }
            var wire = _handleWire;
            var point = e.GetPosition(Board);
            if (_handleIndex < wire.Bends.Count)
            {
                wire.Bends[_handleIndex] = point;
            }
            else
            {
                // The natural middle handle: the first drag turns it into a
                // real bend point and the next one can be added with Ctrl.
                wire.Bends.Add(point);
                _handleIndex = wire.Bends.Count - 1;
                SyncHandles(wire);
            }
            DrawWire(wire);
            e.Handled = true;
        }

        private void OnHandleUp(object sender, MouseButtonEventArgs e)
        {
            var element = sender as FrameworkElement;
            if (element != null && element.IsMouseCaptured)
            {
                element.ReleaseMouseCapture();
            }
            if (_handleSnapshot != null)
            {
                PushUndo(_handleSnapshot);
                _handleSnapshot = null;
            }
            _handleWire = null;
            _handleIndex = -1;
            e.Handled = true;
        }

        private void OnHandleRemove(object sender, MouseButtonEventArgs e)
        {
            var reference = (sender as FrameworkElement) == null
                ? null
                : (sender as FrameworkElement).Tag as WireHandleRef;
            if (reference == null || reference.Wire == null)
            {
                return;
            }
            var wire = reference.Wire;
            if (reference.Index < wire.Bends.Count)
            {
                PushUndo();
                wire.Bends.RemoveAt(reference.Index);
                SyncHandles(wire);
                DrawWire(wire);
                Ui.Tell("Bend point removed.");
            }
            e.Handled = true;
        }

        // -- drawing -----------------------------------------------------

        private void RedrawWires()
        {
            if (Board == null || WireLayer == null)
            {
                return;
            }
            foreach (var node in _nodes)
            {
                foreach (var wire in node.Wires)
                {
                    DrawWire(wire);
                }
            }
            // The logic-box membership lines move with the cards, so they are
            // repainted on every wire redraw.
            RedrawBoxLinks();
        }

        private void DrawWire(BlueprintWire wire)
        {
            if (wire == null || wire.Line == null)
            {
                return;
            }
            var start = CenterOf(wire.From == null ? null : wire.From.OutputPort, Board);
            var end = CenterOf(wire.To == null ? null : wire.To.InputPort, Board);
            if (double.IsNaN(start.X) || double.IsNaN(end.X))
            {
                // A channel panel that is being rebuilt briefly has ports
                // with no size yet.  Keep the last good geometry instead of
                // making a healthy wire blink out; it is redrawn as soon as
                // the new ports are measured.
                if (wire.Line.Data != null)
                {
                    return;
                }
                wire.Line.Visibility = Visibility.Collapsed;
                if (wire.Hit != null)
                {
                    wire.Hit.Visibility = Visibility.Collapsed;
                }
                if (wire.Handles != null)
                {
                    foreach (var handle in wire.Handles)
                    {
                        handle.Visibility = Visibility.Collapsed;
                    }
                }
                return;
            }

            wire.Line.Visibility = Visibility.Visible;
            if (wire.Hit != null)
            {
                wire.Hit.Visibility = Visibility.Visible;
            }

            var geometry = BuildWireGeometry(wire, start, end);
            wire.Line.Data = geometry;
            if (wire.Hit != null)
            {
                // A 14 px stroke is easy to click at 100%, but at 20% zoom the
                // same line is under two pixels wide on screen and misses every
                // click.  Keep the *screen* target the same at any zoom.
                wire.Hit.StrokeThickness = Math.Max(
                    10.0, 18.0 / Math.Max(_zoom, 0.1));
                wire.Hit.Data = geometry;
            }
            PositionHandle(wire, start, end);
            PaintWire(wire);
        }

        private static Geometry BuildWireGeometry(BlueprintWire wire, Point start, Point end)
        {
            var figure = new PathFigure { StartPoint = start };
            if (wire.Style == "straight")
            {
                figure.Segments.Add(new LineSegment(end, true));
            }
            else if (wire.Bends.Count > 0)
            {
                // A smooth Catmull-Rom through every bend point: the line
                // passes exactly through each circle, so dragging one point
                // moves that part of the wire and nothing else.
                var points = new List<Point> { start };
                points.AddRange(wire.Bends);
                points.Add(end);
                for (var i = 0; i < points.Count - 1; i++)
                {
                    var p0 = i == 0 ? points[0] : points[i - 1];
                    var p1 = points[i];
                    var p2 = points[i + 1];
                    var p3 = i + 2 < points.Count ? points[i + 2] : points[i + 1];
                    var c1 = new Point(p1.X + (p2.X - p0.X) / 6.0,
                                       p1.Y + (p2.Y - p0.Y) / 6.0);
                    var c2 = new Point(p2.X - (p3.X - p1.X) / 6.0,
                                       p2.Y - (p3.Y - p1.Y) / 6.0);
                    figure.Segments.Add(new BezierSegment(c1, c2, p2, true));
                }
            }
            else if (wire.Style == "elbow")
            {
                var midX = (start.X + end.X) / 2.0 + wire.BendX;
                figure.Segments.Add(new LineSegment(new Point(midX, start.Y), true));
                figure.Segments.Add(new LineSegment(new Point(midX, end.Y), true));
                figure.Segments.Add(new LineSegment(end, true));
            }
            else
            {
                var dx = Math.Max(50.0, Math.Abs(end.X - start.X) * 0.45);
                figure.Segments.Add(new BezierSegment(
                    new Point(start.X + dx + wire.BendX, start.Y + wire.BendY),
                    new Point(end.X - dx + wire.BendX, end.Y + wire.BendY),
                    end,
                    true));
            }
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            return geometry;
        }

        private static Point CurveMidpoint(Point start, Point end,
                                           double bendX, double bendY)
        {
            var dx = Math.Max(50.0, Math.Abs(end.X - start.X) * 0.45);
            var c1 = new Point(start.X + dx + bendX, start.Y + bendY);
            var c2 = new Point(end.X - dx + bendX, end.Y + bendY);
            return new Point(
                0.125 * start.X + 0.375 * c1.X + 0.375 * c2.X + 0.125 * end.X,
                0.125 * start.Y + 0.375 * c1.Y + 0.375 * c2.Y + 0.125 * end.Y);
        }

        private void PositionHandle(BlueprintWire wire, Point start, Point end)
        {
            if (wire.Handles == null || wire.Handles.Count == 0)
            {
                return;
            }
            Point middle;
            if (wire.Style == "elbow" && wire.Bends.Count == 0)
            {
                middle = new Point((start.X + end.X) / 2.0 + wire.BendX,
                                   (start.Y + end.Y) / 2.0);
            }
            else
            {
                middle = CurveMidpoint(start, end, wire.BendX, wire.BendY);
            }
            // Bends shrink with the map, just like the cards do.  Growing the
            // circle in board units keeps it about 14 px on screen, so a
            // zoomed-out wire can still be grabbed.
            var size = Math.Max(14.0, 14.0 / Math.Max(_zoom, 0.15));
            for (var i = 0; i < wire.Handles.Count; i++)
            {
                var handle = wire.Handles[i];
                handle.Width = size;
                handle.Height = size;
                var point = i < wire.Bends.Count ? wire.Bends[i] : middle;
                Canvas.SetLeft(handle, point.X - size / 2.0);
                Canvas.SetTop(handle, point.Y - handle.Height / 2.0);
            }
        }

        private static Point CenterOf(FrameworkElement element, Visual ancestor)
        {
            if (element == null || ancestor == null || element.ActualWidth <= 0.0)
            {
                return new Point(double.NaN, double.NaN);
            }
            try
            {
                return element.TransformToAncestor(ancestor).Transform(
                    new Point(element.ActualWidth / 2.0, element.ActualHeight / 2.0));
            }
            catch (InvalidOperationException)
            {
                return new Point(double.NaN, double.NaN);
            }
        }

        // -- ports and order badges --------------------------------------

        private void PaintPorts()
        {
            foreach (var node in _nodes)
            {
                if (node.OutputPort == null)
                {
                    continue;
                }
                var from = ReferenceEquals(node, _wireFrom);
                node.OutputPort.Stroke = from ? RowSync.Busy : RowSync.Accent;
                if (node.OutputDot != null)
                {
                    node.OutputDot.Fill = from ? RowSync.Busy : RowSync.Accent;
                }
                foreach (var channel in node.Channels)
                {
                    if (channel.InputPort == null)
                    {
                        continue;
                    }
                    channel.InputPort.Fill = _wireFrom == null
                        ? RowSync.Accent
                        : RowSync.Busy;
                }
            }
        }

        private void UpdateOrderBadges()
        {
            foreach (var account in _nodes.Where(node => node.Kind == "account"))
            {
                if (account.RouteSummary == null)
                {
                    continue;
                }
                var steps = account.Wires
                    .Where(wire => wire.To != null)
                    .OrderBy(wire => wire.Order)
                    .Select(wire => "#" + (wire.To.ChannelName.Length > 0
                        ? wire.To.ChannelName
                        : wire.To.ChannelId))
                    .ToList();
                account.RouteSummary.Text = steps.Count == 0
                    ? "No channels wired yet. Drag the out dot to a channel's in dot."
                    : "Route: " + string.Join("  \u2192  ", steps.ToArray());
                account.RouteSummary.Foreground = steps.Count == 0
                    ? Ink("Text3")
                    : RowSync.Accent;
                RefreshCheck(account);
            }

            var account2 = _selected != null && _selected.Kind == "account"
                ? _selected
                : null;
            foreach (var server in _nodes.Where(node => node.Kind == "server"))
            {
                foreach (var channel in server.Channels)
                {
                    var order = 0;
                    if (account2 != null)
                    {
                        var wire = account2.Wires.FirstOrDefault(one =>
                            one.To != null &&
                            one.To.GuildId == channel.GuildId &&
                            one.To.ChannelId == channel.ChannelId);
                        if (wire != null)
                        {
                            order = wire.Order;
                        }
                    }
                    if (channel.OrderBadge != null)
                    {
                        channel.OrderBadge.Text = order > 0 ? order.ToString() : "";
                    }
                    if (channel.Row != null)
                    {
                        channel.Row.BorderBrush = order > 0
                            ? RowSync.Accent
                            : Ink("Line");
                        channel.Row.Background = order > 0
                            ? WiredFill
                            : Bg("Bg2");
                    }
                }
            }
        }
    }
}
