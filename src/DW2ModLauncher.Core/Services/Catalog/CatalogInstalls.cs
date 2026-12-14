using System;
using System.Collections.Generic;
using System.IO;
using DW2ModLauncher.Core.Models;

namespace DW2ModLauncher.Core.Services.Catalog
{
    /// <summary>What the launcher knows about a mod it took from the mod catalog (GitHub): the version it holds and when it was installed (null when only recognized, not installed by this launcher).</summary>
    public class CatalogInstallRecord
    {
        public string Version { get; set; }
        public DateTime? InstalledUtc { get; set; }
    }

    /// <summary>
    /// The launcher's own record of which local mods came from the catalog, kept in the launcher settings and never in the mod's folder (a signed mod's files
    /// must stay as signed). A mod is "from GitHub" when it is local, not the player's own, and has a record here; the record is made when the launcher
    /// installs or updates it, or when a check finds a local mod by someone else whose uid is in the catalog index.
    /// </summary>
    public static class CatalogInstalls
    {
        /// <summary>The record's key: the mod's uid, or the folder name for a mod that has none.</summary>
        public static string Key(string uid, string folder)
        {
            if (!string.IsNullOrWhiteSpace(uid)) return uid.Trim().ToLowerInvariant();
            string name = string.IsNullOrWhiteSpace(folder) ? "" : Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return name.Length == 0 ? null : "folder:" + name.ToLowerInvariant();
        }

        public static bool IsFromCatalog(Dictionary<string, CatalogInstallRecord> records, ModInfo mod)
        {
            if (records == null || mod == null || mod.IsWorkshop) return false;
            string key = Key(mod.Uid, mod.Folder);
            return key != null && records.ContainsKey(key);
        }

        /// <summary>Notes an install or update that just happened. Returns true when the records changed.</summary>
        public static bool RecordInstall(Dictionary<string, CatalogInstallRecord> records, string uid, string folder, string version, DateTime nowUtc)
        {
            string key = Key(uid, folder);
            if (key == null) return false;
            records[key] = new CatalogInstallRecord { Version = version, InstalledUtc = nowUtc };
            return true;
        }

        /// <summary>Notes a local mod found to be the catalog's (same uid) that no record covers yet; its install time stays unknown. Returns true when the records changed.</summary>
        public static bool RecordRecognized(Dictionary<string, CatalogInstallRecord> records, ModInfo mod)
        {
            string key = Key(mod.Uid, mod.Folder);
            if (key == null || records.ContainsKey(key)) return false;
            records[key] = new CatalogInstallRecord { Version = mod.Version };
            return true;
        }
    }
}
