using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DW2ModLauncher.Core.Services.Signing
{
    /// <summary>
    /// An author's signing key (docs/plans/mod-signing.md): ES256 on P-256, made by the launcher and kept by the author. The private half never
    /// leaves this object except as <see cref="ExportEncrypted"/>, which needs a passphrase.
    /// </summary>
    public class AuthorKey
    {
        public const string ExportFormat = "dw2ml-author-key";
        public const string StoreFormat = "dw2ml-author-key-store";
        public const int MinPassphraseLength = 8;
        public const int Iterations = 600000;

        public string Alg { get; private set; } = SigningAlgorithms.Es256;
        /// <summary>The author name the key was made for. A label for people reading the file; the name a signature carries is the mod's own author.</summary>
        public string Author { get; private set; }
        /// <summary>The first 16 bytes of the public key's SHA-256, lower-case hex (see <see cref="KeyIdOf"/>).</summary>
        public string KeyId { get; private set; }
        /// <summary>Base64 SubjectPublicKeyInfo.</summary>
        public string PublicKey { get; private set; }
        /// <summary>
        /// The author's Steam account (a SteamID64) the key is linked to, or null. A claim the key's holder makes about themselves: every signature made with the key
        /// carries it (signed with the rest), so a player can compare it with what Steam says about a Workshop mod. Linked when the key is made with Steam on, or later
        /// (<see cref="WithSteamId"/>); never changed to another account.
        /// </summary>
        public string SteamId { get; private set; }
        /// <summary>
        /// The handovers that lead to this key (an older key signing "K1 is replaced by K2", and so on down the line). Every signature this key makes carries them, so
        /// whoever trusted an older key follows the move without anyone's approval. Empty for a key that never replaced another.
        /// </summary>
        public IReadOnlyList<KeySuccession> Successions { get; private set; } = new List<KeySuccession>();
        /// <summary>Base64 PKCS#8, unencrypted. Never log or show.</summary>
        public string PrivateKey { get; private set; }

        private AuthorKey() { }

        /// <summary>Makes a new key for <paramref name="author"/>.</summary>
        public static AuthorKey Generate(string author, string steamId = null)
        {
            if (string.IsNullOrWhiteSpace(author)) throw new ArgumentException("A signing key is made for a named author.");
            if (steamId != null && !IsSteamId(steamId)) throw new ArgumentException("\"" + steamId + "\" is not a Steam account id (a 17-digit SteamID64).");
            using (ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256))
                return From(ecdsa, author, steamId);
        }

        /// <summary>Whether the text is a SteamID64: exactly 17 digits.</summary>
        public static bool IsSteamId(string text)
        {
            return text != null && text.Length == 17 && text.All(c => c >= '0' && c <= '9');
        }

        /// <summary>
        /// The same key linked to a Steam account. A key already linked to that account is returned as it is; one linked to another account is refused
        /// (<see cref="InvalidOperationException"/>): a key that changes accounts is exactly what players are warned about.
        /// </summary>
        public AuthorKey WithSteamId(string steamId)
        {
            if (!IsSteamId(steamId)) throw new ArgumentException("\"" + steamId + "\" is not a Steam account id (a 17-digit SteamID64).");
            if (SteamId == steamId) return this;
            if (SteamId != null) throw new InvalidOperationException("This key is already linked to the Steam account " + SteamId + " and cannot be linked to another.");
            return new AuthorKey { Alg = Alg, Author = Author, KeyId = KeyId, PublicKey = PublicKey, PrivateKey = PrivateKey, SteamId = steamId, Successions = Successions };
        }

        /// <summary>
        /// This key (new) taking over from <paramref name="old"/>: the old key signs the handover, and the statements that led to the old key come along. The
        /// result is this key with <see cref="Successions"/> filled in; the old key is not changed.
        /// </summary>
        public AuthorKey TakingOverFrom(AuthorKey old, DateTime signedUtc)
        {
            KeySuccession handover = KeySuccession.Create(old, this, signedUtc);
            // what led to the old key, what already led to this one (an imported key may have its own), and the new handover
            List<KeySuccession> all = Successions.Concat(old.Successions).GroupBy(s => s.FromKeyId + ">" + s.ToKeyId).Select(g => g.First()).ToList();
            all.Add(handover);
            return new AuthorKey { Alg = Alg, Author = Author, KeyId = KeyId, PublicKey = PublicKey, PrivateKey = PrivateKey, SteamId = SteamId, Successions = all };
        }

        private static AuthorKey From(ECDsa ecdsa, string author, string steamId = null)
        {
            byte[] publicDer = ecdsa.ExportSubjectPublicKeyInfo();
            return new AuthorKey
            {
                Author = (author ?? "").Trim(),
                PublicKey = Convert.ToBase64String(publicDer),
                KeyId = KeyIdOf(publicDer),
                PrivateKey = Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()),
                SteamId = steamId
            };
        }

        /// <summary>The key id of a public key given as DER bytes.</summary>
        public static string KeyIdOf(byte[] publicKeyDer)
        {
            return Convert.ToHexString(SHA256.HashData(publicKeyDer), 0, 16).ToLowerInvariant();
        }

        /// <summary>The key id of a public key given as base64 SubjectPublicKeyInfo; throws <see cref="FormatException"/> for text that is not base64.</summary>
        public static string KeyIdOf(string publicKeyBase64)
        {
            return KeyIdOf(Convert.FromBase64String(publicKeyBase64));
        }

        /// <summary>The key id as people read it: groups of four (<c>3f2a 91bc ...</c>). A value that is not a key id is returned as it is.</summary>
        public static string Fingerprint(string keyId)
        {
            if (string.IsNullOrEmpty(keyId) || keyId.Length % 4 != 0) return keyId ?? "";
            return string.Join(" ", Enumerable.Range(0, keyId.Length / 4).Select(i => keyId.Substring(i * 4, 4)));
        }

        /// <summary>The private key as a signer. Dispose it.</summary>
        public ECDsa CreateSigner()
        {
            ECDsa ecdsa = ECDsa.Create();
            try
            {
                ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(PrivateKey), out _);
                SigningAlgorithms.RequireP256(ecdsa);
                return ecdsa;
            }
            catch
            {
                ecdsa.Dispose();
                throw;
            }
        }

        /// <summary>Why a passphrase cannot be used for an export, or null.</summary>
        public static string PassphraseProblem(string passphrase)
        {
            if (string.IsNullOrEmpty(passphrase) || passphrase.Length < MinPassphraseLength)
                return "The passphrase needs at least " + MinPassphraseLength + " characters.";
            return null;
        }

        private static readonly JsonSerializerOptions Pretty = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>The key as the text of a <c>.dw2key</c> file: public parts in the clear, the private key encrypted with the passphrase (PKCS#8 PBES2, AES-256-CBC, PBKDF2-HMAC-SHA-256).</summary>
        public string ExportEncrypted(string passphrase)
        {
            string problem = PassphraseProblem(passphrase);
            if (problem != null) throw new ArgumentException(problem);
            using (ECDsa ecdsa = CreateSigner())
            {
                byte[] encrypted = ecdsa.ExportEncryptedPkcs8PrivateKey(passphrase.AsSpan(), new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, Iterations));
                JsonObject file = new JsonObject
                {
                    ["format"] = ExportFormat,
                    ["version"] = 1,
                    ["alg"] = Alg,
                    ["author"] = Author,
                    ["keyId"] = KeyId,
                    ["publicKey"] = PublicKey,
                    ["encryptedPrivateKey"] = Convert.ToBase64String(encrypted)
                };
                if (SteamId != null) file["steamId"] = SteamId;
                if (Successions.Count > 0) file["successions"] = SuccessionsJson();
                return file.ToJsonString(Pretty) + "\n";
            }
        }

        /// <summary>
        /// The key as the text of a <c>.dw2key</c> file with <b>no passphrase</b>: the private key is in it as it is (<c>"protection": "none"</c>). For an author who puts the file straight
        /// into something that is already encrypted (a password manager). Anyone who gets the file can sign as the author, so the launcher says so when it is made.
        /// </summary>
        public string ExportUnprotected()
        {
            JsonObject file = new JsonObject
            {
                ["format"] = ExportFormat,
                ["version"] = 1,
                ["protection"] = "none",
                ["alg"] = Alg,
                ["author"] = Author,
                ["keyId"] = KeyId,
                ["publicKey"] = PublicKey,
                ["privateKey"] = PrivateKey
            };
            if (SteamId != null) file["steamId"] = SteamId;
            if (Successions.Count > 0) file["successions"] = SuccessionsJson();
            return file.ToJsonString(Pretty) + "\n";
        }

        /// <summary>Whether reading this <c>.dw2key</c> text needs a passphrase: false for an unprotected export (<see cref="ExportUnprotected"/>), true for anything else (including text that is not a key file, which <see cref="Import"/> then explains).</summary>
        public static bool NeedsPassphrase(string text)
        {
            try
            {
                using (JsonDocument document = JsonDocument.Parse(text))
                    return !(document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("privateKey", out _) && !document.RootElement.TryGetProperty("encryptedPrivateKey", out _));
            }
            catch (JsonException) { return true; }
        }

        /// <summary>
        /// Reads a <c>.dw2key</c> file, protected by a passphrase (<see cref="ExportEncrypted"/>) or not (<see cref="ExportUnprotected"/>; <paramref name="passphrase"/> is then not used).
        /// Throws <see cref="InvalidDataException"/> saying what is wrong: not a key file, an algorithm this launcher does not accept, a wrong passphrase or damaged file, or parts that do not belong together.
        /// </summary>
        public static AuthorKey Import(string text, string passphrase)
        {
            JsonElement root = ParseObject(text, "key file");
            string format = String(root, "format");
            if (format != ExportFormat) throw new InvalidDataException("This is not a mod author key file (its format is \"" + format + "\").");
            string alg = String(root, "alg");
            if (!SigningAlgorithms.IsAllowed(alg)) throw new InvalidDataException("This key uses the algorithm \"" + alg + "\", which this launcher does not accept (only " + SigningAlgorithms.Es256 + ").");
            string author = String(root, "author");
            string keyId = String(root, "keyId");
            string publicKey = String(root, "publicKey");
            string steamId = OptionalSteamId(root);
            List<KeySuccession> successions = ReadSuccessions(root, keyId);
            bool plain = !NeedsPassphrase(text);
            byte[] keyBytes;
            try { keyBytes = Convert.FromBase64String(String(root, plain ? "privateKey" : "encryptedPrivateKey")); }
            catch (FormatException) { throw new InvalidDataException("The key file's private key is not valid base64."); }
            if (!plain && string.IsNullOrEmpty(passphrase)) throw new InvalidDataException("A passphrase is needed to read the key.");
            using (ECDsa ecdsa = ECDsa.Create())
            {
                if (plain)
                {
                    try { ecdsa.ImportPkcs8PrivateKey(keyBytes, out _); }
                    catch (CryptographicException) { throw new InvalidDataException("The key file's private key cannot be read: the file is damaged."); }
                }
                else
                {
                    try { ecdsa.ImportEncryptedPkcs8PrivateKey(passphrase.AsSpan(), keyBytes, out _); }
                    catch (CryptographicException) { throw new InvalidDataException("The passphrase is wrong, or the key file is damaged."); }
                }
                AuthorKey imported = Checked(ecdsa, author, keyId, publicKey, steamId, "key file");
                imported.Successions = successions;
                return imported;
            }
        }

        private static AuthorKey Checked(ECDsa ecdsa, string author, string keyId, string publicKey, string steamId, string what)
        {
            try { SigningAlgorithms.RequireP256(ecdsa); }
            catch (CryptographicException error) { throw new InvalidDataException("The " + what + " holds a key that is not usable: " + error.Message); }
            AuthorKey key = From(ecdsa, author, steamId);
            if (!string.Equals(key.PublicKey, publicKey, StringComparison.Ordinal))
                throw new InvalidDataException("The " + what + "'s public key does not belong to its private key.");
            if (!string.Equals(key.KeyId, keyId, StringComparison.Ordinal))
                throw new InvalidDataException("The " + what + "'s key id (" + keyId + ") is not the one its key has (" + key.KeyId + ").");
            return key;
        }

        // ---- The copy the launcher keeps (AuthorKeyStore): the same parts, with the private key not encrypted.

        internal string ToStoreText()
        {
            JsonObject file = new JsonObject
            {
                ["format"] = StoreFormat,
                ["version"] = 1,
                ["alg"] = Alg,
                ["author"] = Author,
                ["keyId"] = KeyId,
                ["publicKey"] = PublicKey,
                ["privateKey"] = PrivateKey
            };
            if (SteamId != null) file["steamId"] = SteamId;
            if (Successions.Count > 0) file["successions"] = SuccessionsJson();
            return file.ToJsonString(Pretty) + "\n";
        }

        internal static AuthorKey FromStoreText(string text)
        {
            JsonElement root = ParseObject(text, "stored key");
            if (String(root, "format") != StoreFormat) throw new InvalidDataException("The stored author key is not in the launcher's key format.");
            string alg = String(root, "alg");
            if (!SigningAlgorithms.IsAllowed(alg)) throw new InvalidDataException("The stored author key uses the algorithm \"" + alg + "\", which this launcher does not accept (only " + SigningAlgorithms.Es256 + ").");
            using (ECDsa ecdsa = ECDsa.Create())
            {
                try { ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(String(root, "privateKey")), out _); }
                catch (Exception error) when (error is CryptographicException || error is FormatException)
                { throw new InvalidDataException("The stored author key's private key cannot be read: " + error.Message); }
                AuthorKey stored = Checked(ecdsa, String(root, "author"), String(root, "keyId"), String(root, "publicKey"), OptionalSteamId(root), "stored author key");
                stored.Successions = ReadSuccessions(root, stored.KeyId);
                return stored;
            }
        }

        private static JsonElement ParseObject(string text, string what)
        {
            try
            {
                JsonDocument document = JsonDocument.Parse(text);
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("The " + what + " is not a JSON object.");
                return document.RootElement;
            }
            catch (JsonException error)
            {
                throw new InvalidDataException("The " + what + " cannot be read: " + error.Message);
            }
        }

        private JsonArray SuccessionsJson()
        {
            JsonArray array = new JsonArray();
            foreach (KeySuccession s in Successions) array.Add(s.ToJson());
            return array;
        }

        /// <summary>The handovers a key file lists. Each must verify and the last must lead to this key: a file that says otherwise is damaged or forged, an error and never ignored.</summary>
        private static List<KeySuccession> ReadSuccessions(JsonElement root, string keyId)
        {
            List<KeySuccession> list = new List<KeySuccession>();
            if (!root.TryGetProperty("successions", out JsonElement array) || array.ValueKind == JsonValueKind.Null) return list;
            if (array.ValueKind != JsonValueKind.Array) throw new InvalidDataException("The key's successions are not a list.");
            foreach (JsonElement item in array.EnumerateArray())
            {
                KeySuccession s = KeySuccession.FromJson(item);
                if (!s.Verifies(out string problem)) throw new InvalidDataException("A key succession in the file does not hold: " + problem + ".");
                list.Add(s);
            }
            if (list.Count > 0 && !string.Equals(list.Last().ToKeyId, keyId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The key's last succession does not lead to this key.");
            return list;
        }

        /// <summary>The key's "steamId", or null when it has none; one that is not a SteamID64 is an error, never ignored.</summary>
        private static string OptionalSteamId(JsonElement root)
        {
            if (!root.TryGetProperty("steamId", out JsonElement value) || value.ValueKind == JsonValueKind.Null) return null;
            string text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            if (!IsSteamId(text)) throw new InvalidDataException("The key's steamId is not a Steam account id (a 17-digit SteamID64).");
            return text;
        }

        private static string String(JsonElement root, string name)
        {
            if (!root.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(value.GetString()))
                throw new InvalidDataException("The key is missing its \"" + name + "\".");
            return value.GetString();
        }
    }
}
