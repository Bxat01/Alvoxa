using System;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;

namespace Alvoxa
{
    /// <summary>
    /// The shared emoji chooser: the built-in shortlist plus every custom emoji
    /// of the server the page is working in.
    ///
    /// Mini Discord and Reactions both put an emoji into something, so they
    /// both use this rather than each keeping a copy of the same grid.
    /// </summary>
    public partial class EmojiPicker : UserControl
    {
        /// <summary>Raised with the text to insert - a character or &lt;:name:id&gt;.</summary>
        public event Action<string> Picked;

        private readonly ObservableCollection<EmojiItem> _items =
            new ObservableCollection<EmojiItem>();

        private bool _busy;
        private string _accountId = "";
        private string _guildId = "";

        public EmojiPicker()
        {
            InitializeComponent();
            List.ItemsSource = _items;
            FillCommon();
        }

        /// <summary>Which account asks Discord for the custom emoji.</summary>
        public string AccountId
        {
            get { return _accountId; }
            set { _accountId = value ?? ""; }
        }

        /// <summary>Which server's custom emoji to offer.</summary>
        public string GuildId
        {
            get { return _guildId; }
            set
            {
                var next = value ?? "";
                if (next != _guildId)
                {
                    _guildId = next;
                    // A different server means a different set; fetch again.
                    Load();
                }
            }
        }

        public void Close()
        {
            Popup.IsOpen = false;
        }

        private void FillCommon()
        {
            _items.Clear();
            foreach (var pick in EmojiLibrary.Common())
            {
                _items.Add(pick);
            }
            PaintHint();
        }

        /// <summary>Bring in the server's own emoji, if there are any to bring.</summary>
        public async void Load()
        {
            if (_busy || _accountId.Length == 0 || _guildId.Length == 0)
            {
                PaintHint();
                return;
            }
            _busy = true;
            try
            {
                var reply = await App.Client.Send("chat.emojis",
                    Json.New(new object[] { "id", _accountId, "guild_id", _guildId }));

                var items = Json.Arr(Json.Obj(reply), "emojis");
                if (items == null)
                {
                    return;
                }

                foreach (var raw in items)
                {
                    var map = Json.Obj(raw);
                    if (map == null)
                    {
                        continue;
                    }
                    var markup = Json.Get(map, "markup");
                    if (markup.Length == 0)
                    {
                        continue;
                    }
                    _items.Add(EmojiLibrary.Custom(markup, Json.Get(map, "name")));
                }
                PaintHint();
            }
            catch (Exception)
            {
                // Custom emoji are a nicety: the built-in set still stands.
                PaintHint();
            }
            finally
            {
                _busy = false;
            }
        }

        private void PaintHint()
        {
            var custom = 0;
            foreach (var item in _items)
            {
                if (item.Insert.Length > 0 && item.Insert[0] == '<')
                {
                    custom++;
                }
            }
            Hint.Text = custom > 0
                ? custom + " custom emoji from this server, on top of the usual set."
                : _guildId.Length > 0
                    ? "No custom emoji in this server - the usual set still stands."
                    : "Pick a server to bring its own emoji in as well.";
        }

        private void OnOpen(object sender, RoutedEventArgs e)
        {
            Popup.IsOpen = !Popup.IsOpen;
            if (Popup.IsOpen)
            {
                Load();
            }
        }

        private void OnPick(object sender, RoutedEventArgs e)
        {
            var button = sender as Button;
            var insert = button == null ? "" : Convert.ToString(button.Tag);
            if (string.IsNullOrEmpty(insert))
            {
                return;
            }
            var handler = Picked;
            if (handler != null)
            {
                handler(insert);
            }
            Popup.IsOpen = false;
        }
    }
}
