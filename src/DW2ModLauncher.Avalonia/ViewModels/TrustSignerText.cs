using System;
using System.Collections.Generic;
using System.Linq;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;
using DW2ModLauncher.Core.Services.Signing;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    /// <summary>The signature lines of a trust question (see <see cref="Views.TrustPrompt"/>): green for what is signed, orange for a question, red for a conflict.</summary>
    public class SignerLines
    {
        public string Signer { get; set; } = "";
        public string SignerNotice { get; set; } = "";
        /// <summary>Red: the signature contradicts what Steam or the player's own earlier answers say about who signed.</summary>
        public string SignerAlert { get; set; } = "";
    }

    /// <summary>
    /// Words what the trust question says about a mod's signature (docs/plans/mod-signing.md). An unsigned mod gets nothing: signing is opt-in, and
    /// not being signed is no reason for suspicion.
    /// </summary>
    public static class TrustSignerText
    {
        /// <param name="main">For the language and the player's known signers.</param>
        /// <param name="mod">The mod's name, for the notices.</param>
        /// <param name="author">The author the signature names (or, for a catalog claim, the entry's).</param>
        /// <param name="keyId">The key the mod is signed with, or null when it is not signed (or its signature did not hold).</param>
        /// <param name="claimedOnly">True before a catalog download: the key is what the catalog lists, and is checked once the file is here.</param>
        /// <param name="changedFrom">The earlier trust that was tied to another key (or to a key this release no longer has), or null.</param>
        /// <param name="problem">Why a signature that is there does not hold (altered files, not valid), or null.</param>
        /// <param name="steamId">The Steam account the signing key says it belongs to, or null.</param>
        /// <param name="workshopCreator">The Steam account that really published the mod on the Workshop (from Steam), or null when it is not a Workshop mod.</param>
        public static SignerLines Describe(MainViewModel main, string mod, string author, string keyId, bool claimedOnly, TrustedCatalogMod changedFrom, string problem, string steamId = null, string workshopCreator = null)
        {
            SignerLines lines = new SignerLines();
            List<string> notices = new List<string>();
            List<string> alerts = new List<string>();
            List<string> signer = new List<string>();
            bool nameClash = false;
            if (keyId != null)
            {
                string fingerprint = AuthorKey.Fingerprint(keyId);
                List<string> others = KnownSigners.OtherKeys(main.LauncherSettings.KnownSigners, author, keyId);
                nameClash = others.Count > 0;
                if (nameClash)
                {
                    // Another key already answers to this name: never say "Signed by {Author}" (green) about a key the player has no reason to link to that name.
                    notices.Add(main.T("TrustSignerNameClash", ("Author", author), ("OldKey", string.Join(", ", others.Select(AuthorKey.Fingerprint))), ("Key", fingerprint)));
                }
                else
                {
                    signer.Add(main.T(claimedOnly ? "TrustSignerClaimed" : "TrustSigned", ("Author", author), ("Key", fingerprint)));
                    signer.Add(main.T(KnownSigners.IsKnown(main.LauncherSettings.KnownSigners, author, keyId) ? "TrustSignerKnown" : "TrustSignerNew", ("Author", author)));
                }

                if (steamId != null)
                {
                    // The Steam account in a signature is the key holder's own word, unless Steam itself says who published the mod.
                    if (workshopCreator != null && workshopCreator != steamId)
                        alerts.Add(main.T("TrustSteamCreatorMismatch", ("SteamId", steamId), ("Creator", workshopCreator)));
                    foreach (string old in KnownSigners.OtherKeysForSteamId(main.LauncherSettings.KnownSigners, steamId, keyId))
                        alerts.Add(main.T("TrustSteamIdOtherKey", ("SteamId", steamId), ("OldKey", AuthorKey.Fingerprint(old)), ("Key", fingerprint)));
                    foreach (string old in KnownSigners.OtherSteamIdsForKey(main.LauncherSettings.KnownSigners, keyId, steamId))
                        alerts.Add(main.T("TrustKeyOtherSteamId", ("Key", fingerprint), ("OldSteamId", old), ("SteamId", steamId)));
                    if (alerts.Count == 0)
                        signer.Add(main.T(workshopCreator != null ? "TrustSteamCreatorMatches" : "TrustSteamClaimed", ("SteamId", steamId)));
                }
            }
            if (changedFrom != null)
                notices.Add(keyId == null
                    ? main.T("TrustKeyDropped", ("Mod", mod), ("OldKey", AuthorKey.Fingerprint(changedFrom.KeyId)))
                    : main.T("TrustKeyChanged", ("Mod", mod), ("OldKey", AuthorKey.Fingerprint(changedFrom.KeyId)), ("Key", AuthorKey.Fingerprint(keyId))));
            if (problem != null) notices.Add(problem);
            // A conflict or a clash means the green "signed by" line must not be shown at all.
            lines.Signer = alerts.Count > 0 || nameClash ? "" : string.Join("\n", signer);
            lines.SignerNotice = string.Join("\n\n", notices);
            lines.SignerAlert = string.Join("\n\n", alerts);
            return lines;
        }

        /// <summary>The notice for a signature that is there but does not hold.</summary>
        public static string ProblemOf(MainViewModel main, string mod, SignatureCheck check)
        {
            if (check.Status == SignatureStatus.Altered)
                return main.T("TrustSignatureAltered", ("Mod", mod), ("Problem", string.Join("; ", check.Problems.Take(5)) + (check.Problems.Count > 5 ? "; ..." : "")));
            if (check.Status == SignatureStatus.Invalid)
                return main.T("TrustSignatureInvalid", ("Mod", mod), ("Problem", check.Problems.FirstOrDefault() ?? ""));
            return null;
        }
    }
}
