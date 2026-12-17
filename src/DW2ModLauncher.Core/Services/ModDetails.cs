using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Publishing;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>The text shown in a mod's details panel. Localised through the supplied lookup. No UI.</summary>
    public static class ModDetails
    {
        /// <summary>
        /// What the mod declares in dw2modlauncher.json about other mods, as "label: value" lines with who is on the other end among the enabled mods (in load order):
        /// the channels it receives and who supplies them, the channels it provides and who receives them, and its dependencies.
        /// File channels come from dw2modlauncher.json, live channels from the hooks manifest <paramref name="declaredHooks"/> returns (null: none).
        /// Empty when it declares nothing.
        /// </summary>
        public static string BuildLinks(ModInfo mod, IList<ModInfo> orderedEnabled, Func<string, string> t, Func<ModInfo, HookManifest> declaredHooks = null, ObservedHooksFile observed = null)
        {
            return string.Join("\n", BuildLinkLines(mod, orderedEnabled, t, declaredHooks, observed).Select(l => l.Text));
        }

        /// <summary>The lines of <see cref="BuildLinks"/>, each with whether it is met (shown with a green check mark) or unmet and required (shown in red).</summary>
        public static List<DetailLine> BuildLinkLines(ModInfo mod, IList<ModInfo> orderedEnabled, Func<string, string> t, Func<ModInfo, HookManifest> declaredHooks = null, ObservedHooksFile observed = null)
        {
            List<DetailLine> lines = new List<DetailLine>();
            Func<IEnumerable<ModInfo>, string> names = mods => string.Join(t("ListSeparator"), mods.Select(m => m.DisplayName ?? m.Id));
            if (!string.IsNullOrWhiteSpace(mod.MinLauncherVersion))
            {
                bool tooOld = LauncherRequirement.IsUnmet(mod);
                lines.Add(new DetailLine(NamedText.Fill(t(tooOld ? "LinkLauncherTooOld" : "LinkLauncherNeeds"), ("Version", mod.MinLauncherVersion.Trim()), ("Current", AppVersion.Display)), tooOld ? LineState.Unmet : LineState.Met));
            }
            foreach (string channel in (mod.Receives ?? new List<string>()).Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                List<ModInfo> providers = orderedEnabled.Where(m => m != mod && (m.Provides ?? new List<LauncherProvision>())
                    .Any(p => p != null && string.Equals(p.channel?.Trim(), channel, StringComparison.OrdinalIgnoreCase))).ToList();
                LineState supplied = providers.Count == 0 ? LineState.None : LineState.Met;
                lines.Add(new DetailLine(NamedText.Fill(t("LinkReceives"), ("Channel", channel)), supplied));
                lines.Add(new DetailLine(providers.Count == 0 ? t("LinkProvidersNone") : NamedText.Fill(t("LinkProviders"), ("Mods", names(providers))), supplied));
            }
            foreach (LauncherProvision provision in mod.Provides ?? new List<LauncherProvision>())
            {
                if (provision == null || string.IsNullOrWhiteSpace(provision.channel)) continue;
                string channel = provision.channel.Trim();
                List<ModInfo> receivers = orderedEnabled.Where(m => m != mod && (m.Receives ?? new List<string>())
                    .Any(c => string.Equals(c?.Trim(), channel, StringComparison.OrdinalIgnoreCase))).ToList();
                LineState taken = receivers.Count == 0 ? LineState.None : LineState.Met;
                lines.Add(new DetailLine(NamedText.Fill(t("LinkProvides"), ("Channel", channel)), taken));
                lines.Add(new DetailLine(receivers.Count == 0 ? t("LinkReceiversNone") : NamedText.Fill(t("LinkReceivers"), ("Mods", names(receivers))), taken));
            }
            // Live channels (declared in dw2modlauncher.hooks.json) read the same to the player as file channels: what the mod takes, what it gives, who is on the other end.
            foreach (string role in new[] { "consumes", "provides" })
            {
                string otherRole = role == "consumes" ? "provides" : "consumes";
                foreach (string channel in LiveChannelNames(mod, role, declaredHooks, observed))
                {
                    List<ModInfo> others = orderedEnabled.Where(m => m != mod && LiveChannelNames(m, otherRole, declaredHooks, observed).Contains(channel, StringComparer.OrdinalIgnoreCase)).ToList();
                    LineState met = others.Count == 0 ? LineState.None : LineState.Met;
                    bool receives = role == "consumes";
                    lines.Add(new DetailLine(NamedText.Fill(t(receives ? "LinkReceives" : "LinkProvides"), ("Channel", channel)), met));
                    lines.Add(new DetailLine(others.Count == 0 ? t(receives ? "LinkProvidersNone" : "LinkReceiversNone") : NamedText.Fill(t(receives ? "LinkProviders" : "LinkReceivers"), ("Mods", names(others))), met));
                }
            }
            foreach (LauncherDependency dep in mod.Dependencies ?? new List<LauncherDependency>())
            {
                if (!ModDependencies.NamesAMod(dep)) continue;
                if (ModDependencies.Find(orderedEnabled, dep) != null) lines.Add(new DetailLine(NamedText.Fill(t("LinkDependsOn"), ("Mod", ModDependencies.Label(dep))), LineState.Met));
                else lines.Add(new DetailLine(NamedText.Fill(t("LinkDependsOnNotEnabled"), ("Mod", ModDependencies.Label(dep))), dep.required ? LineState.Unmet : LineState.None));
            }
            // Load order the mod insists on: met when the other mod is enabled and on the right side, unmet when it is on the wrong side, plain when it is not enabled.
            foreach (LauncherDependency dep in mod.Dependencies ?? new List<LauncherDependency>())
            {
                if (!ModDependencies.NamesAMod(dep)) continue;
                ModInfo other = ModDependencies.Find(orderedEnabled, dep);
                int own = orderedEnabled.IndexOf(mod);
                foreach (bool after in new[] { true, false })
                {
                    if (after ? !dep.loadAfter : !dep.loadBefore) continue;
                    string key = after ? "LinkLoadsAfter" : "LinkLoadsBefore";
                    if (other == null || other == mod || own < 0) { lines.Add(new DetailLine(NamedText.Fill(t(key + "NotEnabled"), ("Mod", ModDependencies.Label(dep))), LineState.None)); continue; }
                    bool inOrder = after ? orderedEnabled.IndexOf(other) < own : orderedEnabled.IndexOf(other) > own;
                    lines.Add(new DetailLine(NamedText.Fill(t(inOrder ? key : key + "Wrong"), ("Mod", other.DisplayName ?? other.Id)), inOrder ? LineState.Met : LineState.Unmet));
                }
            }
            // music is merged with the other mods' at runtime, so it is information, never a conflict (ModMusic)
            ConflictAnalyzer.EnumeratePaths(mod);
            if (mod.MusicFileCount > 0)
            {
                lines.Add(new DetailLine(NamedText.Fill(t("MusicMerged"), ("Count", mod.MusicFileCount))));
                if (mod.MusicUnleveledCount > 0) lines.Add(new DetailLine(NamedText.Fill(t("MusicUnleveled"), ("Count", mod.MusicUnleveledCount))));
            }
            return lines;
        }

        /// <summary>
        /// The live channels the mod has for a role ("provides" or "consumes"), by name: those it declares in its hooks manifest, plus those the last
        /// game session saw it use, when that session ran the installed version of the mod (so a mod that ships no manifest still shows its channels).
        /// A manifest that cannot be read is reported by the hook analysis, so it declares none here.
        /// </summary>
        private static List<string> LiveChannelNames(ModInfo mod, string role, Func<ModInfo, HookManifest> declaredHooks, ObservedHooksFile observed)
        {
            HookManifest manifest = declaredHooks?.Invoke(mod);
            IEnumerable<string> names = (manifest?.Channels ?? new List<DeclaredChannel>())
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.Name) && string.Equals(c.Role, role, StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Name);
            if (observed?.Channels != null && HookOverlapAnalyzer.Observes(observed, mod))
            {
                names = names.Concat(role == "provides"
                    ? (observed.Channels.Provided ?? new List<ObservedChannelProvisionInfo>()).Where(c => string.Equals(c?.ProviderKey, mod.Key, StringComparison.OrdinalIgnoreCase)).Select(c => c.Channel)
                    : (observed.Channels.Consumed ?? new List<ObservedChannelUseInfo>()).Where(c => string.Equals(c?.ConsumerKey, mod.Key, StringComparison.OrdinalIgnoreCase)).Select(c => c.Channel));
            }
            return names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The mod's description as written (BBCode): the long descriptionFile overrides the short mod.json description; Steam's text only fills in when neither is local. Empty when there is none.</summary>
        public static string Description(ModInfo mod)
        {
            string description = !string.IsNullOrWhiteSpace(mod.DescriptionOverride) ? mod.DescriptionOverride
                : !string.IsNullOrWhiteSpace(mod.WorkshopDescription) ? mod.WorkshopDescription : mod.Description;
            return string.IsNullOrWhiteSpace(description) ? "" : description.Trim();
        }

        /// <summary>The plain lines under the description (tools, documents, conflicts, Workshop info). The description itself is <see cref="Description"/>, shown as BBCode.</summary>
        public static string BuildText(ModInfo mod, bool isSelected, Func<string, string> t)
        {
            StringBuilder b = new StringBuilder();
            // Source and enabled state are not repeated here: the list already shows the state, and SourceText sits above this text.
            if (mod.IncludedTools != null && mod.IncludedTools.Count > 0)
            {
                b.AppendLine();
                b.AppendLine(NamedText.Fill(t("IncludedToolsLabel"), ("Count", mod.IncludedTools.Count)));
                foreach (string tool in mod.IncludedTools) b.AppendLine("  • " + tool);
            }
            if (mod.IncludedDocuments != null && mod.IncludedDocuments.Count > 0)
            {
                b.AppendLine();
                b.AppendLine(NamedText.Fill(t("IncludedDocuments"), ("Count", mod.IncludedDocuments.Count)));
                foreach (string document in mod.IncludedDocuments) b.AppendLine("  • " + document);
            }

            if (isSelected && mod.ConflictFiles != null && mod.ConflictFiles.Count > 0)
            {
                b.AppendLine();
                b.AppendLine(t("ConflictFilesHeader"));
                foreach (string file in mod.ConflictFiles.Take(8)) b.AppendLine("  • " + file);
                if (mod.ConflictFiles.Count > 8) b.AppendLine("  " + NamedText.Fill(t("MoreItems"), ("Count", mod.ConflictFiles.Count - 8)));
            }

            if (mod.IsWorkshop)
            {
                b.AppendLine();
                // "Update available" is in the problems callout and "up to date" is the healthy default, so only the unknown case is worth a line.
                if (mod.UpdateState != "update" && mod.UpdateState != "current")
                    b.AppendLine(t("WorkshopStateUnknown"));

                if (mod.LocalWorkshopTimeUpdated > 0)
                    b.AppendLine(NamedText.Fill(t("LocalUpdate"), ("Time", WorkshopUpdateService.UnixTimeText(mod.LocalWorkshopTimeUpdated))));
                if (mod.RemoteWorkshopTimeUpdated > 0)
                    b.AppendLine(NamedText.Fill(t("SteamUpdate"), ("Time", WorkshopUpdateService.UnixTimeText(mod.RemoteWorkshopTimeUpdated))));

                b.AppendLine();
                if (mod.WorkshopFileSize > 0) b.AppendLine(NamedText.Fill(t("FileSize"), ("Bytes", mod.WorkshopFileSize)));
                if (!string.IsNullOrWhiteSpace(mod.WorkshopCreator)) b.AppendLine(NamedText.Fill(t("CreatorSteamID"), ("Id", mod.WorkshopCreator)));
                if (mod.WorkshopTimeCreated > 0) b.AppendLine(NamedText.Fill(t("Created"), ("Time", WorkshopUpdateService.UnixTimeText(mod.WorkshopTimeCreated))));
                if (!string.IsNullOrWhiteSpace(mod.WorkshopTags)) b.AppendLine(NamedText.Fill(t("Tags"), ("Tags", mod.WorkshopTags)));
            }
            return b.ToString();
        }

        /// <summary>The short status line for a published local mod ("Status: up to date"), or "" when the mod has no publish state.</summary>
        public static string PublishStatusShort(ModInfo mod, Func<string, string> t)
        {
            switch (mod.PublishStatus)
            {
                case PublishStatus.Unpublished: return t("PublishStateUnpublished");
                case PublishStatus.Unknown: return t("PublishStateUnknown");
                case PublishStatus.Current: return NamedText.Fill(t("PublishStateCurrent"), ("When", PublishedWhen(mod)));
                case PublishStatus.Changed: return t("PublishStateChanged");
                default: return "";
            }
        }

        /// <summary>When the last publish happened: the date, plus the time if that was today. Empty when unknown.</summary>
        public static string PublishedWhen(ModInfo mod)
        {
            if (!mod.PublishedUtc.HasValue) return "";
            DateTime local = mod.PublishedUtc.Value.ToLocalTime();
            return local.ToString(local.Date == DateTime.Today ? "g" : "d", System.Globalization.CultureInfo.CurrentCulture);
        }

        /// <summary>What the status means in a sentence ("3 files changed since the last publish on ..."), or "" when there is no publish state.</summary>
        public static string PublishStatusSentence(ModInfo mod, Func<string, string> t)
        {
            string when = PublishedWhen(mod);
            switch (mod.PublishStatus)
            {
                case PublishStatus.Unpublished: return t("PublishStateUnpublishedDetail");
                case PublishStatus.Unknown: return t("PublishStateUnknownDetail");
                case PublishStatus.Current: return NamedText.Fill(t("PublishStateCurrentDetail"), ("When", when));
                case PublishStatus.Changed: return NamedText.Fill(t("PublishStateChangedDetail"), ("Count", mod.UnpublishedChanges.Count), ("When", when));
                default: return "";
            }
        }

        /// <summary>
        /// For a modified mod: first (when the mod's changelog.txt has unreleased lines) a "Change log:" heading with those lines indented under it,
        /// then the sentence ("N files changed since ...") heading up to <paramref name="maxFiles"/> of the changed files, one per line; for a tooltip.
        /// <paramref name="includeChangeLog"/> false leaves the change log out (the publish dialog shows it in its own section).
        /// </summary>
        public static string PublishStatusTooltip(ModInfo mod, Func<string, string> t, int maxFiles = 12, bool includeChangeLog = true)
        {
            string text = PublishStatusSentence(mod, t);
            if (mod.PublishStatus != PublishStatus.Changed) return text;
            string notes = includeChangeLog ? ModChangelog.UnreleasedText(mod.ContentRoot ?? mod.Folder) : "";
            if (notes.Length > 0)
                text = NamedText.Fill(t("PublishStateChangeLog"), ("Notes", string.Join("\n", notes.Split('\n').Select(l => "  " + l)))) + "\n\n" + text;
            text += "\n" + string.Join("\n", mod.UnpublishedChanges.Take(maxFiles).Select(c => "  " + c));
            if (mod.UnpublishedChanges.Count > maxFiles) text += "\n  " + NamedText.Fill(t("MoreItems"), ("Count", mod.UnpublishedChanges.Count - maxFiles));
            return text;
        }

        /// <summary>
        /// Where the mod comes from: "MyMod" for a local mod (the path under the managed mods folder, so nested folders show, and
        /// nothing about where that folder is), "Steam Workshop" for a Workshop item. The source name when the folder is unknown.
        /// </summary>
        public static string SourceText(ModInfo mod, string managedModsRoot)
        {
            if (mod.IsWorkshop || string.IsNullOrWhiteSpace(mod.Folder)) return mod.SourceName ?? "";
            string folder = Path.GetFileName(mod.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(managedModsRoot) && ModFileImporter.IsInside(managedModsRoot, mod.Folder))
                folder = Path.GetRelativePath(managedModsRoot, mod.Folder);
            return folder.Length == 0 ? mod.SourceName ?? "" : folder;
        }

        /// <summary>The Workshop item id: the folder name of a Workshop copy, or the id a publish wrote into mod.json. Null for an unpublished local mod.</summary>
        public static string WorkshopId(ModInfo mod)
        {
            string id = mod.IsWorkshop ? mod.Id : mod.WorkshopId;
            return string.IsNullOrWhiteSpace(id) ? null : id.Trim();
        }

        /// <summary>
        /// The lines of the coloured callout shown under the title: whatever is actually wrong with the mod.
        /// Empty when there is nothing to flag, so a clean mod shows no box at all.
        /// </summary>
        /// <summary>
        /// The problems of <see cref="BuildProblems"/> split by level, so the details can show a conflict callout and a caution callout apart:
        /// conflicts are what makes the mod's health a conflict (high-risk file clashes, hook conflicts, enabled twice), the rest are cautions.
        /// Both empty when <paramref name="severity"/> is below caution.
        /// </summary>
        public static (List<string> Conflicts, List<string> Cautions) BuildProblemGroups(ModInfo mod, int severity, Func<string, string> t, int maxFiles = 15)
        {
            List<string> conflicts = new List<string>(), cautions = new List<string>();
            if (severity < 2) return (conflicts, cautions);
            if (mod.HighRiskConflictCount > 0 || mod.LowRiskConflictCount > 0)
            {
                List<string> files = mod.HighRiskConflictCount > 0 ? conflicts : cautions;
                files.Add(string.Join("\n", ConflictFileLines(mod, t, maxFiles)));
            }
            foreach (string note in mod.HookNotes ?? new List<string>()) (mod.HookConflictNotes != null && mod.HookConflictNotes.Contains(note) ? conflicts : cautions).Add(note);
            if (mod.EnabledCopyCount > 0) conflicts.Add(t("EnabledMoreThanOnce"));
            if (mod.IdenticalFileCount > 0) cautions.Add(NamedText.Fill(t("SamePathAndIdenticalContent"), ("Count", mod.IdenticalFileCount)));
            if (mod.IsWorkshop && mod.UpdateState == "update") cautions.Add(t("SteamWorkshopUpdateAvailable"));
            if (mod.CatalogUpdateVersion != null) cautions.Add(NamedText.Fill(t("CatalogUpdateAvailable"), ("Version", mod.CatalogUpdateVersion)));
            if (LauncherRequirement.IsUnmet(mod)) conflicts.Add(NamedText.Fill(t("LauncherTooOld"), ("Required", mod.MinLauncherVersion), ("Current", AppVersion.Display)));
            foreach (string problem in mod.DependencyProblems ?? new List<string>()) cautions.Add(problem);
            if (mod.ModJsonError != null) cautions.Add(NamedText.Fill(t("ModJsonNotValid"), ("Problem", mod.ModJsonError)));
            if (mod.LauncherJsonError != null) cautions.Add(NamedText.Fill(t("LauncherJsonNotValid"), ("Problem", mod.LauncherJsonError)));
            return (conflicts, cautions);
        }

        /// <summary>
        /// The drill-down of the file conflicts: each other mod that ships a differing copy, with how many files, then those files (data files first).
        /// The count and the mods are in the header, so nothing here repeats them.
        /// </summary>
        private static List<string> ConflictFileLines(ModInfo mod, Func<string, string> t, int maxFiles)
        {
            List<string> lines = new List<string>();
            SortedDictionary<string, List<string>> byMod = new SortedDictionary<string, List<string>>(StringComparer.CurrentCultureIgnoreCase);
            Dictionary<string, ModInfo> modOf = new Dictionary<string, ModInfo>(StringComparer.CurrentCultureIgnoreCase);
            foreach (string file in mod.ConflictFiles ?? new List<string>())
            {
                List<ModInfo> others;
                if (mod.ConflictOwners == null || !mod.ConflictOwners.TryGetValue(file, out others) || others.Count == 0) others = new List<ModInfo>();
                foreach (ModInfo other in others)
                {
                    string name = other.DisplayName ?? other.Id ?? "?";
                    List<string> list;
                    if (!byMod.TryGetValue(name, out list)) byMod[name] = list = new List<string>();
                    list.Add(file);
                    modOf[name] = other;
                }
            }
            foreach (KeyValuePair<string, List<string>> kv in byMod)
            {
                List<string> files = kv.Value
                    .OrderBy(f => Path.GetExtension(f).Equals(".xml", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                // the one later in the load order is the one the game uses, for every file the two share
                ModInfo other = modOf.TryGetValue(kv.Key, out ModInfo found) ? found : null;
                bool weWin = other == null || other.LoadOrderRank <= mod.LoadOrderRank;
                lines.Add(NamedText.Fill(t("ConflictModWinner"), ("Mod", kv.Key), ("Outcome", t(weWin ? "ConflictWeWin" : "ConflictWeLose"))));
                lines.AddRange(files.Take(maxFiles).Select(f => "   " + f));
                if (files.Count > maxFiles) lines.Add("   " + NamedText.Fill(t("ConflictMoreFiles"), ("Count", files.Count - maxFiles)));
            }
            return lines;
        }

        public static List<string> BuildProblems(ModInfo mod, int severity, Func<string, string> t, int maxFiles = 15)
        {
            List<string> lines = new List<string>();
            if (severity < 2) return lines;
            if (mod.HighRiskConflictCount > 0 || mod.LowRiskConflictCount > 0)
            {
                lines.AddRange(ConflictFileLines(mod, t, maxFiles));
                lines.Add(t("ConflictWinnerExplain"));
            }
            foreach (string note in mod.HookNotes ?? new List<string>()) lines.Add(note);
            if (mod.EnabledCopyCount > 0) lines.Add(t("EnabledMoreThanOnce"));
            if (mod.IdenticalFileCount > 0) lines.Add(NamedText.Fill(t("SamePathAndIdenticalContent"), ("Count", mod.IdenticalFileCount)));
            if (mod.IsWorkshop && mod.UpdateState == "update") lines.Add(t("SteamWorkshopUpdateAvailable"));
            if (mod.CatalogUpdateVersion != null) lines.Add(NamedText.Fill(t("CatalogUpdateAvailable"), ("Version", mod.CatalogUpdateVersion)));
            if (LauncherRequirement.IsUnmet(mod)) lines.Add(NamedText.Fill(t("LauncherTooOld"), ("Required", mod.MinLauncherVersion), ("Current", AppVersion.Display)));
            foreach (string problem in mod.DependencyProblems ?? new List<string>()) lines.Add(problem);
            if (mod.ModJsonError != null) lines.Add(NamedText.Fill(t("ModJsonNotValid"), ("Problem", mod.ModJsonError)));
            if (mod.LauncherJsonError != null) lines.Add(NamedText.Fill(t("LauncherJsonNotValid"), ("Problem", mod.LauncherJsonError)));
            return lines;
        }
    }

    public static class ModDocuments
    {
        /// <summary>
        /// The full path of one of the mod's included documents, or null if it doesn't exist or would resolve
        /// outside the mod's own folder (e.g. "../../something").
        /// </summary>
        public static string ResolveSafe(ModInfo mod, string selected)
        {
            string root = !string.IsNullOrWhiteSpace(mod.ContentRoot) ? mod.ContentRoot : mod.Folder;
            if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(selected)) return null;
            string fullPath = Path.GetFullPath(Path.Combine(root, selected));
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return fullPath.StartsWith(fullRoot, comparison) && File.Exists(fullPath) ? fullPath : null;
        }
    }
}

namespace DW2ModLauncher.Core.Services
{
    public enum LineState { None, Met, Unmet }

    /// <summary>One line of a mod's links in the details pane and whether what it asks for is there.</summary>
    public sealed class DetailLine
    {
        public DetailLine(string text, LineState state = LineState.None) { Text = text; State = state; }
        public string Text { get; }
        public LineState State { get; }
        public bool IsMet { get { return State == LineState.Met; } }
        public bool IsUnmet { get { return State == LineState.Unmet; } }
    }
}
