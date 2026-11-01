using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// One file "Copy Me" can save: a custom emoji or a sticker. The engine
    /// hands over the CDN address, so the page only has to fetch and write it.
    /// </summary>
    public sealed class AssetItem : Notify
    {
        private bool _selected;

        public string Id { get; set; }
        public string Name { get; set; }
        public string Url { get; set; }
        public string Ext { get; set; }

        public string PreviewUrl
        {
            get
            {
                if (string.IsNullOrEmpty(Url))
                {
                    return Url;
                }
                Uri uri;
                if (Uri.TryCreate(Url, UriKind.Absolute, out uri) &&
                    (uri.Host.Equals("cdn.discordapp.com", StringComparison.OrdinalIgnoreCase) ||
                     uri.Host.Equals("media.discordapp.net", StringComparison.OrdinalIgnoreCase)))
                {
                    var queryIndex = Url.IndexOf('?');
                    if (queryIndex < 0)
                    {
                        return Url + "?size=64";
                    }

                    var query = Url.Substring(queryIndex + 1);
                    var parts = query.Split('&');
                    var foundSize = false;
                    for (var i = 0; i < parts.Length; i++)
                    {
                        if (parts[i].StartsWith("size=", StringComparison.OrdinalIgnoreCase))
                        {
                            parts[i] = "size=64";
                            foundSize = true;
                        }
                    }
                    if (foundSize)
                    {
                        return Url.Substring(0, queryIndex + 1) + string.Join("&", parts);
                    }
                }
                return Url;
            }
        }

        /// <summary>"emoji" or "sticker" - decides which sub-folder it lands in.</summary>
        public string Kind { get; set; }

        /// <summary>Ticked assets are the ones that get written to disk.</summary>
        public bool IsSelected
        {
            get { return _selected; }
            set { Set(ref _selected, value); }
        }

        public string FileName
        {
            get { return (Name ?? "asset") + "." + (string.IsNullOrEmpty(Ext) ? "png" : Ext); }
        }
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

        public int SelectedCount
        {
            get { return Emojis.Count(e => e.IsSelected) + Stickers.Count(s => s.IsSelected); }
        }

        public string Summary
        {
            get
            {
                var assets = EmojiCount + StickerCount;
                if (assets == 0)
                {
                    return "No custom emojis or stickers";
                }
                var emojis = EmojiCount == 1 ? "1 emoji" : EmojiCount + " emojis";
                var stickers = StickerCount == 1 ? "1 sticker" : StickerCount + " stickers";
                return emojis + "  ·  " + stickers + "  ·  " + SelectedCount + " selected";
            }
        }

        /// <summary>Ticked means "save this server too".</summary>
        public bool IsChecked
        {
            get { return _checked; }
            set
            {
                if (Set(ref _checked, value))
                {
                    Raise(nameof(SelectedCount));
                    Raise(nameof(Summary));
                }
            }
        }

        /// <summary>Lets the search box hide a row without rebuilding the list.</summary>
        public Visibility Visible
        {
            get { return _visible; }
            set { Set(ref _visible, value); }
        }

        public void SelectAll(bool on)
        {
            foreach (var emoji in Emojis)
            {
                emoji.IsSelected = on;
            }
            foreach (var sticker in Stickers)
            {
                sticker.IsSelected = on;
            }
            Raise(nameof(SelectedCount));
            Raise(nameof(Summary));
        }

        public void SelectionChanged()
        {
            Raise(nameof(SelectedCount));
            Raise(nameof(Summary));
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

    public sealed class AssetTargetRow
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Icon { get; set; }
        public bool CanEmoji { get; set; }
        public bool CanSticker { get; set; }
        public bool PermissionsKnown { get; set; }
        public bool IsSelected { get; set; }

        public string Initial { get { return Initials.Of(Name); } }
        public Brush Avatar { get { return RowSync.Avatar(Name); } }
        public Brush InitialInk { get { return RowSync.AvatarInk(Name); } }

        public string PermissionLabel
        {
            get
            {
                if (!PermissionsKnown)
                {
                    return "Permissions checked during upload";
                }
                if (CanEmoji && CanSticker)
                {
                    return "Emojis and stickers";
                }
                if (CanEmoji)
                {
                    return "Emojis only";
                }
                if (CanSticker)
                {
                    return "Stickers only";
                }
                return "No upload permission";
            }
        }
    }
}
