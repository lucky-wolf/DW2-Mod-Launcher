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
                    if (named.Length > 0) { managed = true; return ToHostPath(named, gameRoot, OperatingSystem.IsWindows()); }
                }
            }
            return own;
        }

        /// <summary>
        /// A folder as the game wrote it, as the launcher can open it. The note is written by the game, so under Proton it holds a Windows path (<c>Z:\home\me\Saves</c>,
        /// or <c>C:\users\steamuser\Documents\...</c> inside the Wine prefix); on Linux that is mapped back: Z: is the host's root, C: the prefix's drive_c, any other
        /// letter the prefix's dosdevices entry. A Windows host, or a path that already is a host path, is returned as it is.
        /// </summary>
        internal static string ToHostPath(string gamePath, string gameRoot, bool hostIsWindows)
        {
            if (hostIsWindows || gamePath.Length < 3 || !char.IsAsciiLetter(gamePath[0]) || gamePath[1] != ':' || (gamePath[2] != '\\' && gamePath[2] != '/')) return gamePath;
            string rest = gamePath.Substring(3).Replace('\\', '/');
            char drive = char.ToLowerInvariant(gamePath[0]);
            if (drive == 'z') return "/" + rest;
            string driveC = PathTokens.ProtonDriveC(gameRoot);
            if (driveC == null) return gamePath;
            string prefix = driveC.TrimEnd('/', '\\');
            if (drive == 'c') return prefix + "/" + rest;
            // the prefix folder is drive_c's parent; Wine keeps each other drive as a link in its dosdevices folder
            return prefix.Substring(0, prefix.Length - "drive_c".Length) + "dosdevices/" + drive + ":/" + rest;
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
