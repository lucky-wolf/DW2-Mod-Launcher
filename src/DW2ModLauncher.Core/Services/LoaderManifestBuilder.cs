using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DW2ModLauncher.Core.Models;

namespace DW2ModLauncher.Core.Services
{
    /// <summary>
    /// Builds the manifest DW2ModLauncher.Loader.Entry.Init() reads at --low-level-inject time.
    /// A mod's injection DLLs are inferred (InjectionScanner: a public static "Entry" class with Init()/
    /// InitWithOptions(string)); a dw2modlauncher.json "injection" block in the mod folder overrides that.
    /// mod.json is DW2's own file and is not consulted.
    /// </summary>
    public static class LoaderManifestBuilder
    {
        /// <summary>The key added to every code mod's options JSON: the language the mod's in-game text should speak.</summary>
        public const string LanguageKey = "Language";

        /// <summary>The key added to every code mod's options JSON when the launcher's Log Folder setting is set: that folder (as the game sees it), the one place all code mods write their output. A mod's own output-folder setting still overrides it. Reserved like <see cref="LanguageKey"/>: never stored.</summary>
        public const string ModOutputDirectoryKey = "ModOutputDirectory";

        /// <summary>The key added beside <see cref="LanguageKey"/> to a code mod's options JSON: the full paths (as the game sees them) of the translation files that enabled packs supply for the mod's in-game text, in the order they apply (<see cref="TranslationPacks"/>). Absent when there are none; a mod that does not know it ignores it.</summary>
        public const string TranslationFilesKey = "TranslationFiles";

        /// <summary>
        /// <paramref name="language"/> is the resolved in-game language code (<see cref="WidgetLanguage.Choose"/>). When given, every code mod's
        /// options JSON carries it as <see cref="LanguageKey"/>, whether or not the mod has a settings schema; a schema field of the
        /// same name is overridden. Null leaves the options as they were.
        /// <paramref name="gameRoot"/> is the launcher's game folder, the meaning of %DW2% in a folder/file setting.
        /// <paramref name="modOutputDirectory"/> is the launcher's Log Folder setting; when not blank it is handed to every code mod as <see cref="ModOutputDirectoryKey"/>.
        /// </summary>
        public static LoaderManifest Build(List<ModInfo> orderedEnabledMods, string language = null, string gameRoot = null, string modOutputDirectory = null)
        {
            LoaderManifest manifest = new LoaderManifest();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModInfo mod in orderedEnabledMods ?? new List<ModInfo>())
            {
                string modRoot = mod.ContentRoot ?? mod.Folder;
                manifest.ModFolders.Add(LeafName(mod.Folder ?? modRoot));
                foreach (InjectionTarget target in InjectionScanner.TargetsFor(mod))
                    AddEntry(manifest, seen, mod, modRoot, target.Dll, target.EntryPoint, orderedEnabledMods, language, gameRoot, modOutputDirectory);
                AddPatches(manifest, mod, modRoot, manifest.ModFolders.Count - 1);
                manifest.InstalledMods.Add(new LoaderManifestInstalledMod
                {
                    Folder = LeafName(mod.Folder ?? modRoot),
                    Name = mod.DisplayName ?? mod.Id ?? LeafName(mod.Folder ?? modRoot),
                    Version = mod.Version ?? "",
                    WorkshopId = mod.WorkshopId ?? "",
                    Uid = mod.Uid ?? "",
                    HasCode = InjectionScanner.TargetsFor(mod).Any()
                });
            }
            manifest.Fonts.AddRange(FontsOf(orderedEnabledMods));
            manifest.TextFiles.AddRange(TextFilesOf(orderedEnabledMods));
            manifest.GalactopediaReplacesVanilla = (orderedEnabledMods ?? new List<ModInfo>()).Any(ReplacesGalactopedia);
            manifest.ChannelProblems.AddRange(ModChannels.Problems(orderedEnabledMods ?? new List<ModInfo>(), key => Localization.Get(language ?? "en", key)));
            return manifest;
        }

        /// <summary>
        /// The mods' replacements for the text files the game reads straight from its data folder, bypassing the mod file lookup:
        /// Hints.txt, dialog/*.txt and Galactopedia/**/*.txt. (GameText.txt and SystemNames.txt go through the mod lookup and need nothing.)
        /// For the same file the last mod in load order wins, as for the game's own data files.
        /// A mod that declares a language (dw2modlauncher.json "language": "ja") may name its hints Hints_ja.txt, like GameText_ja.txt:
        /// that file is served as Hints.txt and is preferred over the same mod's plain Hints.txt. Hints files of other languages are not read.
        /// </summary>
        public static List<LoaderManifestTextFile> TextFilesOf(IEnumerable<ModInfo> orderedEnabledMods)
        {
            Dictionary<string, LoaderManifestTextFile> found = new Dictionary<string, LoaderManifestTextFile>(StringComparer.OrdinalIgnoreCase);
            foreach (ModInfo mod in orderedEnabledMods ?? new List<ModInfo>())
            {
                string root = mod.ContentRoot ?? mod.Folder;
                if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
                // A mod that replaces the Galactopedia drops the articles of the mods before it (and the game's own, see the manifest).
                if (ReplacesGalactopedia(mod))
                {
                    foreach (string key in found.Keys.Where(k => k.StartsWith("Galactopedia/", StringComparison.OrdinalIgnoreCase)).ToList()) found.Remove(key);
                }
                string language = LauncherMetaReader.Read(mod)?.language?.Trim();
                string languageHints = null;
                foreach (string file in Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                    if (!string.IsNullOrEmpty(language) && relative.Equals("Hints_" + language + ".txt", StringComparison.OrdinalIgnoreCase)) languageHints = file;
                    bool read = relative.Equals("Hints.txt", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("dialog/", StringComparison.OrdinalIgnoreCase)
                        || relative.StartsWith("Galactopedia/", StringComparison.OrdinalIgnoreCase);
                    if (!read) continue;
                    found[relative] = new LoaderManifestTextFile { Relative = relative, Path = GamePaths.ToGameVisiblePath(Path.GetFullPath(file)) };
                }
                if (languageHints != null) found["Hints.txt"] = new LoaderManifestTextFile { Relative = "Hints.txt", Path = GamePaths.ToGameVisiblePath(Path.GetFullPath(languageHints)) };
            }
            return found.Values.OrderBy(f => f.Relative, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Whether the mod's dw2modlauncher.json says "galactopedia": "replace".</summary>
        public static bool ReplacesGalactopedia(ModInfo mod)
        {
            return string.Equals(LauncherMetaReader.Read(mod)?.galactopedia?.Trim(), "replace", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The mod's XML patch files: every *.xml below its "patches" folder, in ordinal path order. They live there, not in the
        /// mod root, because the game loads root *.xml files as data and would read a partial patch as a whole entity.
        /// </summary>
        public static List<string> PatchFilesOf(string modRoot)
        {
            string dir = string.IsNullOrWhiteSpace(modRoot) ? null : Path.Combine(modRoot, "patches");
            if (dir == null || !Directory.Exists(dir)) return new List<string>();
            List<string> files = new List<string>(Directory.GetFiles(dir, "*.xml", SearchOption.AllDirectories));
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files;
        }

        /// <summary>
        /// The font bundles declared by the mods (dw2modlauncher.json "font"), in the order given. Only plain names count: the value ends up
        /// on the game's command line and in a file name, so anything but letters, digits, '_' and '-' is ignored. A font whose
        /// Name.bundle is not in the mod folder is dropped too: the game would be started with a --font it cannot find (see FontIssues).
        /// </summary>
        public static List<LoaderManifestFont> FontsOf(IEnumerable<ModInfo> orderedEnabledMods)
        {
            List<LoaderManifestFont> fonts = new List<LoaderManifestFont>();
            foreach (ModInfo mod in orderedEnabledMods ?? new List<ModInfo>())
            {
                string name = LauncherMetaReader.Read(mod)?.font?.Trim();
                string root = mod.ContentRoot ?? mod.Folder;
                if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(root) || !IsPlainName(name)) continue;
                if (!File.Exists(Path.Combine(root, name + ".bundle"))) continue;
                fonts.Add(new LoaderManifestFont
                {
                    DisplayName = mod.DisplayName ?? mod.Id,
                    Name = name,
                    Folder = GamePaths.ToGameVisiblePath(Path.GetFullPath(root))
                });
            }
            return fonts;
        }

        /// <summary>
        /// What is wrong with the declared fonts, for the pre-launch warnings: a declared font whose bundle file is missing from its
        /// mod ("missing"), and a font that loses to a later mod's different font, since the game takes only one ("overridden").
        /// Each tuple is (kind, mod display name, font name, name of the winning font or null).
        /// </summary>
        public static List<(string Kind, string Mod, string Font, string Winner)> FontIssues(IEnumerable<ModInfo> orderedEnabledMods)
        {
            List<(string Kind, string Mod, string Font, string Winner)> issues = new List<(string Kind, string Mod, string Font, string Winner)>();
            List<ModInfo> mods = (orderedEnabledMods ?? new List<ModInfo>()).ToList();
            foreach (ModInfo mod in mods)
            {
                string name = LauncherMetaReader.Read(mod)?.font?.Trim();
                string root = mod.ContentRoot ?? mod.Folder;
                if (string.IsNullOrEmpty(name) || string.IsNullOrWhiteSpace(root) || !IsPlainName(name)) continue;
                if (!File.Exists(Path.Combine(root, name + ".bundle"))) issues.Add(("missing", mod.DisplayName ?? mod.Id, name, null));
            }
            List<LoaderManifestFont> fonts = FontsOf(mods);
            LoaderManifestFont winner = fonts.LastOrDefault();
            foreach (LoaderManifestFont f in fonts)
            {
                if (winner != null && !string.Equals(f.Name, winner.Name, StringComparison.OrdinalIgnoreCase)) issues.Add(("overridden", f.DisplayName, f.Name, winner.Name));
            }
            return issues;
        }

        /// <summary>The font bundle to start the game with: the last declared in load order, or null.</summary>
        public static string ActiveFont(IEnumerable<ModInfo> orderedEnabledMods)
        {
            return FontsOf(orderedEnabledMods).LastOrDefault()?.Name;
        }

        private static bool IsPlainName(string name)
        {
            if (name.Length == 0 || !char.IsAsciiLetterOrDigit(name[0])) return false;
            foreach (char c in name)
            {
                if (!(c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9' || c == '_' || c == '-')) return false;
            }
            return true;
        }

        private static string LeafName(string folder)
        {
            return Path.GetFileName((folder ?? string.Empty).TrimEnd('/', (char)92));
        }

        private static void AddPatches(LoaderManifest manifest, ModInfo mod, string modRoot, int order)
        {
            List<string> files = PatchFilesOf(modRoot);
            if (files.Count == 0) return;
            LoaderManifestPatchSet set = new LoaderManifestPatchSet { DisplayName = mod.DisplayName ?? mod.Id, Order = order, OnMissing = LauncherMetaReader.Read(mod)?.patchMissing?.Trim() };
            foreach (string file in files)
                set.Files.Add(GamePaths.ToGameVisiblePath(Path.GetFullPath(file)));
            manifest.Patches.Add(set);
        }

        /// <summary>
        /// A copy of the mod's values in which every folder/file setting that names a %TOKEN% folder (see <see cref="PathTokens"/>) holds the real
        /// path as the game sees it, so a mod only ever gets a plain path. A bad token is the user's (or the schema author's) mistake: it throws,
        /// naming the mod and setting, rather than starting the game with a path the user did not choose.
        /// </summary>
        private static JsonObject ExpandPathSettings(ModInfo mod, ModSettingsSchema schema, JsonObject values, string gameRoot)
        {
            JsonObject expanded = JsonNode.Parse(values.ToJsonString()).AsObject();
            foreach (ModSettingsField field in schema.Fields)
            {
                ModSettingKind kind = ModSettingsValues.KindOf(field);
                if ((kind != ModSettingKind.Folder && kind != ModSettingKind.File) || string.IsNullOrWhiteSpace(field.Key)) continue;
                string text = expanded[field.Key]?.ToString();
                if (!PathTokens.HasToken(text))
                {
                    // a plain path the player picked is a host path; under Proton the game sees the host's root as Z: (a blank stays blank)
                    if (!string.IsNullOrWhiteSpace(text)) expanded[field.Key] = GamePaths.ToGameVisiblePath(text.Trim());
                    continue;
                }
                PathExpansion path = PathTokens.ExpandForGame(text, gameRoot);
                if (!path.Ok) throw new PathTokenException(mod.DisplayName ?? mod.Id, field.Key, text, path);
                expanded[field.Key] = path.Path;
            }
            return expanded;
        }

        private static void AddEntry(LoaderManifest manifest, HashSet<string> seen, ModInfo mod, string modRoot, string dllRelative, string entryPoint, IList<ModInfo> enabled, string language, string gameRoot, string modOutputDirectory)
        {
            if (string.IsNullOrWhiteSpace(modRoot) || string.IsNullOrWhiteSpace(dllRelative) || string.IsNullOrWhiteSpace(entryPoint)) return;
            string full = Path.GetFullPath(Path.Combine(modRoot, dllRelative.Replace('/', Path.DirectorySeparatorChar)));
            if (!seen.Add(full + "!" + entryPoint)) return;

            string settingsJson = null;
            ModSettingsSchema schema = ModSettingsSchemaReader.Read(modRoot);
            if (schema != null)
                settingsJson = ExpandPathSettings(mod, schema, ModSettingsStore.GetOrCreateValues(mod, schema), gameRoot).ToJsonString();
            bool hasLanguage = !string.IsNullOrWhiteSpace(language);
            bool hasOutput = !string.IsNullOrWhiteSpace(modOutputDirectory);
            if (hasLanguage || hasOutput)
            {
                JsonObject options = settingsJson == null ? new JsonObject() : JsonNode.Parse(settingsJson).AsObject();
                if (hasLanguage)
                {
                    options[LanguageKey] = language.Trim();
                    List<string> translations = TranslationPacks.FilesFor(enabled, mod, TranslationPacks.Status, language);
                    if (translations.Count > 0)
                        options[TranslationFilesKey] = new JsonArray(translations.Select(f => (JsonNode)JsonValue.Create(GamePaths.ToGameVisiblePath(Path.GetFullPath(f)))).ToArray());
                }
                if (hasOutput) options[ModOutputDirectoryKey] = GamePaths.ToGameVisiblePath(modOutputDirectory.Trim());
                settingsJson = options.ToJsonString();
            }

            manifest.Entries.Add(new LoaderManifestEntry
            {
                DllPath = GamePaths.ToGameVisiblePath(full),
                HostDllPath = full,
                EntryType = entryPoint,
                SettingsJson = settingsJson,
                Files = ModChannels.FilesFor(mod, enabled),
                DisplayName = mod.DisplayName ?? mod.Id,
                ModKey = mod.Key,
                ModVersion = mod.Version,
                ModFolder = GamePaths.ToGameVisiblePath(Path.GetFullPath(modRoot))
            });
        }
    }
}
