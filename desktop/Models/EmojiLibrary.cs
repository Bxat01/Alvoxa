using System.Collections.Generic;

namespace Alvoxa
{
    /// <summary>One emoji in the picker: what to draw, and what to type.</summary>
    public sealed class EmojiItem
    {
        /// <summary>What the button shows - a character, or custom markup.</summary>
        public string Display { get; private set; }

        /// <summary>What goes into the message.</summary>
        public string Insert { get; private set; }

        public string Name { get; private set; }

        public EmojiItem(string display, string insert, string name)
        {
            Display = display ?? "";
            Insert = insert ?? display ?? "";
            Name = name ?? Display;
        }
    }

    /// <summary>
    /// The emoji the picker offers without asking Discord for anything.
    ///
    /// It is a hand-picked shortlist rather than the whole Unicode block: the
    /// point is to reach the ones people actually use in a couple of clicks.
    /// Custom emoji are added on top of this, straight from the server.
    /// </summary>
    public static class EmojiLibrary
    {
        private static readonly string[] Picks = new string[]
        {
            "😀", "😄", "😁", "😂", "🤣", "😊", "🙂", "😉", "😍", "😘",
            "😜", "🤔", "😐", "😴", "😭", "😡", "🥳", "😎", "🤯", "😳",
            "👍", "👎", "👏", "🙏", "💪", "🖐", "👋", "🤝", "👀", "🧠",
            "🔥", "✨", "🎉", "💯", "✅", "❌", "⚠", "❤", "💔", "⭐",
            "🎵", "🎧", "🔊", "🔈", "📌", "📢", "📷", "🎮", "🏆", "🎁",
            "💀", "🤖", "👑", "💎", "🚀", "⚡", "🌙", "☀", "🍀", "🌈"
        };

        private static List<EmojiItem> _common;

        /// <summary>The built-in shortlist, built once and shared.</summary>
        public static List<EmojiItem> Common()
        {
            if (_common == null)
            {
                var list = new List<EmojiItem>();
                foreach (var emoji in Picks)
                {
                    list.Add(new EmojiItem(emoji, emoji, emoji));
                }
                _common = list;
            }
            return _common;
        }

        /// <summary>One custom emoji of a server, as the engine reports it.</summary>
        public static EmojiItem Custom(string markup, string name)
        {
            return new EmojiItem(markup, markup, ":" + (name ?? "") + ":");
        }
    }
}
