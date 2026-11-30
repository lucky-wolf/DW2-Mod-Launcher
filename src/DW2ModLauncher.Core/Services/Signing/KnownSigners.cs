using System;
using System.Collections.Generic;
using System.Linq;

namespace DW2ModLauncher.Core.Services.Signing
{
    /// <summary>One author name and the key the player first saw sign a mod they trusted under it.</summary>
    public class KnownSigner
    {
        public string Author { get; set; }
        public string KeyId { get; set; }
        /// <summary>The Steam account that key's signatures named when it was remembered, or null.</summary>
        public string SteamId { get; set; }
    }

    /// <summary>
    /// Trust on first use for author names (docs/plans/mod-signing.md): anyone can write a name into a signature, so the launcher remembers the key it
    /// saw first under each name the player trusted, and warns when a signed mod claims the same name with another key.
    /// </summary>
    public static class KnownSigners
    {
        /// <summary>The keys the player already knows under this author name, other than <paramref name="keyId"/>: non-empty means this mod's claim to the name is suspect.</summary>
        public static List<string> OtherKeys(IEnumerable<KnownSigner> known, string author, string keyId)
        {
            if (known == null || string.IsNullOrWhiteSpace(author)) return new List<string>();
            return known.Where(k => string.Equals(k.Author, author.Trim(), StringComparison.OrdinalIgnoreCase) && !string.Equals(k.KeyId, keyId, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.KeyId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static bool IsKnown(IEnumerable<KnownSigner> known, string author, string keyId)
        {
            return known != null && !string.IsNullOrWhiteSpace(author)
                && known.Any(k => string.Equals(k.Author, author.Trim(), StringComparison.OrdinalIgnoreCase) && string.Equals(k.KeyId, keyId, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The Steam accounts already seen with this key, other than <paramref name="steamId"/>: non-empty means the key now names a different account than before.</summary>
        public static List<string> OtherSteamIdsForKey(IEnumerable<KnownSigner> known, string keyId, string steamId)
        {
            if (known == null || string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(steamId)) return new List<string>();
            return known.Where(k => string.Equals(k.KeyId, keyId, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(k.SteamId) && k.SteamId != steamId)
                .Select(k => k.SteamId).Distinct().ToList();
        }

        /// <summary>The keys already seen with this Steam account, other than <paramref name="keyId"/>: non-empty means the account is now claimed by a different key.</summary>
        public static List<string> OtherKeysForSteamId(IEnumerable<KnownSigner> known, string steamId, string keyId)
        {
            if (known == null || string.IsNullOrWhiteSpace(steamId)) return new List<string>();
            return known.Where(k => k.SteamId == steamId && !string.Equals(k.KeyId, keyId, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.KeyId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Remembers the key under the author's name (once; the earlier ones stay), with the Steam account its signature named. A key remembered without an account
        /// gets one when it first names one. Call it only on the player's own Yes.
        /// </summary>
        public static void Remember(IList<KnownSigner> known, string author, string keyId, string steamId = null)
        {
            if (string.IsNullOrWhiteSpace(author) || string.IsNullOrWhiteSpace(keyId)) return;
            KnownSigner existing = known.FirstOrDefault(k => string.Equals(k.Author, author.Trim(), StringComparison.OrdinalIgnoreCase) && string.Equals(k.KeyId, keyId, StringComparison.OrdinalIgnoreCase));
            if (existing == null) known.Add(new KnownSigner { Author = author.Trim(), KeyId = keyId, SteamId = steamId });
            else if (string.IsNullOrEmpty(existing.SteamId) && !string.IsNullOrEmpty(steamId)) existing.SteamId = steamId;
        }
    }
}
