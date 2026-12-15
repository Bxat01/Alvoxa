using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace Alvoxa
{
    /// <summary>
    /// How the pages reach the window and the engine without either of them
    /// holding a reference to the other.
    /// </summary>
    public static class Ui
    {
        public static MainWindow Shell { get; set; }

        /// <summary>A short message in the corner. Safe from any thread.</summary>
        public static void Tell(string text)
        {
            Tell(text, false);
        }

        public static void Tell(string text, bool error)
        {
            var shell = Shell;
            if (shell != null)
            {
                shell.Toast(text, error);
            }
        }

        /// <summary>Open another page by the name on its nav row, so one page
        /// can point at another ("this belongs over in Routing").</summary>
        public static void ShowPage(string title)
        {
            var shell = Shell;
            if (shell != null)
            {
                shell.ShowPage(title);
            }
        }

        /// <summary>
        /// Send one command and come back with the reply, or null. Failures
        /// are shown using the engine's own wording, which is written for a
        /// person rather than a log file.
        /// </summary>
        public static async Task<object> Run(string cmd, object args, string failure)
        {
            try
            {
                return await App.Client.Send(cmd, args);
            }
            catch (EngineException ex)
            {
                Tell(string.IsNullOrEmpty(failure) ? ex.Message : failure + ": " + ex.Message, true);
                return null;
            }
            catch (Exception ex)
            {
                Tell(string.IsNullOrEmpty(failure) ? ex.Message : failure + ": " + ex.Message, true);
                return null;
            }
        }

        public static async Task<object> Run(string cmd, object args)
        {
            return await Run(cmd, args, null);
        }

        /// <summary>Ask a yes/no question in the middle of the window.
        ///
        /// The owner is the window that is actually in front, not always the
        /// main one: a confirmation opened from Blueprint Studio used to pull
        /// the small window over the studio and look like the app had jumped
        /// back.  Whatever window is active owns the dialog.</summary>
        public static bool Ask(string title, string message, string yes, string no)
        {
            var shell = Shell;
            if (shell == null)
            {
                return MessageBox.Show(message, "Alvoxa",
                                       MessageBoxButton.YesNo,
                                       MessageBoxImage.Question) == MessageBoxResult.Yes;
            }

            Window owner = shell;
            var app = Application.Current;
            if (app != null)
            {
                var active = app.Windows.OfType<Window>()
                    .FirstOrDefault(window => window.IsActive && window.IsVisible);
                if (active != null)
                {
                    owner = active;
                }
            }

            var dialog = new ConfirmDialog(title, message, yes, no);
            dialog.Owner = owner;
            return dialog.ShowDialog() == true;
        }

        /// <summary>
        /// Show a voice channel on the Voice page and bring that page to the
        /// front.  Mini Discord's voice panel uses it: clicking a member is the
        /// same as walking to the channel by hand.
        /// </summary>
        public static void ShowVoice(string guildId, string guildName,
                                     string channelId, string channelName,
                                     string accountId = "")
        {
            var shell = Shell;
            if (shell == null)
            {
                return;
            }
            var voice = shell.VoicePage;
            if (voice != null)
            {
                voice.Focus(guildId, guildName, channelId, channelName, accountId);
            }
            shell.ShowPage("Voice");
        }

        /// <summary>The tick boxes of an account picker, as one argument dict.</summary>
        public static object Ids(AccountPicker picker)
        {
            var ids = picker.CheckedIdArray();
            return Json.New(new object[] { "ids", ToArrayList(ids) });
        }

        public static System.Collections.ArrayList ToArrayList(string[] values)
        {
            var list = new System.Collections.ArrayList();
            foreach (var value in values)
            {
                list.Add(value);
            }
            return list;
        }

        public static System.Collections.ArrayList ToArrayList(System.Collections.Generic.List<string> values)
        {
            var list = new System.Collections.ArrayList();
            foreach (var value in values)
            {
                list.Add(value);
            }
            return list;
        }

        /// <summary>
        /// Show a folder - or the folder holding a file - in Explorer. Used by
        /// the settings window, so people can find what the app wrote.
        /// </summary>
        public static void Open(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                Tell("There is nothing to open yet.", true);
                return;
            }

            try
            {
                if (System.IO.Directory.Exists(path))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + path + "\"");
                    return;
                }

                if (System.IO.File.Exists(path))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    return;
                }

                var folder = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder) && System.IO.Directory.Exists(folder))
                {
                    System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\"");
                    return;
                }

                Tell("That folder is not there yet.", true);
            }
            catch (Exception ex)
            {
                Tell("Could not open it: " + ex.Message, true);
            }
        }
    }
}
