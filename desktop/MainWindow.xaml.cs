using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Alvoxa
{
    /// <summary>
    /// The shell: nav rail, title bar, and the one place that owns the engine
    /// connection.
    ///
    /// Every page is handed the same state snapshot and talks back to the
    /// engine through Ui.Run, so there is exactly one pipe in the whole app and
    /// exactly one place that knows about it.
    /// </summary>
    public partial class MainWindow : Window
    {
        private const int VoicePageIndex = 8;

        // Kept in step with the order of the items in the nav rail.
        private readonly List<UserControl> _views = new List<UserControl>();
        private readonly List<Func<UserControl>> _viewFactories =
            new List<Func<UserControl>>();
        private readonly DispatcherTimer _toastTimer;

        private readonly DashboardView _dashboard;
        private EngineState _state;
        private bool _starting;

        private SettingsWindow _settings;
        private CaptchaWindow _captcha;
        private string _captchaShowing = "";

        /// <summary>True when the nav rail is showing icons only.</summary>
        private bool _railCollapsed;

        // -- floating quick bar ------------------------------------------
        private readonly List<QuickAction> _quickCatalog = new List<QuickAction>();
        private readonly List<string> _quickKeys = new List<string>();
        // Live label/button for each quick action, so mute/deafen/leave can
        // paint the current state instead of showing a frozen caption.
        private readonly Dictionary<string, TextBlock> _quickLabels =
            new Dictionary<string, TextBlock>();
        private readonly Dictionary<string, Button> _quickButtons =
            new Dictionary<string, Button>();
        private bool _quickCollapsed;
        private bool _quickHidden;
        private bool _quickDragging;
        private Point _quickDragOrigin;
        private double _quickDragX;
        private double _quickDragY;
        private int _quickPlaceTries;

        public MainWindow()
        {
            InitializeComponent();

            _dashboard = new DashboardView();
            _views.Add(_dashboard);
            _viewFactories.Add(null);
            AddLazyView(delegate { return new AccountsView(); });
            AddLazyView(delegate { return new JoinServerView(); });
            AddLazyView(delegate { return new ServersView(); });
            AddLazyView(delegate { return new FriendsView(); });
            AddLazyView(delegate { return new DmsView(); });
            AddLazyView(delegate { return new SpamDmView(); });
            AddLazyView(delegate { return new MiniDiscordView(); });
            AddLazyView(delegate { return new VoiceView(); });
            AddLazyView(delegate { return new MassMoveView(); });
            AddLazyView(delegate { return new FollowMeView(); });
            AddLazyView(delegate { return new MusicPlayerView(); });
            AddLazyView(delegate { return new MusicView(); });
            AddLazyView(delegate { return new ListenView(); });
            AddLazyView(delegate { return new RoutingView(); });
            AddLazyView(delegate { return new ReactionsView(); });
            AddLazyView(delegate { return new CopyMeView(); });
            AddLazyView(delegate { return new PasteMeView(); });

            Ui.Shell = this;

            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(3800) };
            _toastTimer.Tick += delegate { FadeToast(); };

            Theme.Changed += PaintTheme;

            Loaded += OnLoaded;
            StateChanged += delegate
            {
                MaxButton.Content = WindowState == WindowState.Maximized
                    ? "\uE923"
                    : "\uE922";
            };
            Closing += delegate
            {
                if (_quickWindow != null)
                {
                    try
                    {
                        _quickWindow.Close();
                    }
                    catch (InvalidOperationException)
                    {
                    }
                    _quickWindow = null;
                }
                App.Client.Dispose();
            };

            PaintTheme();
            _railCollapsed = UiSettings.GetFlag(UiSettings.RailKey, false);
            ApplyRail(_railCollapsed, false);

            _quickCatalog.AddRange(CreateQuickActions());
            BuildQuickBar();
            QuickBar.SizeChanged += delegate { ClampQuickBar(); };
            SizeChanged += delegate { ClampQuickBar(); };

            App.Note("window built");
        }

        // -- sidebar -------------------------------------------------------

        private void OnToggleRail(object sender, RoutedEventArgs e)
        {
            ApplyRail(!_railCollapsed, true);
        }

        /// <summary>
        /// Widen the rail, or fold it down to a strip of icons.  Every label
        /// in it disappears when it is narrow - the icons on their own are
        /// what the collapsed rail is for.
        /// </summary>
        private void ApplyRail(bool collapsed, bool animate)
        {
            var from = Rail.Width;
            var to = collapsed ? 64.0 : 212.0;

            _railCollapsed = collapsed;
            UiSettings.Set(UiSettings.RailKey, collapsed);

            RailHeader.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            BrandText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
            SettingsLabel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;

            Brand.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            Brand.Margin = collapsed ? new Thickness(0, 12, 0, 16) : new Thickness(20, 12, 0, 16);

            SettingsButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            SettingsButton.HorizontalContentAlignment = HorizontalAlignment.Center;
            // Width may be NaN (stretch), MinWidth may not - so the fixed
            // size when folded is set through Width only.
            SettingsButton.Width = collapsed ? 46.0 : double.NaN;
            SettingsButton.MinWidth = 46.0;
            SettingsIcon.Margin = collapsed ? new Thickness(0) : new Thickness(2, 0, 10, 0);
            SettingsFooter.Margin = collapsed ? new Thickness(6, 8, 6, 14) : new Thickness(12, 8, 12, 14);

            Nav.Margin = collapsed ? new Thickness(6, 0, 6, 12) : new Thickness(12, 0, 12, 12);
            foreach (var raw in Nav.Items)
            {
                var item = raw as ListBoxItem;
                if (item == null)
                {
                    continue;
                }
                item.HorizontalAlignment = collapsed
                    ? HorizontalAlignment.Center
                    : HorizontalAlignment.Left;
                var row = item.Content as StackPanel;
                if (row != null && row.Children.Count > 1)
                {
                    row.Children[1].Visibility = collapsed
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                }
            }

            RailButton.ToolTip = collapsed
                ? "Expand the sidebar"
                : "Collapse the sidebar to icons";

            if (!animate)
            {
                Rail.BeginAnimation(FrameworkElement.WidthProperty, null);
                Rail.Width = to;
                return;
            }

            Rail.Width = to;
            var slide = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(190))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Rail.BeginAnimation(FrameworkElement.WidthProperty, slide);
        }

        // -- theme ---------------------------------------------------------

        /// <summary>
        /// Anything that had to be worked out in code rather than in XAML has
        /// to be worked out again when the palette changes.
        /// </summary>
        private void PaintTheme()
        {
            // Show the one you would switch to, not the one you are in.
            ThemeButton.Content = Theme.IsNight ? "\uE706" : "\uE708";
            ThemeButton.ToolTip = Theme.IsNight ? "Switch to day mode" : "Switch to night mode";
        }

        private void OnTheme(object sender, RoutedEventArgs e)
        {
            Theme.Toggle();
            UiSettings.Set(UiSettings.ThemeKey, Theme.Current);
            PaintTheme();
            Ui.Tell(Theme.IsNight ? "Night mode." : "Day mode.");
        }

        // -- engine lifecycle --------------------------------------------

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            App.Note("window loaded");
            PlaceQuickBar();
            var scheduledPlace = Dispatcher.BeginInvoke(new Action(PlaceQuickBar),
                                  DispatcherPriority.ContextIdle);
            // A pinned bar was pinned last time; bring it back out.
            if (UiSettings.GetFlag("quick_floating", false))
            {
                SetQuickFloating(true, false);
            }
            Nav.SelectedIndex = 0;
            if (!await StartEngine())
            {
                return;
            }

            // The desktop app is the only thing that connects the stored
            // accounts; the engine leaves them alone on purpose.  This is
            // deliberately not awaited: the window is already usable and the
            // account rows paint the moment the engine reports them.
            StatusText.Text = "connecting accounts…";
            var ignored = ConnectAccounts();
        }

        private async Task ConnectAccounts()
        {
            var reply = await Ui.Run("accounts.connectAll", Json.New(),
                                     "could not connect the accounts");
            if (reply != null)
            {
                StatusText.Text = "ready";
            }
        }

        private async Task<bool> StartEngine()
        {
            if (_starting)
            {
                return false;
            }
            _starting = true;

            App.Client.StateReceived -= OnState;
            App.Client.LogReceived -= OnLog;
            App.Client.Stopped -= OnStopped;
            App.NewClient();

            App.Client.StateReceived += OnState;
            App.Client.LogReceived += OnLog;
            App.Client.Stopped += OnStopped;

            EngineBanner.Visibility = Visibility.Collapsed;

            var root = App.ProjectRoot;
            var ok = await Task.Run(() => App.Client.Start(root));
            _starting = false;

            if (!ok)
            {
                var why = App.Client.StartupError;
                EngineBannerText.Text = string.IsNullOrEmpty(why)
                    ? "The engine could not be started."
                    : "The engine could not be started: " + why;
                EngineBanner.Visibility = Visibility.Visible;
                StatusText.Text = "the engine is not running";
                return false;
            }

            App.Note("engine process=" + App.Client.EnginePath);
            try
            {
                var hello = await App.Client.Send("hello", Json.New(), 10000);
                var commands = Json.Arr(hello, "commands");
                var hasAssetUpload = commands != null &&
                    commands.Any(command => Json.Str(command) == "guilds.assetUpload");
                var hasAssetTargets = commands != null &&
                    commands.Any(command => Json.Str(command) == "guilds.assetTargets");
                if (!hasAssetUpload || !hasAssetTargets)
                {
                    throw new InvalidOperationException(
                        "The engine does not include the current asset commands. " +
                        "Reinstall Alvoxa and restart it.");
                }
            }
            catch (Exception ex)
            {
                App.Note("engine handshake failed: " + ex.Message);
                App.Client.Dispose();
                EngineBannerText.Text = ex.Message.IndexOf(
                    "asset commands", StringComparison.OrdinalIgnoreCase) >= 0
                    ? ex.Message
                    : "The engine could not complete its startup check: " + ex.Message;
                EngineBanner.Visibility = Visibility.Visible;
                StatusText.Text = "the engine is not ready";
                return false;
            }

            StatusText.Text = "ready";
            return true;
        }

        private async void OnRestartEngine(object sender, RoutedEventArgs e)
        {
            await StartEngine();
        }

        // -- state ---------------------------------------------------------

        private void OnState(EngineState state)
        {
            Dispatcher.BeginInvoke(new Action(delegate { ApplyState(state); }));
        }

        private void ApplyState(EngineState state)
        {
            _state = state;
            App.LastState = state;

            UptimeText.Text = state.UptimeText.Length == 0 ? "" : "up " + state.UptimeText;
            SettingsWindow.AccountsFile = state.AccountsFile;

            foreach (var view in _views)
            {
                var page = view as IPage;
                if (page == null)
                {
                    continue;
                }
                try
                {
                    page.Refresh(state);
                }
                catch (Exception ex)
                {
                    // One page having a bad day must not stop the other eight
                    // from refreshing - log it and carry on.
                    App.Note("refresh " + page.GetType().Name + ": " + ex.Message);
                }
            }

            if (_settings != null)
            {
                _settings.Absorb(state);
            }

            RefreshQuickState(state);
            FollowCaptcha(state.Captcha);
        }

        /// <summary>
        /// When Discord asks for a human, the engine parks the challenge and
        /// waits. This is the part that puts it in front of one.
        /// </summary>
        private void FollowCaptcha(CaptchaState captcha)
        {
            var wanted = captcha == null || captcha.Pending == 0 ? "" : captcha.Id;

            if (wanted.Length == 0)
            {
                if (_captcha != null)
                {
                    _captcha.Close();
                }
                _captcha = null;
                _captchaShowing = "";
                return;
            }

            if (_captchaShowing == wanted && _captcha != null)
            {
                _captcha.ApplyState(captcha);
                return;
            }

            if (_captcha != null)
            {
                _captcha.Close();
            }

            _captchaShowing = wanted;
            _captcha = new CaptchaWindow(captcha) { Owner = this };
            _captcha.Closed += delegate
            {
                if (_captchaShowing == wanted)
                {
                    _captchaShowing = "";
                }
            };
            _captcha.Show();
            // The check is the thing standing between the user and the action
            // they asked for, so it must never open behind the main window.
            _captcha.Activate();
            _captcha.Topmost = true;
            _captcha.Topmost = false;
        }

        private void OnLog(string line)
        {
            _dashboard.AddLog(line);

            // The footer is a live ticker, not an engine status panel - the
            // "engine connected" chatter is not something to show the user.
            if (line.StartsWith("Alvoxa engine", StringComparison.OrdinalIgnoreCase) ||
                line.IndexOf("engine ready", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return;
            }
            Dispatcher.BeginInvoke(new Action(delegate { StatusText.Text = line; }));
        }

        private void OnStopped()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                EngineBannerText.Text =
                    "The engine stopped. The accounts have been left where they were - " +
                    "start it again to carry on.";
                EngineBanner.Visibility = Visibility.Visible;
            }));
        }

        // -- navigation ----------------------------------------------------

        /// <summary>The Voice page, so another page can hand it a channel.</summary>
        public VoiceView VoicePage
        {
            get { return EnsurePage(VoicePageIndex) as VoiceView; }
        }

        private void AddLazyView(Func<UserControl> factory)
        {
            _views.Add(null);
            _viewFactories.Add(factory);
        }

        private UserControl EnsurePage(int index)
        {
            var view = _views[index];
            if (view == null)
            {
                view = _viewFactories[index]();
                _views[index] = view;
            }
            return view;
        }

        /// <summary>Open one of the pages by the name on its nav item.</summary>
        public void ShowPage(string title)
        {
            for (var i = 0; i < Nav.Items.Count; i++)
            {
                var item = Nav.Items[i] as ListBoxItem;
                if (item != null &&
                    string.Equals(LabelOf(item), title, StringComparison.OrdinalIgnoreCase))
                {
                    Nav.SelectedIndex = i;
                    return;
                }
            }
        }

        /// <summary>The word on a nav row - each one is an icon plus a label,
        /// so the ListBoxItem's own Content is a panel, not a string.</summary>
        private static string LabelOf(ListBoxItem item)
        {
            var panel = item.Content as Panel;
            if (panel != null)
            {
                string label = null;
                foreach (var child in panel.Children)
                {
                    var text = child as TextBlock;
                    if (text == null)
                    {
                        continue;
                    }
                    // The first TextBlock is the icon glyph; the label is the
                    // plain one after it.
                    if (text.FontFamily != null &&
                        text.FontFamily.Source.IndexOf("MDL2", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        continue;
                    }
                    label = text.Text;
                }
                if (label != null)
                {
                    return label;
                }
            }
            return Convert.ToString(item.Content);
        }

        private void OnNav(object sender, SelectionChangedEventArgs e)
        {
            var index = Nav.SelectedIndex;
            if (index < 0 || index >= _views.Count)
            {
                return;
            }
            UserControl view;
            try
            {
                view = EnsurePage(index);
            }
            catch (Exception ex)
            {
                App.Note("create page " + index + ": " + ex.Message);
                Ui.Tell("That section could not open: " + ex.Message, true);
                return;
            }
            ContentHost.Content = view;
            var page = view as IPage;
            if (page == null)
            {
                return;
            }
            try
            {
                page.Refresh(_state);
            }
            catch (Exception ex)
            {
                // A page that fails to paint still has to appear; say so in
                // the app instead of dying quietly.
                App.Note("open " + page.GetType().Name + ": " + ex.Message);
                Ui.Tell("That section could not open: " + ex.Message, true);
            }
        }

        private void OnSettings(object sender, RoutedEventArgs e)
        {
            if (_settings == null)
            {
                _settings = new SettingsWindow { Owner = this };
                _settings.Closed += delegate { _settings = null; };
            }
            if (_state != null)
            {
                _settings.Absorb(_state);
            }
            _settings.Show();
            if (_settings.WindowState == WindowState.Minimized)
            {
                _settings.WindowState = WindowState.Normal;
            }
            _settings.Activate();
        }

        /// <summary>
        /// Ctrl+1…9 jump straight to a page, Ctrl+0 opens Copy Me and Ctrl+,
        /// opens Settings. Kept here rather than on each page so the keys mean
        /// the same thing wherever the focus happens to be.
        /// </summary>
        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            if (e.Handled ||
                (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            {
                return;
            }

            if (e.Key == Key.Q &&
                (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
            {
                SetQuickBarHidden(!_quickHidden);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.OemComma)
            {
                OnSettings(this, null);
                e.Handled = true;
                return;
            }

            var index = -1;
            if (e.Key >= Key.D1 && e.Key <= Key.D9)
            {
                index = e.Key - Key.D1;
            }
            else if (e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9)
            {
                index = e.Key - Key.NumPad1;
            }
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0)
            {
                index = 9;
            }

            if (index >= 0 && index < Nav.Items.Count)
            {
                Nav.SelectedIndex = index;
                e.Handled = true;
            }
        }

        // -- window chrome -------------------------------------------------

        private void OnTitleBar(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }
            if (e.ClickCount == 2)
            {
                ToggleMaximise();
                return;
            }

            // A maximised window has no room to be dragged, which is exactly
            // when people try to.  Put it back to its normal size underneath
            // the cursor first - the same thing Windows itself does - so the
            // bar can be grabbed and moved from anywhere, at any time.
            if (WindowState == WindowState.Maximized)
            {
                UnmaximiseUnder(e);
            }

            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // the mouse button was already up
            }
        }

        /// <summary>
        /// Restore a maximised window so the pointer is still over the same
        /// part of the title bar it was holding, then let the drag carry on.
        /// </summary>
        private void UnmaximiseUnder(MouseButtonEventArgs e)
        {
            try
            {
                // Where the pointer is, in this window's own pixels and on
                // screen, taken before the size changes.
                var here = e.GetPosition(this);
                var screen = PointToScreen(here);
                var dpi = VisualTreeHelper.GetDpi(this);

                var ratioX = ActualWidth > 1.0
                    ? Math.Min(1.0, Math.Max(0.0, here.X / ActualWidth))
                    : 0.5;

                WindowState = WindowState.Normal;

                // Keep the grabbed part of the bar under the pointer, and never
                // let the bar end up above the top of the screen.
                var bar = Math.Min(Math.Max(here.Y, 12.0), 24.0);
                var left = screen.X / Math.Max(dpi.DpiScaleX, 0.01) - ratioX * Width;
                var top = screen.Y / Math.Max(dpi.DpiScaleY, 0.01) - bar;

                var work = SystemParameters.WorkArea;
                var minLeft = work.Left - Width + 160.0;
                var maxLeft = work.Left + work.Width - 160.0;
                Left = Math.Min(Math.Max(left, minLeft), maxLeft);
                Top = Math.Max(top, work.Top);
            }
            catch (Exception)
            {
                // A window that cannot be moved is worse than one that is not
                // exactly where it was let go.
            }
        }

        private void OnMinimise(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void OnMaximise(object sender, RoutedEventArgs e)
        {
            ToggleMaximise();
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void ToggleMaximise()
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        // -- toasts ---------------------------------------------------------

        public void Toast(string text, bool error)
        {
            ToastText.Text = text;
            ToastText.Foreground = Theme.Brush(error ? "Bad" : "Text");
            ToastCard.Visibility = Visibility.Visible;
            ToastCard.BeginAnimation(
                OpacityProperty,
                new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(150)));
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void FadeToast()
        {
            _toastTimer.Stop();
            var fade = new DoubleAnimation(1.0, 0.0, TimeSpan.FromMilliseconds(450));
            fade.Completed += delegate { ToastCard.Visibility = Visibility.Collapsed; };
            ToastCard.BeginAnimation(OpacityProperty, fade);
        }

        // -- floating quick bar ---------------------------------------------

        /// <summary>One entry in the Quick Bar palette.  The same catalog is
        /// used both for the buttons and for the right-click menu, so a new
        /// action only has to be described once.</summary>
        private sealed class QuickAction
        {
            public string Key { get; private set; }
            public string Label { get; private set; }
            public string Glyph { get; private set; }
            public string Tip { get; private set; }
            public Action Run { get; private set; }

            public QuickAction(string key, string label, string glyph,
                               string tip, Action run)
            {
                Key = key;
                Label = label;
                Glyph = glyph;
                Tip = tip;
                Run = run;
            }
        }

        private List<QuickAction> CreateQuickActions()
        {
            return new List<QuickAction>
            {
                new QuickAction("join", "Join ticked", "\uE71B",
                    "Send the ticked accounts to the channel picked on Voice",
                    delegate { VoicePage.QuickJoin(); }),
                new QuickAction("leave", "Leave voice", "\uE711",
                    "Every account leaves its voice channel",
                    delegate { VoicePage.QuickLeaveAll(); }),
                new QuickAction("play", "Everyone plays", "\uE768",
                    "Play the loaded track through every account in voice, once per channel",
                    delegate { VoicePage.QuickPlayEveryone(); }),
                new QuickAction("stopmusic", "Stop music", "\uE71A",
                    "Stop playback on every account",
                    delegate { VoicePage.QuickStop(); }),
                new QuickAction("mute", "Mute all", "\uE74F",
                    "Mute or unmute everyone who is in voice",
                    delegate { VoicePage.QuickMuteAll(); }),
                new QuickAction("deafen", "Deafen all", "\uE74F",
                    "Deafen or undeafen everyone who is in voice",
                    delegate { VoicePage.QuickDeafenAll(); }),
                new QuickAction("routing", "Routing", "\uE895",
                    "Open the Routing blueprint",
                    delegate { Ui.ShowPage("Routing"); }),
                new QuickAction("voice", "Voice", "\uE720",
                    "Open the Voice page",
                    delegate { Ui.ShowPage("Voice"); }),
                new QuickAction("followme", "Follow Me", "\uE716",
                    "Open Follow Me",
                    delegate { Ui.ShowPage("Follow Me"); }),
                new QuickAction("followtoggle", "Start / stop Follow Me", "\uE8FB",
                    "Start or stop the floating Follow Me synchronization",
                    delegate { ToggleQuickFollowMe(); }),
                new QuickAction("followjoin", "Join me", "\uE71B",
                    "Send Follow Me targets to the source account voice channel",
                    delegate { QuickFollowMe("join"); }),
                new QuickAction("followleave", "Leave me", "\uE711",
                    "Send Follow Me targets out of voice",
                    delegate { QuickFollowMe("leave"); }),
                new QuickAction("followcopy", "Copy my actions", "\uE896",
                    "Copy the source account voice state to Follow Me targets",
                    delegate { QuickFollowMe("copy"); }),
                new QuickAction("copyme", "Copy Me", "\uE896",
                    "Open Copy Me",
                    delegate { Ui.ShowPage("Copy Me"); }),
                new QuickAction("listen", "Live Listen", "\uE767",
                    "Open Live Listen",
                    delegate { Ui.ShowPage("Live Listen"); }),
                new QuickAction("accounts", "Accounts", "\uE716",
                    "Open Accounts",
                    delegate { Ui.ShowPage("Accounts"); }),
                new QuickAction("stoptop", "Stop routes", "\uE71A",
                    "Stop every running route plan",
                    delegate { StopQuickRoutes(); }),
                new QuickAction("theme", "Day / night", "\uE706",
                    "Switch between day and night",
                    delegate { OnTheme(this, null); }),
                new QuickAction("settings", "Settings", "\uE713",
                    "Open Settings",
                    delegate { OnSettings(this, null); })
            };
        }

        private async void QuickFollowMe(string action)
        {
            await Ui.Run("followMe.action", Json.New(new object[] {
                "action", action
            }), "Follow Me action failed");
        }

        private async void ToggleQuickFollowMe()
        {
            await Ui.Run("followMe.toggle", Json.New());
        }

        private void BuildQuickBar()
        {
            if (QuickBarActions == null)
            {
                return;
            }

            _quickKeys.Clear();
            var saved = UiSettings.Get(UiSettings.QuickBarKeysKey, "");
            if (saved.Length == 0)
            {
                _quickKeys.AddRange(new[]
                {
                    "join", "leave", "followme", "followjoin", "followleave", "followcopy", "play", "stopmusic", "mute", "deafen"
                });
            }
            else
            {
                foreach (var raw in saved.Split(','))
                {
                    var key = raw.Trim();
                    if (key.Length > 0 && !_quickKeys.Contains(key) &&
                        _quickCatalog.Any(action => action.Key == key))
                    {
                        _quickKeys.Add(key);
                    }
                }
            }

            if (_quickKeys.Count == 0)
            {
                _quickKeys.Add("leave");
            }

            RefreshQuickButtons();

            _quickCollapsed = UiSettings.GetFlag(UiSettings.QuickBarCollapsedKey, false);
            ApplyQuickBarCollapsed();

            _quickHidden = UiSettings.GetFlag(UiSettings.QuickBarHiddenKey, false);
            ApplyQuickBarVisibility();

            QuickBar.ContextMenu = BuildQuickBarMenu();
            var scheduledClamp = Dispatcher.BeginInvoke(new Action(ClampQuickBar),
                                  DispatcherPriority.ContextIdle);
        }

        private void RefreshQuickButtons()
        {
            if (QuickBarActions == null)
            {
                return;
            }
            QuickBarActions.Children.Clear();
            _quickLabels.Clear();
            _quickButtons.Clear();
            foreach (var key in _quickKeys)
            {
                var action = _quickCatalog.FirstOrDefault(one => one.Key == key);
                if (action != null)
                {
                    QuickBarActions.Children.Add(BuildQuickButton(action));
                }
            }
            RefreshQuickState(_state);
        }

        private Button BuildQuickButton(QuickAction action)
        {
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            var glyph = new TextBlock
            {
                Text = action.Glyph,
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Margin = new Thickness(0, 0, 7, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, "Text3");
            content.Children.Add(glyph);
            var label = new TextBlock
            {
                Text = action.Label,
                VerticalAlignment = VerticalAlignment.Center
            };
            content.Children.Add(label);

            var button = new Button
            {
                Content = content,
                Style = (Style)FindResource("BtnFlat"),
                MinHeight = 30,
                Padding = new Thickness(10, 0, 10, 0),
                Margin = new Thickness(0, 0, 4, 4),
                ToolTip = action.Tip
            };
            button.Click += delegate { action.Run(); };
            _quickLabels[action.Key] = label;
            _quickButtons[action.Key] = button;
            return button;
        }

        /// <summary>Paint the quick bar from the newest engine state.</summary>
        private void RefreshQuickState(EngineState state)
        {
            if (state == null || _quickButtons.Count == 0)
            {
                return;
            }
            var inVoice = state.Accounts.Where(one => one.InVoice).ToList();
            var muted = inVoice.Count(one => one.SelfMute);
            var deafened = inVoice.Count(one => one.SelfDeaf);
            var playing = state.Accounts.Any(one => one.Playing);

            var allMuted = inVoice.Count > 0 && muted == inVoice.Count;
            var allDeaf = inVoice.Count > 0 && deafened == inVoice.Count;

            SetQuickState("join", "Join ticked", true, false);
            SetQuickState("leave",
                inVoice.Count == 0
                    ? "Leave voice"
                    : "Leave voice (" + inVoice.Count + ")",
                inVoice.Count > 0, false);
            SetQuickState("mute",
                allMuted ? "Unmute all" : "Mute all",
                inVoice.Count > 0, allMuted);
            SetQuickState("deafen",
                allDeaf ? "Undeafen all" : "Deafen all",
                inVoice.Count > 0, allDeaf);
            SetQuickState("play", "Everyone plays", inVoice.Count > 0, false);
            SetQuickState("stopmusic", "Stop music", playing, false);
        }

        private void SetQuickState(string key, string text, bool enabled,
                                   bool active)
        {
            TextBlock label;
            if (_quickLabels.TryGetValue(key, out label))
            {
                label.Text = text;
            }
            Button button;
            if (!_quickButtons.TryGetValue(key, out button))
            {
                return;
            }
            button.IsEnabled = enabled;
            button.Opacity = enabled ? 1.0 : 0.45;
            if (active)
            {
                button.SetResourceReference(Button.BackgroundProperty, "Acc");
                button.SetResourceReference(Button.ForegroundProperty, "OnAcc");
            }
            else
            {
                button.ClearValue(Button.BackgroundProperty);
                button.ClearValue(Button.ForegroundProperty);
            }
        }

        private ContextMenu BuildQuickBarMenu()
        {
            var menu = new ContextMenu();
            foreach (var action in _quickCatalog)
            {
                var item = new MenuItem
                {
                    Header = action.Label,
                    IsCheckable = true,
                    IsChecked = _quickKeys.Contains(action.Key),
                    Tag = action.Key
                };
                item.Click += OnQuickActionToggled;
                menu.Items.Add(item);
            }

            menu.Items.Add(new Separator());

            var reset = new MenuItem { Header = "Reset to defaults" };
            reset.Click += delegate
            {
                UiSettings.Remove(UiSettings.QuickBarKeysKey);
                BuildQuickBar();
                Ui.Tell("Quick actions reset.");
            };
            menu.Items.Add(reset);

            var hide = new MenuItem { Header = "Hide quick bar" };
            hide.Click += delegate { SetQuickBarHidden(true); };
            menu.Items.Add(hide);
            return menu;
        }

        private void OnQuickActionToggled(object sender, RoutedEventArgs e)
        {
            var item = sender as MenuItem;
            if (item == null)
            {
                return;
            }
            var key = Convert.ToString(item.Tag);
            if (item.IsChecked)
            {
                if (!_quickKeys.Contains(key))
                {
                    _quickKeys.Add(key);
                }
            }
            else
            {
                _quickKeys.Remove(key);
            }

            if (_quickKeys.Count == 0)
            {
                // A bar with no buttons would look broken; keep the one the
                // user just clicked and say why.
                _quickKeys.Add(key);
                item.IsChecked = true;
                Ui.Tell("Keep at least one quick action.", true);
            }

            UiSettings.Set(UiSettings.QuickBarKeysKey, string.Join(",", _quickKeys));
            RefreshQuickButtons();
            ClampQuickBar();
        }

        private void OnQuickBarCollapse(object sender, RoutedEventArgs e)
        {
            SetQuickBarCollapsed(!_quickCollapsed);
        }

        private void SetQuickBarCollapsed(bool collapsed)
        {
            _quickCollapsed = collapsed;
            UiSettings.Set(UiSettings.QuickBarCollapsedKey, collapsed);
            ApplyQuickBarCollapsed();
        }

        private void ApplyQuickBarCollapsed()
        {
            if (QuickBarActions == null)
            {
                return;
            }
            QuickBarActions.Visibility = _quickCollapsed
                ? Visibility.Collapsed
                : Visibility.Visible;
            QuickBarCollapseButton.Content = _quickCollapsed ? "\uE70D" : "\uE70E";
            QuickBarCollapseButton.ToolTip = _quickCollapsed
                ? "Show the buttons"
                : "Fold the buttons away";
            QuickBar.Padding = _quickCollapsed
                ? new Thickness(8, 6, 8, 6)
                : new Thickness(8);
            var scheduledClamp = Dispatcher.BeginInvoke(new Action(ClampQuickBar),
                                  DispatcherPriority.Loaded);
        }

        private void OnQuickBarHide(object sender, RoutedEventArgs e)
        {
            SetQuickBarHidden(true);
        }

        private void OnToggleQuickBar(object sender, RoutedEventArgs e)
        {
            SetQuickBarHidden(!_quickHidden);
        }

        private void SetQuickBarHidden(bool hidden)
        {
            _quickHidden = hidden;
            UiSettings.Set(UiSettings.QuickBarHiddenKey, hidden);
            ApplyQuickBarVisibility();
            Ui.Tell(hidden
                ? "Quick bar hidden. Ctrl+Shift+Q brings it back."
                : "Quick bar shown. Drag it anywhere, right-click to choose its buttons.");
        }

        /// <summary>Used by Settings so a hidden bar can be brought back
        /// without knowing the shortcut.</summary>
        public void ShowQuickBar()
        {
            SetQuickBarHidden(false);
        }

        /// <summary>Forget the chosen buttons, position and folded state,
        /// then put the bar back at its default spot.</summary>
        public void ResetQuickBar()
        {
            UiSettings.Remove(UiSettings.QuickBarKeysKey);
            UiSettings.Remove(UiSettings.QuickBarXKey);
            UiSettings.Remove(UiSettings.QuickBarYKey);
            UiSettings.Remove(UiSettings.QuickBarCollapsedKey);
            UiSettings.Remove(UiSettings.QuickBarHiddenKey);
            _quickPlaceTries = 0;
            BuildQuickBar();
            PlaceQuickBar();
        }

        private void ApplyQuickBarVisibility()
        {
            if (QuickBar == null)
            {
                return;
            }
            // Hidden, not Collapsed: the bar still measures itself while it
            // is away, so its saved position is known the moment it returns.
            QuickBar.Visibility = _quickHidden
                ? Visibility.Hidden
                : Visibility.Visible;
            if (QuickBarButton != null)
            {
                QuickBarButton.Opacity = _quickHidden ? 0.45 : 1.0;
            }
        }

        // -- floating quick bar -------------------------------------------
        //
        // Inside the window the bar disappears with Alvoxa.  Pinning it moves
        // the very same bar into a small always-on-top window, so it stays
        // over other programs even when the main window is minimised.

        private Window _quickWindow;
        private System.Drawing.Point _quickScreenOrigin;

        private void OnToggleQuickFloat(object sender, RoutedEventArgs e)
        {
            SetQuickFloating(_quickWindow == null, true);
        }

        public void SetQuickFloating(bool on, bool tell)
        {
            if (on == (_quickWindow != null) || QuickBar == null)
            {
                return;
            }
            if (on)
            {
                var host = new Border { Background = Brushes.Transparent };
                QuickBarLayer.Children.Remove(QuickBar);
                host.Child = QuickBar;

                var dpi = VisualTreeHelper.GetDpi(this);
                var origin = new Point(0, 0);
                try
                {
                    origin = QuickBarLayer.PointToScreen(new Point(0, 0));
                }
                catch (InvalidOperationException)
                {
                }

                var window = new Window
                {
                    Title = "Alvoxa quick actions",
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    Topmost = true,
                    ResizeMode = ResizeMode.NoResize,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    Content = host,
                    ShowActivated = false,
                    Owner = null
                };
                var x = UiSettings.Get(UiSettings.QuickBarXKey, "");
                var y = UiSettings.Get(UiSettings.QuickBarYKey, "");
                double left;
                double top;
                if (double.TryParse(x, out left) && double.TryParse(y, out top))
                {
                    window.Left = origin.X / dpi.DpiScaleX + left;
                    window.Top = origin.Y / dpi.DpiScaleY + top;
                }
                else
                {
                    window.Left = origin.X / dpi.DpiScaleX + 24;
                    window.Top = origin.Y / dpi.DpiScaleY + 24;
                }
                _quickWindow = window;
                window.Show();
                if (QuickBarPinButton != null)
                {
                    QuickBarPinButton.Opacity = 1.0;
                    QuickBarPinButton.ToolTip = "Pinned above every window — click to put it back";
                }
                UiSettings.Set("quick_floating", true);
                if (tell)
                {
                    Ui.Tell("Quick actions stay above every window now, even when " +
                            "Alvoxa is minimised.");
                }
            }
            else
            {
                var window = _quickWindow;
                _quickWindow = null;
                var host = window.Content as Border;
                if (host != null)
                {
                    host.Child = null;
                }
                window.Content = null;
                try
                {
                    window.Close();
                }
                catch (InvalidOperationException)
                {
                }
                QuickBarLayer.Children.Add(QuickBar);
                PlaceQuickBar();
                if (QuickBarPinButton != null)
                {
                    QuickBarPinButton.Opacity = 0.6;
                    QuickBarPinButton.ToolTip = "Float above every window, even when Alvoxa is minimised";
                }
                UiSettings.Set("quick_floating", false);
                if (tell)
                {
                    Ui.Tell("Quick actions are back inside the window.");
                }
            }
        }

        private void PlaceQuickBar()
        {
            if (QuickBar == null || QuickBarLayer == null || _quickWindow != null)
            {
                return;
            }
            if (QuickBarLayer.ActualWidth < 1.0 || QuickBar.ActualWidth < 1.0)
            {
                if (_quickPlaceTries++ < 20)
                {
                    var scheduledPlace = Dispatcher.BeginInvoke(
                        new Action(PlaceQuickBar), DispatcherPriority.Loaded);
                }
                return;
            }

            double x;
            double y;
            var hasX = double.TryParse(UiSettings.Get(UiSettings.QuickBarXKey, ""), out x);
            var hasY = double.TryParse(UiSettings.Get(UiSettings.QuickBarYKey, ""), out y);
            double viewW;
            double viewH;
            QuickBarViewport(out viewW, out viewH);
            if (!hasX || !hasY)
            {
                var width = Math.Max(QuickBar.ActualWidth, QuickBar.DesiredSize.Width);
                x = viewW - width - 28.0;
                y = 18.0;
            }
            App.Note(string.Format(
                "quickbar place canvas={0}x{1} view={2}x{3} bar={4}x{5} window={6}x{7} x={8} y={9}",
                (int)QuickBarLayer.ActualWidth, (int)QuickBarLayer.ActualHeight,
                (int)viewW, (int)viewH,
                (int)QuickBar.ActualWidth, (int)QuickBar.ActualHeight,
                (int)ActualWidth, (int)ActualHeight,
                (int)x, (int)y));
            SetQuickBarPosition(x, y);
            _quickPlaceTries = 0;
        }

        /// <summary>The part of the quick-bar canvas the user can actually
        /// see.  The canvas normally matches the page area, but the page can
        /// be wider than the window while a layout is still settling, so the
        /// window edge is the final authority.</summary>
        private void QuickBarViewport(out double width, out double height)
        {
            width = QuickBarLayer.ActualWidth;
            height = QuickBarLayer.ActualHeight;
            try
            {
                var origin = QuickBarLayer.TransformToAncestor(this)
                    .Transform(new Point(0, 0));
                var visibleW = Math.Max(0.0, ActualWidth - origin.X);
                var visibleH = Math.Max(0.0, ActualHeight - origin.Y);
                if (visibleW > 0.0)
                {
                    width = Math.Min(width <= 0.0 ? visibleW : width, visibleW);
                }
                if (visibleH > 0.0)
                {
                    height = Math.Min(height <= 0.0 ? visibleH : height, visibleH);
                }
            }
            catch (InvalidOperationException)
            {
                // Not in the visual tree yet; the canvas size is all we have.
            }
        }

        private void ClampQuickBar()
        {
            if (QuickBar == null || QuickBarLayer == null || _quickWindow != null ||
                QuickBar.Visibility == Visibility.Collapsed)
            {
                return;
            }
            var left = Canvas.GetLeft(QuickBar);
            var top = Canvas.GetTop(QuickBar);
            if (double.IsNaN(left) || double.IsNaN(top))
            {
                return;
            }
            SetQuickBarPosition(left, top);
        }

        private void SetQuickBarPosition(double x, double y)
        {
            if (QuickBar == null || QuickBarLayer == null)
            {
                return;
            }
            // DesiredSize is the measured width, which is already correct
            // while the first arrange is still pending; ActualWidth is not.
            var width = Math.Max(QuickBar.ActualWidth, QuickBar.DesiredSize.Width);
            var height = Math.Max(QuickBar.ActualHeight, QuickBar.DesiredSize.Height);
            double viewW;
            double viewH;
            QuickBarViewport(out viewW, out viewH);
            var maxX = Math.Max(0.0, viewW - width);
            var maxY = Math.Max(0.0, viewH - height);
            Canvas.SetLeft(QuickBar, Math.Max(0.0, Math.Min(x, maxX)));
            Canvas.SetTop(QuickBar, Math.Max(0.0, Math.Min(y, maxY)));
        }

        private void OnQuickBarDragStart(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left ||
                FindQuickBarButton(e.OriginalSource as DependencyObject) != null)
            {
                return;
            }

            _quickDragging = true;
            if (_quickWindow != null)
            {
                _quickScreenOrigin = System.Windows.Forms.Cursor.Position;
                _quickDragX = _quickWindow.Left;
                _quickDragY = _quickWindow.Top;
                QuickBarHeader.CaptureMouse();
                e.Handled = true;
                return;
            }
            _quickDragOrigin = e.GetPosition(QuickBarLayer);
            _quickDragX = Canvas.GetLeft(QuickBar);
            _quickDragY = Canvas.GetTop(QuickBar);
            if (double.IsNaN(_quickDragX))
            {
                _quickDragX = 0.0;
            }
            if (double.IsNaN(_quickDragY))
            {
                _quickDragY = 0.0;
            }
            QuickBarHeader.CaptureMouse();
            e.Handled = true;
        }

        private void OnQuickBarDragMove(object sender, MouseEventArgs e)
        {
            if (!_quickDragging)
            {
                return;
            }
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                OnQuickBarDragEnd(sender, e);
                return;
            }

            if (_quickWindow != null)
            {
                var now = System.Windows.Forms.Cursor.Position;
                var dpi = VisualTreeHelper.GetDpi(this);
                _quickWindow.Left = _quickDragX +
                                    (now.X - _quickScreenOrigin.X) / dpi.DpiScaleX;
                _quickWindow.Top = _quickDragY +
                                   (now.Y - _quickScreenOrigin.Y) / dpi.DpiScaleY;
                return;
            }

            var point = e.GetPosition(QuickBarLayer);
            SetQuickBarPosition(_quickDragX + (point.X - _quickDragOrigin.X),
                                _quickDragY + (point.Y - _quickDragOrigin.Y));
        }

        private void OnQuickBarDragEnd(object sender, MouseEventArgs e)
        {
            if (!_quickDragging)
            {
                return;
            }
            _quickDragging = false;
            if (QuickBarHeader.IsMouseCaptured)
            {
                QuickBarHeader.ReleaseMouseCapture();
            }
            if (_quickWindow != null)
            {
                return;
            }
            UiSettings.Set(UiSettings.QuickBarXKey,
                           Math.Round(Canvas.GetLeft(QuickBar)).ToString());
            UiSettings.Set(UiSettings.QuickBarYKey,
                           Math.Round(Canvas.GetTop(QuickBar)).ToString());
        }

        private static Button FindQuickBarButton(DependencyObject node)
        {
            while (node != null)
            {
                var button = node as Button;
                if (button != null)
                {
                    return button;
                }
                node = VisualTreeHelper.GetParent(node);
            }
            return null;
        }

        private async void StopQuickRoutes()
        {
            var reply = await Ui.Run("voice.routeStop", Json.New(),
                                     "could not stop routes");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Route plans stopped."));
            }
        }

        // -- how big the window is allowed to get ---------------------------

        /// <summary>
        /// This window draws its own frame, which means Windows sizes it to the
        /// whole screen and then adds a little more for the grab border - so a
        /// maximised window ends up 16px taller than the screen and the bottom
        /// strip (the status line, a page's composer, the rail's Settings row)
        /// slides off the edge where it cannot be clicked or seen.
        ///
        /// Handing Windows the monitor's *work area* instead - the screen minus
        /// the taskbar - keeps the whole window on screen and the taskbar
        /// reachable, which is what a maximised window is supposed to be.
        /// </summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);

            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var source = System.Windows.Interop.HwndSource.FromHwnd(handle);
            if (source != null)
            {
                source.AddHook(OnWindowMessage);
            }
        }

        private const int WmGetMinMaxInfo = 0x0024;

        private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WmGetMinMaxInfo)
            {
                return IntPtr.Zero;
            }

            var monitor = MonitorFromWindow(hwnd, 2);
            if (monitor == IntPtr.Zero)
            {
                return IntPtr.Zero;
            }

            var screen = new MonitorInfo();
            screen.Size = Marshal.SizeOf(typeof(MonitorInfo));
            if (!GetMonitorInfo(monitor, ref screen))
            {
                return IntPtr.Zero;
            }

            var info = (MinMaxInfo)Marshal.PtrToStructure(lParam, typeof(MinMaxInfo));

            info.MaxPosition.X = screen.Work.Left - screen.Monitor.Left;
            info.MaxPosition.Y = screen.Work.Top - screen.Monitor.Top;
            info.MaxSize.X = screen.Work.Right - screen.Work.Left;
            info.MaxSize.Y = screen.Work.Bottom - screen.Work.Top;

            // The window's own smallest size, in the pixels Windows is asking
            // about: the frame is drawn here, so WPF's own answer would have
            // gone missing.
            var dpi = VisualTreeHelper.GetDpi(this);
            if (MinWidth > 0.0)
            {
                info.MinTrackSize.X = (int)Math.Ceiling(MinWidth * Math.Max(dpi.DpiScaleX, 0.5));
            }
            if (MinHeight > 0.0)
            {
                info.MinTrackSize.Y = (int)Math.Ceiling(MinHeight * Math.Max(dpi.DpiScaleY, 0.5));
            }

            // Never let the ceiling sit below the floor, whatever the DPI.
            info.MaxTrackSize.X = Math.Max(info.MaxTrackSize.X, info.MaxSize.X);
            info.MaxTrackSize.Y = Math.Max(info.MaxTrackSize.Y, info.MaxSize.Y);

            Marshal.StructureToPtr(info, lParam, true);
            handled = true;
            return IntPtr.Zero;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Point32
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MinMaxInfo
        {
            public Point32 Reserved;
            public Point32 MaxSize;
            public Point32 MaxPosition;
            public Point32 MinTrackSize;
            public Point32 MaxTrackSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect32
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public Rect32 Monitor;
            public Rect32 Work;
            public int Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    }
}
