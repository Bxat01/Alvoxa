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
            AutosaveCheck.IsChecked = UiSettings.Get("routing_autosave", "1") != "0";
            PaintChoice();
        }

        private void OnAutosaveChanged(object sender, RoutedEventArgs e)
        {
            var on = AutosaveCheck.IsChecked == true;
            UiSettings.Set("routing_autosave", on ? "1" : "0");
            if (SavedHint != null)
            {
                SavedHint.Text = on
                    ? "Routing autosave is on."
                    : "Routing autosave is off. Ctrl+S still saves.";
            }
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

            DownloadLayoutHint.Text = expiry.Value.Year > 9000
                ? "A layout is saved forever."
                : "A layout is saved until " +
                  expiry.Value.ToLocalTime().ToString("g") + ".";
            ResetDownloadLayoutButton.IsEnabled = true;
        }

        private void OnResetDownloadLayout(object sender, RoutedEventArgs e)
        {
            AssetDownloadPreferences.Clear();
            RefreshDownloadLayout();
            SavedHint.Text = "Copy Me will ask for a layout next time.";
        }

        private void OnOpenDocs(object sender, RoutedEventArgs e)
        {
            var path = FindDocs();
            if (path.Length == 0)
            {
                Ui.Tell("The guide (docs\\HOW-TO.md) was not found next to the app.", true);
                return;
            }
            Ui.Open(path);
        }

        /// <summary>The guide ships in docs\ beside the project; a built exe sits
        /// a couple of folders deeper, so walk up until it is found.</summary>
        private static string FindDocs()
        {
            var folder = AppDomain.CurrentDomain.BaseDirectory;
            for (var i = 0; i < 5 && !string.IsNullOrEmpty(folder); i++)
            {
                var candidate = System.IO.Path.Combine(folder, "docs", "HOW-TO.md");
                if (System.IO.File.Exists(candidate))
                {
                    return candidate;
                }
                var parent = System.IO.Directory.GetParent(folder);
                folder = parent == null ? "" : parent.FullName;
            }
            return "";
        }

        private void OnExportSettings(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save every Alvoxa setting",
                Filter = "Alvoxa backup (*.zip)|*.zip",
                FileName = "Alvoxa-settings-" + DateTime.Now.ToString("yyyy-MM-dd") + ".zip",
                AddExtension = true,
                DefaultExt = ".zip"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            try
            {
                var message = SettingsBackup.Export(dialog.FileName);
                BackupHint.Text = message;
                Ui.Tell(message);
            }
            catch (Exception ex)
            {
                BackupHint.Text = "Could not save the backup: " + ex.Message;
                Ui.Tell("Could not save the backup: " + ex.Message, true);
            }
        }

        private void OnImportSettings(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Restore Alvoxa settings",
                Filter = "Alvoxa backup (*.zip)|*.zip|All files|*.*"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }
            if (!Ui.Ask("Restore from this backup?",
                        "The accounts, music, routing maps and window settings in " +
                        System.IO.Path.GetFileName(dialog.FileName) +
                        " replace the current ones. A copy of each replaced file is " +
                        "kept with .before-restore next to it.",
                        "Restore", "Cancel"))
            {
                return;
            }
            try
            {
                var message = SettingsBackup.Import(dialog.FileName);
                BackupHint.Text = message;
                Ui.Tell(message);
                Ui.Tell("Close and reopen Alvoxa so the restored settings are loaded.");
            }
            catch (Exception ex)
            {
                BackupHint.Text = "Could not restore: " + ex.Message;
                Ui.Tell("Could not restore: " + ex.Message, true);
            }
        }

        private void OnClearImageCache(object sender, RoutedEventArgs e)
        {
            if (!Ui.Ask("Clear the image cache?",
                        "Every cached emoji, sticker and picture is deleted from " +
                        "this PC. They are downloaded again the next time you open " +
                        "a server, which costs a little time once.",
                        "Clear it", "Keep"))
            {
                return;
            }
            NetCache.ClearDisk();
            EmojiImages.ClearMemory();
            SavedHint.Text = "The image cache was cleared.";
        }

        private void OnShowQuickBar(object sender, RoutedEventArgs e)
        {
            if (Ui.Shell != null)
            {
                Ui.Shell.ShowQuickBar();
            }
        }

        private void OnResetQuickBar(object sender, RoutedEventArgs e)
        {
            if (Ui.Shell != null)
            {
                Ui.Shell.ResetQuickBar();
                Ui.Tell("Quick bar reset to its default buttons and position.");
            }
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

        private void OnOpenGitHub(object sender, RoutedEventArgs e)
        {
            Ui.Open("https://github.com/Bxat01/Alvoxa");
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
