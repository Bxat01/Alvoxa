using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// The writing box of the Mini Discord, built rather than borrowed.
    ///
    /// A plain TextBox can only hold characters, and a custom emoji is not
    /// characters - so the box is a RichTextBox that can hold the emoji's
    /// picture in the middle of a line, which is what Discord does.  The
    /// picture is drawn by the same code the message list uses, so a custom
    /// emoji looks exactly the same while it is being written and once it has
    /// been sent.
    ///
    /// Everything outside this file only ever asks for <see cref="Text"/> and
    /// hands over what the picker produced.
    /// </summary>
    public partial class ComposerBox : UserControl
    {
        /// <summary>Raised for Enter on its own; Shift+Enter is left to the
        /// box, which starts a new line with it.</summary>
        public event Action Send;

        /// <summary>Raised when the upload button is clicked.</summary>
        public event Action Attach;

        /// <summary>Raised after every edit, with the plain text before the
        /// caret.  Mini Discord uses it to open the mention list as soon as
        /// someone types "@".</summary>
        public event Action<string> Typing;

        public ComposerBox()
        {
            InitializeComponent();

            EnsureParagraph();
            Box.TextChanged += delegate
            {
                PaintHint();
                var handler = Typing;
                if (handler != null)
                {
                    handler(TextBeforeCaret());
                }
            };
            Box.GotKeyboardFocus += delegate { PaintHint(); };
            Box.LostKeyboardFocus += delegate { PaintHint(); };
            Emojis.Picked += Insert;
            PaintHint();
        }

        /// <summary>What is in the box, as it should be sent - a custom emoji
        /// comes back out as its &lt;:name:id&gt; markup.</summary>
        public string Text
        {
            get { return Read(); }
            set { Write(value ?? ""); }
        }

        public bool IsEmpty
        {
            get { return Text.Trim().Length == 0; }
        }

        /// <summary>
        /// Whether the box takes writing at all.  A channel with no permission
        /// still gets its box, just a quiet one: typing, the emoji chooser and
        /// the upload button all disappear, so nothing offers an action that
        /// Discord would refuse.
        /// </summary>
        public bool Writable
        {
            get { return !Box.IsReadOnly; }
            set
            {
                Box.IsReadOnly = !value;
                Shell.Opacity = value ? 1.0 : 0.6;
                var tools = value ? Visibility.Visible : Visibility.Collapsed;
                Emojis.Visibility = tools;
                GifButton.Visibility = tools;
                AttachButton.Visibility = tools;
            }
        }

        /// <summary>The wording shown while the box is empty.</summary>
        public string Placeholder
        {
            get { return Hint.Text; }
            set { Hint.Text = value ?? ""; }
        }

        /// <summary>Which account and which server the emoji chooser should
        /// ask for custom emoji.</summary>
        public void SetEmojiSource(string accountId, string guildId)
        {
            Emojis.AccountId = accountId ?? "";
            Emojis.GuildId = guildId ?? "";
        }

        /// <summary>Shut the chooser, for when the page is left.</summary>
        public void CloseEmoji()
        {
            Emojis.Close();
        }

        /// <summary>Hand the box an emoji from the picker: a custom one goes in
        /// as its picture, anything else as the characters themselves.</summary>
        public void Insert(string insert)
        {
            if (string.IsNullOrEmpty(insert) || Box.IsReadOnly)
            {
                return;
            }

            Box.Focus();
            var custom = EmojiMarkup.IsCustom(insert)
                ? EmojiMarkup.ParseCustom(insert)
                : null;
            if (custom != null)
            {
                InsertElement(PictureOf(custom), custom.Text);
            }
            else
            {
                // A single emoji character goes in as a picture too, so it
                // shows in colour while it is being written instead of the
                // black-and-white glyph the text box would draw by itself.
                var pieces = EmojiMarkup.Split(insert);
                if (pieces.Count == 1 && pieces[0].Kind == PieceKind.Emoji)
                {
                    InsertElement(CharacterOf(insert), insert);
                }
                else
                {
                    InsertText(insert);
                }
            }
            PaintHint();
        }

        public void Clear()
        {
            Box.Document.Blocks.Clear();
            EnsureParagraph();
            Box.CaretPosition = Box.Document.ContentStart;
            PaintHint();
        }

        public void FocusBox()
        {
            Box.Focus();
        }

        /// <summary>Put the caret at the end, where someone who has just
        /// opened a channel expects to carry on from.</summary>
        public void CaretToEnd()
        {
            Box.CaretPosition = Box.Document.ContentEnd;
        }

        /// <summary>The plain text from the start of the current line up to
        /// the caret - enough to recognise a half-typed "@name".</summary>
        public string TextBeforeCaret()
        {
            try
            {
                var caret = Box.CaretPosition;
                var start = Box.Document.ContentStart;
                var range = new TextRange(start, caret);
                var text = range.Text ?? "";
                // TextRange uses "\r\n" between paragraphs; a mention never
                // spans a line, so the tail after the last break is enough.
                var cut = text.LastIndexOfAny(new[] { '\n', '\r' });
                return cut < 0 ? text : text.Substring(cut + 1);
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>Remove the half-typed token and put <paramref name="insert"/>
        /// in its place - what picking a suggestion from the mention list does.</summary>
        public void ReplaceBeforeCaret(int count, string insert)
        {
            if (count <= 0)
            {
                InsertText(insert ?? "");
                return;
            }
            try
            {
                var end = Box.CaretPosition;
                var start = end.GetPositionAtOffset(-count);
                if (start == null)
                {
                    InsertText(insert ?? "");
                    return;
                }
                Box.Selection.Select(start, end);
                Box.Selection.Text = insert ?? "";
                Box.CaretPosition = Box.Selection.End;
                PaintHint();
            }
            catch (Exception)
            {
                InsertText(insert ?? "");
            }
        }

        // -- what is in the box -------------------------------------------

        private string Read()
        {
            var text = new StringBuilder();
            var firstLine = true;
            foreach (var block in Box.Document.Blocks)
            {
                var paragraph = block as Paragraph;
                if (paragraph == null)
                {
                    continue;
                }
                if (!firstLine)
                {
                    text.Append('\n');
                }
                firstLine = false;
                foreach (var inline in paragraph.Inlines)
                {
                    Append(text, inline);
                }
            }
            return text.ToString();
        }

        private static void Append(StringBuilder text, Inline inline)
        {
            var run = inline as Run;
            if (run != null)
            {
                text.Append(run.Text);
                return;
            }

            // A picture carries the text it stands for, so the emoji is sent
            // as Discord writes it however it is drawn here.
            var container = inline as InlineUIContainer;
            if (container != null)
            {
                text.Append(container.Tag as string ?? "");
                return;
            }

            var span = inline as Span;
            if (span != null)
            {
                foreach (var child in span.Inlines)
                {
                    Append(text, child);
                }
            }
        }

        private void Write(string text)
        {
            Box.Document.Blocks.Clear();

            var lines = text.Split('\n');
            foreach (var line in lines)
            {
                var paragraph = new Paragraph();
                foreach (var piece in EmojiMarkup.Split(line))
                {
                    Add(paragraph, piece);
                }
                Box.Document.Blocks.Add(paragraph);
            }
            if (lines.Length == 0)
            {
                EnsureParagraph();
            }
            Box.CaretPosition = Box.Document.ContentEnd;
            PaintHint();
        }

        private void Add(Paragraph paragraph, EmojiPiece piece)
        {
            switch (piece.Kind)
            {
                case PieceKind.Custom:
                    paragraph.Inlines.Add(new InlineUIContainer(PictureOf(piece))
                    {
                        BaselineAlignment = BaselineAlignment.Center,
                        Tag = piece.Text
                    });
                    break;
                case PieceKind.Emoji:
                    paragraph.Inlines.Add(new InlineUIContainer(CharacterOf(piece.Text))
                    {
                        BaselineAlignment = BaselineAlignment.Center,
                        Tag = piece.Text
                    });
                    break;
                default:
                    paragraph.Inlines.Add(new Run(piece.Text));
                    break;
            }
        }

        // -- putting things in --------------------------------------------

        private void InsertText(string text)
        {
            try
            {
                var caret = Box.CaretPosition;
                caret.InsertTextInRun(text);
                Box.CaretPosition = caret.GetPositionAtOffset(text.Length) ?? caret;
            }
            catch (Exception)
            {
                // A caret sitting between blocks cannot take text; put the run
                // on the end of the paragraph instead of losing the emoji.
                var paragraph = Box.CaretPosition.Paragraph;
                if (paragraph == null)
                {
                    return;
                }
                var run = new Run(text);
                paragraph.Inlines.Add(run);
                Box.CaretPosition = run.ContentEnd;
            }
        }

        private void InsertElement(FrameworkElement element, string tag)
        {
            try
            {
                // This constructor drops the inline in at the caret and splits
                // whatever run it landed in, which is exactly the behaviour
                // wanted and is not available any other way.
                var container = new InlineUIContainer(element, Box.CaretPosition)
                {
                    BaselineAlignment = BaselineAlignment.Center,
                    Tag = tag
                };
                Box.CaretPosition = container.ElementEnd;
            }
            catch (Exception)
            {
                var paragraph = Box.CaretPosition.Paragraph;
                if (paragraph == null)
                {
                    return;
                }
                var container = new InlineUIContainer(element)
                {
                    BaselineAlignment = BaselineAlignment.Center,
                    Tag = tag
                };
                paragraph.Inlines.Add(container);
                Box.CaretPosition = container.ElementEnd;
            }
        }

        /// <summary>The element for one custom emoji: its picture, with
        /// :name: behind it until the picture arrives.</summary>
        private FrameworkElement PictureOf(EmojiPiece piece)
        {
            var picture = new Image
            {
                Width = 20,
                Height = 20,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var fallback = new TextBlock
            {
                Text = ":" + piece.Name + ":",
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center
            };
            var holder = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = ":" + piece.Name + ":"
            };
            holder.Children.Add(fallback);
            holder.Children.Add(picture);

            var known = EmojiImages.Cached(piece.Id, piece.Animated);
            if (known != null)
            {
                ImageEffects.Reveal(picture, known);
                fallback.Visibility = Visibility.Collapsed;
            }
            else
            {
                EmojiImages.Fetch(piece.Id, piece.Animated, delegate(ImageSource source)
                {
                    if (source == null)
                    {
                        return;
                    }
                    ImageEffects.Reveal(picture, source);
                    fallback.Visibility = Visibility.Collapsed;
                });
            }

            return holder;
        }

        /// <summary>The element for one emoji character: its colour picture,
        /// with the character itself behind it as the fallback.</summary>
        private FrameworkElement CharacterOf(string sequence)
        {
            var size = Math.Round((Box.FontSize <= 0.0 ? 13.0 : Box.FontSize) * 1.18, 1);
            var picture = new Image
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var fallback = new TextBlock
            {
                Text = sequence,
                VerticalAlignment = VerticalAlignment.Center
            };
            var holder = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = sequence
            };
            holder.Children.Add(picture);
            holder.Children.Add(fallback);

            var known = EmojiImages.UnicodeCached(sequence);
            if (known != null)
            {
                ImageEffects.Reveal(picture, known);
                fallback.Visibility = Visibility.Collapsed;
            }
            else
            {
                EmojiImages.UnicodeFetch(sequence, delegate(ImageSource source)
                {
                    if (source == null)
                    {
                        return;
                    }
                    ImageEffects.Reveal(picture, source);
                    fallback.Visibility = Visibility.Collapsed;
                });
            }

            return holder;
        }

        // -- housekeeping --------------------------------------------------

        private void EnsureParagraph()
        {
            if (Box.Document.Blocks.Count == 0)
            {
                Box.Document.Blocks.Add(new Paragraph());
            }
        }

        private void PaintHint()
        {
            Hint.Visibility = IsEmpty && !Box.IsKeyboardFocusWithin
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter || (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
            {
                return;
            }
            e.Handled = true;
            var handler = Send;
            if (handler != null)
            {
                handler();
            }
        }

        private void OnGif(object sender, RoutedEventArgs e)
        {
            if (Box.IsReadOnly)
            {
                return;
            }
            GifPopup.IsOpen = !GifPopup.IsOpen;
            if (GifPopup.IsOpen)
            {
                GifBox.Focus();
                GifBox.SelectAll();
            }
        }

        private void OnGifInsert(object sender, RoutedEventArgs e)
        {
            var link = (GifBox.Text ?? "").Trim();
            if (link.Length == 0)
            {
                GifBox.Focus();
                return;
            }
            InsertText(link + " ");
            GifBox.Text = "";
            GifPopup.IsOpen = false;
            Box.Focus();
            PaintHint();
        }

        private void OnAttach(object sender, RoutedEventArgs e)
        {
            var handler = Attach;
            if (handler != null)
            {
                handler();
            }
        }
    }
}
