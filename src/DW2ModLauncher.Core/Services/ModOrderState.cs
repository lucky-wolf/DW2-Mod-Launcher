using System;
using System.Collections.Generic;
using System.Linq;
using DW2ModLauncher.Core.Models;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>
    /// DW2's own mods.json load order as last read, plus the rules for deciding whether a mod counts as
    /// enabled. mods.json is the only authority, as it is for the game: a mod it does not list is not enabled,
    /// and with no mods.json no mod is.
    /// </summary>
    public class ModOrderState
    {
        public List<string> Order { get; set; } = new List<string>();
        public bool FileFound { get; set; }
        public bool ReadFailed { get; set; }

        public int IndexOf(string token)
        {
            return Order == null ? -1 : Order.FindIndex(x => string.Equals(x, token, StringComparison.OrdinalIgnoreCase));
        }

        public bool Contains(string token) { return IndexOf(token) >= 0; }

        public bool IsSelected(ModInfo mod, LauncherSettings settings)
        {
            return mod != null && !string.IsNullOrWhiteSpace(mod.ActiveToken) && Contains(mod.ActiveToken);
        }

        // Red conflicts are based only on the authoritative enabled set.
        // Installed but disabled Workshop/local copies must not participate.
        public bool IsEnabledForConflict(ModInfo mod, LauncherSettings settings)
        {
            return IsSelected(mod, settings);
        }
    }
}
