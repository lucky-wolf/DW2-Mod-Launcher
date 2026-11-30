using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DW2ModLauncher.Core.Diagnostics;

namespace DW2ModLauncher.Core.Services.Signing
{
    /// <summary>
    /// Keeps the author's one signing key in <c>&lt;data root&gt;/AuthorKey/author-key.json</c> (the roaming folder: the key cannot be fetched again).
    /// <b>On Windows the file is encrypted with DPAPI for the current Windows user</b> (no passphrase, no prompt): a copy of the file taken by a backup, a sync, a copied
    /// profile or another user is unreadable. It does not stop a program running as the same user, which can ask Windows to decrypt it. A plain file saved before
    /// this is protected the first time it is loaded. Elsewhere (Linux) the file is plain text only its owner can read. The author's real safety net is the
    /// passphrase-protected export (<see cref="AuthorKey.ExportEncrypted"/>); a key Windows can no longer unlock (the account was reset, the profile lost) is
    /// restored from it.
    /// </summary>
    public static class AuthorKeyStore
    {
        public const string FolderName = "AuthorKey";
        public const string FileName = "author-key.json";
        public const string ProtectedFormat = "dw2ml-author-key-protected";
        private const string DpapiCurrentUser = "dpapi-current-user";
        // Not a secret: it only keeps this use of DPAPI apart from any other program's.
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("DW2ModLauncher author key v1");

        public static string PathIn(string dataRoot)
        {
            return Path.Combine(dataRoot, FolderName, FileName);
        }

        /// <summary>Whether the file at <paramref name="dataRoot"/> is stored encrypted (Windows) rather than as plain text. False when there is no file.</summary>
        public static bool IsProtected(string dataRoot)
        {
            string path = PathIn(dataRoot);
            return File.Exists(path) && File.ReadAllText(path, Encoding.UTF8).Contains(ProtectedFormat, StringComparison.Ordinal);
        }

        /// <summary>
        /// The stored key, or null when there is none. A file that is there but unusable throws <see cref="InvalidDataException"/> (never reported as "no key"), naming
        /// how to recover when Windows cannot unlock it.
        /// </summary>
        public static AuthorKey Load(string dataRoot)
        {
            string path = PathIn(dataRoot);
            if (!File.Exists(path)) return null;
            string text = File.ReadAllText(path, Encoding.UTF8);
            AuthorKey key;
            bool wasPlain;
            try
            {
                (string readable, bool plain) = Unwrap(text);
                wasPlain = plain;
                key = AuthorKey.FromStoreText(readable);
            }
            catch (InvalidDataException error) { throw new InvalidDataException(path + ": " + error.Message); }
            if (wasPlain && OperatingSystem.IsWindows())
            {
                // A key saved before it was protected: protect it now. The key is usable either way, so a failure is reported and logged, not fatal.
                try { Save(dataRoot, key); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is CryptographicException)
                { Logger.LogException("Protect the saved author key", error); }
            }
            return key;
        }

        /// <summary>The key's own text and whether the file held it as plain text. Throws <see cref="InvalidDataException"/> when a protected file cannot be unlocked.</summary>
        private static (string Text, bool Plain) Unwrap(string fileText)
        {
            JsonElement root;
            try { root = JsonDocument.Parse(fileText).RootElement; }
            catch (JsonException error) { throw new InvalidDataException("The stored author key cannot be read: " + error.Message); }
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out JsonElement format) || format.GetString() != ProtectedFormat) return (fileText, true);
            string protection = root.TryGetProperty("protection", out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (protection != DpapiCurrentUser) throw new InvalidDataException("The stored author key is protected in a way this launcher does not know (\"" + protection + "\").");
            if (!OperatingSystem.IsWindows())
                throw new InvalidDataException("The stored author key is encrypted by Windows and cannot be read here. Import your exported key file (Import key...) to use it on this computer.");
            byte[] data;
            try { data = Convert.FromBase64String(root.GetProperty("data").GetString()); }
            catch (Exception error) when (error is FormatException || error is KeyNotFoundException || error is InvalidOperationException)
            { throw new InvalidDataException("The stored author key's protected data is damaged."); }
            try { return (Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser)), false); }
            catch (CryptographicException)
            {
                throw new InvalidDataException("Windows cannot unlock the stored author key (it was saved under another Windows account, or the account was reset). Import your exported key file (Import key...) to use it again.");
            }
        }

        /// <summary>Stores the key, replacing any earlier one: encrypted for the current Windows user on Windows; elsewhere plain, readable only by its owner.</summary>
        public static void Save(string dataRoot, AuthorKey key)
        {
            string path = PathIn(dataRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string content = key.ToStoreText();
            if (OperatingSystem.IsWindows())
            {
                byte[] sealedBytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(content), Entropy, DataProtectionScope.CurrentUser);
                content = new JsonObject
                {
                    ["format"] = ProtectedFormat,
                    ["version"] = 1,
                    ["protection"] = DpapiCurrentUser,
                    ["data"] = Convert.ToBase64String(sealedBytes)
                }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
            }
            string temp = path + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temp, path, true);
        }
    }
}
