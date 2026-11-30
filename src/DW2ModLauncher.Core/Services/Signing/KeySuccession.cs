using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DW2ModLauncher.Core.Services.Catalog;

namespace DW2ModLauncher.Core.Services.Signing
{
    /// <summary>
    /// A key handing over to another (docs/plans/mod-signing.md, "Key succession"): "key K1 is replaced by key K2", signed by K1. It proves the holder of K1 chose K2, so a
    /// launcher or the catalog can follow the move with nobody's approval. It carries the old public key, so it verifies on its own. It rides inside every signature the new
    /// key makes (and the manifest's <c>signedBy</c>), outside the signed statement of the mod: nothing can be forged into it, only left out.
    /// </summary>
    public class KeySuccession
    {
        public const string Header = "DW2ML-SUCCESSION-1";

        public string Alg { get; set; }
        public string FromKeyId { get; set; }
        /// <summary>Base64 SubjectPublicKeyInfo of the old key.</summary>
        public string FromPublicKey { get; set; }
        public string ToKeyId { get; set; }
        public string Author { get; set; }
        public string SignedUtc { get; set; }
        /// <summary>Base64, 64 bytes.</summary>
        public string Signature { get; set; }

        /// <summary>The text the old key signs (never the JSON bytes).</summary>
        public static string Statement(string alg, string fromKeyId, string toKeyId, string author, string signedUtc)
        {
            return Header + "\nalg " + alg + "\nfrom " + fromKeyId + "\nto " + toKeyId + "\nauthor " + author + "\nsigned " + signedUtc + "\n";
        }

        /// <summary>The old key hands over to the new one. Throws <see cref="InvalidOperationException"/> when it makes no sense (the same key, a new key with no author).</summary>
        public static KeySuccession Create(AuthorKey from, AuthorKey to, DateTime signedUtc)
        {
            if (from.KeyId == to.KeyId) throw new InvalidOperationException("A key cannot hand over to itself.");
            if (string.IsNullOrWhiteSpace(to.Author) || to.Author.Any(char.IsControl)) throw new InvalidOperationException("The new key has no usable author name.");
            string signed = signedUtc.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture);
            string text = Statement(from.Alg, from.KeyId, to.KeyId, to.Author, signed);
            string signature;
            using (ECDsa signer = from.CreateSigner())
                signature = Convert.ToBase64String(SigningAlgorithms.Sign(signer, Encoding.UTF8.GetBytes(text)));
            return new KeySuccession { Alg = from.Alg, FromKeyId = from.KeyId, FromPublicKey = from.PublicKey, ToKeyId = to.KeyId, Author = to.Author, SignedUtc = signed, Signature = signature };
        }

        /// <summary>Whether the old key really signed this. <paramref name="problem"/> says why not (algorithm, key id, curve, signature).</summary>
        public bool Verifies(out string problem)
        {
            problem = null;
            if (!SigningAlgorithms.IsAllowed(Alg)) { problem = "the algorithm \"" + Alg + "\" is not accepted"; return false; }
            if (string.IsNullOrEmpty(FromKeyId) || string.IsNullOrEmpty(ToKeyId) || string.IsNullOrWhiteSpace(Author) || string.IsNullOrEmpty(SignedUtc) || string.IsNullOrEmpty(Signature) || string.IsNullOrEmpty(FromPublicKey))
            { problem = "a field is missing"; return false; }
            if (new[] { Author, SignedUtc, FromKeyId, ToKeyId }.Any(t => t.Any(char.IsControl))) { problem = "a field holds a control character"; return false; }
            if (FromKeyId == ToKeyId) { problem = "a key cannot hand over to itself"; return false; }
            byte[] publicDer, signature;
            try { publicDer = Convert.FromBase64String(FromPublicKey); signature = Convert.FromBase64String(Signature); }
            catch (FormatException) { problem = "a key or signature is not valid base64"; return false; }
            if (AuthorKey.KeyIdOf(publicDer) != FromKeyId) { problem = "the old key id is not the id of its public key"; return false; }
            using (ECDsa verifier = ECDsa.Create())
            {
                try
                {
                    verifier.ImportSubjectPublicKeyInfo(publicDer, out _);
                    SigningAlgorithms.RequireP256(verifier);
                }
                catch (CryptographicException error) { problem = "the old key is not usable: " + error.Message; return false; }
                if (!SigningAlgorithms.Verify(verifier, Encoding.UTF8.GetBytes(Statement(Alg, FromKeyId, ToKeyId, Author, SignedUtc)), signature))
                { problem = "the signature does not verify"; return false; }
            }
            return true;
        }

        public JsonObject ToJson()
        {
            return new JsonObject
            {
                ["alg"] = Alg,
                ["fromKeyId"] = FromKeyId,
                ["fromPublicKey"] = FromPublicKey,
                ["toKeyId"] = ToKeyId,
                ["author"] = Author,
                ["signedUtc"] = SignedUtc,
                ["signature"] = Signature
            };
        }

        /// <summary>Reads one statement's shape. Whether it verifies is <see cref="Verifies"/>'s question. Throws <see cref="InvalidDataException"/> for something that is not one.</summary>
        public static KeySuccession FromJson(JsonElement element)
        {
            if (element.ValueKind != JsonValueKind.Object) throw new InvalidDataException("A key succession is not a JSON object.");
            string Text(string name)
            {
                if (!element.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(v.GetString()))
                    throw new InvalidDataException("A key succession is missing its \"" + name + "\".");
                return v.GetString();
            }
            return new KeySuccession
            {
                Alg = Text("alg"),
                FromKeyId = Text("fromKeyId"),
                FromPublicKey = Text("fromPublicKey"),
                ToKeyId = Text("toKeyId"),
                Author = Text("author"),
                SignedUtc = Text("signedUtc"),
                Signature = Text("signature")
            };
        }

        /// <summary>
        /// The keys that, through the (already verified) statements, handed over down to <paramref name="signerKeyId"/>: its predecessor, that key's predecessor, and so on.
        /// Empty when none did. Statements that lead elsewhere are not followed.
        /// </summary>
        public static List<string> PredecessorsOf(string signerKeyId, IEnumerable<KeySuccession> verified)
        {
            List<KeySuccession> edges = verified.ToList();
            List<string> found = new List<string>();
            Queue<string> pending = new Queue<string>();
            pending.Enqueue(signerKeyId);
            while (pending.Count > 0)
            {
                string current = pending.Dequeue();
                foreach (KeySuccession edge in edges.Where(e => string.Equals(e.ToKeyId, current, StringComparison.OrdinalIgnoreCase)))
                {
                    if (found.Contains(edge.FromKeyId, StringComparer.OrdinalIgnoreCase) || string.Equals(edge.FromKeyId, signerKeyId, StringComparison.OrdinalIgnoreCase)) continue;
                    found.Add(edge.FromKeyId);
                    pending.Enqueue(edge.FromKeyId);
                }
            }
            return found;
        }

        /// <summary>
        /// Follows a verified handover down to <paramref name="signerKeyId"/>: every trust record and remembered author held under a predecessor key moves to the signer's key,
        /// since the predecessor's holder chose it. Returns the predecessor keys that had anything to move (empty: nothing changed, nothing to save or say).
        /// </summary>
        public static List<string> Follow(IList<TrustedCatalogMod> trusted, IList<KnownSigner> known, string signerKeyId, IEnumerable<KeySuccession> verified)
        {
            List<string> moved = new List<string>();
            foreach (string old in PredecessorsOf(signerKeyId, verified))
            {
                bool any = false;
                foreach (TrustedCatalogMod record in trusted.Where(t => string.Equals(t.KeyId, old, StringComparison.OrdinalIgnoreCase)))
                {
                    record.KeyId = signerKeyId;
                    any = true;
                }
                foreach (KnownSigner signer in known.Where(k => string.Equals(k.KeyId, old, StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    KnownSigner already = known.FirstOrDefault(k => !ReferenceEquals(k, signer) && string.Equals(k.KeyId, signerKeyId, StringComparison.OrdinalIgnoreCase) && string.Equals(k.Author, signer.Author, StringComparison.OrdinalIgnoreCase));
                    if (already == null) signer.KeyId = signerKeyId;
                    else
                    {
                        if (string.IsNullOrEmpty(already.SteamId)) already.SteamId = signer.SteamId;
                        known.Remove(signer);
                    }
                    any = true;
                }
                if (any) moved.Add(old);
            }
            return moved;
        }
    }
}
