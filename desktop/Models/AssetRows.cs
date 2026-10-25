using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// One file "Copy Me" can save: a custom emoji or a sticker. The engine
    /// hands over the CDN address, so the page only has to fetch and write it.
    /// </summary>
    public sealed class AssetItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Ext { get; set; }

        /// <summary>"emoji" or "sticker" - decides which sub-folder it lands in.</summary>
        public string Kind { get; set; }
    }

    /// <summary>
    /// One server in the Copy Me list, with everything it offers. The counts
    /// are properties rather than strings so the row keeps reading correctly
    /// after a reload.
    /// </summary>
    public sealed class AssetGuildRow : Notify
    {
        private bool _checked;
        private Visibility _visible = Visibility.Visible;

        public string Id { get; private set; }
        public string Name { get; private set; }
        public string Icon { get; private set; }
        public string Initial { get; private set; }
        public Brush Avatar { get; private set; }
        public Brush InitialInk { get; private set; }

        public List<AssetItem> Emojis { get; private set; }
        public List<AssetItem> Stickers { get; private set; }

        public int EmojiCount { get { return Emojis.Count; } }
        public int StickerCount { get { return Stickers.Count; } }

        public string Summary
        {
            get
            {
                if (EmojiCount == 0 && StickerCount == 0)
                {
                    return "No custom emojis or stickers";
                }
                var emojis = EmojiCount == 1 ? "1 emoji" : EmojiCount + " emojis";
                var stickers = StickerCount == 1 ? "1 sticker" : StickerCount + " stickers";
                return emojis + "  ·  " + stickers;
            }
        }

        /// <summary>Ticked means "save this server too".</summary>
        public bool IsChecked
        {
            get { return _checked; }
            set { Set(ref _checked, value); }
        }

        /// <summary>Lets the search box hide a row without rebuilding the list.</summary>
        public Visibility Visible
        {
            get { return _visible; }
            set { Set(ref _visible, value); }
        }

        public AssetGuildRow(string id, string name, string icon,
                             List<AssetItem> emojis, List<AssetItem> stickers)
        {
            Id = id ?? "";
            Name = name ?? "";
            Icon = icon ?? "";
            Emojis = emojis ?? new List<AssetItem>();
            Stickers = stickers ?? new List<AssetItem>();
            Initial = Initials.Of(Name);
            Avatar = RowSync.Avatar(Name);
            InitialInk = RowSync.AvatarInk(Name);
        }
    }
}
