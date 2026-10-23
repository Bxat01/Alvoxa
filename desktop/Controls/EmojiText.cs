using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Alvoxa
{
    /// <summary>
    /// A TextBlock that shows emoji the way Discord does.
    ///
    /// Two things are special about emoji in WPF:
    ///
    /// * the emoji characters in Segoe UI Emoji are drawn in black and white,
    ///   because WPF never asks the font for its colour layers.  Discord draws
    ///   them with Twemoji, so the same pictures are fetched and put in the
    ///   text as small inline images - with the plain character sitting behind
    ///   them, so an emoji still reads if the picture never arrives;
    /// * a custom emoji is written &lt;:name:id&gt; inside the text, which means
    ///   nothing to a reader, so the real picture is put in its place, with
    ///   :name: as the fallback.
    /// </summary>
    public sealed class EmojiText : TextBlock
    {
        /// <summary>The text to draw, custom emoji markup and all.</summary>
        public static readonly DependencyProperty BodyProperty =
            DependencyProperty.Register("Body", typeof(string), typeof(EmojiText),
                new PropertyMetadata("", OnBodyChanged));

        public EmojiText()
        {
            // Segoe UI first would draw boxes: it has no emoji at all.
            FontFamily = new FontFamily("Segoe UI Emoji, Segoe UI");
        }

        public string Body
        {
            get { return (string)GetValue(BodyProperty) ?? ""; }
            set { SetValue(BodyProperty, value); }
        }

        private static void OnBodyChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
        {
            ((EmojiText)target).Rebuild((string)e.NewValue ?? "");
        }

        private void Rebuild(string text)
        {
            Inlines.Clear();
            if (string.IsNullOrEmpty(text))
            {
                return;
            }

            foreach (var piece in EmojiMarkup.Split(text))
            {
                switch (piece.Kind)
                {
                    case PieceKind.Custom:
                        AddCustom(piece);
                        break;
                    case PieceKind.Emoji:
                        AddEmoji(piece.Text);
                        break;
                    default:
                        Inlines.Add(new Run(piece.Text));
                        break;
                }
            }
        }

        /// <summary>
        /// One emoji character: a picture with the character itself behind it.
        /// The character is hidden only once the picture is really there, so
        /// with no network an emoji still reads as a character.
        /// </summary>
        private void AddEmoji(string sequence)
        {
            var size = EmojiSize();

            var picture = new Image
            {
                Width = size,
                Height = size,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var ghost = new TextBlock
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
            holder.Children.Add(ghost);

            Inlines.Add(new InlineUIContainer(holder)
            {
                BaselineAlignment = BaselineAlignment.Center
            });

            var known = EmojiImages.UnicodeCached(sequence);
            if (known != null)
            {
                picture.Source = known;
                picture.Visibility = Visibility.Visible;
                ghost.Visibility = Visibility.Collapsed;
                return;
            }

            EmojiImages.UnicodeFetch(sequence, delegate(ImageSource source)
            {
                if (source == null)
                {
                    return;
                }
                picture.Source = source;
                picture.Visibility = Visibility.Visible;
                ghost.Visibility = Visibility.Collapsed;
            });
        }

        private double EmojiSize()
        {
            var size = FontSize;
            if (double.IsNaN(size) || size <= 0.0)
            {
                size = 13.0;
            }
            return System.Math.Round(size * 1.18, 1);
        }

        private void AddCustom(EmojiPiece piece)
        {
            var animated = piece.Animated;
            var name = piece.Name;
            var id = piece.Id;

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
                Text = ":" + name + ":",
                FontSize = FontSize,
                VerticalAlignment = VerticalAlignment.Center
            };
            var holder = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                ToolTip = ":" + name + ":"
            };
            holder.Children.Add(fallback);
            holder.Children.Add(picture);

            Inlines.Add(new InlineUIContainer(holder)
            {
                BaselineAlignment = BaselineAlignment.Center
            });

            var known = EmojiImages.Cached(id, animated);
            if (known != null)
            {
                picture.Source = known;
                picture.Visibility = Visibility.Visible;
                fallback.Visibility = Visibility.Collapsed;
                return;
            }

            EmojiImages.Fetch(id, animated, delegate(ImageSource source)
            {
                if (source == null)
                {
                    return;
                }
                picture.Source = source;
                picture.Visibility = Visibility.Visible;
                fallback.Visibility = Visibility.Collapsed;
            });
        }
    }
}
