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
        // Kept in step with the order of the items in the nav rail.
        private readonly List<UserControl> _views = new List<UserControl>();
        private readonly DispatcherTimer _toastTimer;

        private readonly DashboardView _dashboard;
        private readonly VoiceView _voice;
        private EngineState _state;
        private bool _starting;

        private SettingsWindow _settings;
        private CaptchaWindow _captcha;
        private string _captchaShowing = "";

        /// <summary>True when the nav rail is showing icons only.</summary>
        private bool _railCollapsed;

        public MainWindow()
        {
            InitializeComponent();

            _dashboard = new DashboardView();
            _voice = new VoiceView();
            _views.Add(_dashboard);
            _views.Add(new AccountsView());
            _views.Add(new JoinServerView());
            _views.Add(new ServersView());
            _views.Add(new MiniDiscordView());
            _views.Add(_voice);
            _views.Add(new ListenView());
            _views.Add(new RoutingView());
            _views.Add(new ReactionsView());
            _views.Add(new CopyMeView());
            _views.Add(new PasteMeView());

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
            Closing += delegate { App.Client.Dispose(); };

            PaintTheme();
            _railCollapsed = UiSettings.GetFlag(UiSettings.RailKey, false);
            ApplyRail(_railCollapsed, false);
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
            Nav.SelectedIndex = 0;
            if (!await StartEngine())
            {
                return;
            }

            // The desktop app is the only thing that connects the stored
            // accounts; the engine leaves them alone on purpose.
            await Ui.Run("accounts.connectAll", Json.New(), "could not connect the accounts");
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
            get { return _voice; }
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
            ContentHost.Content = _views[index];
            var page = _views[index] as IPage;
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
