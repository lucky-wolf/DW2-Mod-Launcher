using System.IO;
using System.Linq;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>
    /// Which mods run no code of their own, and what kind of mod each is, for the list's "nothing to trust" mark. Such a mod is never asked about (trust is for code) and is
    /// trusted automatically. A mod counts as code when it holds any DLL at all or its dw2modlauncher.json names an injection DLL; this errs towards "code" (a DLL the launcher
    /// would not load still gets no mark), never the other way.
    /// </summary>
    public static class NoCodeKinds
    {
        public const string Font = "font";
        public const string Translation = "translation";
        public const string Art = "art";
        public const string Data = "data";

        /// <summary>
        /// The kind of a mod that runs no code: a font (its launcher file names a font), a translation (names a language), art (tagged art), else a data mod; null when the mod
        /// runs code or its launcher file could not be read (<paramref name="meta"/> null with <paramref name="launcherJsonBroken"/>). Throws IOException / UnauthorizedAccessException when the folder cannot be read.
        /// </summary>
        public static string Of(string contentRoot, LauncherMeta meta, bool launcherJsonBroken)
        {
            if (launcherJsonBroken || string.IsNullOrWhiteSpace(contentRoot) || !Directory.Exists(contentRoot)) return null;
            if (meta?.injection != null && !string.IsNullOrWhiteSpace(meta.injection.dll)) return null;
            if (Directory.EnumerateFiles(contentRoot, "*.dll", SearchOption.AllDirectories).Any()) return null;
            if (!string.IsNullOrWhiteSpace(meta?.font)) return Font;
            if (!string.IsNullOrWhiteSpace(meta?.language)) return Translation;
            if (CatalogTags.Normalize(meta?.tags).Contains("art")) return Art;
            return Data;
        }
    }
}
