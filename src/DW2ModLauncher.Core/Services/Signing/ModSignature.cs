using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DW2ModLauncher.Core.Services.Publishing;

namespace DW2ModLauncher.Core.Services.Signing
{
    public enum SignatureStatus
    {
        /// <summary>No signature file. Never a problem: signing is opt-in.</summary>
        Unsigned,
        /// <summary>The signature checks out and the files are exactly the signed ones.</summary>
        Valid,
        /// <summary>The signature checks out but the files differ from what was signed (<see cref="SignatureCheck.Problems"/> lists them).</summary>
        Altered,
        /// <summary>The signature file is unreadable or malformed, names an algorithm or key the launcher does not accept, or the signature does not verify.</summary>
        Invalid
    }

    /// <summary>What a signature file says and how it checks out.</summary>
    public class SignatureCheck
    {
        public SignatureStatus Status { get; set; }
        public string KeyId { get; set; }
        public string PublicKey { get; set; }
        public string Alg { get; set; }
        public string Uid { get; set; }
        public string Author { get; set; }
        /// <summary>The Steam account the signing key was linked to (signed with the rest), or null.</summary>
        public string SteamId { get; set; }
        public string ModVersion { get; set; }
        public string SignedUtc { get; set; }
        /// <summary>What is wrong, one line each: for Invalid why, for Altered the changed ("≠ path"), missing ("- path") and extra ("+ path") files.</summary>
        public List<string> Problems { get; } = new List<string>();
        /// <summary>The key handovers that lead to the signing key and verify (see <see cref="KeySuccession"/>); empty when none. Only filled by <see cref="ModSignature.Verify"/>.</summary>
        public List<KeySuccession> Successions { get; } = new List<KeySuccession>();
        /// <summary>Handovers the signature lists that do not hold (they prove nothing and are not used); one line each.</summary>
        public List<string> SuccessionProblems { get; } = new List<string>();
        /// <summary>The signature's files, path to SHA-256 hex.</summary>
        public Dictionary<string, string> Files { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        public bool IsSigned { get { return Status != SignatureStatus.Unsigned; } }
        /// <summary>True when the signature and the files were really checked (<see cref="ModSignature.Verify"/>). A claim read without checking (<see cref="ModSignature.ReadClaim"/>) is only well formed: its status says nothing about the files.</summary>
        public bool Checked { get; set; }
    }

    /// <summary>
    /// Signs a mod folder and checks a signed one (docs/plans/mod-signing.md). The signature lives in <see cref="FileName"/> at the mod's root; it
    /// covers the uid, author, version, signing time and the SHA-256 of every file the publish sends except the signature file, the changelog
    /// (stamped after an upload) and the hook manifest.
    /// </summary>
    public static class ModSignature
    {
        public const string FileName = "dw2modlauncher.sig.json";
        public const string FormatName = "dw2ml-signature";
        private const string StatementHeader = "DW2ML-SIGNATURE-1";

        private static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>The files a signature covers, as paths relative to the folder with '/'.</summary>
        public static List<string> SignedFiles(string folder)
        {
            return PublishedState.ContentFiles(folder)
                .Where(f => !f.Equals(FileName, StringComparison.OrdinalIgnoreCase) && !f.Equals(ModChangelog.FileName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();
        }

        private static string Hash(string folder, string rel)
        {
            using (FileStream stream = File.OpenRead(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar))))
                return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        }

        private static bool HasControl(string text)
        {
            return text.Any(char.IsControl);
        }

        /// <summary>The exact text a signature is made over (never the JSON bytes, so JSON formatting never matters).</summary>
        public static string Statement(string alg, string keyId, string uid, string author, string steamId, string modVersion, string signedUtc, IDictionary<string, string> files)
        {
            StringBuilder text = new StringBuilder();
            text.Append(StatementHeader).Append('\n');
            text.Append("alg ").Append(alg).Append('\n');
            text.Append("key ").Append(keyId).Append('\n');
            text.Append("uid ").Append(uid).Append('\n');
            text.Append("author ").Append(author).Append('\n');
            if (steamId != null) text.Append("steam ").Append(steamId).Append('\n');
            text.Append("version ").Append(modVersion).Append('\n');
            text.Append("signed ").Append(signedUtc).Append('\n');
            foreach (KeyValuePair<string, string> file in files.OrderBy(f => f.Key, StringComparer.Ordinal))
                text.Append("file ").Append(file.Value).Append(' ').Append(file.Key).Append('\n');
            return text.ToString();
        }

        private static string UtcText(DateTime utc)
        {
            return utc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Signs the folder as it is now and writes <see cref="FileName"/>, replacing an earlier one. Throws <see cref="InvalidDataException"/> naming
        /// what cannot be signed: a uid that is not a UUID, a blank author or version, a control character in the author, version or a file path.
        /// </summary>
        public static void Sign(string folder, AuthorKey key, string uid, string author, string modVersion, DateTime signedUtc)
        {
            string canonicalUid = ModUid.Normalize(uid) ?? throw new InvalidDataException("The mod's uid (" + uid + ") is not a UUID, so it cannot be signed.");
            if (string.IsNullOrWhiteSpace(author)) throw new InvalidDataException("The mod names no author, so it cannot be signed.");
            if (string.IsNullOrWhiteSpace(modVersion)) throw new InvalidDataException("The mod has no version, so it cannot be signed.");
            author = author.Trim();
            modVersion = modVersion.Trim();
            if (HasControl(author) || HasControl(modVersion)) throw new InvalidDataException("The author or version holds a control character, so the mod cannot be signed.");
            Dictionary<string, string> files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (string rel in SignedFiles(folder))
            {
                if (HasControl(rel)) throw new InvalidDataException("The file name \"" + rel + "\" holds a control character, so the mod cannot be signed.");
                files[rel] = Hash(folder, rel);
            }
            string signed = UtcText(signedUtc);
            string statement = Statement(key.Alg, key.KeyId, canonicalUid, author, key.SteamId, modVersion, signed, files);
            string signature;
            using (ECDsa signer = key.CreateSigner())
                signature = Convert.ToBase64String(SigningAlgorithms.Sign(signer, Encoding.UTF8.GetBytes(statement)));
            JsonObject filesJson = new JsonObject();
            foreach (KeyValuePair<string, string> file in files.OrderBy(f => f.Key, StringComparer.Ordinal)) filesJson[file.Key] = file.Value;
            JsonObject json = new JsonObject
            {
                ["format"] = FormatName,
                ["version"] = 1,
                ["alg"] = key.Alg,
                ["keyId"] = key.KeyId,
                ["publicKey"] = key.PublicKey,
                ["uid"] = canonicalUid,
                ["author"] = author,
                ["modVersion"] = modVersion,
                ["signedUtc"] = signed,
                ["files"] = filesJson,
                ["signature"] = signature
            };
            if (key.SteamId != null) json["steamId"] = key.SteamId;
            if (key.Successions.Count > 0)
            {
                JsonArray handovers = new JsonArray();
                foreach (KeySuccession s in key.Successions) handovers.Add(s.ToJson());
                json["successions"] = handovers; // outside the signed statement: each one proves itself
            }
            File.WriteAllText(Path.Combine(folder, FileName), json.ToJsonString(Pretty) + "\n", new UTF8Encoding(false));
        }

        /// <summary>
        /// Makes sure the folder carries a valid signature by <paramref name="key"/> for exactly these files, uid, author and version: one that already
        /// is such is left alone (so a republish does not change the file), anything else is signed anew. Returns true when the file was written.
        /// </summary>
        public static bool EnsureSigned(string folder, AuthorKey key, string uid, string author, string modVersion, DateTime signedUtc)
        {
            SignatureCheck existing = Verify(folder);
            if (existing.Status == SignatureStatus.Valid
                && existing.KeyId == key.KeyId
                && ModUid.Same(existing.Uid, ModUid.Normalize(uid))
                && string.Equals(existing.Author, author?.Trim(), StringComparison.Ordinal)
                && string.Equals(existing.SteamId, key.SteamId, StringComparison.Ordinal)
                && existing.Successions.Select(s => s.FromKeyId + ">" + s.ToKeyId).SequenceEqual(key.Successions.Select(s => s.FromKeyId + ">" + s.ToKeyId))
                && string.Equals(existing.ModVersion, modVersion?.Trim(), StringComparison.Ordinal))
                return false;
            Sign(folder, key, uid, author, modVersion, signedUtc);
            return true;
        }

        /// <summary>What the folder's signature file claims, without hashing a single file or checking the signature: cheap enough for a scan, and unverified. Unsigned when there is no file; Invalid when it cannot be read.</summary>
        public static SignatureCheck ReadClaim(string folder)
        {
            return Read(folder, false);
        }

        /// <summary>Reads and fully checks the folder's signature: the signature itself, then every file against the signed hashes.</summary>
        public static SignatureCheck Verify(string folder)
        {
            return Read(folder, true);
        }

        /// <summary>
        /// Like <see cref="Verify"/>, but a file whose last-write time is before the signing time is taken to be as signed and is not hashed again, so checking a
        /// big folder that has not been touched since it was signed costs a few milliseconds. A file changed with its time put back would pass; the full
        /// <see cref="Verify"/> that every publish and install does would not. For the mod list only, never for deciding trust.
        /// </summary>
        public static SignatureCheck VerifyQuick(string folder)
        {
            return Read(folder, true, true);
        }

        private static SignatureCheck Invalid(SignatureCheck check, string problem)
        {
            check.Status = SignatureStatus.Invalid;
            check.Problems.Add(problem);
            return check;
        }

        /// <summary>The handovers the signature lists: those that verify and lead to the signing key are kept; the rest prove nothing and are listed in <see cref="SignatureCheck.SuccessionProblems"/>.</summary>
        private static void ReadSuccessions(JsonElement root, SignatureCheck check)
        {
            if (!root.TryGetProperty("successions", out JsonElement array) || array.ValueKind == JsonValueKind.Null) return;
            if (array.ValueKind != JsonValueKind.Array) { check.SuccessionProblems.Add("The signature's successions are not a list."); return; }
            List<KeySuccession> verified = new List<KeySuccession>();
            foreach (JsonElement item in array.EnumerateArray())
            {
                try
                {
                    KeySuccession handover = KeySuccession.FromJson(item);
                    if (handover.Verifies(out string problem)) verified.Add(handover);
                    else check.SuccessionProblems.Add("A key succession does not hold: " + problem + ".");
                }
                catch (InvalidDataException error) { check.SuccessionProblems.Add(error.Message); }
            }
            // Only the handovers that lead down to this signature's own key count.
            List<string> chain = KeySuccession.PredecessorsOf(check.KeyId, verified);
            foreach (KeySuccession handover in verified)
            {
                if (string.Equals(handover.ToKeyId, check.KeyId, StringComparison.OrdinalIgnoreCase) || chain.Contains(handover.ToKeyId, StringComparer.OrdinalIgnoreCase)) check.Successions.Add(handover);
                else check.SuccessionProblems.Add("A key succession leads to " + handover.ToKeyId + ", not to the signing key.");
            }
        }

        private static SignatureCheck Read(string folder, bool full, bool quick = false)
        {
            SignatureCheck check = new SignatureCheck { Status = SignatureStatus.Unsigned, Checked = full };
            string path = Path.Combine(folder, FileName);
            if (!File.Exists(path)) return check;
            check.Status = SignatureStatus.Valid;
            JsonDocument document;
            try { document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8)); }
            catch (Exception error) when (error is JsonException || error is IOException || error is UnauthorizedAccessException)
            { return Invalid(check, FileName + " cannot be read: " + error.Message); }
            using (document)
            {
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return Invalid(check, FileName + " is not a JSON object.");
                string Text(string name)
                {
                    return root.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                }
                if (Text("format") != FormatName) return Invalid(check, FileName + " is not a mod signature (format \"" + Text("format") + "\").");
                if (!root.TryGetProperty("version", out JsonElement formatVersion) || formatVersion.ValueKind != JsonValueKind.Number || !formatVersion.TryGetInt32(out int fv) || fv != 1)
                    return Invalid(check, "The signature's format version is not one this launcher knows (it knows 1).");
                check.Alg = Text("alg");
                check.KeyId = Text("keyId");
                check.PublicKey = Text("publicKey");
                check.Uid = Text("uid");
                check.Author = Text("author");
                check.SteamId = Text("steamId");
                if (root.TryGetProperty("steamId", out JsonElement steamElement) && steamElement.ValueKind != JsonValueKind.Null && !AuthorKey.IsSteamId(check.SteamId))
                    return Invalid(check, "The signature's steamId is not a Steam account id (a 17-digit SteamID64).");
                check.ModVersion = Text("modVersion");
                check.SignedUtc = Text("signedUtc");
                string signature = Text("signature");
                foreach ((string name, string value) in new[] { ("alg", check.Alg), ("keyId", check.KeyId), ("publicKey", check.PublicKey), ("uid", check.Uid), ("author", check.Author), ("modVersion", check.ModVersion), ("signedUtc", check.SignedUtc), ("signature", signature) })
                    if (string.IsNullOrEmpty(value)) return Invalid(check, "The signature is missing its \"" + name + "\".");
                if (!SigningAlgorithms.IsAllowed(check.Alg))
                    return Invalid(check, "The signature uses the algorithm \"" + check.Alg + "\", which this launcher does not accept (only " + SigningAlgorithms.Es256 + ").");
                if (HasControl(check.Author) || HasControl(check.ModVersion) || HasControl(check.SignedUtc) || HasControl(check.Uid))
                    return Invalid(check, "The signature holds a control character where none is allowed.");
                if (!root.TryGetProperty("files", out JsonElement filesElement) || filesElement.ValueKind != JsonValueKind.Object)
                    return Invalid(check, "The signature has no list of files.");
                foreach (JsonProperty file in filesElement.EnumerateObject())
                {
                    string hash = file.Value.ValueKind == JsonValueKind.String ? file.Value.GetString() : null;
                    if (hash == null || hash.Length != 64 || !hash.All(Uri.IsHexDigit) || hash != hash.ToLowerInvariant())
                        return Invalid(check, "The signature lists a bad checksum for " + file.Name + ".");
                    if (HasControl(file.Name)) return Invalid(check, "The signature lists a file name with a control character.");
                    check.Files[file.Name] = hash;
                }
                if (!full) return check;

                byte[] publicDer;
                try { publicDer = Convert.FromBase64String(check.PublicKey); }
                catch (FormatException) { return Invalid(check, "The signature's public key is not valid base64."); }
                byte[] signatureBytes;
                try { signatureBytes = Convert.FromBase64String(signature); }
                catch (FormatException) { return Invalid(check, "The signature is not valid base64."); }
                if (AuthorKey.KeyIdOf(publicDer) != check.KeyId) return Invalid(check, "The signature's key id is not the id of its public key.");
                using (ECDsa verifier = ECDsa.Create())
                {
                    try
                    {
                        verifier.ImportSubjectPublicKeyInfo(publicDer, out _);
                        SigningAlgorithms.RequireP256(verifier);
                    }
                    catch (CryptographicException error) { return Invalid(check, "The signature's public key is not usable: " + error.Message); }
                    string statement = Statement(check.Alg, check.KeyId, check.Uid, check.Author, check.SteamId, check.ModVersion, check.SignedUtc, check.Files);
                    if (!SigningAlgorithms.Verify(verifier, Encoding.UTF8.GetBytes(statement), signatureBytes))
                        return Invalid(check, "The signature does not match what it says it signed.");
                }
                ReadSuccessions(root, check);
            }

            // The signature is genuine; now the files against it.
            List<string> present = SignedFiles(folder);
            // The signing time is kept to the second, so a file written within that second is hashed too (strictly earlier only is skipped).
            DateTime? signedAt = quick && DateTime.TryParseExact(check.SignedUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime parsed) ? parsed : (DateTime?)null;
            foreach (string rel in present)
            {
                if (!check.Files.TryGetValue(rel, out string expected)) check.Problems.Add("+ " + rel);
                else if (signedAt.HasValue && File.GetLastWriteTimeUtc(Path.Combine(folder, rel.Replace('/', Path.DirectorySeparatorChar))) < signedAt.Value) continue;
                else if (Hash(folder, rel) != expected) check.Problems.Add("≠ " + rel);
            }
            HashSet<string> presentSet = new HashSet<string>(present, StringComparer.Ordinal);
            foreach (string rel in check.Files.Keys.OrderBy(k => k, StringComparer.Ordinal))
                if (!presentSet.Contains(rel)) check.Problems.Add("- " + rel);
            check.Status = check.Problems.Count == 0 ? SignatureStatus.Valid : SignatureStatus.Altered;
            return check;
        }
    }
}
