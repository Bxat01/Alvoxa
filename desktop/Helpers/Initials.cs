namespace Alvoxa
{
    /// <summary>Small text helpers shared by the lists.</summary>
    public static class Initials
    {
        /// <summary>The one or two letters that go in a row's avatar circle.</summary>
        public static string Of(string name)
        {
            var text = (name ?? "").Trim();
            if (text.Length == 0)
            {
                return "?";
            }
            var first = char.ToUpperInvariant(text[0]);
            if (!char.IsLetterOrDigit(first))
            {
                // an emoji or a symbol reads badly in a circle; use the first
                // letter further in, or fall back to the symbol itself
                foreach (var c in text)
                {
                    if (char.IsLetterOrDigit(c))
                    {
                        return char.ToUpperInvariant(c).ToString();
                    }
                }
                return "?";
            }

            if (text.Length >= 2 && char.IsLetter(first) && !char.IsWhiteSpace(text[1]))
            {
                var second = char.ToUpperInvariant(text[1]);
                if (char.IsLetter(second))
                {
                    return new string(new[] { first, second });
                }
            }
            return first.ToString();
        }

        /// <summary>Cuts a path down to something a row can show.</summary>
        public static string ShortPath(string path, int max)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "";
            }
            if (path.Length <= max)
            {
                return path;
            }
            var tail = System.IO.Path.GetFileName(path);
            if (tail.Length > max - 4)
            {
                tail = "…" + tail.Substring(tail.Length - (max - 5));
            }
            return "…" + tail;
        }

        public static string Clock(double seconds)
        {
            if (seconds < 0)
            {
                seconds = 0;
            }
            var span = System.TimeSpan.FromSeconds(seconds);
            if (span.TotalHours >= 1.0)
            {
                return string.Format("{0}:{1:00}:{2:00}", (int)span.TotalHours, span.Minutes, span.Seconds);
            }
            return string.Format("{0}:{1:00}", span.Minutes, span.Seconds);
        }
    }
}
