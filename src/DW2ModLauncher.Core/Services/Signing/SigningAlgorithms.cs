using System;
using System.Security.Cryptography;

namespace DW2ModLauncher.Core.Services.Signing
{
    /// <summary>
    /// The one signature algorithm the launcher makes and accepts (docs/plans/mod-signing.md): ES256, ECDSA on NIST P-256 with SHA-256, the 64-byte
    /// <c>r || s</c> form. It is fixed on purpose: a verifier that accepts whatever a file names can be talked into the weakest option. A later
    /// algorithm is a launcher release that learns it; anything not listed here is an invalid signature, never "unsigned".
    /// </summary>
    public static class SigningAlgorithms
    {
        public const string Es256 = "ES256";

        /// <summary>The object identifier of curve P-256, the only curve a key may use.</summary>
        public const string P256Oid = "1.2.840.10045.3.1.7";

        public static bool IsAllowed(string alg)
        {
            return string.Equals(alg, Es256, StringComparison.Ordinal);
        }

        /// <summary>Throws <see cref="CryptographicException"/> naming the problem when the key is not a P-256 key.</summary>
        public static void RequireP256(ECDsa key)
        {
            ECParameters parameters = key.ExportParameters(false);
            if (!parameters.Curve.IsNamed || parameters.Curve.Oid?.Value != P256Oid)
                throw new CryptographicException("The key is not on curve P-256, the only curve mod signing accepts.");
        }

        public static byte[] Sign(ECDsa key, byte[] data)
        {
            return key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }

        public static bool Verify(ECDsa key, byte[] data, byte[] signature)
        {
            return signature.Length == 64 && key.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
    }
}
