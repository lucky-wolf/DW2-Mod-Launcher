using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Signing;

namespace DW2ModLauncher.Core.Services.Publishing
{
    /// <summary>One file of the content folder as it was when last published.</summary>
    public class PublishedFile
    {
        public long Size { get; set; }
        /// <summary>Last-write time (UTC ticks) seen at publish. Equal size and time means "unchanged" without hashing.</summary>
        public long ModifiedUtcTicks { get; set; }
        public string Hash { get; set; }
    }

    /// <summary>Per-file record of a mod's content folder at its last publish.</summary>
    public class PublishedManifest
    {
        public DateTime PublishedUtc { get; set; }
        /// <summary>The mod.json version the last publish sent; null in a record made before this was kept.</summary>
        public string Version { get; set; }
        /// <summary>The description text as it was last sent to Steam (placeholders already filled in); null when none was recorded. Steam's own copy is compared with this to spot edits made on the Steam page.</summary>
        public string Description { get; set; }
        /// <summary>Keyed by path relative to the content folder, with '/' separators.</summary>
        public Dictionary<string, PublishedFile> Files { get; set; } = new Dictionary<string, PublishedFile>(StringComparer.Ordinal);
    }

    /// <summary>What differs between a content folder and its last published manifest. Lists are relative paths, sorted.</summary>
    public class PublishedChanges
    {
        public List<string> Added { get; } = new List<string>();
        public List<string> Removed { get; } = new List<string>();
        public List<string> Modified { get; } = new List<string>();

        public int Count { get { return Added.Count + Removed.Count + Modified.Count; } }
        public bool IsClean { get { return Count == 0; } }

        /// <summary>Every changed path, each marked + (added), - (removed) or ≠ (modified), in path order.</summary>
        public IEnumerable<string> Describe()
        {
            return Added.Select(p => "+ " + p).Concat(Removed.Select(p => "- " + p)).Concat(Modified.Select(p => "≠ " + p))
                .OrderBy(s => s.Substring(2), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Records what a publish uploaded and later compares the folder against it, so the launcher can say whether a local mod
    /// has changed since its last publish. Records live under UserDataRoot()\PublishedState\&lt;workshop id&gt;.json - never in
    /// the mod's folder, where they would change what they measure and a Workshop re-sync could overwrite them.
    /// </summary>
    public static class PublishedState
    {
        private static readonly JsonSerializerOptions Options = new JsonSerializerOptions { WriteIndented = true };

        public static string GetRecordPath(string workshopId, string dataRoot = null)
        {
            string token = workshopId ?? throw new ArgumentNullException(nameof(workshopId));
            foreach (char c in Path.GetInvalidFileNameChars()) token = token.Replace(c, '_');
            return Path.Combine(dataRoot ?? UserDataRoot.Get(), "PublishedState", token + ".json");
        }

        /// <summary>Reads every file under the folder (hashing all of them). Used right after a publish, when everything is "as uploaded".</summary>
        public static PublishedManifest Capture(string contentFolder)
        {
            PublishedManifest manifest = new PublishedManifest { PublishedUtc = DateTime.UtcNow };
            foreach (string file in EnumerateFiles(contentFolder))
                manifest.Files[file] = Describe(contentFolder, file);
            return manifest;
        }

        /// <summary>
        /// Compares the folder with the manifest. A file whose size and time match the record is unchanged; any other is hashed, so a
        /// touch or a rebuild with identical output does not count as a change.
        /// </summary>
        public static PublishedChanges Compare(string contentFolder, PublishedManifest manifest)
        {
            PublishedChanges changes = new PublishedChanges();
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string file in EnumerateFiles(contentFolder))
            {
                seen.Add(file);
                if (!manifest.Files.TryGetValue(file, out PublishedFile recorded)) { changes.Added.Add(file); continue; }
                // Every publish signs again (its own version and time inside), so the signature of one target differs from the other's without the mod having changed.
                if (string.Equals(file, ModSignature.FileName, StringComparison.OrdinalIgnoreCase)) continue;
                FileInfo info = new FileInfo(Path.Combine(contentFolder, file));
                if (info.Length == recorded.Size && info.LastWriteTimeUtc.Ticks == recorded.ModifiedUtcTicks) continue;
                // No size shortcut here: a text file saved with other line endings has another size and the same hash.
                if (HashFile(info.FullName) != recorded.Hash && ChangelogHash(info.FullName) != recorded.Hash && JsonHash(info.FullName, file) != recorded.Hash) changes.Modified.Add(file);
            }
            foreach (string file in manifest.Files.Keys)
                if (!seen.Contains(file) && !IsMetadata(file)) changes.Removed.Add(file);
            changes.Added.Sort(StringComparer.OrdinalIgnoreCase);
            changes.Removed.Sort(StringComparer.OrdinalIgnoreCase);
            changes.Modified.Sort(StringComparer.OrdinalIgnoreCase);
            return changes;
        }

        /// <summary>
        /// Sets <see cref="ModInfo.PublishStatus"/> and <see cref="ModInfo.UnpublishedChanges"/> from the mod's folder and its stored
        /// record. Throws if the record or the folder cannot be read; the caller decides how to report that.
        /// </summary>
        public static PublishStatus Evaluate(ModInfo mod, string dataRoot = null)
        {
            mod.UnpublishedChanges = new List<string>();
            mod.PublishedUtc = null;
            string id = ModDetails.WorkshopId(mod);
            if (mod.IsWorkshop || mod.NeverPublish) return mod.PublishStatus = PublishStatus.NotApplicable;
            if (id == null) return mod.PublishStatus = PublishStatus.Unpublished;
            PublishedManifest manifest = Load(id, dataRoot);
            if (manifest == null) return mod.PublishStatus = PublishStatus.Unknown;
            mod.PublishedUtc = manifest.PublishedUtc;
            PublishedChanges changes = Compare(mod.ContentRoot ?? mod.Folder, manifest);
            mod.UnpublishedChanges = changes.Describe().ToList();
            return mod.PublishStatus = changes.IsClean ? PublishStatus.Current : PublishStatus.Changed;
        }

        /// <summary>The record for a Workshop item, or null when none was ever taken (a mod published before this existed).</summary>
        public static PublishedManifest Load(string workshopId, string dataRoot = null)
        {
            return LoadAt(GetRecordPath(workshopId, dataRoot));
        }

        private static PublishedManifest LoadAt(string path)
        {
            if (!File.Exists(path)) return null;
            PublishedManifest manifest;
            try { manifest = JsonSerializer.Deserialize<PublishedManifest>(File.ReadAllText(path, Encoding.UTF8)); }
            catch (JsonException ex) { throw new InvalidDataException("The published-state record is not valid JSON: " + path + "\n" + ex.Message, ex); }
            if (manifest?.Files == null) throw new InvalidDataException("The published-state record has no file list: " + path);
            manifest.Files = new Dictionary<string, PublishedFile>(manifest.Files, StringComparer.Ordinal);
            return manifest;
        }

        public static void Save(string workshopId, PublishedManifest manifest, string dataRoot = null)
        {
            SaveAt(GetRecordPath(workshopId, dataRoot), manifest);
        }

        private static void SaveAt(string path, PublishedManifest manifest)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(manifest, Options), new UTF8Encoding(false));
        }

        /// <summary>Where the record of a mod's GitHub release lives: UserDataRoot()\PublishedState\GitHub\&lt;uid&gt;.json, beside (not among) the Steam records, which are named by Workshop id.</summary>
        public static string GetGitHubRecordPath(string uid, string dataRoot = null)
        {
            string token = ModUid.Normalize(uid) ?? throw new ArgumentException("A GitHub release record is kept by the mod's uid, and \"" + uid + "\" is not one.", nameof(uid));
            return Path.Combine(dataRoot ?? UserDataRoot.Get(), "PublishedState", "GitHub", token + ".json");
        }

        /// <summary>The record of the mod's last GitHub release from this launcher, or null when none was taken (released before this was kept, or never).</summary>
        public static PublishedManifest LoadGitHub(string uid, string dataRoot = null)
        {
            return LoadAt(GetGitHubRecordPath(uid, dataRoot));
        }

        /// <summary>Captures the folder as it is now and stores it as what GitHub has, after a release (or after finding the release already holds exactly these files).</summary>
        public static void RecordGitHub(string uid, string contentFolder, string version = null, string dataRoot = null)
        {
            PublishedManifest manifest = Capture(contentFolder);
            manifest.Version = version;
            SaveAt(GetGitHubRecordPath(uid, dataRoot), manifest);
        }

        /// <summary>
        /// The owner's say-so that the folder as it is now counts as what GitHub has. Unlike the Steam record this works with no record at all (a release made before records were
        /// kept, or by another tool): one is created, stamped with now. With a record, its release time and version are kept.
        /// </summary>
        public static void MarkCurrentGitHub(string uid, string contentFolder, string dataRoot = null)
        {
            PublishedManifest existing = LoadGitHub(uid, dataRoot);
            PublishedManifest manifest = Capture(contentFolder);
            if (existing != null)
            {
                manifest.PublishedUtc = existing.PublishedUtc;
                manifest.Version = existing.Version;
            }
            SaveAt(GetGitHubRecordPath(uid, dataRoot), manifest);
        }

        /// <summary>
        /// Sets <see cref="ModInfo.GitHubStatus"/>, <see cref="ModInfo.GitHubChanges"/> and <see cref="ModInfo.GitHubPublishedUtc"/> the way <see cref="Evaluate"/> does for Steam.
        /// A mod that names no release repository, or has no uid to key the record by, or is a Workshop copy, is NotApplicable; one that names a repository but has no record
        /// is Unknown (it may have been released before records were kept). Throws if the record or the folder cannot be read.
        /// </summary>
        public static PublishStatus EvaluateGitHub(ModInfo mod, string dataRoot = null)
        {
            mod.GitHubChanges = new List<string>();
            mod.GitHubPublishedUtc = null;
            if (mod.IsWorkshop || mod.NeverPublish || string.IsNullOrWhiteSpace(mod.ReleaseRepo) || string.IsNullOrWhiteSpace(mod.Uid)) return mod.GitHubStatus = PublishStatus.NotApplicable;
            PublishedManifest manifest = LoadGitHub(mod.Uid, dataRoot);
            if (manifest == null) return mod.GitHubStatus = PublishStatus.Unknown;
            mod.GitHubPublishedUtc = manifest.PublishedUtc;
            PublishedChanges changes = Compare(mod.ContentRoot ?? mod.Folder, manifest);
            mod.GitHubChanges = changes.Describe().ToList();
            return mod.GitHubStatus = changes.IsClean ? PublishStatus.Current : PublishStatus.Changed;
        }

        /// <summary>Captures the folder as it is now and stores it as the item's published state.</summary>
        public static void Record(string workshopId, string contentFolder, string dataRoot = null, string sentDescription = null, string version = null)
        {
            PublishedManifest manifest = Capture(contentFolder);
            PublishedManifest existing = Load(workshopId, dataRoot);
            // A publish that left the Steam description alone keeps what was recorded for it.
            manifest.Description = sentDescription ?? existing?.Description;
            manifest.Version = version ?? existing?.Version;
            Save(workshopId, manifest, dataRoot);
        }

        /// <summary>
        /// Whether <paramref name="version"/> is the one the item's last publish sent, so the next publish must be a new version. A record
        /// made before versions were kept has none: it is taken to hold the version mod.json had at that publish, which is the one asked about.
        /// False when the item has no record (never published from here).
        /// </summary>
        public static bool VersionWentOut(string workshopId, string version, string dataRoot = null)
        {
            PublishedManifest manifest = Load(workshopId, dataRoot);
            if (manifest == null) return false;
            return manifest.Version == null || manifest.Version.Trim() == (version ?? "").Trim();
        }

        /// <summary>
        /// The owner's say-so that the folder as it is now counts as what Steam has: the files are captured again, but the record keeps
        /// its original publish time (nothing was published). Only differences from here on show as changes. Throws when there is no record.
        /// </summary>
        public static void MarkCurrent(string workshopId, string contentFolder, string dataRoot = null)
        {
            PublishedManifest existing = Load(workshopId, dataRoot)
                ?? throw new InvalidOperationException("There is no published-state record for Workshop item " + workshopId + " to bring up to date.");
            PublishedManifest manifest = Capture(contentFolder);
            manifest.PublishedUtc = existing.PublishedUtc;
            manifest.Description = existing.Description;
            manifest.Version = existing.Version;
            Save(workshopId, manifest, dataRoot);
        }

        /// <summary>
        /// Brings one file's record up to date with the folder, for a change that reached Steam without a full publish (the description
        /// pushed on its own). Nothing else in the record changes, so every other difference still shows. No record: nothing to update.
        /// </summary>
        public static void RecordFile(string workshopId, string contentFolder, string relativePath, string dataRoot = null, string sentDescription = null)
        {
            PublishedManifest manifest = Load(workshopId, dataRoot);
            if (manifest == null) return;
            if (sentDescription != null) manifest.Description = sentDescription;
            string key = relativePath.Replace('\\', '/');
            if (File.Exists(Path.Combine(contentFolder, key))) manifest.Files[key] = Describe(contentFolder, key);
            else manifest.Files.Remove(key);
            Save(workshopId, manifest, dataRoot);
        }

        private static PublishedFile Describe(string contentFolder, string relativePath)
        {
            FileInfo info = new FileInfo(Path.Combine(contentFolder, relativePath));
            return new PublishedFile { Size = info.Length, ModifiedUtcTicks = info.LastWriteTimeUtc.Ticks, Hash = ChangelogHash(info.FullName) ?? JsonHash(info.FullName, relativePath) ?? HashFile(info.FullName) };
        }

        /// <summary>
        /// For a .json file only (null for any other, and for one that is not valid JSON, which is then compared as plain text): the hash of
        /// what the JSON says, not how it is written, so whitespace, line endings, a byte order mark, a trailing newline, the order of the keys
        /// and comments are not changes. In the root mod.json the "version" key is left out as well: a publish stamps it, so the number
        /// alone says nothing about what the item holds. Records made before this hold the plain hash, which <see cref="Compare"/> still accepts.
        /// </summary>
        private static string JsonHash(string path, string relativePath)
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
            bool modJson = string.Equals(relativePath, "mod.json", StringComparison.OrdinalIgnoreCase);
            JsonDocumentOptions lenient = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
            JsonDocument document;
            try { document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8), lenient); }
            catch (JsonException) { return null; }
            using (document)
            using (MemoryStream canonical = new MemoryStream())
            {
                using (Utf8JsonWriter writer = new Utf8JsonWriter(canonical))
                    WriteCanonical(writer, document.RootElement, modJson);
                return Convert.ToHexString(SHA256.HashData(canonical.ToArray()));
            }
        }

        private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element, bool skipVersion)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    writer.WriteStartObject();
                    foreach (JsonProperty property in element.EnumerateObject()
                        .Where(p => !(skipVersion && string.Equals(p.Name, "version", StringComparison.OrdinalIgnoreCase)))
                        .OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        writer.WritePropertyName(property.Name);
                        WriteCanonical(writer, property.Value, false);
                    }
                    writer.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    writer.WriteStartArray();
                    foreach (JsonElement item in element.EnumerateArray()) WriteCanonical(writer, item, false);
                    writer.WriteEndArray();
                    break;
                default:
                    element.WriteTo(writer);
                    break;
            }
        }

        /// <summary>The files a publish sends, as paths relative to the content folder with '/' separators (the hook manifest, being metadata, is not among them). A GitHub release holds exactly these.</summary>
        public static IEnumerable<string> ContentFiles(string contentFolder) => EnumerateFiles(contentFolder);

        private static IEnumerable<string> EnumerateFiles(string contentFolder)
        {
            string root = Path.GetFullPath(contentFolder);
            return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => !IsMetadata(f));
        }

        /// <summary>
        /// The hook manifest (docs/Code Hooks.md) is written by the mod's build tooling from what a game session observed, and carries the
        /// mod version it was observed at, so it changes after every publish without the mod changing. It is metadata, not content: it never
        /// counts as added, modified or removed, even where an older record lists it.
        /// </summary>
        private static bool IsMetadata(string relativePath) =>
            string.Equals(relativePath, HookFiles.ManifestFileName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// For changelog.txt only (null for any other file): the hash with an empty "## Unreleased" heading left out. A publish leaves that
        /// heading behind, so with or without it the changelog is the same as what was published. Records made before this existed hold the
        /// plain hash, which <see cref="Compare"/> still accepts.
        /// </summary>
        private static string ChangelogHash(string path)
        {
            if (!string.Equals(Path.GetFileName(path), ModChangelog.FileName, StringComparison.OrdinalIgnoreCase)) return null;
            string canonical = ModChangelog.WithoutEmptyUnreleased(File.ReadAllText(path, Encoding.UTF8));
            using (SHA256 sha = SHA256.Create())
                return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(canonical)));
        }

        /// <summary>
        /// SHA-256 of the file. A text file (no NUL in its first 8 KiB) is hashed with CRLF read as LF, so a copy that went through
        /// another system's line endings (a repo that keeps LF, a Windows editor) is not a change; binary files are hashed as they are.
        /// </summary>
        private static string HashFile(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] buffer = new byte[81920];
                bool text = true, first = true, pendingCr = false;
                byte[] cr = { (byte)'\r' };
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (first)
                    {
                        first = false;
                        text = Array.IndexOf(buffer, (byte)0, 0, Math.Min(read, 8192)) < 0;
                    }
                    if (!text) { sha.TransformBlock(buffer, 0, read, null, 0); continue; }
                    int start = 0;
                    for (int i = 0; i < read; i++)
                    {
                        if (pendingCr)
                        {
                            pendingCr = false;
                            if (buffer[i] != (byte)'\n') sha.TransformBlock(cr, 0, 1, null, 0);
                        }
                        if (buffer[i] == (byte)'\r')
                        {
                            sha.TransformBlock(buffer, start, i - start, null, 0);
                            start = i + 1;
                            pendingCr = true;
                        }
                    }
                    sha.TransformBlock(buffer, start, read - start, null, 0);
                }
                if (pendingCr) sha.TransformBlock(cr, 0, 1, null, 0);
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                return Convert.ToHexString(sha.Hash);
            }
        }
    }
}
