using System.Windows;
using System.Windows.Input;

namespace Alvoxa
{
    /// <summary>
    /// A small dark question box. The system one is fine for errors but
    /// it turns up in the light theme, which looks wrong in the middle of
    /// this window.
    /// </summary>
    public partial class ConfirmDialog : Window
    {
        public ConfirmDialog(string title, string message, string yes, string no)
        {
            InitializeComponent();
            TitleText.Text = title;
            MessageText.Text = message;
            YesButton.Content = yes;
            NoButton.Content = no;
        }

        private void OnDrag(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                DragMove();
            }
        }

        private void OnYes(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void OnNo(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
