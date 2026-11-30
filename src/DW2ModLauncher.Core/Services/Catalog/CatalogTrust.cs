using System;
using System.Collections.Generic;
using System.Linq;

namespace DW2ModLauncher.Core.Services.Catalog
{
    /// <summary>One answer of "yes, I trust this": the mod's identity, the author the player saw, and where the mod is published.</summary>
    public class TrustedCatalogMod
    {
        public string Uid { get; set; }
        public string Author { get; set; }
        /// <summary>Where the mod comes from, as <see cref="CatalogTrust.SourceOf"/> names it (for GitHub: <c>github.com/owner/repo</c>).</summary>
        public string Source { get; set; }
    }

    /// <summary>
    /// Which downloaded code mods the player has said they trust. A code mod's DLL runs on the player's computer, so the launcher asks once per mod
    /// (before its first download) and remembers the answer. Trust belongs to the mod's <c>uid</c> <b>at one source and from one author</b>: a new version
    /// from the same source is not asked again, but the same <c>uid</c> appearing at another repository, or under another author, only claims to be the
    /// same mod and is a new question. Earlier answers are kept, so a mod that returns to a place the player trusted is trusted there again.
    /// </summary>
    public static class CatalogTrust
    {
        /// <summary>Whether installing this entry needs the player's trust: it holds a DLL. Data, art, fonts and translations run no code.</summary>
        public static bool NeedsTrust(CatalogEntry entry)
        {
            return entry.Kinds.Contains("code");
        }

        /// <summary>
        /// Where the entry is downloaded from: the host and the first two path segments of its download address, lower case
        /// (<c>https://github.com/Owner/Repo/releases/download/...</c> is <c>github.com/owner/repo</c>).
        /// </summary>
        public static string SourceOf(CatalogEntry entry)
        {
            Uri uri = new Uri(entry.DownloadUrl);
            string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            return (uri.Host + "/" + string.Join("/", parts.Take(2))).ToLowerInvariant();
        }

        private static bool Same(TrustedCatalogMod t, CatalogEntry entry)
        {
            return string.Equals(t.Uid, entry.Uid, StringComparison.OrdinalIgnoreCase)
                && string.Equals(t.Author, entry.Author, StringComparison.OrdinalIgnoreCase)
                && string.Equals(t.Source, SourceOf(entry), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether the player already trusted this mod, from this author, at this source.</summary>
        public static bool IsTrusted(IEnumerable<TrustedCatalogMod> trusted, CatalogEntry entry)
        {
            return trusted != null && trusted.Any(t => Same(t, entry));
        }

        /// <summary>Whether the player must be asked before this entry is installed: it runs code and was not trusted at this source and author.</summary>
        public static bool MustAsk(IEnumerable<TrustedCatalogMod> trusted, CatalogEntry entry)
        {
            return NeedsTrust(entry) && !IsTrusted(trusted, entry);
        }

        /// <summary>The player's latest earlier trust in a mod with this same <c>uid</c> that is not this source and author (the mod moved, or someone else claims its ID); null when there is none.</summary>
        public static TrustedCatalogMod PreviousElsewhere(IEnumerable<TrustedCatalogMod> trusted, CatalogEntry entry)
        {
            return trusted.LastOrDefault(t => string.Equals(t.Uid, entry.Uid, StringComparison.OrdinalIgnoreCase) && !Same(t, entry));
        }

        // ---- Steam Workshop mods: Steam downloads them, so the question is asked when the player enables one (and every one present when this began is trusted).

        /// <summary>The source recorded for a Workshop mod; its identity is the Workshop item (the mod's <c>steam/&lt;id&gt;</c> token). The author is not part of it: Steam's item is the identity.</summary>
        public const string SteamSource = "steam";

        public static bool IsSteamTrusted(IEnumerable<TrustedCatalogMod> trusted, Models.ModInfo mod)
        {
            return trusted != null && trusted.Any(t => t.Source == SteamSource && string.Equals(t.Uid, mod.ActiveToken, StringComparison.OrdinalIgnoreCase));
        }

        public static void TrustSteam(IList<TrustedCatalogMod> trusted, Models.ModInfo mod)
        {
            if (IsSteamTrusted(trusted, mod)) return;
            trusted.Add(new TrustedCatalogMod { Uid = mod.ActiveToken, Author = mod.Author ?? "", Source = SteamSource });
        }

        /// <summary>Forgets every trust record for this mod ID, wherever it came from (the player deleted the mod). A null or blank uid forgets nothing. Returns how many were removed.</summary>
        public static int Revoke(IList<TrustedCatalogMod> trusted, string uid)
        {
            if (string.IsNullOrWhiteSpace(uid)) return 0;
            int removed = 0;
            for (int i = trusted.Count - 1; i >= 0; i--)
                if (string.Equals(trusted[i].Uid, uid, StringComparison.OrdinalIgnoreCase)) { trusted.RemoveAt(i); removed++; }
            return removed;
        }

        /// <summary>Records the player's trust in this mod from this author at this source. Earlier records stay.</summary>
        public static void Trust(IList<TrustedCatalogMod> trusted, CatalogEntry entry)
        {
            if (IsTrusted(trusted, entry)) return;
            trusted.Add(new TrustedCatalogMod { Uid = entry.Uid, Author = entry.Author, Source = SourceOf(entry) });
        }
    }
}
