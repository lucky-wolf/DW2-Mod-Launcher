using System.Text;

namespace DW2ModLauncher.Core.Services.Publishing
{
    /// <summary>
    /// The longest description Steam accepts for a Workshop item, measured on the text as it is sent (placeholders already filled in,
    /// UTF-8). Steamworks names it <c>k_cchPublishedDocumentDescriptionMax</c> = 8000, and <c>SteamUGC.SetItemDescription</c> returns false past it.
    /// Kept in one place so a limit found to differ in practice is a one-line change.
    /// </summary>
    public static class SteamDescriptionLimit
    {
        public const int MaxBytes = 8000;

        /// <summary>The size of the text as Steam counts it.</summary>
        public static int Size(string text) { return string.IsNullOrEmpty(text) ? 0 : Encoding.UTF8.GetByteCount(text); }

        /// <summary>How many bytes the text is over the limit; 0 when it fits.</summary>
        public static int Over(string text) { return System.Math.Max(0, Size(text) - MaxBytes); }
    }
}
