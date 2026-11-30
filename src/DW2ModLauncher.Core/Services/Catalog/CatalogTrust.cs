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
        /// <summary>The key the mod was signed with when it was trusted (<c>Signing.AuthorKey.KeyId</c>), or null when it was unsigned. Once set, only releases signed by this key stay trusted.</summary>
        public string KeyId { get; set; }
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

        private static bool SameSource(TrustedCatalogMod t, CatalogEntry entry)
        {
            return string.Equals(t.Uid, entry.Uid, StringComparison.OrdinalIgnoreCase)
                && string.Equals(t.Author, entry.Author, StringComparison.OrdinalIgnoreCase)
                && string.Equals(t.Source, SourceOf(entry), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A record without a key (the mod was unsigned when trusted) trusts any release as before; one with a key trusts only releases signed by that key.</summary>
        private static bool KeyHolds(string recordKey, string signerKey)
        {
            return recordKey == null || string.Equals(recordKey, signerKey, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Same(TrustedCatalogMod t, CatalogEntry entry)
        {
            return SameSource(t, entry) && KeyHolds(t.KeyId, entry.Signer?.KeyId);
        }

        /// <summary>
        /// The player's trust in this mod from this same author and source that was tied to a key this release no longer has (it is unsigned, or
        /// signed by another key); null when there is none. Such a release is a new question, and the dialog says why.
        /// </summary>
        public static TrustedCatalogMod KeyChanged(IEnumerable<TrustedCatalogMod> trusted, CatalogEntry entry)
        {
            if (trusted == null || trusted.Any(t => Same(t, entry))) return null;
            return trusted.LastOrDefault(t => SameSource(t, entry) && t.KeyId != null);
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
            return trusted.LastOrDefault(t => string.Equals(t.Uid, entry.Uid, StringComparison.OrdinalIgnoreCase) && !SameSource(t, entry));
        }

        // ---- Steam Workshop mods: Steam downloads them, so the question is asked when the player enables one (and every one present when this began is trusted).

        /// <summary>The source recorded for a Workshop mod; its identity is the Workshop item (the mod's <c>steam/&lt;id&gt;</c> token). The author is not part of it: Steam's item is the identity.</summary>
        public const string SteamSource = "steam";

        /// <param name="signerKeyId">The key the mod's files now say they are signed with (<c>ModSignature.ReadClaim</c>), or null when unsigned. A record made for a signed mod holds only while the key is the same.</param>
        public static bool IsSteamTrusted(IEnumerable<TrustedCatalogMod> trusted, Models.ModInfo mod, string signerKeyId = null)
        {
            return trusted != null && trusted.Any(t => t.Source == SteamSource && string.Equals(t.Uid, mod.ActiveToken, StringComparison.OrdinalIgnoreCase) && KeyHolds(t.KeyId, signerKeyId));
        }

        /// <summary>The trust a Workshop mod had that was tied to a key its files no longer carry; null when none. See <see cref="KeyChanged"/>.</summary>
        public static TrustedCatalogMod SteamKeyChanged(IEnumerable<TrustedCatalogMod> trusted, Models.ModInfo mod, string signerKeyId)
        {
            if (trusted == null || IsSteamTrusted(trusted, mod, signerKeyId)) return null;
            return trusted.LastOrDefault(t => t.Source == SteamSource && string.Equals(t.Uid, mod.ActiveToken, StringComparison.OrdinalIgnoreCase) && t.KeyId != null);
        }

        public static void TrustSteam(IList<TrustedCatalogMod> trusted, Models.ModInfo mod, string signerKeyId = null)
        {
            if (IsSteamTrusted(trusted, mod, signerKeyId)) return;
            trusted.Add(new TrustedCatalogMod { Uid = mod.ActiveToken, Author = mod.Author ?? "", Source = SteamSource, KeyId = signerKeyId });
        }

        // ---- Local mods (in the mods folder): however they got there (the catalog, a download from GitHub or Nexus, a hand-made folder), the question is the same.

        /// <summary>The source recorded for a local mod the player trusted directly. Catalog downloads keep the record the catalog question made (their own source).</summary>
        public const string LocalSource = "local";

        /// <summary>A local mod's identity for trust: its <c>uid</c>, or for one that names none its mods-folder token (<c>mods/&lt;folder&gt;</c>, which a rename loses).</summary>
        public static string LocalId(Models.ModInfo mod)
        {
            return !string.IsNullOrWhiteSpace(mod.Uid) ? mod.Uid : mod.ActiveToken;
        }

        /// <summary>
        /// Whether the player trusted this local mod: a record for its identity from the same author (a catalog download's record counts, its source being where
        /// it came from), and, when the record is tied to a key, the key the mod's files really verify against (<paramref name="signerKeyId"/>, null when unsigned).
        /// </summary>
        public static bool IsLocalTrusted(IEnumerable<TrustedCatalogMod> trusted, Models.ModInfo mod, string signerKeyId = null)
        {
            string id = LocalId(mod);
            return trusted != null && id != null && trusted.Any(t => t.Source != SteamSource && SameLocal(t, mod, id) && KeyHolds(t.KeyId, signerKeyId));
        }

        private static bool SameLocal(TrustedCatalogMod t, Models.ModInfo mod, string id)
        {
            return string.Equals(t.Uid, id, StringComparison.OrdinalIgnoreCase)
                && string.Equals((t.Author ?? "").Trim(), (mod.Author ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The trust a local mod had that was tied to a key its files no longer carry (unsigned now, or another key); null when none. See <see cref="KeyChanged"/>.</summary>
        public static TrustedCatalogMod LocalKeyChanged(IEnumerable<TrustedCatalogMod> trusted, Models.ModInfo mod, string signerKeyId)
        {
            string id = LocalId(mod);
            if (trusted == null || id == null || IsLocalTrusted(trusted, mod, signerKeyId)) return null;
            return trusted.LastOrDefault(t => t.Source != SteamSource && SameLocal(t, mod, id) && t.KeyId != null);
        }

        public static void TrustLocal(IList<TrustedCatalogMod> trusted, Models.ModInfo mod, string signerKeyId = null)
        {
            string id = LocalId(mod) ?? throw new InvalidOperationException("The mod has no identity to trust.");
            if (IsLocalTrusted(trusted, mod, signerKeyId)) return;
            trusted.Add(new TrustedCatalogMod { Uid = id, Author = (mod.Author ?? "").Trim(), Source = LocalSource, KeyId = signerKeyId });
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
            trusted.Add(new TrustedCatalogMod { Uid = entry.Uid, Author = entry.Author, Source = SourceOf(entry), KeyId = entry.Signer?.KeyId });
        }
    }
}
