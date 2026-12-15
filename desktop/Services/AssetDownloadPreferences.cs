using System;
using System.Globalization;

namespace Alvoxa
{
    public static class AssetDownloadPreferences
    {
        private const string LayoutKey = "copy_me_download_layout";
        private const string ExpiresKey = "copy_me_download_layout_expires";

        public const string PerServer = "per-server";
        public const string Combined = "combined";

        public static string GetLayout()
        {
            var layout = UiSettings.Get(LayoutKey, "");
            if (layout != PerServer && layout != Combined)
            {
                Clear();
                return "";
            }

            var expiryText = UiSettings.Get(ExpiresKey, "");
            // An empty expiry means "forever": the user asked to stop being
            // asked, and nothing should quietly expire that choice.
            if (expiryText.Length == 0)
            {
                return layout;
            }

            DateTime expiry;
            if (!DateTime.TryParse(
                    expiryText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out expiry) ||
                expiry.ToUniversalTime() <= DateTime.UtcNow)
            {
                Clear();
                return "";
            }

            return layout;
        }

        public static DateTime? GetExpiryUtc()
        {
            if (GetLayout().Length == 0)
            {
                return null;
            }

            var expiryText = UiSettings.Get(ExpiresKey, "");
            if (expiryText.Length == 0)
            {
                // Saved forever.
                return DateTime.MaxValue;
            }

            DateTime expiry;
            if (!DateTime.TryParse(
                    expiryText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out expiry))
            {
                return null;
            }
            return expiry.ToUniversalTime();
        }

        /// <summary>Save the layout. ``days`` 0 (or less) means forever,
        /// otherwise the choice is forgotten after that many days.</summary>
        public static void Remember(string layout, int days)
        {
            if (layout != PerServer && layout != Combined)
            {
                throw new ArgumentOutOfRangeException(nameof(layout));
            }

            UiSettings.Set(LayoutKey, layout);
            UiSettings.Set(
                ExpiresKey,
                days <= 0
                    ? ""
                    : DateTime.UtcNow.AddDays(days)
                          .ToString("o", CultureInfo.InvariantCulture));
        }

        public static void Remember(string layout)
        {
            Remember(layout, 7);
        }

        public static void Clear()
        {
            UiSettings.Remove(LayoutKey);
            UiSettings.Remove(ExpiresKey);
        }
    }
}
