using System.Collections.Generic;

namespace DW2ModLauncher.Loader
{
    // Mirrors DW2ModLauncher.Core.Models.LoaderManifest field-for-field. Kept as a separate,
    // dependency-free copy on purpose: this project must not ProjectReference Core/App, since it
    // runs injected into the game process and has to stay minimal (BCL + System.Text.Json only).
    public class LoaderManifest
    {
        public List<LoaderManifestEntry> Entries { get; set; } = new List<LoaderManifestEntry>();
        public List<LoaderManifestPatchSet> Patches { get; set; } = new List<LoaderManifestPatchSet>();
        public List<string> ModFolders { get; set; } = new List<string>();
        public List<LoaderManifestInstalledMod> InstalledMods { get; set; } = new List<LoaderManifestInstalledMod>();
        public List<LoaderManifestFont> Fonts { get; set; } = new List<LoaderManifestFont>();
        public List<LoaderManifestTextFile> TextFiles { get; set; } = new List<LoaderManifestTextFile>();
        public bool GalactopediaReplacesVanilla { get; set; }
        public List<string> ChannelProblems { get; set; } = new List<string>();
        public string LogDirectory { get; set; }
        public string DisplayRect { get; set; }
        public string DisplayAdapter { get; set; }
        public int DisplayRefresh { get; set; }
        public string ObservedHooksPath { get; set; }
        public Dictionary<string, string> Strings { get; set; } = new Dictionary<string, string>();
    }

    public class LoaderManifestTextFile
    {
        public string Relative { get; set; }
        public string Path { get; set; }
    }

    public class LoaderManifestPatchSet
    {
        public string DisplayName { get; set; }
        public int Order { get; set; }
        public string OnMissing { get; set; }
        public List<string> Files { get; set; } = new List<string>();
    }

    public class LoaderManifestInstalledMod
    {
        public string Folder { get; set; } = "";
        public string Name { get; set; } = "";
        public string Version { get; set; } = "";
        public string WorkshopId { get; set; } = "";
        public string Uid { get; set; } = "";
        public bool HasCode { get; set; }
    }

    public class LoaderManifestFont
    {
        public string DisplayName { get; set; }
        public string Name { get; set; }
        public string Folder { get; set; }
    }

    public class LoaderManifestEntry
    {
        public string DllPath { get; set; }
        public string EntryType { get; set; }
        public string SettingsJson { get; set; }
        public Dictionary<string, string> Files { get; set; } = new Dictionary<string, string>();
        public string DisplayName { get; set; }
        public string ModKey { get; set; }
        public string ModVersion { get; set; }
        public string ModFolder { get; set; }
    }
}
