using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DW2ModLauncher.Core.Diagnostics;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;

namespace DW2ModLauncher.Core.Services.Signing
{
    /// <summary>
    /// The signing side of the mod list (docs/plans/mod-signing.md). The player's own mods are checked on every scan and, with signing turned on, one that is not
    /// signed counts as changed since its last publish, because the next publish will add the signature and so differs from what is out there. A downloaded mod
    /// that carries a signature is checked once in full (hashing all of it, so off the UI thread) and the result is remembered, on disk too, until its files change.
    /// An unsigned downloaded mod is never marked: that is not a problem.
    /// </summary>
    public static class ModSigningState
    {
        private static readonly ConcurrentDictionary<string, SignatureCheck> Checked = new ConcurrentDictionary<string, SignatureCheck>(StringComparer.Ordinal);
        private static readonly object CacheLock = new object();
        private static readonly JsonSerializerOptions CacheJson = new JsonSerializerOptions { WriteIndented = true };
        private static string cacheFile;
        private static bool cacheLoaded;
        private static readonly Dictionary<string, CachedCheck> Stored = new Dictionary<string, CachedCheck>(StringComparer.Ordinal);

        /// <summary>One remembered full check, as kept in <c>SignatureChecks.json</c> in the cache folder: just what the mod list shows (not the file hashes or key handovers).</summary>
        public class CachedCheck
        {
            public string Folder { get; set; }
            public SignatureStatus Status { get; set; }
            public string Alg { get; set; }
            public string KeyId { get; set; }
            public string Uid { get; set; }
            public string Author { get; set; }
            public string SteamId { get; set; }
            public string ModVersion { get; set; }
            public string SignedUtc { get; set; }
            public List<string> Problems { get; set; } = new List<string>();
        }

        /// <summary>Where the remembered checks are kept; null means <c>SignatureChecks.json</c> in <see cref="UserDataRoot.GetCache"/>. Changing it forgets what was loaded, so the next check reads the new file (tests use this).</summary>
        public static void UseCacheFile(string path)
        {
            lock (CacheLock)
            {
                cacheFile = path;
                cacheLoaded = false;
                Stored.Clear();
                Checked.Clear();
            }
        }

        private static string CachePath()
        {
            return cacheFile ?? Path.Combine(UserDataRoot.GetCache(), "SignatureChecks.json");
        }

        /// <summary>Reads the file once. A file that cannot be read or is not valid is reported and treated as empty (it is only a cache: every check can be made again); entries for folders that are gone are dropped.</summary>
        private static void LoadCache()
        {
            if (cacheLoaded) return;
            cacheLoaded = true;
            string path = CachePath();
            if (!File.Exists(path)) return;
            try
            {
                Dictionary<string, CachedCheck> read = JsonSerializer.Deserialize<Dictionary<string, CachedCheck>>(File.ReadAllText(path, Encoding.UTF8));
                if (read == null) return;
                foreach (KeyValuePair<string, CachedCheck> entry in read)
                    if (entry.Value != null && !string.IsNullOrEmpty(entry.Value.Folder) && Directory.Exists(entry.Value.Folder)) Stored[entry.Key] = entry.Value;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Read the remembered signature checks (" + path + "); they will be made again", ex);
                Stored.Clear();
            }
        }

        private static void SaveCache()
        {
            string path = CachePath();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + ".tmp";
                File.WriteAllText(temp, JsonSerializer.Serialize(Stored, CacheJson), new UTF8Encoding(false));
                File.Move(temp, path, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Write the remembered signature checks (" + path + ")", ex);
            }
        }

        private static string KeyOf(string fingerprint)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)));
        }

        /// <summary>The remembered full check for this folder as it is now (in memory, else from the cache file), or false.</summary>
        private static bool TryKnown(string folder, out SignatureCheck check)
        {
            string key = KeyOf(Fingerprint(folder));
            if (Checked.TryGetValue(key, out check)) return true;
            lock (CacheLock)
            {
                LoadCache();
                if (Stored.TryGetValue(key, out CachedCheck saved))
                {
                    check = FromCached(saved);
                    Checked[key] = check;
                    return true;
                }
            }
            check = null;
            return false;
        }

        private static SignatureCheck FromCached(CachedCheck saved)
        {
            SignatureCheck check = new SignatureCheck
            {
                Status = saved.Status,
                Alg = saved.Alg,
                KeyId = saved.KeyId,
                Uid = saved.Uid,
                Author = saved.Author,
                SteamId = saved.SteamId,
                ModVersion = saved.ModVersion,
                SignedUtc = saved.SignedUtc,
                Checked = true
            };
            check.Problems.AddRange(saved.Problems ?? new List<string>());
            return check;
        }

        private static void Remember(string folder, string key, SignatureCheck check)
        {
            Checked[key] = check;
            lock (CacheLock)
            {
                LoadCache();
                // One entry per folder: an older check of the same folder is for files that have since changed.
                foreach (string old in Stored.Where(e => string.Equals(e.Value.Folder, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase)).Select(e => e.Key).ToList()) Stored.Remove(old);
                Stored[key] = new CachedCheck
                {
                    Folder = Path.GetFullPath(folder),
                    Status = check.Status,
                    Alg = check.Alg,
                    KeyId = check.KeyId,
                    Uid = check.Uid,
                    Author = check.Author,
                    SteamId = check.SteamId,
                    ModVersion = check.ModVersion,
                    SignedUtc = check.SignedUtc,
                    Problems = check.Problems.ToList()
                };
                SaveCache();
            }
        }

        /// <summary>
        /// Sets <see cref="ModInfo.Signature"/>. For a mod of the player's own (a local mod whose author is <paramref name="authorName"/>) that is a quick check of the folder; then, when
        /// <paramref name="signMods"/> is on and the mod has no signature at all, a Steam or GitHub status of Current becomes Changed and the signature file is listed among the
        /// changes (a mod signed before and edited since is not held back: its edits show as changes, and the signature stays the one it was published with). Call after <see cref="Publishing.PublishedState.Evaluate"/> and <see cref="Publishing.PublishedState.EvaluateGitHub"/>.
        /// For any other mod: an unsigned one gets null, a malformed signature file is reported as it is, and a signed one gets the remembered full check if its files are
        /// as they were, else null and a return of true: call <see cref="CheckDownloaded"/> for it off the UI thread and set the result.
        /// Throws if the folder cannot be read; the caller decides how to report that.
        /// </summary>
        public static bool Evaluate(ModInfo mod, bool signMods, string authorName)
        {
            mod.Signature = null;
            mod.SignatureIsOwn = false;
            string folder = mod.ContentRoot ?? mod.Folder;
            if (string.IsNullOrWhiteSpace(folder)) return false;
            if (!CatalogAutoUpdate.IsOwn(mod, authorName))
            {
                SignatureCheck claim = ModSignature.ReadClaim(folder);
                if (claim.Status == SignatureStatus.Unsigned) return false;
                if (claim.Status == SignatureStatus.Invalid) { mod.Signature = claim; return false; }
                if (!TryKnown(folder, out SignatureCheck known)) return true;
                mod.Signature = known;
                return false;
            }
            mod.SignatureIsOwn = true;
            mod.Signature = ModSignature.VerifyQuick(folder);
            // Only a mod with no signature at all is held back by signing: a signed mod edited since is the same signed version modified, and its edits already show as changes.
            if (!signMods || mod.Signature.Status != SignatureStatus.Unsigned) return false;
            string line = "+ " + ModSignature.FileName;
            if (Require(mod.PublishStatus, mod.UnpublishedChanges, line)) mod.PublishStatus = PublishStatus.Changed;
            if (Require(mod.GitHubStatus, mod.GitHubChanges, line)) mod.GitHubStatus = PublishStatus.Changed;
            return false;
        }

        /// <summary>The full check of a downloaded mod's signature (every file hashed), remembered in memory and in the cache folder until the folder's files change. Slow for a big mod the first time: never on the UI thread.</summary>
        public static SignatureCheck CheckDownloaded(ModInfo mod)
        {
            string folder = mod.ContentRoot ?? mod.Folder;
            if (TryKnown(folder, out SignatureCheck known)) return known;
            SignatureCheck check = ModSignature.Verify(folder);
            Remember(folder, KeyOf(Fingerprint(folder)), check);
            return check;
        }

        /// <summary>What the remembered check is keyed by: the folder, the signature file and every signed file's name, size and last-write time (so any change makes a new key).</summary>
        private static string Fingerprint(string folder)
        {
            StringBuilder text = new StringBuilder(Path.GetFullPath(folder)).Append('\n');
            FileInfo signature = new FileInfo(Path.Combine(folder, ModSignature.FileName));
            text.Append(signature.Length).Append(' ').Append(signature.LastWriteTimeUtc.Ticks).Append('\n');
            foreach (string rel in ModSignature.SignedFiles(folder))
            {
                FileInfo info = new FileInfo(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar)));
                text.Append(rel).Append(' ').Append(info.Length).Append(' ').Append(info.LastWriteTimeUtc.Ticks).Append('\n');
            }
            return text.ToString();
        }

        /// <summary>A signature that checks out and covers exactly the files in the folder.</summary>
        public static bool IsGood(SignatureCheck check)
        {
            return check != null && check.Status == SignatureStatus.Valid;
        }

        private static bool Require(PublishStatus status, List<string> changes, string line)
        {
            if (status != PublishStatus.Current && status != PublishStatus.Changed) return false;
            if (!changes.Contains(line)) changes.Add(line);
            return true;
        }
    }
}
