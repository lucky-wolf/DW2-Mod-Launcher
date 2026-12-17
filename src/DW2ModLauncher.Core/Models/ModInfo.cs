using System.Collections.Generic;

namespace DW2ModLauncher.Core.Models
{
    /// <summary>Whether a local mod's folder differs from what its last publish uploaded.</summary>
    public enum PublishStatus
    {
        /// <summary>A Workshop copy, or a mod marked never-publish: nothing to compare.</summary>
        NotApplicable,
        /// <summary>A local mod that was never published.</summary>
        Unpublished,
        /// <summary>Published, but no record was taken (published before change tracking existed).</summary>
        Unknown,
        Current,
        Changed
    }

    public class ModInfo
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string Description { get; set; }
        /// <summary>Text of the file named by mod.json's "descriptionFile". When present it wins over the short description (and Steam's).</summary>
        public string DescriptionOverride { get; set; }
        public string Version { get; set; }
        public string PreviewImage { get; set; }
        public string Folder { get; set; }
        public string ContentRoot { get; set; }
        public bool IsWorkshop { get; set; }
        public string SourceName { get; set; }
        public string ActiveToken { get; set; }
        public string WorkshopDescription { get; set; }
        public string WorkshopTitle { get; set; }
        public string WorkshopPreviewUrl { get; set; }
        public string WorkshopCreator { get; set; }
        public long WorkshopFileSize { get; set; }
        public long WorkshopTimeCreated { get; set; }
        public string WorkshopTags { get; set; }
        public long LocalWorkshopTimeUpdated { get; set; }
        public long RemoteWorkshopTimeUpdated { get; set; }
        public string UpdateState { get; set; }
        /// <summary>The version of a newer catalog release of this local mod that has not been installed yet, or null.</summary>
        public string CatalogUpdateVersion { get; set; }
        public int ConflictCount { get; set; }
        public List<string> ConflictFiles { get; set; }
        public List<string> ConflictMods { get; set; }
        /// <summary>For each conflicting file (as in <see cref="ConflictFiles"/>), the other enabled mods that ship a differing copy.</summary>
        public Dictionary<string, List<ModInfo>> ConflictOwners { get; set; } = new Dictionary<string, List<ModInfo>>();
        /// <summary>Position in the load order (0 loads first; -1 when not in it), set by the launcher whenever the order is shown. For two mods that ship the same file, the higher one is used.</summary>
        public int LoadOrderRank { get; set; } = -1;
        public List<string> ConflictPathCache { get; set; }
        /// <summary>Audio files under music\ (set with <see cref="ConflictPathCache"/>), and how many of them are not in a music\&lt;mood&gt;\&lt;intensity&gt; folder.</summary>
        public int MusicFileCount { get; set; }
        public int MusicUnleveledCount { get; set; }
        public string ModJsonPath { get; set; }
        /// <summary>Why mod.json could not be parsed (its display name and description were then recovered loosely), or null when it parsed.</summary>
        public string ModJsonError { get; set; }
        /// <summary>The GitHub repository (OWNER/NAME) the mod's releases go to (dw2modlauncher.json "releaseRepo"), or null.</summary>
        public string ReleaseRepo { get; set; }
        /// <summary>A permanently private mod (dw2modlauncher.json "neverPublish"): it has no publish state on any channel (both statuses are NotApplicable).</summary>
        public bool NeverPublish { get; set; }
        /// <summary>Why dw2modlauncher.json exists but could not be read (so the mod's dependencies, tags, uid and author are unknown), or null.</summary>
        public string LauncherJsonError { get; set; }
        /// <summary>Why the mod's files could not be scanned for conflicts (so none are reported for it), or null.</summary>
        public string ScanError { get; set; }
        // The "workshopId" field from mod.json, if the Mod author has published it before (see
        // ModPublishCommandBuilder/ModJsonWorkshopIdWriter) - distinct from IsWorkshop, which means
        // "this copy came from a Steam Workshop subscription," not "this Mod has ever been published."
        public string WorkshopId { get; set; }
        public PublishStatus PublishStatus { get; set; }
        /// <summary>The item's visibility on Steam, once Steam has been asked (the startup / Refresh sweep, or when the mod is selected); null until then and for mods that are not published.</summary>
        public DW2ModLauncher.Core.Services.Publishing.ModVisibility? Visibility { get; set; }
        /// <summary>When the last recorded publish happened (UTC), or null when there is no record.</summary>
        public System.DateTime? PublishedUtc { get; set; }
        /// <summary>When <see cref="PublishStatus"/> is Changed, the changed files, each marked + (added), - (removed) or ≠ (modified).</summary>
        public List<string> UnpublishedChanges { get; set; } = new List<string>();
        /// <summary>The same comparison for the mod's GitHub release (see PublishedState.EvaluateGitHub): NotApplicable for a Workshop copy and for a mod that names no release repository or has no uid, Unknown when it names one but no release was recorded here, else Current or Changed.</summary>
        public PublishStatus GitHubStatus { get; set; }
        /// <summary>When the last recorded GitHub release happened (UTC), or null when there is no record.</summary>
        public System.DateTime? GitHubPublishedUtc { get; set; }
        /// <summary>When <see cref="GitHubStatus"/> is Changed, the files that differ from the last GitHub release, each marked + (added), - (removed) or ≠ (modified).</summary>
        public List<string> GitHubChanges { get; set; } = new List<string>();
        /// <summary>How the folder's signature checks out (see ModSigningState.Evaluate): always for the player's own mods; for a downloaded mod only when it carries a signature that is checked (null while that check is still running, and for an unsigned mod).</summary>
        public DW2ModLauncher.Core.Services.Signing.SignatureCheck Signature { get; set; }
        /// <summary>True when <see cref="Signature"/> was taken for a mod of the player's own, so a missing signature is theirs to fix; false for a downloaded mod, whose signature is only ever shown, never required.</summary>
        public bool SignatureIsOwn { get; set; }
        /// <summary>For a mod that runs no code: its kind (see NoCodeKinds: font, translation, art, data), which the list shows as "trusted automatically". Null for a mod that runs code, or when that could not be told.</summary>
        public string NoCodeKind { get; set; }
        public List<string> IncludedTools { get; set; }
        public List<string> IncludedDocuments { get; set; }
        /// <summary>dw2modlauncher.json "docsUrl" (a valid http or https address), or null when the mod names none.</summary>
        public string DocsUrl { get; set; }
        /// <summary>dw2modlauncher.json "minLauncherVersion", or null/empty when the mod names no floor.</summary>
        public string MinLauncherVersion { get; set; }
        /// <summary>dw2modlauncher.json "author", or null/empty when the mod names none.</summary>
        public string Author { get; set; }
        /// <summary>dw2modlauncher.json "uid" in canonical form (lower case, hyphenated), or null when the mod has none or it is not a UUID.</summary>
        public string Uid { get; set; }
        /// <summary>True when <see cref="Author"/> is not the mod's own statement but the handle of its Workshop creator (SteamAuthors).</summary>
        public bool AuthorFromSteam { get; set; }
        /// <summary>dw2modlauncher.json "dependencies" (empty when the mod names none).</summary>
        public List<LauncherDependency> Dependencies { get; set; } = new List<LauncherDependency>();
        /// <summary>dw2modlauncher.json "provides" (empty when the mod supplies nothing).</summary>
        public List<LauncherProvision> Provides { get; set; } = new List<LauncherProvision>();
        /// <summary>dw2modlauncher.json "receives" (empty when the mod's DLL takes no channels).</summary>
        public List<string> Receives { get; set; } = new List<string>();
        /// <summary>How many shared code hooks (HookOverlapAnalyzer) are a caution for this mod; set by HookOverlapAnalyzer.Apply.</summary>
        public int HookCautionCount { get; set; }
        /// <summary>How many shared code hooks are a conflict for this mod.</summary>
        public int HookConflictCount { get; set; }
        /// <summary>How many other mods, and how many distinct game methods, this mod conflicts over (HookOverlapAnalyzer.Apply); for the details header.</summary>
        public int HookConflictMods { get; set; }
        public int HookConflictMethods { get; set; }
        /// <summary>The same for cautions (overlaps that are not conflicts).</summary>
        public int HookCautionMods { get; set; }
        public int HookCautionMethods { get; set; }
        /// <summary>The other mods this one has an unresolved caution or conflict with (HookOverlapAnalyzer.Apply), enabled or not; the publish dialog flags them.</summary>
        public List<ModInfo> HookProblemPartners { get; set; } = new List<ModInfo>();
        /// <summary>One line per caution or conflict above, for the health tooltip and details.</summary>
        public List<string> HookNotes { get; set; } = new List<string>();
        /// <summary>The lines of HookNotes that are conflicts (the rest are cautions).</summary>
        public List<string> HookConflictNotes { get; set; } = new List<string>();
        /// <summary>What is wrong with this mod's dw2modlauncher.json dependencies while it is enabled (a required mod missing, too old); set by the launcher's analysis, empty when all is met.</summary>
        public List<string> DependencyProblems { get; set; } = new List<string>();
        /// <summary>dw2modlauncher.json "hooksCoordinatedWith" (empty when the mod names none).</summary>
        // PHASE-OUT: the old whole-mod "Compatible with" (hooksCoordinatedWith) goes about three releases after hook claims ship; checklist in docs/plans/hook-compatibility-claims.md.
        public List<string> HooksCoordinatedWith { get; set; } = new List<string>();
        /// <summary>dw2modlauncher.json "tags", normalized (empty when the mod has none).</summary>
        public List<string> Tags { get; set; } = new List<string>();
        public int IdenticalFileCount { get; set; }
        public int LowRiskConflictCount { get; set; }
        public int HighRiskConflictCount { get; set; }
        /// <summary>How many other enabled copies of this same mod (same Workshop item id) are enabled alongside it.</summary>
        public int EnabledCopyCount { get; set; }

        /// <summary>
        /// The launcher's own per-mod storage key (settings values, editor state, version-bump policy) for a local mod
        /// that has a Workshop id: "local/&lt;id&gt;", which survives the folder being renamed and stays distinct from the
        /// subscribed copy ("steam/&lt;id&gt;"). Null for a Workshop copy (its ActiveToken already is the id) and for a local
        /// mod never published, whose only identity is its folder name.
        /// </summary>
        public string PublishedLocalKey
        {
            get { return !IsWorkshop && !string.IsNullOrWhiteSpace(WorkshopId) ? "local/" + WorkshopId.Trim() : null; }
        }

        /// <summary>The key under which this mod's launcher-side state is stored: the id-based one when there is one, else the id/folder name.</summary>
        public string StateKey
        {
            get { return PublishedLocalKey ?? Id ?? System.IO.Path.GetFileName(Folder) ?? ""; }
        }

        public string Key
        {
            get
            {
                return (IsWorkshop ? "workshop:" : "managed:") + (Id ?? Folder ?? DisplayName ?? "unknown");
            }
        }
    }
}
