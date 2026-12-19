using System.Collections.Generic;

namespace DW2ModLauncher.Core.Models
{
    public class LauncherMeta
    {
        public LauncherInjection injection { get; set; }

        /// <summary>
        /// Name of a font bundle the mod ships (e.g. "RussianFont" for RussianFont.bundle in the mod folder, also listed in mod.json "bundles").
        /// The launcher starts the game with --font and makes the game find the bundle in the mod folder. Used by localization mods
        /// for non-Latin text; when several enabled mods declare one, the last in load order wins.
        /// </summary>
        public string font { get; set; }

        /// <summary>The language code of a translation mod (the name of a launcher language pack, e.g. "ru"). The in-game widget and Mods menu use the pack of the last enabled mod that declares one.</summary>
        public string language { get; set; }

        /// <summary>Who made the mod, as a name shown in the launcher's Author column. The launcher stamps it from the user's Author setting when they create or publish a mod.</summary>
        public string author { get; set; }

        /// <summary>The mod's identity: a random UUID the launcher writes once, where the mod is made or first published, and never changes (the name may). The mod catalog, duplicate detection and dependencies recognize the mod by it, whatever it is called or hosted.</summary>
        public string uid { get; set; }

        /// <summary>Topics the author gives the mod for the mod catalog's search and filter (music, art, icons ...). Free-form; the launcher writes them lower case with single spaces (CatalogTags).</summary>
        public List<string> tags { get; set; }

        /// <summary>The GitHub repository (OWNER/NAME) that holds this mod's releases for the mod catalog. Publishing from the launcher makes the release there with the machine's <c>gh</c> login.</summary>
        public string releaseRepo { get; set; }

        /// <summary>True for a mod that is a local tool and will never be released anywhere: the launcher shows no publish state for it (no dots, never counted as unreleased or modified) and the owner is never nudged to publish it. Absent means a mod meant to be released.</summary>
        public bool neverPublish { get; set; }

        /// <summary>
        /// True for a mod that decides where the game's saves are kept (Save Vault). While it is enabled the launcher looks for saves in the folder named by the
        /// note it keeps in the game's data/SavedGames (<see cref="Services.SaveGames.NoteName"/>, written at every game start) instead of the game's own data/SavedGames:
        /// for "Open Save Game Folder", the Continue name and a bug report's save.
        /// </summary>
        public bool managesSaves { get; set; }

        /// <summary>
        /// What it means when one of this mod's XML patches names an entity no loaded data defines: "error" (the default: counted as skipped and
        /// flagged in the game), "warning" (logged as a warning), or "info" (logged as info only: for a translation, whose entity may be absent
        /// because another mod replaced it). A patch file or entity can say otherwise with onMissing="...". The launcher's translation shortcut writes "info".
        /// </summary>
        public string patchMissing { get; set; }

        /// <summary>"replace": this mod's Galactopedia articles replace those of the game and of the mods before it (instead of being added to them). For translations.</summary>
        public string galactopedia { get; set; }

        /// <summary>A web page that explains the mod to players (an illustrated guide, a manual). Must be an absolute http or https address. The launcher's mod menu offers it as Open Guide.</summary>
        public string docsUrl { get; set; }

        /// <summary>The oldest launcher version this mod works with (e.g. "1.0.6"; a leading "v" and any "-dev" suffix are ignored). Older launchers flag the mod before launch.</summary>
        public string minLauncherVersion { get; set; }

        /// <summary>The other mods this mod depends on: whether it needs them, its load order against them, the version it needs, and the text files it wants from them. See docs/plans/mod-dependencies.md.</summary>
        public List<LauncherDependency> dependencies { get; set; }

        /// <summary>Data this mod supplies to other mods' DLLs over named channels (see ModChannels and docs/DLL Injection.md).</summary>
        public List<LauncherProvision> provides { get; set; }

        /// <summary>Other mods whose patches of the same game code this mod's author has already coordinated with (matched like a dependency's "mod"); overlaps between the two are then Info, never a caution. Mods by one author need no entry. See docs/plans/hook-manifest.md.</summary>
        public List<string> hooksCoordinatedWith { get; set; }

        /// <summary>The channels this mod's DLL receives data on, in the second argument of InitWithOptions(string, IReadOnlyDictionary).</summary>
        public List<string> receives { get; set; }

        /// <summary>How far the publish dialog raises the version of an update: "none", "minor" or "major". Absent means patch. Stays with the mod, so the choice is the same on every machine that publishes it.</summary>
        public string versionBump { get; set; }
    }

    /// <summary>One entry of dw2modlauncher.json "provides": the files this mod fills a channel's slots with.</summary>
    public class LauncherProvision
    {
        /// <summary>The channel, e.g. "coherent-research.profiles". Its owner documents the slots and their formats.</summary>
        public string channel { get; set; }

        /// <summary>Slot name (as the channel defines it) to the path of this mod's file for it, relative to the mod's folder.</summary>
        public Dictionary<string, string> files { get; set; }
    }

    /// <summary>One entry of dw2modlauncher.json "dependencies": what a mod needs from one other mod.</summary>
    public class LauncherDependency
    {
        /// <summary>The other mod by name, matched against its id, display name, folder name or token, ignoring case. Optional when <see cref="workshopId"/> is given; ignored when it is.</summary>
        public string mod { get; set; }

        /// <summary>The other mod by identity (its dw2modlauncher.json "uid"). Optional; wins over <see cref="workshopId"/> and <see cref="mod"/> when given, and is the only way to name a mod that has no Workshop item.</summary>
        public string uid { get; set; }

        /// <summary>The other mod by Workshop id (its mod.json "workshopId", or the folder of a subscribed Workshop mod). Optional when <see cref="mod"/> is given; wins over it when both are.</summary>
        [System.Text.Json.Serialization.JsonNumberHandling(System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString)]
        public long? workshopId { get; set; }

        /// <summary>True: the mod does not work without it (a launch warning when it is missing). False: the entry applies only when the other mod is enabled.</summary>
        public bool required { get; set; }

        /// <summary>Whether publishing links the other mod on this mod's Steam page as a Workshop dependency. True: always. False: never, even when required. Absent: a required mod is linked, an optional one as the launcher's "Link optional mods on Steam" setting says.</summary>
        public bool? steamLink { get; set; }

        /// <summary>The oldest version of the other mod that works (compared with the version in its mod.json).</summary>
        public string minVersion { get; set; }

        /// <summary>This mod loads after the other one (when the other one is enabled).</summary>
        public bool loadAfter { get; set; }

        /// <summary>This mod loads before the other one (when the other one is enabled).</summary>
        public bool loadBefore { get; set; }

    }

    // Optional manual override of injection discovery (normally inferred, see InjectionScanner):
    // dll is a path relative to the mod's own content folder; entryPoint is the
    // Namespace.Type.Method the loader should invoke on it.
    public class LauncherInjection
    {
        public string dll { get; set; }
        public string entryPoint { get; set; }
    }
}
