using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Alvoxa
{
    /// <summary>
    /// The embedded browser, and the only place it is used.
    ///
    /// Discord sometimes answers a request with "prove you are human". The
    /// engine parks that challenge and waits; this window puts it on screen in
    /// a real browser, and whatever the browser produces is handed straight
    /// back. The request the engine already had open then finishes on its own -
    /// there is no second attempt to get right.
    ///
    /// The page is served from a throwaway https host mapped onto the app's own
    /// Assets folder, because the CAPTCHA service refuses to render for a page
    /// with no real origin.
    /// </summary>
    public partial class CaptchaWindow : Window
    {
        /// <summary>
        /// The origin the challenge is rendered on.  Discord's site keys are
        /// registered to discord.com, and both hCaptcha and reCAPTCHA check
        /// the page's origin before they hand out a token.  Mapping the
        /// folder under that name gives the page the origin Discord expects
        /// without loading the real site.
        /// </summary>
        private const string Host = "discord.com";

        private readonly CaptchaState _request;
        private bool _answered;
        private bool _starting = true;
        private bool _resultShown;
        private readonly DispatcherTimer _resultTimer;
        private readonly DispatcherTimer _waitTimer;

        public CaptchaWindow(CaptchaState request)
        {
            InitializeComponent();
            _request = request ?? new CaptchaState();
            _resultTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            _resultTimer.Tick += delegate
            {
                _resultTimer.Stop();
                Close();
            };

            // A response Discord never answers used to leave the window
            // disabled for good, which looked exactly like "the verification
            // is stuck".  Give it a minute, then let the user try again.
            _waitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            _waitTimer.Tick += delegate
            {
                _waitTimer.Stop();
                if (_resultShown)
                {
                    return;
                }
                _answered = false;
                Browser.IsEnabled = true;
                StateText.Text = "Discord did not answer. Solve the challenge again, " +
                                 "or close this and retry the action.";
            };

            WhoText.Text = _request.AccountName.Length > 0
                ? _request.AccountName + " needs to pass a check"
                : "An account needs to pass a check";

            Loaded += OnLoaded;
        }

        public void ApplyState(CaptchaState state)
        {
            if (state == null || state.Id != _request.Id)
            {
                return;
            }

            if (state.Status == "checking")
            {
                _answered = true;
                Browser.IsEnabled = false;
                StateText.Text = "Response sent. Waiting for Discord to check it...";
                _waitTimer.Stop();
                _waitTimer.Start();
            }
            else if (state.Status == "accepted" && !_resultShown)
            {
                _waitTimer.Stop();
                _resultShown = true;
                Browser.Visibility = Visibility.Collapsed;
                Fallback.Visibility = Visibility.Visible;
                FallbackTitle.Text = "Verification accepted";
                FallbackText.Text = state.Message.Length == 0
                    ? "Discord accepted the response."
                    : state.Message;
                StateText.Text = "Discord accepted the response.";
                _resultTimer.Start();
            }
            else if (state.Status == "rejected" && !_resultShown)
            {
                _waitTimer.Stop();
                _resultShown = true;
                ShowFallback("Discord did not accept the response",
                    state.Message.Length == 0
                        ? "Retry the action. Discord may ask for a new challenge."
                        : state.Message);
                StateText.Text = "The response was rejected.";
            }
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_request.SiteKey.Length == 0)
            {
                ShowFallback("Nothing to solve",
                    "Discord did not send a site key with this challenge, so there is " +
                    "nothing the browser can show. Try the action again.");
                return;
            }

            if (!string.Equals(_request.Service, "hcaptcha", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(_request.Service, "recaptcha", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(_request.Service, "recaptcha_enterprise", StringComparison.OrdinalIgnoreCase))
            {
                ShowFallback("Not supported yet",
                    "This challenge wants " + _request.Service + ", which the embedded " +
                    "browser cannot show. Try the action again in a moment.");
                return;
            }

            try
            {
                var fixedRuntime = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory, "WebView2Runtime");
                if (!File.Exists(Path.Combine(fixedRuntime, "msedgewebview2.exe")))
                {
                    fixedRuntime = null;
                }

                var runtime = CoreWebView2Environment.GetAvailableBrowserVersionString(fixedRuntime);
                if (string.IsNullOrEmpty(runtime))
                {
                    ShowFallback("The browser is missing",
                        "The WebView2 runtime is not included and is not installed, so the " +
                        "embedded browser cannot start. Install the \"Microsoft Edge " +
                        "WebView2 Runtime\" and try again.");
                    return;
                }

                var userDataFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Alvoxa",
                    "WebView2");
                Directory.CreateDirectory(userDataFolder);
                var environment = await CoreWebView2Environment.CreateAsync(
                    fixedRuntime, userDataFolder);
                await Browser.EnsureCoreWebView2Async(environment);

                var core = Browser.CoreWebView2;
                core.Settings.AreDefaultContextMenusEnabled = false;
                core.Settings.AreBrowserAcceleratorKeysEnabled = false;
                core.Settings.IsStatusBarEnabled = false;

                var assets = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets");
                core.SetVirtualHostNameToFolderMapping(
                    Host, assets, CoreWebView2HostResourceAccessKind.Allow);

                core.WebMessageReceived += OnBrowserMessage;

                Browser.Visibility = Visibility.Visible;
                Fallback.Visibility = Visibility.Collapsed;
                _starting = false;
                Navigate();
            }
            catch (Exception ex)
            {
                ShowFallback("The browser would not start",
                    ex.Message + "\n\nYou can still solve this in a normal browser, then " +
                    "try the action again here.");
            }
        }

        private void Navigate()
        {
            var url = "https://" + Host + "/captcha.html"
                      + "?sitekey=" + Uri.EscapeDataString(_request.SiteKey)
                      + "&service=" + Uri.EscapeDataString(_request.Service)
                      + "&rqdata=" + Uri.EscapeDataString(_request.RqData)
                      + "&invisible=" + (_request.Invisible ? "1" : "0");
            try
            {
                Browser.CoreWebView2.Navigate(url);
                StateText.Text = "waiting for the challenge…";
            }
            catch (Exception ex)
            {
                StateText.Text = "could not load the challenge: " + ex.Message;
            }
        }

        private void ShowFallback(string title, string text)
        {
            _starting = false;
            Browser.Visibility = Visibility.Collapsed;
            Fallback.Visibility = Visibility.Visible;
            FallbackTitle.Text = title;
            FallbackText.Text = text;
            StateText.Text = "nothing to solve here";
        }

        private void OnBrowserMessage(object sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            string raw;
            try
            {
                raw = e.TryGetWebMessageAsString();
            }
            catch (Exception)
            {
                return;
            }

            var message = Json.Obj(Json.Parse(raw));
            if (message == null)
            {
                return;
            }

            var kind = Json.Get(message, "kind");
            if (kind == "token")
            {
                Submit(Json.Get(message, "token"));
                return;
            }

            var text = Json.Get(message, "text");
            if (text.Length > 0)
            {
                StateText.Text = text;
            }
        }

        /// <summary>Send the response and wait for Discord's decision.</summary>
        private async void Submit(string token)
        {
            if (_answered || token.Length == 0)
            {
                return;
            }
            _answered = true;
            Browser.IsEnabled = false;
            var reply = await Ui.Run("captcha.solve",
                                     Json.New(new object[] { "id", _request.Id, "key", token }),
                                     "could not send the verification");
            if (reply == null)
            {
                _answered = false;
                Browser.IsEnabled = true;
                StateText.Text = "Could not send the response. Try again.";
                return;
            }
            StateText.Text = "Response sent. Waiting for Discord to check it...";
            _waitTimer.Stop();
            _waitTimer.Start();
        }

        private void OnReload(object sender, RoutedEventArgs e)
        {
            if (!_starting && Browser.CoreWebView2 != null)
            {
                Navigate();
            }
        }

        private void OnTitleBar(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // released mid-drag
                }
            }
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);

            if (_request.Id.Length > 0)
            {
                // Before submission this cancels the waiting request; after
                // submission it dismisses the result window.
                _ = Ui.Run("captcha.cancel", Json.New(new object[] { "id", _request.Id }),
                           "nothing to cancel");
                _answered = true;
            }

            _resultTimer.Stop();
            _waitTimer.Stop();

            try
            {
                Browser.Dispose();
            }
            catch (Exception)
            {
                // the browser was never started
            }
        }
    }
}
