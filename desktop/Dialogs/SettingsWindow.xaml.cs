using System;
using System.IO;
using System.Windows;
using System.Windows.Input;

namespace Alvoxa
{
    /// <summary>
    /// The settings popup: appearance, where the files live, and the warning
    /// that belongs next to a self-bot.
    ///
    /// It shares the application's palette, so switching theme from in here
    /// repaints this window at the same moment as everything behind it.
    /// </summary>
    public partial class SettingsWindow : Window
    {
        public SettingsWindow()
        {
            InitializeComponent();

            Theme.Changed += OnThemeChanged;
            Closed += delegate { Theme.Changed -= OnThemeChanged; };
            KeyDown += OnKeyDown;

            RefreshPaths();
            RefreshEngine();
            RefreshDownloadLayout();
            PaintChoice();
        }

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                Close();
                e.Handled = true;
            }
        }

        private void OnNight(object sender, RoutedEventArgs e)
        {
            ChooseTheme(Theme.Night);
        }        private void OnDay(object sender, RoutedEventArgs e)
        {
            ChooseTheme(Theme.Day);
        }

        /// <summary>The account file, handed down by the engine when it knows.</summary>
        public static string AccountsFile = "";

        private void OnThemeChanged()
        {
            PaintChoice();
        }

        private void ChooseTheme(string name)
        {
            Theme.Apply(name);
            UiSettings.Set(UiSettings.ThemeKey, name);
            PaintChoice();
            SavedHint.Text = name == Theme.Day ? "Day mode saved." : "Night mode saved.";
        }

        private void PaintChoice()
        {
            var night = Theme.IsNight;
            NightButton.Style = (Style)FindResource(night ? "ChoiceOn" : "ChoiceOff");
            DayButton.Style = (Style)FindResource(night ? "ChoiceOff" : "ChoiceOn");

            ThemeHint.Text = night
                ? "Night: dark surfaces with the white mark."
                : "Day: light surfaces with the black mark.";
        }

        private void RefreshPaths()
        {
            AccountsPath.Text = AccountsFile.Length > 0
                ? AccountsFile
                : "not known yet - the engine reports it when it starts";

            UiPath.Text = UiSettings.FilePath;
        }

        private void RefreshDownloadLayout()
        {
            var expiry = AssetDownloadPreferences.GetExpiryUtc();
            if (!expiry.HasValue)
            {
                DownloadLayoutHint.Text = "No layout is saved. Copy Me will ask on the next download.";
                ResetDownloadLayoutButton.IsEnabled = false;
                return;
            }

            DownloadLayoutHint.Text = "A layout is saved until " +
                expiry.Value.ToLocalTime().ToString("g") + ".";
            ResetDownloadLayoutButton.IsEnabled = true;
        }

        private void OnResetDownloadLayout(object sender, RoutedEventArgs e)
        {
            AssetDownloadPreferences.Clear();
            RefreshDownloadLayout();
            SavedHint.Text = "Copy Me will ask for a layout next time.";
        }

        private void RefreshEngine()
        {
            var state = App.LastState;
            if (state == null)
            {
                EngineLine.Text = "The engine has not reported in yet.";
                return;
            }

            var accounts = state.Accounts.Count;
            var online = 0;
            foreach (var account in state.Accounts)
            {
                if (account.LoggedIn)
                {
                    online++;
                }
            }

            EngineLine.Text = string.Format(
                "{0} - {1} account{2}, {3} online.",
                state.Name.Length > 0 ? state.Name : "Alvoxa",
                accounts, accounts == 1 ? "" : "s", online);
            VersionLine.Text = "Version " + state.Version + "  ·  beta software";
        }

        private void OnOpenFolder(object sender, RoutedEventArgs e)
        {
            var target = AccountsFile.Length > 0
                ? System.IO.Path.GetDirectoryName(AccountsFile)
                : App.ProjectRoot;
            Ui.Open(target);
        }

        private void OnOpenLog(object sender, RoutedEventArgs e)
        {
            Ui.Open(System.IO.Path.Combine(App.ProjectRoot, "logs"));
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
                    // the button came up mid-drag; nothing to do
                }
            }
        }

        private void OnClose(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>Refreshed by the window whenever a new snapshot arrives.</summary>
        public void Absorb(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            RefreshEngine();
            RefreshPaths();
        }
    }
}
