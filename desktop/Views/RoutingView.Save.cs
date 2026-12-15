using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace Alvoxa
{
    /// <summary>
    /// Saving, importing, history and autosave for the blueprint.
    ///
    /// A map is a JSON document: the cards with their positions and logic,
    /// then the wires by channel id.  Channels are re-read from Discord when
    /// a map is opened, so an old save still points at the right rooms even
    /// if they were renamed.
    /// </summary>
    public partial class RoutingView
    {
        private const string AutosaveName = "autosave.json";
        private string _routeFile = "";
        private bool _routeDirty;
        private bool _restoredAutosave;
        private DispatcherTimer _autosaveTimer;

        public static string RoutesFolder
        {
            get
            {
                var root = Environment.GetFolderPath(
                    Environment.SpecialFolder.ApplicationData);
                var folder = Path.Combine(root, "Alvoxa", "routes");
                Directory.CreateDirectory(folder);
                return folder;
            }
        }

        private static string AutosavePath
        {
            get { return Path.Combine(RoutesFolder, AutosaveName); }
        }

        private bool AutosaveEnabled
        {
            get { return UiSettings.Get("routing_autosave", "1") != "0"; }
        }

        private void StartRouteAutosave()
        {
            _autosaveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _autosaveTimer.Tick += delegate
            {
                if (_routeDirty && AutosaveEnabled)
                {
                    if (WriteRoute(AutosavePath, true))
                    {
                        _routeDirty = false;
                    }
                }
            };
            _autosaveTimer.Start();

            var application = Application.Current;
            if (application != null)
            {
                application.Exit += OnApplicationExit;
            }
        }

        private void OnApplicationExit(object sender, ExitEventArgs e)
        {
            if (_routeDirty && AutosaveEnabled &&
                WriteRoute(AutosavePath, true))
            {
                _routeDirty = false;
            }
        }

        private void MarkRouteDirty()
        {
            _routeDirty = true;
        }

        /// <summary>Load the last autosave once, after the accounts are known,
        /// so closing the app no longer loses the whole map.</summary>
        private void RestoreAutosaveIfNeeded()
        {
            if (_restoredAutosave || _nodes.Count > 0 || _state == null)
            {
                return;
            }
            if (_state.Accounts.Count == 0)
            {
                return;
            }
            _restoredAutosave = true;
            if (!File.Exists(AutosavePath))
            {
                return;
            }
            var ignored = LoadRouteFrom(AutosavePath, true);
        }

        // -- menu --------------------------------------------------------

        private void OnMapMenu(object sender, RoutedEventArgs e)
        {
            var button = sender as FrameworkElement;
            if (button == null || button.ContextMenu == null)
            {
                return;
            }
            button.ContextMenu.PlacementTarget = button;
            button.ContextMenu.IsOpen = true;
        }

        private void OnSaveRoute(object sender, RoutedEventArgs e)
        {
            SaveRoute(false);
        }

        private void OnSaveRouteAs(object sender, RoutedEventArgs e)
        {
            SaveRouteAs();
        }

        private void OnImportRoute(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import a routing map",
                Filter = "Alvoxa route (*.json)|*.json|All files (*.*)|*.*",
                InitialDirectory = RoutesFolder
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            var ignored = LoadRouteFrom(dialog.FileName, false);
        }

        private void OnRouteHistory(object sender, RoutedEventArgs e)
        {
            var dialog = new RouteHistoryWindow(RoutesFolder)
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() == true && dialog.SelectedPath.Length > 0)
            {
                var ignored = LoadRouteFrom(dialog.SelectedPath, false);
            }
        }

        // -- big editor ---------------------------------------------------

        private Window _bigEditor;
        private WindowStyle _bigEditorWindowStyle;
        private WindowState _bigEditorWindowState;
        private bool _bigEditorFullscreen;
        private StackPanel _bigRailList;
        private StackPanel _bigServerList;
        private TextBlock _bigRailCount;

        /// <summary>
        /// Open this very control in its own large window.  The control is
        /// moved, not copied, so every card, wire and logic box is the same
        /// object the small page uses: edits made big are already there when
        /// the window closes.
        ///
        /// The left rail is the part the small page does not have room for:
        /// every account with its picture, name and live state, so a big map
        /// can be built without going back to the account list.
        /// </summary>
        private void OnOpenBigEditor(object sender, RoutedEventArgs e)
        {
            if (_bigEditor != null)
            {
                _bigEditor.WindowState = WindowState.Maximized;
                _bigEditor.Activate();
                return;
            }
            // Map-only hides the same panels the studio takes over; leave it
            // first so the small page is in a known state when it is put back.
            if (_mapOnly)
            {
                SetMapOnly(false);
            }

            var host = Parent as ContentControl;
            if (host != null)
            {
                host.Content = null;
            }

            var layout = new Grid();
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            layout.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(276)
            });
            layout.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            layout.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(276)
            });

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(276)
            });
            body.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            body.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(276)
            });

            var rail = BuildBigEditorRail();
            Grid.SetColumn(rail, 0);
            body.Children.Add(rail);
            Grid.SetColumn(this, 1);
            body.Children.Add(this);

            // Speakers on the left, the canvas in the middle, servers on the
            // right: the two palettes sit on the two edges of the big map.
            var serverRail = BuildBigEditorServerRail();
            Grid.SetColumn(serverRail, 2);
            body.Children.Add(serverRail);

            // The page's own speakers/servers column is hidden while the big
            // window is open: the rail on the left already lists both, and
            // showing them twice was the "speakers appear twice" complaint.
            var sideWidth = SideColumn.Width;
            var gapWidth = SideGap.Width;
            var sideShown = SidePanel.Visibility;
            SidePanel.Visibility = Visibility.Collapsed;
            SideColumn.Width = new GridLength(0);
            SideGap.Width = new GridLength(0);

            var bar = BuildBigEditorBar();
            Grid.SetRow(bar, 0);
            Grid.SetColumnSpan(bar, 3);
            layout.Children.Add(bar);

            Grid.SetRow(body, 1);
            Grid.SetColumnSpan(body, 3);
            layout.Children.Add(body);

            var window = new Window
            {
                Title = "Alvoxa - Blueprint Studio",
                Width = 1600,
                Height = 1000,
                MinWidth = 900,
                MinHeight = 600,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                WindowState = WindowState.Maximized,
                Background = Theme.Brush("Bg0"),
                Content = layout,
                // A real second window: its own taskbar button, its own
                // minimise/maximise, so the big map can live on another
                // monitor while the small page stays where it is.
                ShowInTaskbar = true,
                WindowStyle = WindowStyle.SingleBorderWindow
            };
            _bigEditor = window;
            window.SourceInitialized += delegate
            {
                UseDarkTitleBar(window);
                // Give the studio its own taskbar identity, so Windows keeps
                // it as a separate button instead of grouping it under the
                // main window's icon.
                WindowAppId.SetAppId(window, "Alvoxa.Blueprint.Studio");
            };
            window.Closed += delegate
            {
                body.Children.Remove(this);
                window.Content = null;
                if (host != null && host.Content == null)
                {
                    host.Content = this;
                }
                SidePanel.Visibility = sideShown;
                SideColumn.Width = sideWidth;
                SideGap.Width = gapWidth;
                _bigEditor = null;
                _bigEditorFullscreen = false;
                _bigRailList = null;
                _bigRailCount = null;
                _bigServerList = null;
            };
            window.Show();
            window.Activate();
            UpdateUndoButtons();
            RefreshBigEditorRail();
        }

        /// <summary>The bar across the top of the big window: the actions that
        /// are normally a click away in the small page, so a big map never
        /// needs the small window at all.</summary>
        private FrameworkElement BuildBigEditorBar()
        {
            var bar = new Border
            {
                Background = Theme.Brush("Bg1"),
                BorderBrush = Theme.Brush("Line"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(14, 8, 14, 8)
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(1, GridUnitType.Star)
            });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock
            {
                Text = "Blueprint Studio",
                Style = (Style)FindResource("TSection")
            });
            title.Children.Add(new TextBlock
            {
                Text = "Alt + drag moves the map · drag a card to move it · drop a speaker on a server to wire it",
                Style = (Style)FindResource("TCap"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            row.Children.Add(title);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            actions.Children.Add(BarButton("Save", "Ctrl+S", delegate
            {
                SaveRoute(false);
            }));
            actions.Children.Add(BarButton("Save as…", "Ctrl+Shift+S", delegate
            {
                SaveRouteAs();
            }));
            actions.Children.Add(BarButton("Import…", "", delegate
            {
                OnImportRoute(null, new RoutedEventArgs());
            }));
            actions.Children.Add(BarButton("History…", "", delegate
            {
                OnRouteHistory(null, new RoutedEventArgs());
            }));
            var undo = BarButton("Undo", "Ctrl+Z", delegate { UndoRoute(); });
            actions.Children.Add(undo);
            actions.Children.Add(BarButton("Redo", "Ctrl+Shift+Z", delegate { RedoRoute(); }));
            actions.Children.Add(BarButton("Fit", "", delegate { FitBoard(); }));
            actions.Children.Add(BarButton("Fullscreen", "F11", delegate
            {
                ToggleBigEditorFullscreen();
            }));
            actions.Children.Add(BarButton("Close", "", delegate
            {
                if (_bigEditor != null)
                {
                    _bigEditor.Close();
                }
            }));

            Grid.SetColumn(actions, 1);
            row.Children.Add(actions);
            bar.Child = row;
            return bar;
        }

        private void ToggleBigEditorFullscreen()
        {
            var window = _bigEditor;
            if (window == null)
            {
                return;
            }

            if (!_bigEditorFullscreen)
            {
                _bigEditorWindowStyle = window.WindowStyle;
                _bigEditorWindowState = window.WindowState;
                window.WindowState = WindowState.Normal;
                window.WindowStyle = WindowStyle.None;
                window.WindowState = WindowState.Maximized;
                _bigEditorFullscreen = true;
                return;
            }

            window.WindowState = WindowState.Normal;
            window.WindowStyle = _bigEditorWindowStyle;
            window.WindowState = _bigEditorWindowState;
            _bigEditorFullscreen = false;
        }

        private Button BarButton(string text, string hint, RoutedEventHandler click)
        {
            var button = new Button
            {
                Content = text,
                Style = (Style)FindResource("BtnFlat"),
                Height = 30,
                MinHeight = 30,
                Padding = new Thickness(11, 0, 11, 0),
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = string.IsNullOrEmpty(hint) ? text : text + "  (" + hint + ")"
            };
            if (click != null)
            {
                button.Click += click;
            }
            return button;
        }

        private static void UseDarkTitleBar(Window window)
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                var on = 1;
                // 20 is the Windows 11 attribute; 19 is the Windows 10 one.
                if (DwmSetWindowAttribute(handle, 20, ref on, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref on, sizeof(int));
                }
            }
            catch
            {
                // A light title bar is cosmetic; never fail opening the map.
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute,
                                                        ref int value, int size);

        private FrameworkElement BuildBigEditorRail()
        {
            var rail = new Border
            {
                Background = Theme.Brush("Bg1"),
                BorderBrush = Theme.Brush("Line"),
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(14, 18, 14, 14)
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel();
            head.Children.Add(new TextBlock
            {
                Text = "Speakers",
                Style = (Style)FindResource("TSection")
            });
            _bigRailCount = new TextBlock
            {
                Style = (Style)FindResource("TCap"),
                Margin = new Thickness(0, 4, 0, 0),
                Text = "Loading accounts…"
            };
            head.Children.Add(_bigRailCount);
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            var addAll = new Button
            {
                Content = "Add every connected speaker",
                Style = (Style)FindResource("Btn"),
                MinHeight = 32,
                Margin = new Thickness(0, 12, 0, 10)
            };
            addAll.Click += delegate
            {
                var added = 0;
                if (_state != null)
                {
                    foreach (var account in _state.Accounts.Where(one => one.LoggedIn))
                    {
                        if (_nodes.Any(node => node.Kind == "account" &&
                                               node.AccountId == account.Id))
                        {
                            continue;
                        }
                        AddAccountNode(account, null, null);
                        added++;
                    }
                }
                Ui.Tell(added == 0
                    ? "Every connected speaker is already on the map."
                    : "Added " + added + " speaker card" + (added == 1 ? "" : "s") + ".");
            };
            Grid.SetRow(addAll, 1);
            grid.Children.Add(addAll);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var stack = new StackPanel();
            _bigRailList = new StackPanel();
            stack.Children.Add(_bigRailList);

            scroll.Content = stack;
            Grid.SetRow(scroll, 2);
            grid.Children.Add(scroll);

            var foot = new TextBlock
            {
                Style = (Style)FindResource("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
                Text = "Drag a speaker or a server from here into the map. The map is the same one the small window shows."
            };
            Grid.SetRow(foot, 3);
            grid.Children.Add(foot);

            rail.Child = grid;
            return rail;
        }

        /// <summary>The server side of the studio: a rail on the right, so a
        /// big map reads left to right - speakers, canvas, servers.</summary>
        private FrameworkElement BuildBigEditorServerRail()
        {
            var rail = new Border
            {
                Background = Theme.Brush("Bg1"),
                BorderBrush = Theme.Brush("Line"),
                BorderThickness = new Thickness(1, 0, 0, 0),
                Padding = new Thickness(14, 18, 14, 14)
            };
            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(1, GridUnitType.Star)
            });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var head = new StackPanel();
            head.Children.Add(new TextBlock
            {
                Text = "Servers",
                Style = (Style)FindResource("TSection")
            });
            head.Children.Add(new TextBlock
            {
                Text = "Drag a server into the map, then wire speakers to its channels.",
                Style = (Style)FindResource("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 10)
            });
            Grid.SetRow(head, 0);
            grid.Children.Add(head);

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            _bigServerList = new StackPanel();
            scroll.Content = _bigServerList;
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);

            var foot = new TextBlock
            {
                Style = (Style)FindResource("TCap"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
                Text = "A server can be dropped straight onto the paper, exactly like the small page."
            };
            Grid.SetRow(foot, 2);
            grid.Children.Add(foot);

            rail.Child = grid;
            return rail;
        }

        /// <summary>The servers side of the studio rail: drag one into the map,
        /// exactly like the small page's palette.</summary>
        private void RefreshBigEditorServers()
        {
            if (_bigServerList == null)
            {
                return;
            }
            _bigServerList.Children.Clear();
            foreach (var row in _serverChoices)
            {
                var tile = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(6),
                    Margin = new Thickness(0, 1, 0, 1),
                    Cursor = Cursors.Hand,
                    Tag = row,
                    ToolTip = "Drag " + row.Name + " into the map"
                };
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });

                var avatar = new Border
                {
                    Width = 32,
                    Height = 32,
                    CornerRadius = new CornerRadius(9),
                    Background = RowSync.Avatar(row.Name),
                    Margin = new Thickness(0, 0, 9, 0)
                };
                var avatarGrid = new Grid();
                avatarGrid.Children.Add(new TextBlock
                {
                    Text = row.Initial,
                    Foreground = row.InitialInk,
                    FontSize = 11,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
                avatarGrid.Children.Add(new AvatarImage
                {
                    UserId = row.Id,
                    Hash = row.Icon,
                    Guild = true,
                    Round = false
                });
                avatar.Child = avatarGrid;
                Grid.SetColumn(avatar, 0);
                line.Children.Add(avatar);

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock
                {
                    Text = row.Name,
                    Style = (Style)FindResource("TRow"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                text.Children.Add(new TextBlock
                {
                    Text = row.Sub,
                    Style = (Style)FindResource("TCap"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                Grid.SetColumn(text, 1);
                line.Children.Add(text);
                tile.Child = line;
                tile.MouseEnter += delegate { tile.Background = Theme.Brush("Bg2"); };
                tile.MouseLeave += delegate { tile.Background = Brushes.Transparent; };

                var source = row;
                Point down = new Point();
                var armed = false;
                tile.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    down = e.GetPosition(this);
                    armed = true;
                };
                tile.PreviewMouseLeftButtonUp += delegate { armed = false; };
                tile.PreviewMouseMove += delegate(object s, MouseEventArgs e)
                {
                    if (!armed || e.LeftButton != MouseButtonState.Pressed)
                    {
                        return;
                    }
                    var now = e.GetPosition(this);
                    if (Math.Abs(now.X - down.X) < 6 && Math.Abs(now.Y - down.Y) < 6)
                    {
                        return;
                    }
                    armed = false;
                    try
                    {
                        DragDrop.DoDragDrop(tile, new DataObject(ServerFormat, source.Id),
                                            DragDropEffects.Copy);
                    }
                    catch (Exception)
                    {
                        // a cancelled drag is not an error
                    }
                };

                _bigServerList.Children.Add(tile);
            }
        }

        private void RefreshBigEditorRail()
        {
            if (_bigRailList == null)
            {
                return;
            }
            _bigRailList.Children.Clear();
            var accounts = _state == null
                ? new List<AccountState>()
                : _state.Accounts.ToList();
            if (_bigRailCount != null)
            {
                _bigRailCount.Text = accounts.Count + " account" +
                    (accounts.Count == 1 ? "" : "s") + " · " +
                    accounts.Count(one => one.LoggedIn) + " connected";
            }
            foreach (var account in accounts)
            {
                var row = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(6, 6, 6, 6),
                    Margin = new Thickness(0, 1, 0, 1),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Add " + account.Name + " to the map"
                };
                var line = new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = GridLength.Auto
                });
                line.ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = new GridLength(1, GridUnitType.Star)
                });

                var avatar = new Border
                {
                    Width = 36,
                    Height = 36,
                    CornerRadius = new CornerRadius(18),
                    Background = RowSync.Avatar(account.Name),
                    Margin = new Thickness(0, 0, 10, 0)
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
                line.Children.Add(avatar);

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock
                {
                    Text = account.Name,
                    Style = (Style)FindResource("TRow"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                var state = new StackPanel { Orientation = Orientation.Horizontal };
                state.Children.Add(new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    Fill = RowSync.Status(account.Status),
                    Margin = new Thickness(0, 0, 6, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                state.Children.Add(new TextBlock
                {
                    Text = account.InVoice && account.VoiceChannelName.Length > 0
                        ? "in #" + account.VoiceChannelName
                        : account.LoggedIn ? "connected" : "offline",
                    Style = (Style)FindResource("TCap"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                text.Children.Add(state);
                Grid.SetColumn(text, 1);
                line.Children.Add(text);
                row.Child = line;
                row.MouseEnter += delegate { row.Background = Theme.Brush("Bg2"); };
                row.MouseLeave += delegate { row.Background = Brushes.Transparent; };
                var captured = account;
                row.MouseLeftButtonUp += delegate
                {
                    if (_nodes.Any(node => node.Kind == "account" &&
                                           node.AccountId == captured.Id))
                    {
                        Ui.Tell(captured.Name + " is already on the map.");
                        return;
                    }
                    AddAccountNode(captured, null, null);
                    Ui.Tell("Added " + captured.Name + " to the map.");
                };
                // Drag it into the map as well as clicking it: dropping lands
                // the card where the pointer is, which is what a big canvas
                // wants.
                Point down = new Point();
                var armed = false;
                row.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e)
                {
                    down = e.GetPosition(this);
                    armed = true;
                };
                row.PreviewMouseLeftButtonUp += delegate { armed = false; };
                row.PreviewMouseMove += delegate(object s, MouseEventArgs e)
                {
                    if (!armed || e.LeftButton != MouseButtonState.Pressed)
                    {
                        return;
                    }
                    var now = e.GetPosition(this);
                    if (Math.Abs(now.X - down.X) < 6 && Math.Abs(now.Y - down.Y) < 6)
                    {
                        return;
                    }
                    armed = false;
                    try
                    {
                        DragDrop.DoDragDrop(row, new DataObject(AccountFormat, captured.Id),
                                            DragDropEffects.Copy);
                    }
                    catch (Exception)
                    {
                    }
                };
                _bigRailList.Children.Add(row);
            }
            RefreshBigEditorServers();
        }


        private void SaveRoute(bool silent)
        {
            var path = _routeFile;
            if (string.IsNullOrEmpty(path))
            {
                path = Path.Combine(RoutesFolder, "My route.json");
            }
            if (WriteRoute(path, silent))
            {
                _routeFile = path;
                _routeDirty = false;
            }
        }

        private void SaveRouteAs()
        {
            var dialog = new SaveFileDialog
            {
                Title = "Save this routing map",
                Filter = "Alvoxa route (*.json)|*.json",
                InitialDirectory = RoutesFolder,
                FileName = string.IsNullOrEmpty(_routeFile)
                    ? "My route.json"
                    : Path.GetFileName(_routeFile),
                AddExtension = true,
                DefaultExt = ".json"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            if (WriteRoute(dialog.FileName, false))
            {
                _routeFile = dialog.FileName;
                _routeDirty = false;
            }
        }

        // -- writing -----------------------------------------------------

        private bool WriteRoute(string path, bool silent)
        {
            try
            {
                var nodes = new List<object>();
                foreach (var node in _nodes)
                {
                    nodes.Add(new Dictionary<string, object>
                    {
                        { "id", node.Id },
                        { "kind", node.Kind },
                        { "accountId", node.AccountId },
                        { "guildId", node.GuildId },
                        { "guildName", node.GuildName },
                        { "guildIcon", node.GuildIcon },
                        { "x", node.X },
                        { "y", node.Y },
                        { "width", node.Width },
                        { "height", node.Height },
                        { "mode", node.Kind == "account" ? node.Mode : "" },
                        { "interval", node.Kind == "account" ? node.Interval : 0 },
                        { "repeat", node.Kind == "account" ? node.Repeat : 0 },
                        { "sound", node.Kind == "account" ? node.Sound : "" },
                        { "joinableOnly", node.JoinableOnly },
                        { "boxMode", node.Kind == "box" ? node.BoxMode : "" },
                        { "boxDelay", node.Kind == "box" ? node.BoxDelay : 0.0 },
                        { "boxGuildId", node.Kind == "box" ? node.BoxGuildId : "" },
                        { "boxGuildName", node.Kind == "box" ? node.BoxGuildName : "" },
                        { "members", node.Kind == "box"
                            ? (object)new System.Collections.ArrayList(node.Members)
                            : new System.Collections.ArrayList() }
                    });
                }

                var wires = new List<object>();
                foreach (var node in _nodes.Where(one => one.Kind == "account"))
                {
                    foreach (var wire in node.Wires)
                    {
                        if (wire.To == null)
                        {
                            continue;
                        }
                        var bends = new List<object>();
                        foreach (var point in wire.Bends)
                        {
                            bends.Add(new Dictionary<string, object>
                            {
                                { "x", point.X },
                                { "y", point.Y }
                            });
                        }
                        wires.Add(new Dictionary<string, object>
                        {
                            { "from", node.Id },
                            { "guildId", wire.To.GuildId },
                            { "channelId", wire.To.ChannelId },
                            { "channelName", wire.To.ChannelName },
                            { "order", wire.Order },
                            { "style", wire.Style },
                            { "bends", bends }
                        });
                    }
                }

                var document = new Dictionary<string, object>
                {
                    { "format", 1 },
                    { "savedUtc", DateTime.UtcNow.ToString("o") },
                    { "zoom", _zoom },
                    { "panX", BoardPan.X },
                    { "panY", BoardPan.Y },
                    { "nodes", nodes },
                    { "wires", wires }
                };
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, Json.Write(document));
                if (!silent)
                {
                    Ui.Tell("Saved " + Path.GetFileName(path) + ".");
                }
                return true;
            }
            catch (Exception ex)
            {
                App.Note("routing save failed for " + path + ": " + ex.Message);
                if (!silent)
                {
                    Ui.Tell("Could not save the map: " + ex.Message, true);
                }
                return false;
            }
        }

        // -- reading -----------------------------------------------------

        private async System.Threading.Tasks.Task LoadRouteFrom(string path,
                                                                bool silent)
        {
            Dictionary<string, object> document;
            try
            {
                document = Json.Obj(Json.Parse(File.ReadAllText(path)));
            }
            catch (Exception ex)
            {
                if (!silent)
                {
                    Ui.Tell("That file is not a routing map: " + ex.Message, true);
                }
                return;
            }
            if (document == null)
            {
                return;
            }

            if (_nodes.Count > 0 &&
                !Ui.Ask("Open this map?",
                        "The map on the canvas is replaced by " +
                        Path.GetFileName(path) + ".", "Open", "Cancel"))
            {
                return;
            }

            // No history entries are recorded while a file is being rebuilt:
            // one Ctrl+Z after opening a map must not half-undo the file.
            _restoring = true;
            try
            {
                await LoadRouteBody(path, document, silent);
            }
            finally
            {
                _restoring = false;
                UpdateUndoButtons();
            }
        }

        private async System.Threading.Tasks.Task LoadRouteBody(
            string path, Dictionary<string, object> document, bool silent)
        {
            ClearBoardForLoad();
            _routeFile = path;

            var nodes = Json.Arr(document.ContainsKey("nodes")
                ? document["nodes"] : null) ?? new List<object>();
            var nodeById = new Dictionary<string, BlueprintNode>();
            foreach (var raw in nodes)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                var kind = Json.Get(map, "kind");
                var x = Json.GetNum(map, "x");
                var y = Json.GetNum(map, "y");
                if (kind == "server")
                {
                    var guild = new GuildTileRow(
                        Json.Get(map, "guildId"), Json.Get(map, "guildName"));
                    guild.Icon = Json.Get(map, "guildIcon");
                    var node = AddServerNode(guild, x, y);
                    if (node != null)
                    {
                        node.Id = Json.Get(map, "id");
                        node.Width = Math.Max(220, Json.GetNum(map, "width", 300));
                        node.Height = Math.Max(180, Json.GetNum(map, "height", 310));
                        node.View.Width = node.Width;
                        node.View.Height = node.Height;
                        node.JoinableOnly = Json.Flag(
                            map.ContainsKey("joinableOnly")
                                ? map["joinableOnly"] : null);
                        if (node.JoinableBox != null)
                        {
                            node.JoinableBox.IsChecked = node.JoinableOnly;
                        }
                        nodeById[node.Id] = node;
                    }
                }
                else if (kind == "box")
                {
                    var node = AddLogicNode(x, y);
                    if (node != null)
                    {
                        node.Id = Json.Get(map, "id", node.Id);
                        node.Width = Math.Max(240, Json.GetNum(map, "width", 286));
                        node.Height = Math.Max(180, Json.GetNum(map, "height", 300));
                        node.View.Width = node.Width;
                        node.View.Height = node.Height;
                        node.BoxMode = Json.Get(map, "boxMode", "random");
                        node.BoxDelay = Json.GetNum(map, "boxDelay", 3.0);
                        node.BoxGuildId = Json.Get(map, "boxGuildId");
                        node.BoxGuildName = Json.Get(map, "boxGuildName");
                        RefreshBoxTarget(node);
                        if (node.BoxDelayBox != null)
                        {
                            node.BoxDelayBox.Text = node.BoxDelay.ToString("0.#");
                        }
                        if (node.BoxModeBox != null)
                        {
                            foreach (var item in node.BoxModeBox.Items.OfType<ComboBoxItem>())
                            {
                                if (Convert.ToString(item.Tag) == node.BoxMode)
                                {
                                    node.BoxModeBox.SelectedItem = item;
                                    break;
                                }
                            }
                        }
                        node.Members.Clear();
                        var members = Json.Arr(map.ContainsKey("members")
                            ? map["members"] : null);
                        if (members != null)
                        {
                            foreach (var member in members)
                            {
                                var id = Json.Str(member);
                                if (id.Length > 0 && !node.Members.Contains(id))
                                {
                                    node.Members.Add(id);
                                }
                            }
                        }
                        RefreshMemberPanel(node);
                        nodeById[node.Id] = node;
                    }
                }
                else
                {
                    var account = _state == null
                        ? null
                        : _state.FindAccount(Json.Get(map, "accountId"));
                    if (account == null)
                    {
                        continue;
                    }
                    AddAccountNode(account, x, y);
                    var node = _nodes.LastOrDefault(one =>
                        one.Kind == "account" && one.AccountId == account.Id);
                    if (node == null)
                    {
                        continue;
                    }
                    node.Id = Json.Get(map, "id");
                    node.Width = Math.Max(220, Json.GetNum(map, "width", 268));
                    node.Height = Math.Max(220, Json.GetNum(map, "height", 360));
                    node.View.Width = node.Width;
                    node.View.Height = node.Height;
                    var loadedMode = Json.Get(map, "mode");
                    // Maps written before repeat existed (or saved by an old
                    // build that defaulted to 1) turned spam into a single
                    // pass.  Loop modes default to forever when the field is
                    // missing; an explicit value is still respected.
                    var defaultRepeat = Json.Get(map, "repeat") == "" &&
                        (loadedMode == "spam" || loadedMode == "play_then_leave")
                        ? 0 : 1;
                    ApplyLogic(node, loadedMode,
                               Json.GetNum(map, "interval", 5.0),
                               (int)Json.GetNum(map, "repeat", defaultRepeat),
                               Json.Get(map, "sound"));
                    nodeById[node.Id] = node;
                }
            }

            foreach (var node in nodeById.Values.Where(one => one.Kind == "server"))
            {
                await LoadChannels(node);
            }

            var wires = Json.Arr(document.ContainsKey("wires")
                ? document["wires"] : null) ?? new List<object>();
            foreach (var raw in wires)
            {
                var map = Json.Obj(raw);
                if (map == null)
                {
                    continue;
                }
                BlueprintNode from;
                if (!nodeById.TryGetValue(Json.Get(map, "from"), out from) ||
                    from == null)
                {
                    continue;
                }
                var guildId = Json.Get(map, "guildId");
                var channelId = Json.Get(map, "channelId");
                var server = nodeById.Values.FirstOrDefault(one =>
                    one.Kind == "server" && one.GuildId == guildId);
                var channel = server == null
                    ? null
                    : server.Channels.FirstOrDefault(one =>
                        one.ChannelId == channelId);
                if (channel == null && server != null && channelId.Length > 0)
                {
                    // The channel was renamed, deleted or momentarily missing
                    // from the reply.  Keep the wire by putting a placeholder
                    // row on the server card: dropping it here is what made a
                    // saved map come back with half of its lines gone.
                    channel = new BlueprintChannel
                    {
                        GuildId = guildId,
                        GuildName = server.GuildName,
                        ChannelId = channelId,
                        ChannelName = Json.Get(map, "channelName"),
                        CanJoin = null
                    };
                    server.Channels.Add(channel);
                    RenderChannels(server);
                    UpdateLayout();
                }
                if (channel == null || !AddWire(from, channel, true))
                {
                    continue;
                }
                var wire = from.Wires.Last();
                wire.Style = Json.Get(map, "style", "curve");
                wire.Bends.Clear();
                var bends = Json.Arr(map.ContainsKey("bends")
                    ? map["bends"] : null);
                if (bends != null)
                {
                    foreach (var bend in bends)
                    {
                        var point = Json.Obj(bend);
                        if (point != null)
                        {
                            wire.Bends.Add(new Point(Json.GetNum(point, "x"),
                                                     Json.GetNum(point, "y")));
                        }
                    }
                }
                SyncHandles(wire);
            }

            _zoom = Json.GetNum(document, "zoom", 1.0);
            _zoom = Clamp(_zoom, MinZoom, MaxZoom);
            BoardScale.ScaleX = _zoom;
            BoardScale.ScaleY = _zoom;
            BoardPan.X = Json.GetNum(document, "panX", 0.0);
            BoardPan.Y = Json.GetNum(document, "panY", 0.0);
            UpdateZoomText();
            UpdateGrid();
            GrowBoard();
            RedrawWires();
            QueueWireRepaint();
            UpdateHint();
            RebuildPreview();
            _routeDirty = false;
            ClearHistory();
            if (!silent)
            {
                Ui.Tell("Opened " + Path.GetFileName(path) + ".");
            }
        }

        private void ApplyLogic(BlueprintNode node, string mode,
                                double interval, int repeat, string sound)
        {
            if (node.ModeBox != null)
            {
                foreach (var item in node.ModeBox.Items.OfType<ComboBoxItem>())
                {
                    if (Convert.ToString(item.Tag) == mode)
                    {
                        node.ModeBox.SelectedItem = item;
                        break;
                    }
                }
                node.LastMode = node.Mode;
            }
            if (node.IntervalBox != null)
            {
                node.IntervalBox.Text = interval > 0
                    ? interval.ToString("0.#")
                    : "5";
            }
            if (node.RepeatBox != null)
            {
                // 0 means "forever" and has to survive a save/load round trip;
                // the old code turned it into 1, which quietly turned a
                // forever loop into a single pass after reopening a map.
                node.RepeatBox.Text = repeat < 0 ? "1" : repeat.ToString();
            }
            if (node.SoundBox != null)
            {
                node.SoundBox.Text = sound ?? "";
            }
        }

        private void ClearBoardForLoad()
        {
            _selectedWire = null;
            _selectedWires.Clear();
            _wireFrom = null;
            _wireDragging = false;
            _selection.Clear();
            _nodes.Clear();
            if (NodeLayer != null)
            {
                NodeLayer.Children.Clear();
            }
            if (WireLayer != null)
            {
                WireLayer.Children.Clear();
            }
            if (OverlayLayer != null)
            {
                OverlayLayer.Children.Clear();
            }
            if (LinkLayer != null)
            {
                LinkLayer.Children.Clear();
            }
            _liveWire = null;
            _snapChannel = null;
            // The snap pill belongs to the overlay that was just emptied; a
            // stale reference would make the next wire drag target an element
            // that is no longer in the tree.
            _snapPill = null;
        }
    }
}
