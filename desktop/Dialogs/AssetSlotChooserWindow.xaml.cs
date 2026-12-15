using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;

namespace Alvoxa
{
    /// <summary>
    /// Picks which assets fit into the free emoji or sticker slots of one
    /// server.  Discord refuses the whole upload once a server is full, so
    /// asking first turns a mid-run failure into a clear choice: tick up to
    /// the number of slots that are actually left, and the rest lock.
    /// </summary>
    public partial class AssetSlotChooserWindow : Window
    {
        private readonly List<SlotChoice> _choices;
        private readonly int _emojiLimit;
        private readonly int _stickerLimit;
        private bool _adjusting;

        public AssetSlotChooserWindow(string title, string message,
                                      IEnumerable<SlotChoice> choices,
                                      int emojiLimit, int stickerLimit)
        {
            InitializeComponent();
            _emojiLimit = emojiLimit;
            _stickerLimit = stickerLimit;
            _choices = (choices ?? Enumerable.Empty<SlotChoice>()).ToList();
            TitleText.Text = title ?? "Choose assets to upload";
            MessageText.Text = message ?? "";
            Choices.ItemsSource = _choices;

            // Start with the first slots worth of each kind ticked, so the
            // obvious answer is one click away.
            var emojiTaken = 0;
            var stickerTaken = 0;
            foreach (var choice in _choices)
            {
                var isEmoji = choice.Kind != "sticker";
                var allowed = isEmoji ? _emojiLimit : _stickerLimit;
                var taken = isEmoji ? emojiTaken : stickerTaken;
                if (allowed < 0 || taken < allowed)
                {
                    choice.IsSelected = true;
                    if (isEmoji)
                    {
                        emojiTaken++;
                    }
                    else
                    {
                        stickerTaken++;
                    }
                }
            }
            UpdateState();
        }

        public List<SlotChoice> SelectedChoices
        {
            get { return _choices.Where(choice => choice.IsSelected).ToList(); }
        }

        private void OnChoiceChanged(object sender, RoutedEventArgs e)
        {
            if (_adjusting)
            {
                return;
            }
            var box = sender as FrameworkElement;
            var choice = box == null ? null : box.DataContext as SlotChoice;
            if (choice == null || !choice.IsSelected)
            {
                UpdateState();
                return;
            }

            var limit = choice.Kind == "sticker" ? _stickerLimit : _emojiLimit;
            if (limit >= 0)
            {
                var taken = _choices.Count(item =>
                    item.IsSelected && item.Kind == choice.Kind);
                if (taken > limit)
                {
                    // The slot the user just tried to take is already full.
                    _adjusting = true;
                    choice.IsSelected = false;
                    _adjusting = false;
                    CountText.Text = "That kind is full: only " + limit +
                        " slot(s) left. Untick something first.";
                }
            }
            UpdateState();
        }

        private void UpdateState()
        {
            var emojiSelected = _choices.Count(item =>
                item.IsSelected && item.Kind != "sticker");
            var stickerSelected = _choices.Count(item =>
                item.IsSelected && item.Kind == "sticker");

            _adjusting = true;
            foreach (var choice in _choices)
            {
                var limit = choice.Kind == "sticker" ? _stickerLimit : _emojiLimit;
                var taken = choice.Kind == "sticker" ? stickerSelected : emojiSelected;
                // Once a kind has no free slot, only the ticked rows stay
                // usable; every other row of that kind is locked.
                choice.CanSelect = choice.IsSelected || limit < 0 || taken < limit;
            }
            _adjusting = false;

            var parts = new List<string>();
            if (_emojiLimit >= 0)
            {
                parts.Add("Emojis " + emojiSelected + "/" + _emojiLimit);
            }
            if (_stickerLimit >= 0)
            {
                parts.Add("Stickers " + stickerSelected + "/" + _stickerLimit);
            }
            CountText.Text = parts.Count == 0
                ? emojiSelected + stickerSelected + " selected."
                : string.Join("  ·  ", parts) +
                  (emojiSelected + stickerSelected == 0
                      ? "  ·  tick the ones to upload."
                      : "  ·  untick one to swap it.");
            UseButton.IsEnabled = emojiSelected + stickerSelected > 0;
        }

        private void OnUse(object sender, RoutedEventArgs e)
        {
            if (SelectedChoices.Count == 0)
            {
                return;
            }
            DialogResult = true;
        }

        private void OnCancel(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }

    /// <summary>One row in the slot chooser.  Payload is the original asset
    /// or local file so the caller does not have to match names back.</summary>
    public sealed class SlotChoice : INotifyPropertyChanged
    {
        private bool _selected;
        private bool _canSelect = true;

        public string Name { get; set; }
        public string Kind { get; set; }
        public object Payload { get; set; }

        public string KindLabel
        {
            get
            {
                var label = Kind == "sticker" ? "Sticker" : "Emoji";
                return label + "  ·  " + (Name ?? "");
            }
        }

        public bool IsSelected
        {
            get { return _selected; }
            set
            {
                if (_selected == value)
                {
                    return;
                }
                _selected = value;
                Raise("IsSelected");
            }
        }

        public bool CanSelect
        {
            get { return _canSelect; }
            set
            {
                if (_canSelect == value)
                {
                    return;
                }
                _canSelect = value;
                Raise("CanSelect");
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void Raise(string name)
        {
            var handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(name));
            }
        }
    }
}
