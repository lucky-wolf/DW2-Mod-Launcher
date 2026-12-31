using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DW2ModLauncher.Core.Diagnostics;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services;
using DW2ModLauncher.Core.Services.Catalog;
using DW2ModLauncher.Core.Services.Publishing;
using DW2ModLauncher.Core.Services.Signing;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    /// <summary>The Settings tab: folders, launch arguments, profiles and snapshots.</summary>
    public class SettingsViewModel : ViewModelBase
    {
        private readonly MainViewModel main;
        private string gameRoot = "";
        private string workshopRoot = "";
        private string managedRoot = "";
        private string profileName = "";
        /// <summary>
        /// The default profile's "saved" copy: what the live list (mods.json) held when it became the default profile, or at the last
        /// Save / launch. Null while a named profile is active. Edits write mods.json at once, so this is what Revert restores.
        /// </summary>
        private List<string> defaultBaseline;

        public SettingsViewModel(MainViewModel main)
        {
            this.main = main;
            ResetCommand = new RelayCommand(delegate
            {
                // puts every box of the general page back to its default: detected game, workshop and mod roots, the log folder back to the game's data/Logs,
                // and the launch options off. The authoring page shares the view model and keeps what it holds. Nothing is saved until OK.
                var keep = new LauncherSettings
                {
                    DescriptionExtension = descriptionExtension,
                    AuthorName = authorName,
                    AutoUpdateDescription = autoUpdateDescription,
                    LinkOptionalModsOnSteam = linkOptionalMods,
                    TrimSteamLinks = trimSteamLinks,
                    PublishNewModsPublic = publishNewModsPublic,
                    OpenSteamPageAfterPublish = openSteamPage,
                    PublishToGitHub = publishToGitHub,
                    SignMods = signMods,
                };
                var detected = new LauncherSettings { AutoSaveProfileOnExit = true };
                SteamSwitch.Resolve(detected); // on exactly when a Steam install is found, which also finds the Workshop folder
                PathDetector.Detect(detected, true);
                SetPathFields(detected);
                DescriptionExtension = ModDescriptionFile.NormalizeExtension(keep.DescriptionExtension);
                AuthorName = keep.AuthorName;
                AutoUpdateDescription = keep.AutoUpdateDescription;
                LinkOptionalMods = keep.LinkOptionalModsOnSteam;
                TrimSteamLinks = keep.TrimSteamLinks;
                PublishNewModsPublic = keep.PublishNewModsPublic;
                OpenSteamPageIndex = (int)keep.OpenSteamPageAfterPublish;
                PublishToGitHub = keep.PublishToGitHub;
                SignMods = keep.SignMods;
            });
            BrowseGameCommand = new RelayCommand(async delegate { string p = await Browse(gameRoot); if (p != null) GameRoot = p; });
            BrowseWorkshopCommand = new RelayCommand(async delegate { string p = await Browse(workshopRoot); if (p != null) WorkshopRoot = p; });
            BrowseManagedCommand = new RelayCommand(async delegate { string p = await Browse(managedRoot); if (p != null) ManagedRoot = p; });
            BrowseLogFolderCommand = new RelayCommand(async delegate { string p = await Browse(logFolder); if (p != null) LogFolder = p; });
            SaveProfileCommand = new RelayCommand(SaveProfile, () => profileIsDirty);
            RevertProfileCommand = new RelayCommand(RevertProfile, () => profileIsDirty);
            SaveProfileAsCommand = new RelayCommand(SaveProfileAs);
            RenameProfileCommand = new RelayCommand(RenameProfile, () => HasProfile);
            NewProfileCommand = new RelayCommand(NewProfile);
            DeleteProfileCommand = new RelayCommand(DeleteProfile, () => HasProfile);
            CreateKeyCommand = new RelayCommand(CreateKey);
            ExportKeyCommand = new RelayCommand(ExportKey, () => authorKey != null);
            ImportKeyCommand = new RelayCommand(ImportKey);
            CopyFingerprintCommand = new RelayCommand(CopyFingerprint, () => authorKey != null);
            LinkSteamCommand = new RelayCommand(LinkSteam, () => authorKey != null && authorKey.SteamId == null && steamEnabled);
        }

        public LocalizedStrings L { get { return main.L; } }

        // ---- Mod signing (docs/plans/mod-signing.md). The key buttons act at once (they write the key file); only the switch waits for OK.

        public RelayCommand CreateKeyCommand { get; }
        public RelayCommand ExportKeyCommand { get; }
        public RelayCommand ImportKeyCommand { get; }
        public RelayCommand CopyFingerprintCommand { get; }
        public RelayCommand LinkSteamCommand { get; }
        private bool signMods;
        /// <summary>Sign the mods this author publishes. Off by default.</summary>
        public bool SignMods { get { return signMods; } set { Set(ref signMods, value); } }
        private AuthorKey authorKey;
        private string keyProblem;

        /// <summary>The line under the switch: who the key is for and its fingerprint, that there is none, or why the stored one cannot be used.</summary>
        public string KeyStatus
        {
            get
            {
                if (keyProblem != null) return main.T("SigningKeyBroken", ("Problem", keyProblem));
                if (authorKey == null) return main.T("SigningKeyNone");
                return authorKey.SteamId == null
                    ? main.T("SigningKeyInfo", ("Author", authorKey.Author), ("Fingerprint", AuthorKey.Fingerprint(authorKey.KeyId)))
                    : main.T("SigningKeyInfoSteam", ("Author", authorKey.Author), ("Fingerprint", AuthorKey.Fingerprint(authorKey.KeyId)), ("SteamId", authorKey.SteamId));
            }
        }

        private void RefreshKey()
        {
            authorKey = null;
            keyProblem = null;
            try { authorKey = AuthorKeyStore.Load(UserDataRoot.Get()); }
            catch (InvalidDataException ex)
            {
                Logger.LogException("Load author key", ex);
                keyProblem = ex.Message;
            }
            Raise(nameof(KeyStatus));
            ExportKeyCommand.RaiseCanExecuteChanged();
            CopyFingerprintCommand.RaiseCanExecuteChanged();
            LinkSteamCommand.RaiseCanExecuteChanged();
        }

        /// <summary>Whether a key (usable or not) is there to lose: replacing it asks first.</summary>
        private bool HasKeyToLose { get { return authorKey != null || keyProblem != null; } }

        private async Task<bool> ConfirmReplaceKeyAsync(string newFingerprint)
        {
            if (!HasKeyToLose) return true;
            string message = authorKey == null
                ? main.T("SigningReplaceBrokenConfirm")
                : main.T("SigningReplaceConfirm", ("Fingerprint", AuthorKey.Fingerprint(authorKey.KeyId)));
            return await main.Dialogs.ConfirmAsync(message, "DW2 Mod Launcher", main.T("Yes"), main.T("No"));
        }

        /// <summary>
        /// When a usable key is being replaced by another, offers to have the old one sign the handover (docs/plans/mod-signing.md, key succession), so players who trusted it
        /// follow the move without being asked again. Returns <paramref name="replacement"/> with the handover when the author agrees, else as it was.
        /// </summary>
        private async Task<AuthorKey> OfferHandoverAsync(AuthorKey replacement)
        {
            if (authorKey == null || authorKey.KeyId == replacement.KeyId) return replacement;
            if (!await main.Dialogs.ConfirmAsync(main.T("SigningHandoverConfirm", ("OldKey", AuthorKey.Fingerprint(authorKey.KeyId)), ("Key", AuthorKey.Fingerprint(replacement.KeyId))), "DW2 Mod Launcher", main.T("Yes"), main.T("No")))
                return replacement;
            try { return replacement.TakingOverFrom(authorKey, DateTime.UtcNow); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is System.Security.Cryptography.CryptographicException)
            {
                Logger.LogException("Hand over the author key", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningHandoverFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
                return replacement;
            }
        }

        private async Task CreateKey()
        {
            string author = (authorName ?? "").Trim();
            if (author.Length == 0) { await main.Dialogs.ShowMessageAsync(main.T("SigningNeedAuthor"), "DW2 Mod Launcher"); return; }
            if (!await ConfirmReplaceKeyAsync(null)) return;
            try
            {
                // With Steam on, the key is made for the account logged in to Steam here, so every signature names it (Steam's own login file; no network).
                SteamLoginAccount account = steamEnabled ? await FindSteamAccountAsync() : null;
                AuthorKey key = await OfferHandoverAsync(AuthorKey.Generate(author, account?.SteamId));
                AuthorKeyStore.Save(UserDataRoot.Get(), key);
                RefreshKey();
                main.SetStatus(main.T("SigningCreated", ("Fingerprint", AuthorKey.Fingerprint(key.KeyId))));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.Cryptography.CryptographicException)
            {
                Logger.LogException("Create author key", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningCreateFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        /// <summary>The account logged in to Steam on this computer, or null (after saying why) when there is none or its file cannot be read.</summary>
        private async Task<SteamLoginAccount> FindSteamAccountAsync()
        {
            try
            {
                SteamLoginAccount account = SteamLoginUser.FindMostRecent();
                if (account == null) await main.Dialogs.ShowMessageAsync(main.T("SigningNoSteamAccount"), "DW2 Mod Launcher");
                return account;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Find the logged-in Steam account", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningSteamUnreadable", ("Problem", ex.Message)), "DW2 Mod Launcher");
                return null;
            }
        }

        private async Task LinkSteam()
        {
            if (authorKey == null || authorKey.SteamId != null) return;
            SteamLoginAccount account = await FindSteamAccountAsync();
            if (account == null) return;
            if (!await main.Dialogs.ConfirmAsync(main.T("SigningLinkConfirm", ("Name", account.PersonaName), ("SteamId", account.SteamId)), "DW2 Mod Launcher", main.T("Yes"), main.T("No"))) return;
            try
            {
                AuthorKey linked = authorKey.WithSteamId(account.SteamId);
                AuthorKeyStore.Save(UserDataRoot.Get(), linked);
                RefreshKey();
                main.SetStatus(main.T("SigningLinked", ("SteamId", account.SteamId)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException)
            {
                Logger.LogException("Link author key to Steam", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningLinkFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        private async Task ExportKey()
        {
            if (authorKey == null) return;
            // A passphrase keeps the file safe wherever it ends up; an author who puts it straight into a password manager can skip it, knowing what that means.
            int how = await main.Dialogs.ChooseAsync(main.T("SigningExportChoice"), main.T("SigningExportTitle"), new[] { main.T("SigningExportWithPassphrase"), main.T("SigningExportNoPassphrase"), main.T("Cancel") });
            if (how != 0 && how != 1) return;
            string passphrase = null;
            if (how == 0)
            {
                passphrase = await main.Dialogs.PromptTextAsync(main.T("SigningExportTitle"), main.T("SigningPassphrasePrompt", ("Count", AuthorKey.MinPassphraseLength)), "", main.T("OK"), main.T("Cancel"),
                    typed => AuthorKey.PassphraseProblem(typed) == null ? "" : main.T("SigningPassphraseTooShort", ("Count", AuthorKey.MinPassphraseLength)),
                    null, typed => AuthorKey.PassphraseProblem(typed) != null, true);
                if (passphrase == null) return;
                string again = await main.Dialogs.PromptTextAsync(main.T("SigningExportTitle"), main.T("SigningPassphraseAgain"), "", main.T("OK"), main.T("Cancel"),
                    typed => typed == passphrase || typed.Length == 0 ? "" : main.T("SigningPassphraseDiffers"), null, typed => typed != passphrase, true);
                if (again == null) return;
            }
            string folder = await main.Dialogs.PickFolderAsync(main.T("SigningExportFolder"), null);
            if (folder == null) return;
            string name = new string(authorKey.Author.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c).ToArray()) + "-author-key.dw2key";
            string path = Path.Combine(folder, name);
            if (File.Exists(path) && !await main.Dialogs.ConfirmAsync(main.T("SigningExportExists", ("File", path)), "DW2 Mod Launcher", main.T("Yes"), main.T("No"))) return;
            try
            {
                string text = passphrase == null ? authorKey.ExportUnprotected() : await Task.Run(() => authorKey.ExportEncrypted(passphrase));
                File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
                main.SetStatus(main.T(passphrase == null ? "SigningExportedPlain" : "SigningExported", ("File", path)));
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.Cryptography.CryptographicException)
            {
                Logger.LogException("Export author key", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningExportFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        private async Task ImportKey()
        {
            string path = await main.Dialogs.PickFileAsync(main.T("SigningImportPick"), null, main.T("SigningKeyFiles"), "*.dw2key", "*.json");
            if (path == null) return;
            string text;
            try { text = File.ReadAllText(path, System.Text.Encoding.UTF8); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Read author key file", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningImportFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
                return;
            }
            string passphrase = null;
            if (AuthorKey.NeedsPassphrase(text))
            {
                passphrase = await main.Dialogs.PromptTextAsync(main.T("SigningImportTitle"), main.T("SigningImportPassphrase"), "", main.T("OK"), main.T("Cancel"), null, null, null, true);
                if (passphrase == null) return;
            }
            try
            {
                AuthorKey key = await Task.Run(() => AuthorKey.Import(text, passphrase));
                if (!await ConfirmReplaceKeyAsync(AuthorKey.Fingerprint(key.KeyId))) return;
                key = await OfferHandoverAsync(key);
                AuthorKeyStore.Save(UserDataRoot.Get(), key);
                RefreshKey();
                main.SetStatus(main.T("SigningImported", ("Fingerprint", AuthorKey.Fingerprint(key.KeyId))));
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Import author key", ex);
                await main.Dialogs.ShowMessageAsync(main.T("SigningImportFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        private async Task CopyFingerprint()
        {
            if (authorKey == null) return;
            try
            {
                await main.Dialogs.CopyTextAsync(AuthorKey.Fingerprint(authorKey.KeyId));
                main.SetStatus(main.T("SigningFingerprintCopied"));
            }
            catch (InvalidOperationException ex)
            {
                Logger.LogException("Copy fingerprint", ex);
                await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        public RelayCommand ResetCommand { get; }
        public RelayCommand BrowseGameCommand { get; }
        public RelayCommand BrowseWorkshopCommand { get; }
        public RelayCommand BrowseManagedCommand { get; }
        public RelayCommand BrowseLogFolderCommand { get; }
        public RelayCommand SaveProfileCommand { get; }
        public RelayCommand RevertProfileCommand { get; }
        public RelayCommand SaveProfileAsCommand { get; }
        public RelayCommand RenameProfileCommand { get; }
        public RelayCommand NewProfileCommand { get; }
        public RelayCommand DeleteProfileCommand { get; }

        public ObservableCollection<string> ProfileNames { get; } = new ObservableCollection<string>();

        public string GameRoot { get { return gameRoot; } set { if (Set(ref gameRoot, value)) Raise(nameof(CommandPreview)); } }
        public string WorkshopRoot { get { return workshopRoot; } set { Set(ref workshopRoot, value); } }
        public string ManagedRoot { get { return managedRoot; } set { Set(ref managedRoot, value); } }
        private string logFolder = "";
        /// <summary>Where the loader writes its logs; blank = the game's data/Logs folder.</summary>
        public string LogFolder { get { return logFolder; } set { Set(ref logFolder, value); } }
        private string descriptionExtension = ModDescriptionFile.DefaultExtension;
        /// <summary>Extension for the description file of a mod that names none (a dot is added if missing); typed freely or picked from <see cref="DescriptionExtensions"/>.</summary>
        public string DescriptionExtension { get { return descriptionExtension; } set { Set(ref descriptionExtension, value); } }
        private bool autoUpdateDescription = true;
        /// <summary>Publishing an update also sends the description when it differs from the Steam page.</summary>
        public bool AutoUpdateDescription { get { return autoUpdateDescription; } set { Set(ref autoUpdateDescription, value); } }
        private bool linkOptionalMods = true;
        /// <summary>Publishing also links a mod's optional dependencies on its Steam page.</summary>
        public bool LinkOptionalMods { get { return linkOptionalMods; } set { Set(ref linkOptionalMods, value); } }
        private bool publishNewModsPublic;
        /// <summary>A mod new to the Workshop is published public instead of private.</summary>
        public bool PublishNewModsPublic { get { return publishNewModsPublic; } set { Set(ref publishNewModsPublic, value); } }
        private bool trimSteamLinks;
        /// <summary>Publishing removes Steam dependency links the mod no longer lists.</summary>
        public bool TrimSteamLinks { get { return trimSteamLinks; } set { Set(ref trimSteamLinks, value); } }
        private bool steamHelperProcess;
        /// <summary>Steam calls run in a short-lived helper process instead of one connection held while the launcher runs.</summary>
        public bool SteamHelperProcess { get { return steamHelperProcess; } set { if (Set(ref steamHelperProcess, value)) Raise(nameof(SteamHelperChecked)); } }
        /// <summary>What the helper checkbox shows: unchecked (and greyed out) while Steam is off; the saved choice comes back when Steam is on again.</summary>
        public bool SteamHelperChecked { get { return steamEnabled && steamHelperProcess; } set { if (steamEnabled) SteamHelperProcess = value; } }
        private bool clearCrashIndication;
        /// <summary>Launching the game first deletes its crashed-last-session marker so it does not ask.</summary>
        public bool ClearCrashIndication { get { return clearCrashIndication; } set { Set(ref clearCrashIndication, value); } }
        private bool skipSplash;
        private bool catalogEnabled = true;
        private bool steamEnabled = true;
        private bool publishToGitHub;
        private bool authorHookDetails;
        private string catalogUrl = "";
        /// <summary>The game starts with its --skip-splash switch, so the splash screen is not shown.</summary>
        public bool SteamEnabled { get { return steamEnabled; } set { if (Set(ref steamEnabled, value)) { LinkSteamCommand?.RaiseCanExecuteChanged(); Raise(nameof(SteamHelperChecked)); } } }
        public bool PublishToGitHub { get { return publishToGitHub; } set { Set(ref publishToGitHub, value); } }
        /// <summary>Show code-hook cautions as well as conflicts. Starts as what the launcher decided (the player has mods of their own) or what they chose.</summary>
        public bool AuthorHookDetails { get { return authorHookDetails; } set { Set(ref authorHookDetails, value); } }
        public bool CatalogEnabled { get { return catalogEnabled; } set { Set(ref catalogEnabled, value); } }
        /// <summary>The catalog address box; empty means the built-in address.</summary>
        public string CatalogUrl { get { return catalogUrl; } set { Set(ref catalogUrl, value ?? ""); } }
        public string CatalogDefaultUrl { get { return CatalogClient.DefaultUrl; } }
        public bool SkipSplash { get { return skipSplash; } set { if (Set(ref skipSplash, value)) Raise(nameof(CommandPreview)); } }
        private GameGraphics graphics = GameGraphics.Auto;
        /// <summary>The 3D engine drop-down: Auto, then DirectX 11, Vulkan 2, Vulkan 1 (the order of the <see cref="GameGraphics"/> numbers).</summary>
        public List<string> GraphicsChoices
        {
            get { return new List<string> { main.T("SettingsGraphicsAuto"), main.T("SettingsGraphicsDirectX11"), main.T("SettingsGraphicsVulkan2"), main.T("SettingsGraphicsVulkan1") }; }
        }
        public int GraphicsIndex { get { return (int)graphics; } set { if (value >= 0 && Set(ref graphics, (GameGraphics)value)) { Raise(); Raise(nameof(CommandPreview)); } } }
        private string gameMonitor = "";
        private List<string> monitorLabels = new List<string>();
        private List<DisplayInfo> monitors = new List<DisplayInfo>();
        /// <summary>The Game monitor row is shown on Windows only; under Proton the game's window is not ours to place.</summary>
        public bool ShowGameMonitor { get { return OperatingSystem.IsWindows(); } }
        /// <summary>"Automatic", then the monitors of this machine; a saved choice that is no longer connected is listed last, marked, never swapped for another monitor.</summary>
        public List<string> GameMonitorChoices
        {
            get
            {
                List<string> choices = new List<string> { main.T("SettingsGameMonitorAutomatic") };
                choices.AddRange(monitorLabels);
                if (gameMonitor.Length > 0 && !monitorLabels.Exists(l => string.Equals(l, gameMonitor, StringComparison.OrdinalIgnoreCase)))
                    choices.Add(main.T("SettingsGameMonitorMissing", ("Monitor", gameMonitor)));
                return choices;
            }
        }
        public int GameMonitorIndex
        {
            get
            {
                if (gameMonitor.Length == 0) return 0;
                int at = monitorLabels.FindIndex(l => string.Equals(l, gameMonitor, StringComparison.OrdinalIgnoreCase));
                return at >= 0 ? at + 1 : monitorLabels.Count + 1;
            }
            set
            {
                if (value < 0) return;
                if (value == 0) gameMonitor = "";
                else if (value <= monitorLabels.Count) gameMonitor = monitorLabels[value - 1];
                Raise();
            }
        }
        private string gameVideoCard = "";
        private List<string> cardNames = new List<string>();
        /// <summary>"Automatic" (the card cabled to the monitor), then the video cards of this machine; a saved card that is gone is listed last, marked, never swapped for another.</summary>
        public List<string> GameVideoCardChoices
        {
            get
            {
                List<string> choices = new List<string> { main.T("SettingsGameVideoCardAutomatic") };
                choices.AddRange(cardNames);
                if (gameVideoCard.Length > 0 && !cardNames.Exists(c => string.Equals(c, gameVideoCard, StringComparison.OrdinalIgnoreCase)))
                    choices.Add(main.T("SettingsGameVideoCardMissing", ("Card", gameVideoCard)));
                return choices;
            }
        }
        public int GameVideoCardIndex
        {
            get
            {
                if (gameVideoCard.Length == 0) return 0;
                int at = cardNames.FindIndex(c => string.Equals(c, gameVideoCard, StringComparison.OrdinalIgnoreCase));
                return at >= 0 ? at + 1 : cardNames.Count + 1;
            }
            set
            {
                if (value < 0) return;
                if (value == 0) gameVideoCard = "";
                else if (value <= cardNames.Count) gameVideoCard = cardNames[value - 1];
                Raise();
            }
        }
        private bool autoSaveProfileOnLaunch = true;
        /// <summary>Launching the game with unsaved profile edits saves them instead of asking.</summary>
        public bool AutoSaveProfileOnLaunch { get { return autoSaveProfileOnLaunch; } set { Set(ref autoSaveProfileOnLaunch, value); } }
        private bool autoSaveProfileOnExit;
        /// <summary>Exiting with unsaved profile edits saves them instead of asking.</summary>
        public bool AutoSaveProfileOnExit { get { return autoSaveProfileOnExit; } set { Set(ref autoSaveProfileOnExit, value); } }
        private OpenSteamPageAfterPublish openSteamPage = OpenSteamPageAfterPublish.Prompt;
        /// <summary>The "after publishing" choice, as the index of <see cref="OpenSteamPageChoices"/> (same order as the enum).</summary>
        public int OpenSteamPageIndex { get { return (int)openSteamPage; } set { if (value >= 0 && Set(ref openSteamPage, (OpenSteamPageAfterPublish)value)) Raise(); } }
        public List<string> OpenSteamPageChoices
        {
            get { return new List<string> { main.T("SettingsOpenSteamPagePrompt"), main.T("SettingsOpenSteamPageAlways"), main.T("SettingsOpenSteamPageNever") }; }
        }
        /// <summary>Whether the in-game widget follows the enabled translation mod (true) or the launcher's own language (false).</summary>
        public bool WidgetLanguageFromMods
        {
            get { return main.WidgetLanguageFromMods; }
            set { if (!value) return; main.WidgetLanguageFromMods = true; Raise(); Raise(nameof(WidgetLanguageFromLauncher)); }
        }

        /// <summary>The other radio button of the pair: the widget uses the launcher's own language.</summary>
        public bool WidgetLanguageFromLauncher
        {
            get { return !main.WidgetLanguageFromMods; }
            set { if (!value) return; main.WidgetLanguageFromMods = false; Raise(); Raise(nameof(WidgetLanguageFromMods)); }
        }
        private string authorName = "";
        /// <summary>The user's author name, stamped into mods they create or publish.</summary>
        public string AuthorName { get { return authorName; } set { Set(ref authorName, value); } }
        public List<string> DescriptionExtensions { get; } = new List<string> { ".bbcode", ".txt" };
        private bool refreshingProfiles;
        /// <summary>
        /// The selected (active) profile; selecting one in the UI switches to it. With no named profile active this is the
        /// "(default profile)" entry, and selecting that detaches the live list from its named profile.
        /// </summary>
        public string ProfileName
        {
            get { return HasProfile ? profileName : DefaultProfileLabel; }
            set
            {
                if (refreshingProfiles || string.IsNullOrWhiteSpace(value)) return;
                if (IsDefaultProfileLabel(value))
                {
                    if (HasProfile) _ = DetachProfileAsync();
                    return;
                }
                if (value == profileName) return;
                _ = SwitchProfileAsync(value);
            }
        }

        public string CommandPreview
        {
            get
            {
                ProcessStartInfo psi = GameLauncher.BuildStartInfo(gameRoot, GameLauncher.BuildArguments(main.LaunchMode, LoaderManifestBuilder.ActiveFont(main.OrderedEnabledMods()), skipSplash: skipSplash, graphics: graphics));
                return "\"" + psi.FileName + "\"" + (string.IsNullOrWhiteSpace(psi.Arguments) ? "" : " " + psi.Arguments);
            }
        }

        public void UpdateCommandPreview() { Raise(nameof(CommandPreview)); }

        /// <summary>Pulls the current settings into the editable fields.</summary>
        public void LoadFromSettings()
        {
            DiscardPathEdits();
            RefreshProfiles();
            UpdateCommandPreview();
        }

        /// <summary>Puts the saved path settings back into the boxes (Cancel).</summary>
        public void DiscardPathEdits()
        {
            SetPathFields(main.LauncherSettings);
        }

        private void SetPathFields(LauncherSettings s)
        {
            GameRoot = s.GameRoot ?? "";
            WorkshopRoot = s.WorkshopRoot ?? "";
            ManagedRoot = s.ManagedModsRoot ?? "";
            LogFolder = s.LogDirectory ?? "";
            DescriptionExtension = ModDescriptionFile.NormalizeExtension(s.DescriptionExtension);
            AuthorName = s.AuthorName ?? "";
            AutoUpdateDescription = s.AutoUpdateDescription;
            LinkOptionalMods = s.LinkOptionalModsOnSteam;
            TrimSteamLinks = s.TrimSteamLinks;
            PublishNewModsPublic = s.PublishNewModsPublic;
            OpenSteamPageIndex = (int)s.OpenSteamPageAfterPublish;
            AutoSaveProfileOnExit = s.AutoSaveProfileOnExit;
            AutoSaveProfileOnLaunch = s.AutoSaveProfileOnLaunch;
            SteamHelperProcess = s.SteamHelperProcessEnabled;
            ClearCrashIndication = s.ClearCrashIndication;
            SkipSplash = s.SkipSplash;
            GraphicsIndex = (int)s.Graphics;
            CatalogEnabled = s.CatalogEnabled;
            SteamEnabled = s.SteamEnabled == true;
            PublishToGitHub = s.PublishToGitHub;
            AuthorHookDetails = main.IsModAuthor;
            SignMods = s.SignMods;
            RefreshKey();
            CatalogUrl = s.CatalogUrl ?? "";
            gameMonitor = (s.GameMonitor ?? "").Trim();
            gameVideoCard = (s.GameVideoCard ?? "").Trim();
            RefreshMonitors();
        }

        /// <summary>Reads the monitors again (the dialog does this each time it opens, so one plugged in since the launcher started is listed). The choice stays, and is shown by the monitor it names.</summary>
        public void RefreshMonitors()
        {
            monitors = DisplayEnumerator.List();
            monitorLabels = DisplayChoices.Labels(monitors);
            // a choice saved by an earlier version ("monitor on card") is now stored as the monitor alone
            DisplayInfo chosen = DisplayChoices.Find(gameMonitor, monitors);
            if (chosen != null) gameMonitor = monitorLabels[monitors.IndexOf(chosen)];
            cardNames = DisplayEnumerator.ListCards();
            Raise(nameof(GameMonitorChoices));
            Raise(nameof(GameMonitorIndex));
            Raise(nameof(GameVideoCardChoices));
            Raise(nameof(GameVideoCardIndex));
        }

        /// <summary>Writes the editable fields into the settings object without validating (used right before launch).</summary>
        public void CommitToSettings()
        {
            main.SaveSettings();
        }

        private async Task<string> Browse(string start)
        {
            return await main.Dialogs.PickFolderAsync(main.T("SelectGameFolderHint"), start);
        }

        /// <summary>
        /// Validates the path boxes and saves them; false (after telling the user why) when one is invalid. Nothing is written or
        /// rescanned when the boxes still match the saved settings. The settings dialog cannot close until this is true.
        /// </summary>
        public async Task<bool> TrySaveAsync()
        {
            string game = (gameRoot ?? "").Trim();
            string workshop = (workshopRoot ?? "").Trim();
            string managed = (managedRoot ?? "").Trim();
            switch (LauncherSettingsStore.Validate(game, workshop, managed, (logFolder ?? "").Trim(), steamEnabled))
            {
                case SettingsProblem.LogFolderMissing: await main.Dialogs.ShowMessageAsync(main.T("LogFolderMissing"), "DW2 Mod Launcher"); return false;
                case SettingsProblem.GameFolderInvalid: await main.Dialogs.ShowMessageAsync(main.T("SelectGameFolderHint"), "DW2 Mod Launcher"); return false;
                case SettingsProblem.WorkshopFolderMissing: await main.Dialogs.ShowMessageAsync(main.T("WorkshopFolderMissing"), "DW2 Mod Launcher"); return false;
                case SettingsProblem.ManagedFolderMissing: await main.Dialogs.ShowMessageAsync(main.T("TheDW2ModFolderDoesNotExist"), "DW2 Mod Launcher"); return false;
            }
            string log = (logFolder ?? "").Trim();
            LauncherSettings s = main.LauncherSettings;
            string extension = ModDescriptionFile.NormalizeExtension(descriptionExtension);
            DescriptionExtension = extension;
            bool pathsSame = steamEnabled == (s.SteamEnabled == true) && game == s.GameRoot && workshop == s.WorkshopRoot && managed == s.ManagedModsRoot && log == s.LogDirectory;
            string author = (authorName ?? "").Trim();
            AuthorName = author;
            string catalog = (catalogUrl ?? "").Trim();
            if (catalog.Length > 0 && !(Uri.TryCreate(catalog, UriKind.Absolute, out Uri catalogUri) && catalogUri.Scheme == Uri.UriSchemeHttps))
            {
                await main.Dialogs.ShowMessageAsync(main.T("SettingsCatalogUrlInvalid", ("Url", catalog)), "DW2 Mod Launcher");
                return false;
            }
            CatalogUrl = catalog;
            if (pathsSame && extension == ModDescriptionFile.NormalizeExtension(s.DescriptionExtension) && author == (s.AuthorName ?? "") && autoUpdateDescription == s.AutoUpdateDescription && openSteamPage == s.OpenSteamPageAfterPublish && autoSaveProfileOnExit == s.AutoSaveProfileOnExit && autoSaveProfileOnLaunch == s.AutoSaveProfileOnLaunch && steamHelperProcess == s.SteamHelperProcessEnabled && clearCrashIndication == s.ClearCrashIndication && skipSplash == s.SkipSplash && graphics == s.Graphics && catalogEnabled == s.CatalogEnabled && publishToGitHub == s.PublishToGitHub && signMods == s.SignMods && catalog == (s.CatalogUrl ?? "") && gameMonitor == (s.GameMonitor ?? "") && gameVideoCard == (s.GameVideoCard ?? "") && authorHookDetails == main.IsModAuthor) return true;
            s.ClearCrashIndication = clearCrashIndication;
            s.SkipSplash = skipSplash;
            s.Graphics = graphics;
            s.CatalogEnabled = catalogEnabled;
            s.SteamEnabled = steamEnabled;
            s.PublishToGitHub = publishToGitHub;
            s.SignMods = signMods;
            s.AuthorName = author;
            // a choice is stored only when it differs from what the launcher finds by itself, so a player who starts making mods later is detected
            s.AuthorHookDetails = authorHookDetails == main.DetectedModAuthor ? (bool?)null : authorHookDetails;
            main.AuthorModeChanged();
            s.CatalogUrl = catalog.Length == 0 ? null : catalog;
            main.CatalogSettingChanged();
            s.GameMonitor = gameMonitor;
            s.GameVideoCard = gameVideoCard;
            s.AutoSaveProfileOnLaunch = autoSaveProfileOnLaunch;
            s.SteamHelperProcessEnabled = steamHelperProcess;
            ModPublisherFactory.UseHelperProcess = steamHelperProcess;
            ModPublisherFactory.Enabled = steamEnabled;
            s.OpenSteamPageAfterPublish = openSteamPage;
            s.AutoSaveProfileOnExit = autoSaveProfileOnExit;
            s.DescriptionExtension = extension;
            s.AuthorName = author;
            s.AutoUpdateDescription = autoUpdateDescription;
            s.LinkOptionalModsOnSteam = linkOptionalMods;
            s.TrimSteamLinks = trimSteamLinks;
            s.PublishNewModsPublic = publishNewModsPublic;
            if (pathsSame)
            {
                main.SaveSettings();
                return true;
            }
            s.GameRoot = game;
            s.WorkshopRoot = workshop;
            s.ManagedModsRoot = managed;
            s.LogDirectory = log;
            PathDetector.Detect(s, false);
            main.SaveSettings();
            main.Refresh();
            return true;
        }

        /// <summary>Lists DW2's own profiles (mods.&lt;name&gt;.json) and selects the active one from currentProfile.txt.</summary>
        public void RefreshProfiles()
        {
            GameProfileStore store = main.GameProfiles;
            refreshingProfiles = true;
            try
            {
                // Edit the list in place: clearing it makes the ComboBox drop its selection and show a blank name.
                // "(default profile)" always leads the list; it stands for the blank current profile.
                List<string> names = store.ListNames();
                names.Insert(0, DefaultProfileLabel);
                for (int i = ProfileNames.Count - 1; i >= 0; i--)
                    if (!names.Contains(ProfileNames[i])) ProfileNames.RemoveAt(i);
                for (int i = 0; i < names.Count; i++)
                {
                    if (i < ProfileNames.Count && ProfileNames[i] == names[i]) continue;
                    ProfileNames.Remove(names[i]);
                    ProfileNames.Insert(i, names[i]);
                }
                string current = store.ReadCurrent();
                if (store.ReadError != null) main.AddProblem(main.T("ProfilesUnreadable", ("Folder", store.ModsFolder), ("Problem", store.ReadError)));
                profileName = string.IsNullOrWhiteSpace(current) || IsDefaultProfileLabel(current) ? ""
                    : ProfileNames.FirstOrDefault(n => string.Equals(n, current, StringComparison.OrdinalIgnoreCase)) ?? "";
                defaultBaseline = HasProfile ? null : defaultBaseline ?? main.ModOrder.Order.ToList();
                Raise(nameof(ProfileName));
                UpdateProfileCommands();
            }
            finally { refreshingProfiles = false; }
        }

        private bool profileIsDirty;
        /// <summary>Drives the "*" next to the profile name; refreshed by <see cref="RaiseDirty"/> whenever the list or profile changes.</summary>
        public bool ProfileIsDirty { get { return profileIsDirty; } }

        public void RaiseDirty()
        {
            if (Set(ref profileIsDirty, ProfileDirty, nameof(ProfileIsDirty)))
            {
                SaveProfileCommand.RaiseCanExecuteChanged();
                RevertProfileCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Save, Rename and Delete need a selected profile.</summary>
        private bool HasProfile { get { return !string.IsNullOrWhiteSpace(profileName); } }

        private void UpdateProfileCommands()
        {
            SaveProfileCommand.RaiseCanExecuteChanged();
            RenameProfileCommand.RaiseCanExecuteChanged();
            DeleteProfileCommand.RaiseCanExecuteChanged();
            RaiseDirty();
        }

        private async Task<bool> GameClosedAsync()
        {
            if (!GameProcess.IsRunning(main.LauncherSettings.GameRoot)) return true;
            await main.Dialogs.ShowMessageAsync(main.T("CloseGameBeforeProfileSwitch"), "DW2 Mod Launcher");
            return false;
        }

        /// <summary>Selecting a profile makes it the active one: its order becomes mods.json and it is shown for editing.</summary>
        private async Task SwitchProfileAsync(string target)
        {
            GameProfileStore store = main.GameProfiles;
            try
            {
                ModOrderState profile = store.Read(target);
                if (!profile.FileFound) { await main.Dialogs.ShowMessageAsync(main.T("ProfileNotFound"), "DW2 Mod Launcher"); RefreshProfiles(); return; }
                if (!await GameClosedAsync()) { RefreshProfiles(); return; }
                bool dirty = ProfileDirty;
                string current = ProfileName;
                profileName = target; // the ComboBox already shows it; keep the view-model in step (a failure below refreshes it back)
                UpdateProfileCommands();
                if (dirty
                    && !await main.Dialogs.ConfirmAsync(main.T("DiscardUnsavedProfileChanges", ("Profile", current)), main.T("ModProfiles"), main.T("Yes"), main.T("No")))
                {
                    RefreshProfiles();
                    return;
                }
                ModOrderStore.Write(main.ModsJsonPath(), profile.Order);
                store.WriteCurrent(target);
                main.Refresh();
                main.SetStatus(main.T("SwitchedModProfile", ("Profile", target)));
            }
            catch (Exception ex)
            {
                Logger.LogException("Switch profile", ex);
                await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                RefreshProfiles();
            }
        }

        /// <summary>Writes the live mod order into the profile (creating it if new) and makes it the active one.</summary>
        private async Task<bool> WriteProfileAsync(string name)
        {
            GameProfileStore store = main.GameProfiles;
            name = store.CanonicalName(name);
            try
            {
                store.Write(name, main.ModOrder.Order);
                store.WriteCurrent(name);
                RefreshProfiles();
                main.SetStatus(main.T("ModProfileSaved", ("Profile", name)));
                return true;
            }
            catch (Exception ex)
            {
                Logger.LogException("Save profile", ex);
                await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                return false;
            }
        }

        /// <summary>True when the live mod list (mods.json) differs from the selected profile's file (or, in the default profile, from its saved copy).</summary>
        public bool ProfileDirty
        {
            get
            {
                if (!HasProfile) return defaultBaseline != null && !defaultBaseline.SequenceEqual(main.ModOrder.Order, StringComparer.OrdinalIgnoreCase);
                GameProfileStore store = main.GameProfiles;
                return !string.IsNullOrWhiteSpace(profileName) && store.Exists(profileName)
                    && !store.Read(profileName).Order.SequenceEqual(main.ModOrder.Order, StringComparer.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Before launching: unsaved edits are saved to the profile without asking (returns false only if the save fails).
        /// Otherwise the profile on screen is made the active one.
        /// </summary>
        public async Task<bool> ConfirmSaveForLaunchAsync()
        {
            if (string.IsNullOrWhiteSpace(profileName))
            {
                // Launching is a save point for the default profile: the game is about to read exactly this list.
                defaultBaseline = main.ModOrder.Order.ToList();
                RaiseDirty();
                return true;
            }
            if (ProfileDirty)
                return main.LauncherSettings.AutoSaveProfileOnLaunch
                    ? await WriteProfileAsync(profileName)
                    : await AskSaveOrDisconnectAsync(main.T("UnsavedProfileExit", ("Profile", profileName)));
            try { main.GameProfiles.WriteCurrent(profileName); }
            catch (Exception ex) { Logger.LogException("Set active profile before launch", ex); }
            return true;
        }

        /// <summary>On exit with unsaved edits: Save changes / Don't save / cancel the exit (returns false).</summary>
        public async Task<bool> ConfirmSaveForExitAsync()
        {
            if (!ProfileDirty) return true;
            // Chosen in settings: the edits were deliberate, so write them. The default profile has no file; its list is already in mods.json.
            if (main.LauncherSettings.AutoSaveProfileOnExit) return !HasProfile || await WriteProfileAsync(profileName);
            return await AskSaveOrDisconnectAsync(main.T("UnsavedProfileExit", ("Profile", profileName)));
        }

        /// <summary>
        /// Save changes writes the profile. Don't save keeps the live list but makes it the default profile (no active named profile), so it is
        /// no longer tied to the profile it came from. Null from the dialog cancels (returns false).
        /// </summary>
        private async Task<bool> AskSaveOrDisconnectAsync(string message)
        {
            int choice = await main.Dialogs.ChooseAsync(message, main.T("ModProfiles"), new[] { main.T("SaveChanges"), main.T("DontSave"), main.T("Cancel") });
            if (choice == 0) return await WriteProfileAsync(profileName);
            if (choice != 1) return false;
            try
            {
                Disconnect();
            }
            catch (Exception ex) { Logger.LogException("Disconnect profile", ex); }
            return true;
        }

        /// <summary>Discards unsaved edits by reloading the selected profile into mods.json (after a confirm).</summary>
        private async Task RevertProfile()
        {
            string name = ProfileName;
            GameProfileStore store = main.GameProfiles;
            ModOrderState profile = HasProfile ? store.Read(name) : null;
            if (profile != null && !profile.FileFound) { await main.Dialogs.ShowMessageAsync(main.T("ProfileNotFound"), "DW2 Mod Launcher"); return; }
            if (!await GameClosedAsync()) return;
            try
            {
                ModOrderStore.Write(main.ModsJsonPath(), profile != null ? profile.Order : defaultBaseline);
                main.Refresh();
                main.SetStatus(main.T("SwitchedModProfile", ("Profile", name)));
            }
            catch (Exception ex)
            {
                Logger.LogException("Revert profile", ex);
                await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        private async Task SaveProfile()
        {
            if (string.IsNullOrWhiteSpace(profileName))
            {
                // The default profile is backed by mods.json itself, which already holds the live list: saving just accepts it.
                defaultBaseline = main.ModOrder.Order.ToList();
                RaiseDirty();
                main.SetStatus(main.T("ModProfileSaved", ("Profile", ProfileName)));
                return;
            }
            if (!await GameClosedAsync()) return;
            await WriteProfileAsync(profileName);
        }

        /// <summary>DW2's own name for "no named profile": the live list (mods.json) stays, but is tied to nothing.</summary>
        private string DefaultProfileLabel { get { return main.T("UnnamedActive"); } }

        private bool IsDefaultProfileLabel(string text) { return string.Equals((text ?? "").Trim(), DefaultProfileLabel, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Picked from the drop-down: the live list carries on as the default profile, with unsaved edits kept.</summary>
        private async Task DetachProfileAsync()
        {
            if (!await GameClosedAsync()) { RefreshProfiles(); return; }
            try { Disconnect(); main.SetStatus(main.T("ProfileUnlinked")); }
            catch (Exception ex) { Logger.LogException("Disconnect profile", ex); await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher"); RefreshProfiles(); }
        }

        /// <summary>Makes the live list the default profile (no active named profile). The list itself and every profile file are left alone.</summary>
        private void Disconnect()
        {
            main.GameProfiles.WriteCurrent("");
            defaultBaseline = null; // the list being kept becomes the default profile's saved copy
            RefreshProfiles();
        }

        /// <summary>
        /// Asks for a profile name; null if cancelled. Blank to type in. With <paramref name="allowOverwrite"/> the box is also a
        /// drop-down of the existing profiles (minus <paramref name="exclude"/>) and picking or typing one warns it will be
        /// overwritten; without it, an existing name is flagged as taken. <paramref name="unnamedHintKey"/> adds the
        /// "(default profile)" entry with that explanatory note; without it that label is not a legal name.
        /// </summary>
        private async Task<string> AskNewProfileNameAsync(bool allowOverwrite = false, string exclude = null, string own = null, string unnamedHintKey = null)
        {
            GameProfileStore store = main.GameProfiles;
            List<string> choices = allowOverwrite
                ? store.ListNames().Where(n => !string.Equals(n, exclude, StringComparison.OrdinalIgnoreCase)).ToList()
                : null;
            if (choices != null && unnamedHintKey != null) choices.Insert(0, DefaultProfileLabel);
            return await main.Dialogs.PromptTextAsync(main.T("ModProfiles"), main.T("NewProfileNamePrompt"), "", main.T("OK"), main.T("Cancel"),
                typed =>
                {
                    typed = (typed ?? "").Trim();
                    if (typed.Length == 0) return "";
                    if (IsDefaultProfileLabel(typed)) return unnamedHintKey == null ? "" : main.T(unnamedHintKey);
                    return store.Exists(typed) && !string.Equals(typed, own, StringComparison.OrdinalIgnoreCase)
                        ? main.T(allowOverwrite ? "ProfileWillOverwrite" : "ProfileNameExists") : "";
                }, choices,
                typed => IsDefaultProfileLabel(typed) ? unnamedHintKey == null : !allowOverwrite && store.Exists(typed));
        }

        private async Task SaveProfileAs()
        {
            if (!await GameClosedAsync()) return;
            string name = (await AskNewProfileNameAsync(true, null, profileName, "UnnamedSaveAsHint"))?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return;
            if (IsDefaultProfileLabel(name))
            {
                try { Disconnect(); main.SetStatus(main.T("ProfileUnlinked")); }
                catch (Exception ex) { Logger.LogException("Disconnect profile", ex); await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher"); }
                return;
            }
            // Choosing the active profile's own name is just a Save: nothing to warn about.
            bool own = string.Equals(name, profileName, StringComparison.OrdinalIgnoreCase);
            if (!own && main.GameProfiles.Exists(name) && !await main.Dialogs.ConfirmAsync(main.T("OverwriteProfileConfirm", ("Profile", name)), main.T("ModProfiles"), main.T("Yes"), main.T("No"))) return;
            await WriteProfileAsync(name);
        }

        private async Task RenameProfile()
        {
            string old = profileName;
            GameProfileStore store = main.GameProfiles;
            if (string.IsNullOrWhiteSpace(old) || !store.Exists(old)) { await main.Dialogs.ShowMessageAsync(main.T("ProfileNotFound"), "DW2 Mod Launcher"); return; }
            if (!await GameClosedAsync()) return;
            string name = (await AskNewProfileNameAsync(true, old, old, "UnnamedRenameHint"))?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return;
            if (IsDefaultProfileLabel(name))
            {
                // The profile gives up its name: its file goes, and the live list carries on as the default profile.
                if (!await main.Dialogs.ConfirmAsync(main.T("RenameToUnnamedConfirm", ("Profile", old)), main.T("ModProfiles"), main.T("Yes"), main.T("No"))) return;
                try
                {
                    store.Delete(old);
                    Disconnect();
                    main.SetStatus(main.T("ProfileUnlinked"));
                }
                catch (Exception ex)
                {
                    Logger.LogException("Rename profile to unnamed", ex);
                    await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                    RefreshProfiles();
                }
                return;
            }
            // Renaming to its own name changes nothing, so it counts as a Save.
            if (name == old) { await WriteProfileAsync(old); return; }
            bool overwrites = store.Exists(name) && !string.Equals(name, old, StringComparison.OrdinalIgnoreCase);
            if (overwrites && !await main.Dialogs.ConfirmAsync(main.T("OverwriteProfileConfirm", ("Profile", name)), main.T("ModProfiles"), main.T("Yes"), main.T("No"))) return;
            try
            {
                string target = store.CanonicalName(name);
                bool active = string.Equals(store.ReadCurrent(), old, StringComparison.OrdinalIgnoreCase);
                store.Rename(old, name);
                if (active) store.WriteCurrent(overwrites ? target : name);
                RefreshProfiles();
            }
            catch (Exception ex)
            {
                Logger.LogException("Rename profile", ex);
                await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                RefreshProfiles();
            }
        }

        /// <summary>Creates an empty profile and switches to it (so every mod starts disabled).</summary>
        private async Task NewProfile()
        {
            GameProfileStore store = main.GameProfiles;
            if (!await GameClosedAsync()) return;
            string name = (await AskNewProfileNameAsync())?.Trim();
            if (string.IsNullOrWhiteSpace(name)) return;
            if (store.Exists(name)) { await main.Dialogs.ShowMessageAsync(main.T("ProfileNameExists"), "DW2 Mod Launcher"); return; }
            if (ProfileDirty && !await main.Dialogs.ConfirmAsync(main.T("DiscardUnsavedProfileChanges", ("Profile", profileName)), main.T("ModProfiles"), main.T("Yes"), main.T("No"))) return;
            try
            {
                List<string> empty = new List<string>();
                store.Write(name, empty);
                ModOrderStore.Write(main.ModsJsonPath(), empty);
                store.WriteCurrent(name);
                main.Refresh();
                main.SetStatus(main.T("SwitchedModProfile", ("Profile", name)));
            }
            catch (Exception ex)
            {
                Logger.LogException("New profile", ex);
                await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                RefreshProfiles();
            }
        }

        private async Task DeleteProfile()
        {
            string name = profileName;
            GameProfileStore store = main.GameProfiles;
            if (string.IsNullOrWhiteSpace(name) || !store.Exists(name)) { await main.Dialogs.ShowMessageAsync(main.T("ProfileNotFound"), "DW2 Mod Launcher"); return; }
            if (!await GameClosedAsync()) return;
            if (!await main.Dialogs.ConfirmAsync(main.T("DeleteProfileConfirm", ("Profile", name)), main.T("ModProfiles"), main.T("Yes"), main.T("No"))) return;
            try
            {
                int index = store.ListNames().IndexOf(name);
                bool wasActive = string.Equals(store.ReadCurrent(), name, StringComparison.Ordinal);
                store.Delete(name);
                List<string> remaining = store.ListNames();
                if (wasActive) store.WriteCurrent("");
                // Land on the previous profile in the list (or the next one if it was first); the default profile only when none are left.
                if (wasActive && remaining.Count > 0)
                {
                    string next = remaining[Math.Max(0, Math.Min(index - 1, remaining.Count - 1))];
                    ModOrderStore.Write(main.ModsJsonPath(), store.Read(next).Order);
                    store.WriteCurrent(next);
                    main.Refresh();
                    main.SetStatus(main.T("SwitchedModProfile", ("Profile", next)));
                }
                else RefreshProfiles();
            }
            catch (Exception ex) { await main.Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher"); }
        }
    }
}
