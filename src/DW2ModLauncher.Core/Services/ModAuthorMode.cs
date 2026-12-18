using System.Collections.Generic;
using System.Linq;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>Whether the player is a mod author, which turns on the findings that only an author can act on (see <see cref="LauncherSettings.AuthorHookDetails"/>).</summary>
    public static class ModAuthorMode
    {
        /// <summary>By elimination: a local mod that is the player's own (the Mine filter: no author named, or the Author name setting) means they make mods; a player whose local mods all name another author does not.</summary>
        public static bool Detect(LauncherSettings settings, IEnumerable<ModInfo> mods)
        {
            return mods.Any(m => !m.IsWorkshop && CatalogAutoUpdate.IsOwn(m, settings.AuthorName));
        }

        /// <summary>The player's choice when they made one, else <see cref="Detect"/>.</summary>
        public static bool IsOn(LauncherSettings settings, IEnumerable<ModInfo> mods)
        {
            return settings.AuthorHookDetails ?? Detect(settings, mods);
        }
    }
}
