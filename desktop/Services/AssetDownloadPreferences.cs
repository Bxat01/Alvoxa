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

            DateTime expiry;
            if (!DateTime.TryParse(
                    UiSettings.Get(ExpiresKey, ""),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out expiry))
            {
                return null;
            }
            return expiry.ToUniversalTime();
        }

        public static void Remember(string layout)
        {
            if (layout != PerServer && layout != Combined)
            {
                throw new ArgumentOutOfRangeException(nameof(layout));
            }

            UiSettings.Set(LayoutKey, layout);
            UiSettings.Set(
                ExpiresKey,
                DateTime.UtcNow.AddDays(7).ToString("o", CultureInfo.InvariantCulture));
        }

        public static void Clear()
        {
            UiSettings.Remove(LayoutKey);
            UiSettings.Remove(ExpiresKey);
        }
    }
}
