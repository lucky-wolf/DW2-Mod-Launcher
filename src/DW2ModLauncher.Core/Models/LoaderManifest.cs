using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace DW2ModLauncher.Core.Models
{
    // Written by the launcher next to the shipped loader DLL before each launch, and read back by
    // DW2ModLauncher.Loader.Entry.Init() at --low-level-inject time. Kept in sync manually with
    // the loader project's own copy of this shape (see DW2ModLauncher.Loader/LoaderManifest.cs) -
    // the loader intentionally has no ProjectReference to Core.
    public class LoaderManifest
    {
        public List<LoaderManifestEntry> Entries { get; set; } = new List<LoaderManifestEntry>();

        /// <summary>The XML patch files of every enabled mod, in load order (a mod needs no DLL to have patches).</summary>
        public List<LoaderManifestPatchSet> Patches { get; set; } = new List<LoaderManifestPatchSet>();

        /// <summary>Folder names (the game's /mods/Name/ or /steam/Id/) of every enabled mod, in load order; a patch set's Order is an index into it.</summary>
        public List<string> ModFolders { get; set; } = new List<string>();

        /// <summary>Every enabled mod with the version it has installed, in load order, code or not: what the loader stamps into a new game (and every save) so the game says which mods made its data.</summary>
        public List<LoaderManifestInstalledMod> InstalledMods { get; set; } = new List<LoaderManifestInstalledMod>();

        /// <summary>Font bundles declared by enabled mods (dw2modlauncher.json "font"), in load order; the last one is the one passed to the game as --font.</summary>
        public List<LoaderManifestFont> Fonts { get; set; } = new List<LoaderManifestFont>();

        /// <summary>Text files the game reads straight from its data folder (Hints.txt, dialog, Galactopedia), which the loader serves from the mods instead.</summary>
        public List<LoaderManifestTextFile> TextFiles { get; set; } = new List<LoaderManifestTextFile>();

        /// <summary>True when a mod asked (dw2modlauncher.json "galactopedia": "replace") for the game's own Galactopedia articles to be dropped.</summary>
        public bool GalactopediaReplacesVanilla { get; set; }

        /// <summary>Why a file an enabled mod promised to supply on a channel could not be handed over (ModChannels.Problems); the loader raises each as an error on the status widget.</summary>
        public List<string> ChannelProblems { get; set; } = new List<string>();

        /// <summary>Where the loader writes its logs (as the game process sees the path); blank = the game's data/Logs folder.</summary>
        public string LogDirectory { get; set; } = "";

        /// <summary>"x,y,width,height" of the monitor the game should open on, in true pixels; blank = leave the game where it puts itself.</summary>
        public string DisplayRect { get; set; } = "";

        /// <summary>That monitor's own refresh rate in hertz; 0 = unknown, the game keeps its own answer.</summary>
        public int DisplayRefresh { get; set; }

        /// <summary>The video card behind that monitor, as Windows names it (the game's adapter name); blank = the game's own choice.</summary>
        public string DisplayAdapter { get; set; } = "";

        /// <summary>Where the loader writes hooks-observed.json (as the game process sees the path): what the mods actually patched, for the launcher's code-overlap check. Blank = not written.</summary>
        public string ObservedHooksPath { get; set; } = "";

        /// <summary>The widget's and Mods menu's own words in the chosen language (the Widget* keys of the launcher's language pack); empty = the loader's built-in English.</summary>
        public Dictionary<string, string> Strings { get; set; } = new Dictionary<string, string>();
    }

    /// <summary>One mod's XML patch files (see docs/plans/xml-patching.md), in the order they apply.</summary>
    public class LoaderManifestPatchSet
    {
        public string DisplayName { get; set; }
        /// <summary>The mod's position in <see cref="LoaderManifest.ModFolders"/>: the patches apply to data of this mod and of the ones before it.</summary>
        public int Order { get; set; }
        /// <summary>The mod's dw2modlauncher.json "patchMissing" (error, warning or info), or null: what a patch naming an entity that no data defines counts as.</summary>
        public string OnMissing { get; set; }
        /// <summary>Paths as the game process sees them (Z:\... under Proton).</summary>
        public List<string> Files { get; set; } = new List<string>();
    }

    /// <summary>A font bundle shipped by a mod: the game's --font looks in data/db/bundles only, so the loader serves Name*.bundle from Folder.</summary>
    public class LoaderManifestFont
    {
        public string DisplayName { get; set; }
        /// <summary>Bundle name without extension, e.g. RussianFont.</summary>
        public string Name { get; set; }
        /// <summary>The mod's content folder as the game process sees it.</summary>
        public string Folder { get; set; }
    }

    /// <summary>A mod's replacement for a text file the game reads from its data folder; the last mod in load order wins per Relative.</summary>
    public class LoaderManifestTextFile
    {
        /// <summary>Path below the data folder with forward slashes, e.g. Hints.txt or dialog/zenox.txt.</summary>
        public string Relative { get; set; }
        /// <summary>The mod's file as the game process sees it.</summary>
        public string Path { get; set; }
    }

    public class LoaderManifestEntry
    {
        /// <summary>The path as the game process sees it (Z:\... under Proton); this is what the loader reads.</summary>
        public string DllPath { get; set; }
        /// <summary>The same file as the launcher itself sees it; not written to the manifest.</summary>
        [JsonIgnore]
        public string HostDllPath { get; set; }
        public string EntryType { get; set; }
        public string SettingsJson { get; set; }
        /// <summary>Text files of the mods this mod depends on that it asked for (dw2modlauncher.json "dependencies" "needs"), keyed "mod/file name" as the mod wrote them; passed as the second argument of InitWithOptions(string, IReadOnlyDictionary).</summary>
        public Dictionary<string, string> Files { get; set; } = new Dictionary<string, string>();
        public string DisplayName { get; set; }
        /// <summary>The launcher's <see cref="ModInfo.Key"/> for the mod; the observed-hooks file names its patch owners by it.</summary>
        public string ModKey { get; set; }
        /// <summary>The mod's version as the launcher knows it (mod.json), recorded with the observed hooks.</summary>
        public string ModVersion { get; set; }
        /// <summary>The mod's content folder as the game process sees it: a Harmony patch whose code lives below it belongs to the mod.</summary>
        public string ModFolder { get; set; }
    }

    /// <summary>One enabled mod as the loader records it in saved games. Version is blank when the mod declares none.</summary>
    public class LoaderManifestInstalledMod
    {
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string WorkshopId { get; set; } = "";
        /// <summary>dw2modlauncher.json "uid" in canonical form; blank when the mod has none.</summary>
        public string Uid { get; set; } = "";
        public bool HasCode { get; set; }
    }
}
