using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Alvoxa
{
    /// <summary>
    /// The account list: add, change, remove, and connect or disconnect one
    /// at a time or all at once.
    /// </summary>
    public partial class AccountsView : UserControl, IPage
    {
        private EngineState _state;
        private string _editingId = "";
        private string _editingToken = "";

        public AccountsView()
        {
            InitializeComponent();
            Picker.Action += OnRowAction;
        }

        public void Refresh(EngineState state)
        {
            if (state == null)
            {
                return;
            }
            _state = state;
            Picker.Apply(state);

            var online = 0;
            foreach (var account in state.Accounts)
            {
                if (account.LoggedIn)
                {
                    online++;
                }
            }

            Subtitle.Text = state.Accounts.Count == 0
                ? "Nothing here yet. Add an account, or paste a stack of tokens."
                : state.Accounts.Count + " account(s), " + online +
                  " connected. Encrypted in %LOCALAPPDATA%\\Alvoxa\\accounts.json.";
        }

        // -- toolbar -----------------------------------------------------

        /// <summary>
        /// Scroll a freshly opened panel up so it is fully on screen, then
        /// put the caret in its first box.  Done through the dispatcher so
        /// it runs after layout, which is the only moment the panel has a
        /// real height to bring into view.
        /// </summary>
        private void Reveal(FrameworkElement panel, System.Windows.Controls.Control focus, bool selectAll)
        {
            if (panel == null)
            {
                return;
            }
            Dispatcher.BeginInvoke(
                new Action(delegate
                {
                    panel.BringIntoView();
                    if (focus != null)
                    {
                        focus.Focus();
                        if (selectAll && focus is TextBox)
                        {
                            ((TextBox)focus).SelectAll();
                        }
                    }
                }),
                System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void OnAdd(object sender, RoutedEventArgs e)
        {
            ImportPanel.Visibility = Visibility.Collapsed;
            EditorTitle.Text = "Add an account";
            _editingId = "";
            _editingToken = "";
            EditorName.Text = "";
            EditorToken.Text = "";
            EditorPanel.Visibility = Visibility.Visible;
            Reveal(EditorPanel, EditorName, false);
        }

        private void OnCloseEditor(object sender, RoutedEventArgs e)
        {
            EditorPanel.Visibility = Visibility.Collapsed;
        }

        private void OnOpenImport(object sender, RoutedEventArgs e)
        {
            EditorPanel.Visibility = Visibility.Collapsed;
            ImportBox.Text = "";
            ImportPanel.Visibility = Visibility.Visible;
            Reveal(ImportPanel, ImportBox, false);
        }

        private void OnCloseImport(object sender, RoutedEventArgs e)
        {
            ImportPanel.Visibility = Visibility.Collapsed;
        }

        private async void OnSaveAccount(object sender, RoutedEventArgs e)
        {
            var name = EditorName.Text.Trim();
            var token = EditorToken.Text.Trim();
            if (token.Length == 0)
            {
                token = _editingToken;
            }
            if (token.Length == 0)
            {
                Ui.Tell("Paste the account's token first.", true);
                return;
            }

            var adding = _editingId.Length == 0;
            object reply;
            if (adding)
            {
                reply = await Ui.Run(
                    "accounts.add",
                    Json.New(new object[] { "name", name, "token", token, "connect", true }),
                    "could not add the account");
            }
            else
            {
                reply = await Ui.Run(
                    "accounts.update",
                    Json.New(new object[] { "id", _editingId, "name", name, "token", token }),
                    "could not save the account");
            }

            if (reply == null)
            {
                return;
            }
            EditorPanel.Visibility = Visibility.Collapsed;
            Ui.Tell(Json.Get(reply, "message", adding ? "Account added." : "Saved."));
        }

        private async void OnImport(object sender, RoutedEventArgs e)
        {
            var text = ImportBox.Text;
            if (string.IsNullOrEmpty(text.Trim()))
            {
                Ui.Tell("Paste at least one token.", true);
                return;
            }

            var reply = await Ui.Run(
                "accounts.import",
                Json.New(new object[] { "text", text, "connect", true }),
                "could not import");
            if (reply == null)
            {
                return;
            }
            ImportPanel.Visibility = Visibility.Collapsed;
            Ui.Tell(Json.Get(reply, "message", "Imported."));
        }

        private async void OnExport(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("accounts.export", Json.New(), "could not export");
            if (reply == null)
            {
                return;
            }

            var json = Json.Get(reply, "json");
            if (json.Length == 0)
            {
                Ui.Tell("There is nothing to export.", true);
                return;
            }

            var count = Json.GetInt(reply, "count");

            // The save dialog is deliberately the system one: someone
            // exporting tokens should see the real path they are writing to.
            var dialog = new SaveFileDialog
            {
                Title = "Export accounts",
                FileName = "alvoxa-accounts.json",
                Filter = "JSON file (*.json)|*.json|All files (*.*)|*.*"
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
                Ui.Tell("Wrote " + count + " account(s). Keep that file somewhere safe.");
            }
            catch (Exception ex)
            {
                Ui.Tell("Could not write the file: " + ex.Message, true);
            }
        }

        private async void OnConnectAll(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("accounts.connectAll", Json.New(), "could not connect");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Connecting every account…"));
            }
        }

        private async void OnDisconnectAll(object sender, RoutedEventArgs e)
        {
            var reply = await Ui.Run("accounts.disconnectAll", Json.New(), "could not disconnect");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", "Disconnected every account."));
            }
        }

        // -- per-row buttons ---------------------------------------------

        private async void OnRowAction(string what, string id)
        {
            if (what == "connect")
            {
                await ToggleConnection(id);
                return;
            }
            if (what == "edit")
            {
                await BeginEdit(id);
                return;
            }
            if (what == "remove")
            {
                await Remove(id);
            }
        }

        private async System.Threading.Tasks.Task ToggleConnection(string id)
        {
            var account = _state == null ? null : _state.FindAccount(id);
            var online = account != null && account.LoggedIn;

            var reply = await Ui.Run(
                online ? "accounts.disconnect" : "accounts.connect",
                Json.New(new object[] { "ids", Ui.ToArrayList(new[] { id }) }),
                online ? "could not disconnect" : "could not connect");
            if (reply != null)
            {
                Ui.Tell(Json.Get(reply, "message", online ? "Disconnected." : "Connecting…"));
            }
        }

        private async System.Threading.Tasks.Task BeginEdit(string id)
        {
            var reply = await Ui.Run(
                "accounts.get",
                Json.New(new object[] { "id", id }),
                "could not read the account");
            if (reply == null)
            {
                return;
            }

            _editingId = id;
            _editingToken = Json.Get(reply, "token");
            EditorTitle.Text = "Edit " + Json.Get(reply, "name", id);
            EditorName.Text = Json.Get(reply, "name");
            EditorToken.Text = _editingToken;
            ImportPanel.Visibility = Visibility.Collapsed;
            EditorPanel.Visibility = Visibility.Visible;
            Reveal(EditorPanel, EditorName, true);
        }

        private async System.Threading.Tasks.Task Remove(string id)
        {
            var account = _state == null ? null : _state.FindAccount(id);
            var label = account == null || account.Name.Length == 0 ? id : account.Name;

            var sure = Ui.Ask(
                "Remove this account?",
                "\"" + label + "\" is taken out of accounts.json and signed out. " +
                "The token is gone from this machine - you would need to paste it again.",
                "Remove",
                "Keep");
            if (!sure)
            {
                return;
            }

            var reply = await Ui.Run(
                "accounts.remove",
                Json.New(new object[] { "ids", Ui.ToArrayList(new[] { id }) }),
                "could not remove the account");
            if (reply != null)
            {
                Ui.Tell("Removed " + label + ".");
            }
        }
    }
}
