using System.Windows;
using Microsoft.Win32;

namespace Alvoxa
{
    /// <summary>
    /// One small dialog for picking what to play.
    ///
    /// The music page used to have a "Paste link" button next to the source
    /// box, which only ever did one of the three things a source can be.  This
    /// dialog puts a link, a search title and a local file behind the same
    /// "Add a song…" button and says which one it is about to use.
    /// </summary>
    public partial class SongDialog : Window
    {
        public SongDialog(string initial)
        {
            InitializeComponent();
            SongBox.Text = initial ?? "";
            Loaded += delegate
            {
                SongBox.Focus();
                SongBox.CaretIndex = SongBox.Text.Length;
            };
        }

        /// <summary>Open the dialog and return the chosen source, or null.</summary>
        public static string Ask(Window owner, string initial)
        {
            var dialog = new SongDialog(initial);
            if (owner != null && !ReferenceEquals(owner, dialog))
            {
                dialog.Owner = owner;
            }
            return dialog.ShowDialog() == true ? dialog.SongBox.Text.Trim() : null;
        }

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog
            {
                Title = "Choose a track",
                Filter = "Audio and video|*.mp3;*.wav;*.ogg;*.opus;*.m4a;*.flac;*.aac;*.wma;*.mp4;*.webm;*.mkv|All files|*.*"
            };
            if (picker.ShowDialog(this) == true)
            {
                SongBox.Text = picker.FileName;
                SongBox.CaretIndex = SongBox.Text.Length;
            }
        }

        private void OnPaste(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    SongBox.Text = Clipboard.GetText().Trim();
                    SongBox.CaretIndex = SongBox.Text.Length;
                }
            }
            catch
            {
                // A locked clipboard is not worth an error dialog.
            }
        }

        private void OnAdd(object sender, RoutedEventArgs e)
        {
            if (SongBox.Text.Trim().Length == 0)
            {
                Ui.Tell("Type a link or a song title first.", true);
                SongBox.Focus();
                return;
            }
            DialogResult = true;
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
