using System;
using System.Collections.Generic;

namespace DW2ModLauncher.Core.Models
{
    public class LauncherSettings
    {
        public string Language { get; set; }
        /// <summary>True: the in-game widget's language is the one an enabled translation mod declares (dw2modlauncher.json "language"), English if none does. False: it follows <see cref="Language"/>, the launcher's own.</summary>
        public bool WidgetLanguageFromMods { get; set; } = true;
        /// <summary>Code overlaps the player said are fine (HookOverlapAnalyzer.AcknowledgementKey: target, both mods and their versions).</summary>
        public List<string> AcknowledgedHooks { get; set; } = new List<string>();
        /// <summary>File collisions the player launched anyway and asked not to be asked about again (ConflictAcknowledgement.Key: file, the mods that ship it and their versions).</summary>
        public List<string> AcknowledgedFileConflicts { get; set; } = new List<string>();
        /// <summary>Steam user id to handle, for Workshop creators looked up as the author of mods that state none (SteamAuthors).</summary>
        public Dictionary<string, string> SteamNames { get; set; } = new Dictionary<string, string>();
        public string GameRoot { get; set; }
        public string WorkshopRoot { get; set; }
        public string ManagedModsRoot { get; set; }
        /// <summary>Folder the in-game loader writes its logs to; blank = the game's data/Logs folder.</summary>
        public string LogDirectory { get; set; } = "";
        /// <summary>The monitor the game opens on, as DisplayChoices names it ("monitor name and size"); blank = Automatic, the game places itself as it always did. Windows only.</summary>
        public string GameMonitor { get; set; } = "";
        /// <summary>The video card that draws the game, by the name Windows lists; blank = Automatic, the card cabled to the chosen monitor. Windows only.</summary>
        public string GameVideoCard { get; set; } = "";
        /// <summary>The Play button's remembered mode (run / continue / new game).</summary>
        public LaunchMode LaunchMode { get; set; }
        public string LastWorkshopUpdateCheckUtc { get; set; }
        /// <summary>Ask GitHub for a newer launcher release at startup (and offer to install it).</summary>
        public bool CheckForLauncherUpdates { get; set; } = true;
        /// <summary>The About box's "Include my latest save" box: a bug report then also holds the newest save. Off by default, saves are large and private.</summary>
        public bool BugReportIncludesSave { get; set; }
        /// <summary>A launcher version the user chose "Skip this version" for; the startup check stays quiet about exactly that one.</summary>
        public string SkippedLauncherVersion { get; set; } = "";
        public Dictionary<string, bool> SelectedMods { get; set; }
        public string ActiveProfile { get; set; }
        /// <summary>The user's name as a mod author; stamped into dw2modlauncher.json of mods they create or publish. Null = never set, so the launcher fills in the handle of the Steam account logged in on this machine (SteamLoginUser); blank = the user chose no stamping.</summary>
        public string AuthorName { get; set; }
        /// <summary>The mod list shows only mods from the game's mods folder, hiding Steam Workshop copies.</summary>
        public bool LocalModsOnly { get; set; }
        /// <summary>The mod list shows only local mods whose files changed since the last publish (to Steam or GitHub).</summary>
        public bool ModifiedModsOnly { get; set; }
        /// <summary>The mod list shows only mods the game has never run with.</summary>
        public bool NewModsOnly { get; set; }
        /// <summary>The mod list shows only the player's own mods.</summary>
        public bool OwnModsOnly { get; set; }
        /// <summary>The mod list shows only enabled mods.</summary>
        public bool EnabledModsOnly { get; set; }
        /// <summary>The mod list shows only mods that are not enabled.</summary>
        public bool DisabledModsOnly { get; set; }
        /// <summary>The tags ticked in the mod list's tag filter: a mod with any of them is shown.</summary>
        public List<string> TagFilter { get; set; }
        /// <summary>Whether the details pane's conflict list is open; one choice for every mod.</summary>
        public bool ConflictsExpanded { get; set; }
        /// <summary>Whether the details pane's caution list is open; one choice for every mod.</summary>
        public bool CautionsExpanded { get; set; }

        /// <summary>Whether the details pane's requirements and connections section is open.</summary>
        public bool LinksExpanded { get; set; }
        /// <summary>Main window's top-left corner when it last closed; null until first saved.</summary>
        public int? WindowX { get; set; }
        public int? WindowY { get; set; }
        /// <summary>Main window's client size in device-independent pixels when it last closed.</summary>
        public double? WindowWidth { get; set; }
        public double? WindowHeight { get; set; }
        /// <summary>The order of the mod list's columns (ids from ModListColumns), as the user dragged them; null = the default order.</summary>
        public List<string> ModListColumnOrder { get; set; }
        /// <summary>The details pane's share (0 to 1) of the width the mod list and details pane split; null until the user drags the splitter.</summary>
        public double? DetailsFraction { get; set; }
        /// <summary>The details pane is hidden (a state of its own: collapsing never changes <see cref="DetailsFraction"/>).</summary>
        public bool DetailsCollapsed { get; set; }
        /// <summary>The mod settings editor's "Show hidden" checkbox, restored the next time it opens.</summary>
        public bool ShowHiddenSettings { get; set; }
        /// <summary>ActiveToken of the mod selected in the list when the launcher last closed; reselected (and scrolled into view) at startup.</summary>
        public string LastSelectedMod { get; set; }
        /// <summary>Extension of the description file a mod gets when it names none of its own (".bbcode", ".txt", or anything typed); see ModDescriptionFile.</summary>
        public string DescriptionExtension { get; set; } = ".bbcode";
        /// <summary>Publishing an update sends the description to Steam whenever it differs from the Steam page. Off: the author pushes it by hand (the cloud-upload button).</summary>
        public bool AutoUpdateDescription { get; set; } = true;
        /// <summary>Publishing links the mods a mod lists as optional dependencies on its Steam page too (a dependency's "steamLink" overrides this). Required ones are always linked. On by default.</summary>
        public bool LinkOptionalModsOnSteam { get; set; } = true;
        /// <summary>Publishing also removes the Steam page's dependency links to mods the mod no longer lists. Off by default, so links added by hand on Steam stay.</summary>
        public bool TrimSteamLinks { get; set; }
        /// <summary>A mod new to the Workshop is published public instead of private: the choice its Publish dialog opens with, and what a batch sends. Off by default.</summary>
        public bool PublishNewModsPublic { get; set; }
        /// <summary>On launching the game with unsaved mod profile edits: save them without asking (true, default), or ask.</summary>
        public bool AutoSaveProfileOnLaunch { get; set; } = true;
        /// <summary>On exit with unsaved mod profile edits: save them without asking (true, default), or ask.</summary>
        public bool AutoSaveProfileOnExit { get; set; } = true;
        /// <summary>The version of each mod (by uid, else id) the game last ran with, to draw a mod updated since in lime green in the list. Null until first seeded (every mod's current version then counts as played).</summary>
        public Dictionary<string, string> PlayedVersions { get; set; }
        /// <summary>The versions the running game was started with, kept until the game exits and only then moved into <see cref="PlayedVersions"/> (so a mod stays new for the whole session, and across a launcher restart while the game runs).</summary>
        public Dictionary<string, string> PendingPlayedVersions { get; set; }

        /// <summary>Before launching, delete the game's SessionActive marker so it does not ask about a crashed last session (CrashMarker). Off by default.</summary>
        public bool ClearCrashIndication { get; set; }

        /// <summary>
        /// The master Steam switch. Off: the launcher never talks to Steam and Workshop mods do not exist for it (no scan, no folder check, no
        /// Steam menu items, no Steam publishing). Null = never decided; <see cref="Services.SteamSwitch.Resolve"/> sets it from whether Steam is installed.
        /// </summary>
        public bool? SteamEnabled { get; set; }
        /// <summary>
        /// Show the code-hook findings that matter to mod authors (cautions: two mods both change what one game method returns or is given) and not only the real
        /// conflicts. Null = decided by <see cref="Services.ModAuthorMode.Detect"/>: on when the player has mods of their own. A choice made in Settings is kept.
        /// </summary>
        public bool? AuthorHookDetails { get; set; }
        /// <summary>The Workshop folder to scan and watch: the saved one while Steam is on, otherwise none (blank).</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string EffectiveWorkshopRoot { get { return SteamEnabled == true ? WorkshopRoot : ""; } }
        /// <summary>GitHub publishing is on: the Publish dialog offers GitHub releases and the mod's releases repository. A mod publishes there only when it names a repository (dw2modlauncher.json "releaseRepo"). Off by default.</summary>
        public bool PublishToGitHub { get; set; }
        /// <summary>Show the Browse Mod Catalog button in the Mods list. On by default.</summary>
        public bool CatalogEnabled { get; set; } = true;
        /// <summary>Update the mods installed from the catalog by itself when it has a newer release, as Steam does for subscriptions. On by default.</summary>
        public bool CatalogAutoUpdate { get; set; } = true;
        /// <summary>What the Browse window was last left on, restored each time it opens: the search text, the kind (null = all kinds), the tag (null = all tags) and the order (a CatalogSort name; null = the default order).</summary>
        public string CatalogFilterText { get; set; }
        /// <summary>The local mods that came from the mod catalog (GitHub), by uid (see CatalogInstalls). Null until the first one is recorded.</summary>
        public Dictionary<string, DW2ModLauncher.Core.Services.Catalog.CatalogInstallRecord> CatalogInstalls { get; set; }
        public string CatalogKind { get; set; }
        public string CatalogTag { get; set; }
        public string CatalogSortName { get; set; }
        /// <summary>Catalog code mods the player agreed to trust (CatalogTrust): each a mod uid with the author and source the player was shown. Never filled by anything but the player's own Yes.</summary>
        public List<Services.Catalog.TrustedCatalogMod> TrustedCatalogMods { get; set; } = new List<Services.Catalog.TrustedCatalogMod>();
        /// <summary>Sign mods this author publishes (docs/plans/mod-signing.md). Off by default: signing is opt-in, and needs the author key made or imported in Settings.</summary>
        public bool SignMods { get; set; }
        /// <summary>The key first seen under each author name the player trusted a signed mod from (KnownSigners).</summary>
        public List<Services.Signing.KnownSigner> KnownSigners { get; set; } = new List<Services.Signing.KnownSigner>();
        /// <summary>The Workshop mods with code that were already installed when trust began were marked trusted (once; CatalogTrust). Later ones are asked about when enabled.</summary>
        public bool SteamTrustGrandfathered { get; set; }
        /// <summary>The address of the catalog's index.json (a fork or a test catalog). Null or empty: the built-in <see cref="Services.Catalog.CatalogClient.DefaultUrl"/>.</summary>
        public string CatalogUrl { get; set; }

        /// <summary>Start the game with its own --skip-splash switch, so the splash screen is not shown. Off by default.</summary>
        public bool SkipSplash { get; set; }
        /// <summary>Which 3D engine the game is forced to use (its --use-dx11, --use-dxvk2 or --use-dxvk switch). Auto: no switch, the game decides as usual.</summary>
        public GameGraphics Graphics { get; set; } = GameGraphics.Auto;
        /// <summary>After a successful publish: ask whether to open the item's Steam page (default), always open it, or never.</summary>
        public OpenSteamPageAfterPublish OpenSteamPageAfterPublish { get; set; } = OpenSteamPageAfterPublish.Prompt;
        /// <summary>The publish dialog's modified-files section is unfolded (folded by default; remembered).</summary>
        public bool PublishStatusExpanded { get; set; }
        /// <summary>The publish dialog's change-notes section is unfolded (folded by default; remembered).</summary>
        public bool PublishChangeNotesExpanded { get; set; }
        /// <summary>The publish dialog's dependencies section: null (never chosen) opens it when the mod has dependencies; once the owner opens or folds it, that stays.</summary>
        public bool? PublishDependenciesExpanded { get; set; }
        /// <summary>True (default): every Steam call runs in a short-lived helper process, so Steam only sees DW2 running during the call. False: the launcher holds one Steam connection as DW2 for as long as it runs. (Stored under a new key; 1.0.36 saved the old inverted default as SteamHelperProcess, which is ignored.)</summary>
        public bool SteamHelperProcessEnabled { get; set; } = true;
        /// <summary>The folder the last preview image was picked from (outside any mod), offered when the next pick starts from a blank image field.</summary>
        public string LastArtFolder { get; set; }
        /// <summary>Per mod (id, else folder name): headings of the settings editor groups the user collapsed.</summary>
        public Dictionary<string, List<string>> CollapsedSettingGroups { get; set; } = new Dictionary<string, List<string>>();

        /// <summary>Per mod (id, else folder name): how far down the settings editor was scrolled when it was closed, so it opens there again.</summary>
        public Dictionary<string, double> SettingsScrollOffsets { get; set; } = new Dictionary<string, double>();

        /// <summary>Per mod (id, else folder name): how the publish dialog proposes the next version. Mods not listed use the defaults (auto-increment, patch).</summary>
        public Dictionary<string, VersionBumpPolicy> VersionBump { get; set; } = new Dictionary<string, VersionBumpPolicy>();

        /// <summary>Per published local mod ("local/&lt;workshop id&gt;"): the DW2 mods.json token ("mods/&lt;folder&gt;") it had when last seen,
        /// so a renamed folder is recognised as the same mod and its load-order entry and stored state follow it.</summary>
        public Dictionary<string, string> LocalModTokens { get; set; } = new Dictionary<string, string>();

        public VersionBumpPolicy VersionBumpFor(string modKey)
        {
            return VersionBump != null && modKey != null && VersionBump.TryGetValue(modKey, out VersionBumpPolicy p) && p != null ? p : new VersionBumpPolicy();
        }

        /// <summary>Stores the policy, or drops the entry when it is the default so the file stays small.</summary>
        public void SetVersionBump(string modKey, VersionBumpPolicy policy)
        {
            if (VersionBump == null) VersionBump = new Dictionary<string, VersionBumpPolicy>();
            if (string.Equals(policy.Level, "patch", StringComparison.OrdinalIgnoreCase)) VersionBump.Remove(modKey);
            else VersionBump[modKey] = policy;
        }

        public LauncherSettings()
        {
            Language = "en";
            GameRoot = "";
            WorkshopRoot = "";
            ManagedModsRoot = "";
            LastWorkshopUpdateCheckUtc = "";
            SelectedMods = new Dictionary<string, bool>();
            ActiveProfile = "";
        }
    }
}
