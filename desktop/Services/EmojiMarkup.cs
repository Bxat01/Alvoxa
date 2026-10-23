using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Alvoxa
{
    /// <summary>What one piece of a line is.</summary>
    public enum PieceKind
    {
        /// <summary>Ordinary words - no emoji in them at all.</summary>
        Text,

        /// <summary>One emoji character or sequence, drawn with Twemoji.</summary>
        Emoji,

        /// <summary>A custom emoji, written &lt;:name:id&gt; by Discord.</summary>
        Custom
    }

    /// <summary>One piece of a line, ready to be drawn.</summary>
    public sealed class EmojiPiece
    {
        /// <summary>The text as it should be sent: the characters themselves,
        /// or the custom emoji's markup.</summary>
        public string Text = "";

        public PieceKind Kind = PieceKind.Text;

        /// <summary>For a custom emoji: its name, id and whether it moves.</summary>
        public string Name = "";
        public string Id = "";
        public bool Animated;
    }

    /// <summary>
    /// Where emoji live inside a line of text.
    ///
    /// Two things are special about emoji in WPF, and both the message list
    /// and the writing box have to deal with them the same way, so the two
    /// patterns live here rather than in each of them:
    ///
    /// * Segoe UI Emoji is drawn in black and white, because WPF never asks
    ///   the font for its colour layers - so the characters are swapped for
    ///   Twemoji pictures, with the character kept behind as a fallback;
    /// * a custom emoji is written &lt;:name:id&gt;, which means nothing to a
    ///   reader, so its real picture goes in its place.
    /// </summary>
    public static class EmojiMarkup
    {
        private static readonly Regex Custom =
            new Regex("<(a?):([A-Za-z0-9_]+):([0-9]+)>", RegexOptions.Compiled);

        // One emoji: a base character, then any of the things that glue more
        // characters onto it (the invisible variation selector, a skin tone, a
        // zero-width joiner and another emoji), plus keycap sequences.
        private const string Base =
            "(?:[\u00A9\u00AE\u203C\u2049\u2122\u2139\u2600-\u27BF\u2B00-\u2BFF" +
            "\u3030\u303D\u3297\u3299]" +
            "|\uD83C[\uDDE6-\uDDFF]" +
            "|\uD83C[\uDF00-\uDFFF]" +
            "|\uD83D[\uDC00-\uDDFF]" +
            "|\uD83D[\uDE00-\uDE4F]" +
            "|\uD83D[\uDE80-\uDEFF]" +
            "|\uD83E[\uDD00-\uDDFF]" +
            "|\uD83E[\uDF70-\uDFFF])";

        private static readonly Regex Emoji = new Regex(
            "(?:[0-9#*]\uFE0F?\u20E3)" +
            "|(?:" + Base + "(?:[\uFE0F\u20E3]|\uD83C[\uDFFB-\uDFFF]|\u200D" + Base + ")*)",
            RegexOptions.Compiled);

        /// <summary>
        /// Break a line into plain words, emoji characters and custom emoji.
        /// Nothing is dropped, so the pieces always put the line back together.
        /// </summary>
        public static List<EmojiPiece> Split(string text)
        {
            var pieces = new List<EmojiPiece>();
            if (string.IsNullOrEmpty(text))
            {
                return pieces;
            }

            var at = 0;
            foreach (Match match in Custom.Matches(text))
            {
                if (match.Index > at)
                {
                    Plain(text.Substring(at, match.Index - at), pieces);
                }
                pieces.Add(new EmojiPiece
                {
                    Text = match.Value,
                    Kind = PieceKind.Custom,
                    Name = match.Groups[2].Value,
                    Animated = match.Groups[1].Value == "a",
                    Id = match.Groups[3].Value
                });
                at = match.Index + match.Length;
            }
            if (at < text.Length)
            {
                Plain(text.Substring(at), pieces);
            }
            return pieces;
        }

        /// <summary>True when the whole of <paramref name="text"/> is one
        /// custom emoji - which is what the picker hands over.</summary>
        public static bool IsCustom(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            var match = Custom.Match(text);
            return match.Success && match.Index == 0 && match.Length == text.Length;
        }

        /// <summary>Split a piece of plain text into words and emoji.</summary>
        private static void Plain(string text, List<EmojiPiece> into)
        {
            var at = 0;
            foreach (Match match in Emoji.Matches(text))
            {
                if (match.Index > at)
                {
                    into.Add(new EmojiPiece
                    {
                        Text = text.Substring(at, match.Index - at)
                    });
                }
                into.Add(new EmojiPiece
                {
                    Text = match.Value,
                    Kind = PieceKind.Emoji
                });
                at = match.Index + match.Length;
            }
            if (at < text.Length)
            {
                into.Add(new EmojiPiece { Text = text.Substring(at) });
            }
        }

        /// <summary>Turn one custom emoji's markup into its parts.</summary>
        public static EmojiPiece ParseCustom(string markup)
        {
            var match = Custom.Match(markup ?? "");
            if (!match.Success)
            {
                return null;
            }
            return new EmojiPiece
            {
                Text = match.Value,
                Kind = PieceKind.Custom,
                Name = match.Groups[2].Value,
                Animated = match.Groups[1].Value == "a",
                Id = match.Groups[3].Value
            };
        }
    }
}
