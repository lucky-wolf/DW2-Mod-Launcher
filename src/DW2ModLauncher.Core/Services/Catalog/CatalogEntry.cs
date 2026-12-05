using System;
using System.Collections.Generic;

namespace DW2ModLauncher.Core.Services.Catalog
{
    /// <summary>A mod another mod names in its manifest.</summary>
    public class CatalogDependency
    {
        public string Mod { get; set; }
        /// <summary>The other mod's identity in canonical form, or null when the author gave none (then the Workshop id or name is all there is).</summary>
        public string Uid { get; set; }
        /// <summary>Null when the dependency names no Workshop item.</summary>
        public string WorkshopId { get; set; }
        public bool Required { get; set; }
    }

    /// <summary>The key a release says it was signed with (the index's <c>signedBy</c>). A claim until the download is checked (<c>CatalogInstaller.VerifySignature</c>).</summary>
    public class CatalogSigner
    {
        public string Alg { get; set; }
        public string KeyId { get; set; }
        /// <summary>Base64 SubjectPublicKeyInfo.</summary>
        public string PublicKey { get; set; }
        /// <summary>The Steam account the key was linked to when it signed this release, or null.</summary>
        public string SteamId { get; set; }
        /// <summary>The key handovers that lead to this key, those that verified when the index was read (see <c>KeySuccession</c>). Empty when the key never replaced another.</summary>
        public List<Signing.KeySuccession> Successions { get; } = new List<Signing.KeySuccession>();
    }

    /// <summary>One piece of a zip that was released in parts (too big for one release file). Joined in order the pieces are exactly the zip.</summary>
    public class CatalogPart
    {
        public string Url { get; set; }
        public long Size { get; set; }
        /// <summary>Lower-case hex SHA-256 of this piece alone.</summary>
        public string Sha256 { get; set; }
    }

    /// <summary>The newest release of one mod, as listed in the catalog's index.json.</summary>
    public class CatalogEntry
    {
        /// <summary>A short label for the release (used in file names); not the mod's identity, see <see cref="Uid"/>.</summary>
        public string Id { get; set; }
        /// <summary>The mod's identity, the UUID in its dw2modlauncher.json "uid". Always present: the catalog lists no mod without one.</summary>
        public string Uid { get; set; }
        public string Name { get; set; }
        /// <summary>What the mod holds, at least one of "code" (a .dll), "xml" (data or patches), "translation", "font" or "art" (asset bundles), or "empty" for a placeholder that holds none of them. Anything can contain anything, so a mod may have several.</summary>
        public List<string> Kinds { get; } = new List<string>();
        /// <summary>Topics the author gave the mod (music, art, icons ...), written the way <see cref="CatalogTags"/> says. May be empty.</summary>
        public List<string> Tags { get; } = new List<string>();
        public string Version { get; set; }
        /// <summary>Who made the mod. Always present: the catalog lists no mod without an author.</summary>
        public string Author { get; set; }
        public string ShortDescription { get; set; }
        /// <summary>The mod's Steam Workshop item, or null when it has none.</summary>
        public string WorkshopId { get; set; }
        public string MinLauncherVersion { get; set; }
        public List<CatalogDependency> Dependencies { get; } = new List<CatalogDependency>();
        public long Size { get; set; }
        /// <summary>Lower-case hex SHA-256 of the zip.</summary>
        public string Sha256 { get; set; }
        public string DownloadUrl { get; set; }
        /// <summary>The pieces of the zip, in order, when it was released in parts; empty when <see cref="DownloadUrl"/> is the whole zip. <see cref="Size"/> and <see cref="Sha256"/> describe the joined zip either way.</summary>
        public List<CatalogPart> Parts { get; } = new List<CatalogPart>();
        public string ReleaseUrl { get; set; }
        /// <summary>The mod's preview image (a separate release file, so listing needs no zip), or null when the release has none.</summary>
        public string PreviewUrl { get; set; }
        public DateTime PublishedUtc { get; set; }
        /// <summary>Total downloads of every release of this mod, or null where the host publishes no counts (GitLab).</summary>
        public long? Downloads { get; set; }
        /// <summary>The most downloads any one release of this mod has had, or null where the host publishes no counts. Nearly everyone downloads the version current at the time, so this tracks people better than the total, which counts every update again.</summary>
        public long? PeakDownloads { get; set; }
        /// <summary>The key the author signed this release with, or null for an unsigned release (signing is opt-in).</summary>
        public CatalogSigner Signer { get; set; }
    }

    /// <summary>A parsed index.json.</summary>
    public class CatalogIndex
    {
        public DateTime GeneratedUtc { get; set; }
        /// <summary>Key moves the catalog's owner approved: old key id to new key id. The owner's word, not proof: the launcher only mentions it and still asks.</summary>
        public Dictionary<string, string> KeySuccessors { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<CatalogEntry> Entries { get; } = new List<CatalogEntry>();
    }
}
