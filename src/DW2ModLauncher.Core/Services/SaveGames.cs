using System;
using System.IO;
using System.Linq;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>Finds where the saves are and the save the game's own "Continue" would load: the most recently written *.DWGame there.</summary>
    public static class SaveGames
    {
        /// <summary>The note a save-managing mod (dw2modlauncher.json "managesSaves") keeps in the game's own saved games folder; its line "Saves folder: ..." names where the saves really are.</summary>
        public const string NoteName = "Saves are kept elsewhere - see this file.txt";

        private const string FolderPrefix = "Saves folder:";

        /// <summary>
        /// The folder the saves are in: the one the note in the game's own folder names while a save-managing mod is enabled, else the game's own data/SavedGames.
        /// <paramref name="managed"/> says which. A named folder that is gone is still returned, so the caller says so.
        /// </summary>
        public static string Folder(string gameRoot, bool managesSaves, out bool managed)
        {
            managed = false;
            if (string.IsNullOrWhiteSpace(gameRoot)) return null;
            string own = Path.Combine(gameRoot, "data", "SavedGames");
            string note = Path.Combine(own, NoteName);
            if (managesSaves && File.Exists(note))
            {
                foreach (string line in File.ReadLines(note))
                {
                    if (!line.StartsWith(FolderPrefix, StringComparison.Ordinal)) continue;
                    string named = line.Substring(FolderPrefix.Length).Trim();
                    if (named.Length > 0) { managed = true; return named; }
                }
            }
            return own;
        }

        /// <summary>The newest save in <paramref name="dir"/>, or null when there is none.</summary>
        public static FileInfo Latest(string dir)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return null;
                return new DirectoryInfo(dir).EnumerateFiles("*.DWGame", SearchOption.TopDirectoryOnly)
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        /// <summary>The newest save's name without extension, or null when there is none.</summary>
        public static string LatestName(string dir)
        {
            FileInfo newest = Latest(dir);
            return newest == null ? null : Path.GetFileNameWithoutExtension(newest.Name);
        }
    }
}
