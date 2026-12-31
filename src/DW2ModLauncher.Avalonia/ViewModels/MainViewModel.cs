using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using DW2ModLauncher.Avalonia.Services;
using DW2ModLauncher.Avalonia.Views;
using DW2ModLauncher.Core.Diagnostics;
using System.Text.Json.Nodes;
using DW2ModLauncher.Core;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;
using DW2ModLauncher.Core.Services.Publishing;
using DW2ModLauncher.Core.Services.Signing;
using DW2ModLauncher.Core.Services.Updates;
using DW2ModLauncher.Core.Services;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    public class LanguageOption
    {
        public string Code { get; set; }
        public string DisplayName { get; set; }
        public string ShortCode { get { return Code.ToUpperInvariant(); } }
        public override string ToString() { return ShortCode + "  " + DisplayName; }
    }

    /// <summary>Application state and commands behind the main window. All logic that isn't about presentation lives in Core.</summary>
    public class MainViewModel : ViewModelBase
    {
        private readonly string appRoot;
        private readonly LauncherSettingsStore settingsStore;

        private LauncherSettings settings;
        private ModOrderState modOrder = new ModOrderState();
        private List<ModInfo> managedMods = new List<ModInfo>();
        private List<ModInfo> workshopMods = new List<ModInfo>();
        private Dictionary<string, List<ModInfo>> collisions = new Dictionary<string, List<ModInfo>>(StringComparer.OrdinalIgnoreCase);
        private string statusText = "";
        private LanguageOption selectedLanguage;
        private ModRowViewModel selectedRow;
        private string filterText = "";
        private bool updateCheckRunning;
        private bool populating;
        private string detailTitle = "";
        private string detailText = "";
        private string detailDescription = "";
        private string detailVersion = "";
        private string detailSource = "";
        private string detailWorkshopId = "";
        private bool refreshingSteamStatus;
        private Bitmap preview;
        private bool publishRunning;
        // Steam visibility of published local mods by Workshop id, filled by the startup / Refresh sweep (or when a mod is selected, if the sweep missed it) and kept for the session.
        private readonly Dictionary<string, ModVisibility> visibilityCache = new Dictionary<string, ModVisibility>();
        private readonly HashSet<string> visibilityLookups = new HashSet<string>();
        // Set when Steam gave no answer at all (not running, not logged in): no more lookups until the next sweep (startup or Refresh) finds it back.
        private bool steamUnavailable;

        public MainViewModel(IDialogService dialogs, string appRoot)
        {
            Dialogs = dialogs;
            this.appRoot = appRoot;
            settingsStore = new LauncherSettingsStore(Path.Combine(appRoot, "launcher_settings.json"));
            settings = settingsStore.Load();
            LauncherSettingsStore.Normalize(settings);
            SteamSwitch.Resolve(settings);
            ModPublisherFactory.UseHelperProcess = settings.SteamHelperProcessEnabled;
            ModPublisherFactory.Enabled = settings.SteamEnabled == true;
            // before the language is checked: a saved language may be one that only an installed mod supplies
            var installedPackProblems = Localization.UseInstalledPacks(
                string.IsNullOrWhiteSpace(settings.ManagedModsRoot) && !string.IsNullOrWhiteSpace(settings.GameRoot) ? Path.Combine(settings.GameRoot, "mods") : settings.ManagedModsRoot,
                settings.EffectiveWorkshopRoot);
            NormalizeSettings();
            Views.ModColumnLayout.Set(settings.ModListColumnOrder);
            if (string.IsNullOrWhiteSpace(settings.ManagedModsRoot))
                settings.ManagedModsRoot = string.IsNullOrWhiteSpace(settings.GameRoot) ? "" : Path.Combine(settings.GameRoot, "mods");

            L.SetLanguage(settings.Language);
            foreach (var problem in installedPackProblems)
                AddProblem(T("InstalledLanguagePackNotValid", ("File", problem.File), ("Problem", problem.Message)));
            Dialogs.OkText = T("OK");
            Dialogs.CancelText = T("Cancel");
            Dialogs.CopyText = T("CopyToClipboard");
            Dialogs.OpenLogText = T("OpenLog");
            foreach (string code in Localization.AvailableLanguageCodes())
                Languages.Add(new LanguageOption { Code = code, DisplayName = Localization.DisplayNameFor(code) });
            selectedLanguage = Languages.FirstOrDefault(l => l.Code == settings.Language) ?? Languages[0];

            Settings = new SettingsViewModel(this);
            OpenSettingsCommand = new RelayCommand(() => Dialogs.ShowSettingsAsync(Settings, false));
            OpenAuthoringSettingsCommand = new RelayCommand(() => Dialogs.ShowSettingsAsync(Settings, true));
            HookReportCommand = new RelayCommand(() => ShowHookReportAsync(selectedRow?.Mod, null), () => selectedRow != null);
            ShowHooksCommand = new RelayCommand(ShowHooksAsync, () => selectedRow != null);
            ConflictCallout.Expanded = settings.ConflictsExpanded;
            CautionCallout.Expanded = settings.CautionsExpanded;
            ConflictCallout.ExpandedChanged = open => { settings.ConflictsExpanded = open; SaveSettings(); };
            CautionCallout.ExpandedChanged = open => { settings.CautionsExpanded = open; SaveSettings(); };
            ConflictCallout.ReportCommand = ShowHooksCommand;
            CautionCallout.ReportCommand = ShowHooksCommand;
            ConflictCallout.ReportText = CautionCallout.ReportText = T("HookFullReportButton");
            OpenAboutCommand = new RelayCommand(() => Dialogs.ShowAboutAsync(this));
            OpenTrustedModsCommand = new RelayCommand(OpenTrustedModsAsync);
            BrowseCatalogCommand = new RelayCommand(() => Dialogs.ShowCatalogAsync(new CatalogViewModel(this)));
            ChooseGameFolderCommand = new RelayCommand(ChooseGameFolderAsync);
            RefreshCommand = new RelayCommand(() => { Refresh(); var _ = RefreshSteamStatusAsync(); var __ = CheckEnabledTrustAsync(); });
            L.PropertyChanged += delegate { RaiseGroupTooltips(); };
            ClearCommand = new RelayCommand(ClearAsync);
            EnableAllCommand = new RelayCommand(EnableAllAsync);
            PlayCommand = new RelayCommand(PlayOrStopAsync, () => gameState != GameState.Launching);
            SetLaunchModeCommand = RelayCommand.WithParameter(mode =>
            {
                LaunchMode = (LaunchMode)Enum.Parse(typeof(LaunchMode), (string)mode);
            });
            gameWatchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            gameWatchTimer.Tick += delegate { var _ = WatchGameAsync(); RescanIfPending(); };
            folderWatcher.Changed += () => Dispatcher.UIThread.Post(delegate { rescanPending = true; RescanIfPending(); });
            folderWatcher.Failed += message => Dispatcher.UIThread.Post(delegate
            {
                if (watchFailureShown) return;
                watchFailureShown = true;
                AddProblem(message);
                ReportProblems();
            });
            gameWatchTimer.Start();
            var first = WatchGameAsync();
            OpenSelectedFolderCommand = new RelayCommand(OpenModFolder, () => selectedRow != null);
            OpenSaveGameFolderCommand = new RelayCommand(OpenSaveGameFolder);
            OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
            ClearFilterCommand = new RelayCommand(delegate { FilterText = ""; });
            CopyBugSummaryCommand = new RelayCommand(CopyBugSummaryAsync);
            CopyModListCommand = new RelayCommand(CopyModListAsync);
            FinishGitHubCommand = new RelayCommand(FinishGitHubReleaseAsync, () => !publishRunning && SelectedNeedsGitHubRelease);
            CreateBugReportCommand = new RelayCommand(CreateBugReportAsync);
            OpenSteamPageCommand = new RelayCommand(OpenSteamPage, () => SteamPageId(selectedRow) != null);
            OpenGuideCommand = new RelayCommand(OpenGuide, () => selectedRow != null && selectedRow.Mod.DocsUrl != null);
            OpenDocsCommand = new RelayCommand(OpenDocsAsync, () => selectedRow != null && selectedRow.Mod.IncludedDocuments != null && selectedRow.Mod.IncludedDocuments.Count > 0);
            ModSettingsCommand = new RelayCommand(OpenModSettingsAsync, () => SelectedRows.Count <= 1 && HasModSettings(selectedRow));
            PublishCommand = new RelayCommand(PublishAsync, () => selectedRow != null && !publishRunning && (SelectedRows.Count > 1 ? SelectedRows.All(r => IsOwnLocal(r.Mod)) : (IsOwnLocal(selectedRow.Mod) && !selectedRow.Mod.NeverPublish)));
            RepublishCommand = new RelayCommand(RepublishAsync, () => selectedRow != null && !publishRunning && SelectedRows.All(r => IsOwnLocal(r.Mod) && !r.Mod.NeverPublish && PublishedAnywhere(r.Mod)));
            EditPropertiesCommand = new RelayCommand(() => EditPropertiesAsync(selectedRow.Mod), () => selectedRow != null && SelectedRows.Count <= 1 && IsOwnLocal(selectedRow.Mod) && !string.IsNullOrWhiteSpace(selectedRow.Mod.ModJsonPath));
            MarkUpToDateCommand = new RelayCommand(MarkUpToDateAsync, () => selectedRow != null && SelectedRows.Any(r => MarkChannels(r.Mod) != PublishChannels.None));
            CheckLauncherUpdateCommand = new RelayCommand(() => CheckForLauncherUpdateAsync(true));
            CheckUpdatesCommand = new RelayCommand(() => BeginWorkshopUpdateCheck(true), () => !updateCheckRunning && workshopMods.Count > 0);
            CreateModCommand = new RelayCommand(() => CreateModAsync());
            DeleteModCommand = new RelayCommand(DeleteModAsync, () => selectedRow != null && SelectedRows.Any(r => LocalModManager.CanDelete(r.Mod, settings.ManagedModsRoot)));
            ForceUpdateCommand = new RelayCommand(ForceWorkshopUpdateAsync, () => selectedRow != null && SelectedRows.Count <= 1 && SteamEnabled && selectedRow.Mod.IsWorkshop && SteamPageId(selectedRow) != null && !IsGameRunning && !steamRefreshRunning && !unsubscribeRunning);
            UnsubscribeCommand = new RelayCommand(UnsubscribeAsync, () => selectedRow != null && SelectedRows.Count <= 1 && SteamEnabled && selectedRow.Mod.IsWorkshop && SteamPageId(selectedRow) != null && !IsGameRunning && !unsubscribeRunning);
            AddTranslationCommand = new RelayCommand(() => CreateModAsync(selectedRow.Mod), () => CanTranslate());
            AddToTranslationCommand = new RelayCommand(AddToTranslationAsync, () => CanTranslate());
            RenameModCommand = new RelayCommand(RenameModAsync, () => selectedRow != null && SelectedRows.Count <= 1 && IsOwnLocal(selectedRow.Mod) && LocalModManager.CanRename(selectedRow.Mod, settings.ManagedModsRoot));
            NewIdentityCommand = new RelayCommand(NewIdentityAsync, () => selectedRow != null && SelectedRows.Count <= 1 && IsOwnLocal(selectedRow.Mod) && LocalModManager.CanRename(selectedRow.Mod, settings.ManagedModsRoot));

            Mods.CollectionChanged += delegate { if (!populating) SyncVisibleMods(); };
            PathDetector.Detect(settings, false);
            DetectAuthorName();
            SaveSettings();
            Refresh();
            // Reselect what was selected last time; the Mods view scrolls it into view when it loads.
            if (!string.IsNullOrEmpty(settings.LastSelectedMod))
                SelectedRow = Mods.FirstOrDefault(r => string.Equals(r.Mod.ActiveToken, settings.LastSelectedMod, StringComparison.OrdinalIgnoreCase)) ?? selectedRow;
            var verify = RefreshSteamStatusAsync();
        }

        public IDialogService Dialogs { get; }
        public LocalizedStrings L { get; } = new LocalizedStrings();
        public SettingsViewModel Settings { get; }
        public ObservableCollection<LanguageOption> Languages { get; } = new ObservableCollection<LanguageOption>();
        public ObservableCollection<ModRowViewModel> Mods { get; } = new ObservableCollection<ModRowViewModel>();
        /// <summary>What the list shows: the rows of Mods that pass the filter, in the same order. Real removal rather than hiding, so the list lays itself out afresh.</summary>
        public ObservableCollection<ModRowViewModel> VisibleMods { get; } = new ObservableCollection<ModRowViewModel>();

        public RelayCommand OpenSettingsCommand { get; }
        public RelayCommand OpenAuthoringSettingsCommand { get; }
        public RelayCommand OpenAboutCommand { get; }
        public RelayCommand OpenTrustedModsCommand { get; }
        /// <summary>True while the saved game folder is not a Distant Worlds 2 folder (never found, or gone): the main window then shows a notice with <see cref="ChooseGameFolderCommand"/>.</summary>
        public bool NoGameFolder { get { return !GameFolder.IsGameRoot(settings.GameRoot); } }
        /// <summary>Asks for the game folder, checks it holds DistantWorlds2.exe (saying so if not), saves it and rescans.</summary>
        public RelayCommand ChooseGameFolderCommand { get; }

        private async Task ChooseGameFolderAsync()
        {
            string picked = await Dialogs.PickFolderAsync(T("SelectGameFolderHint"), settings.GameRoot);
            if (picked == null) return;
            picked = picked.Trim();
            if (!GameFolder.IsGameRoot(picked))
            {
                await Dialogs.ShowMessageAsync(T("GameFolderNotValid", ("Folder", picked)), "DW2 Mod Launcher");
                return;
            }
            settings.GameRoot = picked;
            PathDetector.Detect(settings, false);
            SaveSettings();
            Refresh();
        }
        /// <summary>The tags the mod catalog has, once Browse has loaded it this session; the tag picker offers them beside the suggested words. Empty until then.</summary>
        public List<string> KnownCatalogTags { get; set; } = new List<string>();
        /// <summary>Opens the Browse window over the mod catalog.</summary>
        public RelayCommand BrowseCatalogCommand { get; }
        /// <summary>Opens the game's install folder (data/Logs, data/SavedGames and mods are under it) for players who are asked to send a log or a save.</summary>
        public RelayCommand OpenSaveGameFolderCommand { get; }
        /// <summary>Opens the folder the game and code mods write their logs to.</summary>
        public RelayCommand OpenLogFolderCommand { get; }
        public RelayCommand ClearFilterCommand { get; }
        /// <summary>Puts a short bug-report summary (versions, mods, the telling log lines) on the clipboard.</summary>
        public RelayCommand CopyBugSummaryCommand { get; }
        public RelayCommand CopyModListCommand { get; }
        public RelayCommand FinishGitHubCommand { get; }
        /// <summary>Zips the recent logs with the summary into the Downloads folder and opens it, for posting in the Discord mods channel.</summary>
        public RelayCommand CreateBugReportCommand { get; }
        public RelayCommand HookReportCommand { get; }
        /// <summary>The Details button of the Conflict and Caution bars: the list of the selected mod's overlapping hooks.</summary>
        public RelayCommand ShowHooksCommand { get; }

        /// <summary>The report of every game method patched by more than one mod; its button either acknowledges what is listed or, once everything is acknowledged, forgets the acknowledgements.</summary>
        private async Task ShowHookReportAsync(ModInfo only, HookSeverity? level)
        {
            Func<HookPair, bool> inScope = p => only == null ? p.BothEnabled : ((p.A == only || p.B == only) && (level == null || p.Severity == level) && (p.BothEnabled || !HookAnalysis.Enabled.Contains(only)));
            bool open = HookAnalysis.Overlaps.Any(o => o.Pairs.Any(p => p.Severity > HookSeverity.Info && inScope(p)));
            bool anyKnown = (settings.AcknowledgedHooks ?? new List<string>()).Count > 0;
            string report = HookReport.Full(HookAnalysis, key => T(key), only, level);
            if (!open && !anyKnown)
            {
                await Dialogs.ShowMessageAsync(report, T("HookReportTitle"));
                return;
            }
            bool act = await Dialogs.ConfirmAsync(report, T("HookReportTitle"), open ? T("HookReportAcknowledge") : T("HookReportForget"), T("Close"));
            if (!act) return;
            if (open)
            {
                if (settings.AcknowledgedHooks == null) settings.AcknowledgedHooks = new List<string>();
                foreach (HookOverlap overlap in HookAnalysis.Overlaps.Where(o => o.Severity > HookSeverity.Info))
                    foreach (HookPair pair in overlap.Pairs.Where(p => p.Severity > HookSeverity.Info && inScope(p)))
                    {
                        string key = HookOverlapAnalyzer.AcknowledgementKey(overlap.Target, pair.A, pair.B);
                        if (!settings.AcknowledgedHooks.Contains(key)) settings.AcknowledgedHooks.Add(key);
                    }
            }
            else settings.AcknowledgedHooks = new List<string>();
            SaveSettings();
            Refresh();
        }
        public RelayCommand CheckLauncherUpdateCommand { get; }
        public RelayCommand RefreshCommand { get; }
        public RelayCommand ClearCommand { get; }
        public RelayCommand EnableAllCommand { get; }
        public RelayCommand PlayCommand { get; }

        // ---- game state: Play -> Launching (spinner, locked) -> Running (Stop) -> Idle

        private enum GameState { Idle, Launching, Running }

        // DW2 can take a long time to show up, so give a launch plenty of time before concluding it never started.
        private static readonly TimeSpan LaunchTimeout = TimeSpan.FromMinutes(3);
        // The process exists long before the game window does, so keep the spinner up for a while before offering Stop.
        private static readonly TimeSpan LaunchMinimum = TimeSpan.FromSeconds(10);
        private readonly DispatcherTimer gameWatchTimer;
        private GameState gameState = GameState.Idle;
        private DateTime launchStartedUtc;
        private bool watching;

        public bool IsLaunching { get { return gameState == GameState.Launching; } }
        public bool IsGameRunning { get { return gameState == GameState.Running; } }
        public bool IsGameIdle { get { return gameState == GameState.Idle; } }
        public string PlayTooltip
        {
            get
            {
                if (gameState == GameState.Idle && LaunchMode == LaunchMode.Continue)
                {
                    string save = SaveGames.LatestName(SaveFolder());
                    return save == null ? T("PlayContinueNoSave") : T("PlayContinueTooltip", ("Save", save));
                }
                return T(gameState == GameState.Launching ? "LaunchingButton" : gameState == GameState.Running ? "StopTooltip" : LaunchMode == LaunchMode.NewGame ? "PlayNewGameTooltip" : "PlayTooltip");
            }
        }
        public string PlayLabel
        {
            get { return T(gameState == GameState.Launching ? "LaunchingButton" : gameState == GameState.Running ? "StopButton" : LaunchMode == LaunchMode.Continue ? "PlayContinueButton" : LaunchMode == LaunchMode.NewGame ? "PlayNewGameButton" : "PlayButton"); }
        }

        /// <summary>The Play button's remembered mode; picking one from the drop-down launches in that mode right away and remembers it for the button.</summary>
        public LaunchMode LaunchMode
        {
            get { return Enum.IsDefined(settings.LaunchMode) ? settings.LaunchMode : LaunchMode.Run; }
            set
            {
                if (settings.LaunchMode == value) return;
                settings.LaunchMode = value;
                SaveSettings();
                Raise(nameof(LaunchMode));
                Raise(nameof(PlayLabel));
                Raise(nameof(PlayTooltip));
                Settings.UpdateCommandPreview();
            }
        }
        public RelayCommand SetLaunchModeCommand { get; }

        private void SetGameState(GameState state)
        {
            if (gameState == state) return;
            gameState = state;
            Raise(nameof(IsLaunching));
            Raise(nameof(IsGameRunning));
            Raise(nameof(IsGameIdle));
            Raise(nameof(HasNewPlaySubtitle));
            Raise(nameof(PlayLabel));
            Raise(nameof(PlayTooltip));
            PlayCommand.RaiseCanExecuteChanged();
            UnsubscribeCommand.RaiseCanExecuteChanged();
            ForceUpdateCommand.RaiseCanExecuteChanged();
        }

        /// <summary>Polls for the game process (off the UI thread) and moves the Play button between its states.</summary>
        private async Task WatchGameAsync()
        {
            if (watching) return;
            watching = true;
            try
            {
                bool running = await Task.Run(() => GameProcess.IsRunning(settings.GameRoot));
                if (running && gameState == GameState.Launching && DateTime.UtcNow - launchStartedUtc < LaunchMinimum) return;
                if (running)
                {
                    bool starting = gameState != GameState.Running;
                    SetGameState(GameState.Running);
                    if (starting) SnapshotPlayedVersions();
                }
                else if (gameState == GameState.Running)
                {
                    SetGameState(GameState.Idle);
                    CommitPlayedVersions();
                    RefreshAfterGame();
                }
                else if (gameState == GameState.Launching && DateTime.UtcNow - launchStartedUtc > LaunchTimeout)
                {
                    SetGameState(GameState.Idle);
                    SetStatus(T("GameLaunchTimedOut"));
                }
                else if (gameState == GameState.Idle) CommitPlayedVersions(); // the game ended while the launcher was closed
            }
            finally { watching = false; }
        }

        private async Task PlayOrStopAsync()
        {
            if (gameState == GameState.Running) await StopGameAsync();
            else await PlayAsync();
        }

        private async Task StopGameAsync()
        {
            await Task.Run(() => GameProcess.Kill(settings.GameRoot));
            SetGameState(GameState.Idle);
            RefreshAfterGame();
            SetStatus(T("GameStopped"));
        }

        private readonly ModFolderWatcher folderWatcher = new ModFolderWatcher(TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(4));
        private bool rescanPending;
        private bool watchFailureShown;

        /// <summary>Set by the mod list while a row is being dragged.</summary>
        public bool DragActive { get; set; }

        /// <summary>The launcher's window came to the front: rescans if the mod folders changed while it was behind another.</summary>
        public void CheckModFolders()
        {
            folderWatcher.CheckNow();
        }

        /// <summary>
        /// Rescans after the mod folders changed. Not while the game runs (the rescan on exit covers it), and not under a dialog or mid-drag, which
        /// would lose the user's place; it waits for the next tick of the game-watch timer instead.
        /// </summary>
        private void RescanIfPending()
        {
            if (!rescanPending || gameState != GameState.Idle || DragActive || Dialogs.IsDialogOpen || steamRefreshRunning) return;
            rescanPending = false;
            Logger.Log("ModFolderWatcher", "Mod folders changed; rescanning.");
            RefreshAfterGame();
            SetStatus(T("ModFoldersRescanned"));
        }

        /// <summary>Mods can write files while the game runs (generated mods, logs, reports), so rescan once it has exited, the same as pressing Refresh.</summary>
        private void RefreshAfterGame()
        {
            Refresh();
            var _ = RefreshSteamStatusAsync();
            if (catalogRecheckPending && gameState == GameState.Idle)
            {
                catalogRecheckPending = false;
                var catalogCheck = BeginCatalogUpdateCheckAsync();
            }
        }
        public RelayCommand OpenSelectedFolderCommand { get; }
        public RelayCommand OpenSteamPageCommand { get; }
        public RelayCommand OpenDocsCommand { get; }
        public RelayCommand OpenGuideCommand { get; }
        public RelayCommand CheckUpdatesCommand { get; }
        public RelayCommand ModSettingsCommand { get; }
        public RelayCommand PublishCommand { get; }
        public RelayCommand RepublishCommand { get; }

        /// <summary>Whether something of this mod is out there to replace: a Steam item, or a recorded GitHub release.</summary>
        private static bool PublishedAnywhere(ModInfo mod)
        {
            return !string.IsNullOrWhiteSpace(mod.WorkshopId) || mod.GitHubStatus == PublishStatus.Current || mod.GitHubStatus == PublishStatus.Changed;
        }
        public RelayCommand EditPropertiesCommand { get; }
        public RelayCommand CreateModCommand { get; }
        public RelayCommand DeleteModCommand { get; }
        public RelayCommand UnsubscribeCommand { get; }
        public RelayCommand ForceUpdateCommand { get; }
        /// <summary>A forced Workshop update is running: the mod may leave its folder for a while, so scans neither prune it from mods.json nor rescan on their own.</summary>
        private bool steamRefreshRunning;
        private bool unsubscribeRunning;
        public RelayCommand AddTranslationCommand { get; }
        public RelayCommand AddToTranslationCommand { get; }
        public RelayCommand RenameModCommand { get; }
        public RelayCommand NewIdentityCommand { get; }
        public RelayCommand MarkUpToDateCommand { get; }

        public ModRowViewModel SelectedRow
        {
            get { return selectedRow; }
            set
            {
                if (!Set(ref selectedRow, value)) return;
                // A null selection is usually the list being rebuilt, not the user deselecting, so only a real pick is remembered.
                if (value != null && !string.IsNullOrEmpty(value.Mod.ActiveToken)) settings.LastSelectedMod = value.Mod.ActiveToken;
                Raise(nameof(SelectedIsWorkshop));
                Raise(nameof(SelectedIsLocal));
                Raise(nameof(SelectedIsOwn));
                Raise(nameof(SelectedHasSteamPage));
                Raise(nameof(SelectedHasGuide));
                ShowDetails();
                OpenSelectedFolderCommand.RaiseCanExecuteChanged();
                OpenSteamPageCommand.RaiseCanExecuteChanged();
                OpenDocsCommand.RaiseCanExecuteChanged();
                OpenGuideCommand.RaiseCanExecuteChanged();
                ModSettingsCommand.RaiseCanExecuteChanged();
                PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
                EditPropertiesCommand.RaiseCanExecuteChanged();
                DeleteModCommand.RaiseCanExecuteChanged();
                UnsubscribeCommand.RaiseCanExecuteChanged();
                ForceUpdateCommand.RaiseCanExecuteChanged();
                AddTranslationCommand.RaiseCanExecuteChanged();
                AddToTranslationCommand.RaiseCanExecuteChanged();
                RenameModCommand.RaiseCanExecuteChanged();
                NewIdentityCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Make this a new mod: a copy that is going its own way (a fork) gets a fresh identity, so the catalog and duplicate detection stop taking it for the original.</summary>
        private async Task NewIdentityAsync()
        {
            if (selectedRow == null) return;
            ModInfo mod = selectedRow.Mod;
            if (!LocalModManager.CanRename(mod, settings.ManagedModsRoot)) return;
            if (!await Dialogs.ConfirmAsync(T("NewIdentityConfirm", ("Mod", ModLabel(mod))), "DW2 Mod Launcher", T("Yes"), T("No"))) return;
            try { LauncherMetaWriter.StampUid(mod.Folder, true); }
            catch (Exception ex)
            {
                Logger.LogException("New identity for " + mod.Folder, ex);
                await Dialogs.ShowMessageAsync(T("NewIdentityFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
                return;
            }
            Refresh();
        }

        public string DetailTitle { get { return detailTitle; } private set { Set(ref detailTitle, value); } }
        /// <summary>The mod's description as written (BBCode), drawn by the BBCode view above <see cref="DetailText"/>.</summary>
        public string DetailDescription { get { return detailDescription; } private set { Set(ref detailDescription, value); } }
        public string DetailText { get { return detailText; } private set { Set(ref detailText, value); } }
        public string DetailVersion { get { return detailVersion; } private set { if (Set(ref detailVersion, value)) Raise(nameof(HasVersion)); } }
        public bool HasVersion { get { return !string.IsNullOrEmpty(detailVersion); } }
        public string DetailSource { get { return detailSource; } private set { Set(ref detailSource, value); } }
        private string detailVisibility = "";
        /// <summary>"Visibility: Private (only you)" for a published local mod once Steam has been asked; empty before that.</summary>
        public string DetailVisibility { get { return detailVisibility; } private set { if (Set(ref detailVisibility, value)) Raise(nameof(HasVisibility)); } }
        public bool HasVisibility { get { return !string.IsNullOrEmpty(detailVisibility); } }

        private string detailPublishState = "";
        /// <summary>The selected local mod's change-since-publish line and file list (empty when there is nothing to say).</summary>
        public string DetailPublishState { get { return detailPublishState; } private set { if (Set(ref detailPublishState, value)) Raise(nameof(HasPublishState)); } }
        /// <summary>Longer explanation of the status line, shown as its tooltip.</summary>
        private string detailPublishTip;
        public string DetailPublishTip { get { return detailPublishTip; } private set { Set(ref detailPublishTip, value); } }
        public bool HasPublishState { get { return !string.IsNullOrEmpty(detailPublishState); } }
        public string DetailWorkshopId { get { return detailWorkshopId; } private set { Set(ref detailWorkshopId, value); } }

        private IReadOnlyList<DetailLine> detailLinks = new List<DetailLine>();
        /// <summary>What the selected mod provides, receives and depends on, with who is on the other end (ModDetails.BuildLinks).</summary>
        /// <summary>
        /// Opens the list of the selected mod's hooks that overlap another mod's (the Details button of the Conflict and Caution bars): every row has a copy icon
        /// for a report or a question. The author of a local mod also gets the ticks to mark a hook compatible and Save; anyone else a read-only list of what still clashes.
        /// </summary>
        private async Task ShowHooksAsync()
        {
            ModInfo mod = selectedRow?.Mod;
            if (mod == null) return;
            CompatibleListViewModel list = new CompatibleListViewModel(Dialogs, L, mod, AllMods.ToList(), HookAnalysis, readOnly: mod.IsWorkshop);
            bool saved = await Dialogs.EditCompatibleAsync(list);
            if (!saved) return;
            string problem = list.Commit();
            if (problem != null) await Dialogs.ShowMessageAsync(problem, "DW2 Mod Launcher");
            Refresh();
        }

        public IReadOnlyList<DetailLine> DetailLinks { get { return detailLinks; } private set { if (Set(ref detailLinks, value)) { Raise(nameof(HasLinks)); Raise(nameof(HasUnmetLinks)); } } }
        public bool HasLinks { get { return detailLinks.Count > 0; } }
        /// <summary>Something the mod needs is missing (a red line), so the folded links section still says so.</summary>
        public bool HasUnmetLinks { get { return detailLinks.Any(l => l.IsUnmet); } }
        /// <summary>Whether the requirements and connections section of the details is open; remembered between runs.</summary>
        public bool LinksExpanded
        {
            get { return settings.LinksExpanded; }
            set
            {
                if (settings.LinksExpanded == value) return;
                settings.LinksExpanded = value;
                SaveSettings();
                Raise(nameof(LinksExpanded));
            }
        }

        /// <summary>The selected mod's problems, split so a caution is never presented as a conflict.</summary>
        public ProblemsCalloutViewModel ConflictCallout { get; } = new ProblemsCalloutViewModel(true);
        public ProblemsCalloutViewModel CautionCallout { get; } = new ProblemsCalloutViewModel(false);
        public Bitmap Preview { get { return preview; } private set { Set(ref preview, value); } }
        public bool HasSelection { get { return selectedRow != null; } }
        /// <summary>Update checks only apply to Steam Workshop items, so the context menu offers them for those alone.</summary>
        public bool SelectedHasGuide { get { return selectedRow?.Mod.DocsUrl != null; } }
        public bool SelectedHasSteamPage { get { return SteamPageId(selectedRow) != null; } }
        public bool SelectedIsWorkshop { get { return selectedRow != null && selectedRow.Mod.IsWorkshop; } }
        /// <summary>The selected Workshop mod has a newer version on Steam than the files installed: the details header says so, with a Force update button.</summary>
        public bool HasSteamUpdate { get { return SteamEnabled && selectedRow != null && selectedRow.Mod.IsWorkshop && selectedRow.Mod.UpdateState == "update"; } }
        /// <summary>The authoring actions (properties, publish, translate, rename, delete) only apply to mods that are not Workshop downloads.</summary>
        public bool SelectedIsLocal { get { return selectedRow != null && !selectedRow.Mod.IsWorkshop; } }
        /// <summary>A local mod that is the player's own: it names no author yet, or names the player's Author setting. A local mod by someone else (a catalog download) can only be removed.</summary>
        public bool SelectedIsOwn
        {
            get
            {
                if (!SelectedIsLocal) return false;
                return CatalogAutoUpdate.IsOwn(selectedRow.Mod, settings.AuthorName);
            }
        }

        public LauncherSettings LauncherSettings { get { return settings; } }
        /// <summary>The master Steam switch: false means nothing in the launcher may ask Steam or show Steam things.</summary>
        public bool SteamEnabled { get { return settings.SteamEnabled == true; } }
        /// <summary>Whether the Mods list shows the Browse Mod Catalog button (a setting).</summary>
        public bool CatalogEnabled { get { return settings.CatalogEnabled; } }
        public void CatalogSettingChanged() { Raise(nameof(CatalogEnabled)); }
        /// <summary>The player makes mods (Settings, or found from their local mods): the code-hook cautions are shown too, not only the conflicts.</summary>
        public bool IsModAuthor { get { return ModAuthorMode.IsOn(settings, AllMods); } }
        /// <summary>What <see cref="IsModAuthor"/> would be without a choice made in Settings.</summary>
        public bool DetectedModAuthor { get { return ModAuthorMode.Detect(settings, AllMods); } }
        /// <summary>The author mode or the author name changed: grade the code overlaps again and redraw the list's health.</summary>
        public void AuthorModeChanged()
        {
            AnalyzeHooks();
            RefreshRowStates();
        }
        public LauncherSettingsStore SettingsStore { get { return settingsStore; } }
        /// <summary>DW2's own named profiles, next to mods.json.</summary>
        public GameProfileStore GameProfiles { get { return new GameProfileStore(Path.GetDirectoryName(ModsJsonPath() ?? "")); } }
        public ModOrderState ModOrder { get { return modOrder; } }
        public string AppRoot { get { return appRoot; } }

        public IEnumerable<ModInfo> AllMods { get { return managedMods.Concat(workshopMods); } }

        public string StatusText { get { return statusText; } set { Set(ref statusText, value); } }

        public LanguageOption SelectedLanguage
        {
            get { return selectedLanguage; }
            set
            {
                if (value == null || !Set(ref selectedLanguage, value)) return;
                settings.Language = value.Code;
                L.SetLanguage(value.Code);
                Dialogs.OkText = T("OK");
                Dialogs.CancelText = T("Cancel");
                Dialogs.CopyText = T("CopyToClipboard");
                Dialogs.OpenLogText = T("OpenLog");
                Raise(nameof(PlayLabel));
                Raise(nameof(PlayTooltip));
                SaveSettings();
                ApplySourceNames();
                AnalyzeDependencies();   // their wording is stored on the mods, so it follows the language
                RebuildRows();
                UpdateStatus();
                Settings.UpdateCommandPreview();
            }
        }

        public string T(string key) { return L[key]; }
        public string T(string key, params (string Name, object Value)[] values) { return L.Format(key, values); }

        public void SetStatus(string text) { StatusText = text; }

        public void NormalizeSettings()
        {
            LauncherSettingsStore.Normalize(settings);
            if (!Localization.AvailableLanguageCodes().Contains(settings.Language)) settings.Language = "en";
        }

        // A never-set Author name (null) becomes the handle of the Steam account that logged in last on this machine. A name the user typed, or cleared on purpose (blank), is left alone.
        private void DetectAuthorName()
        {
            if (settings.AuthorName != null || !SteamEnabled) return;
            try
            {
                SteamLoginAccount account = SteamLoginUser.FindMostRecent();
                if (account != null) settings.AuthorName = account.PersonaName.Trim();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Read the logged-in Steam user", ex);
                AddProblem(T("AuthorDetectFailed", ("Problem", ex.Message)));
            }
        }

        public void SaveSettings()
        {
            try { settingsStore.Save(settings); }
            catch (Exception ex) { SetStatus(T("SettingsSaveError", ("Problem", ex.Message))); }
            // a changed publishing channel setting shows or hides the dots beside the mod names, and changes what Mark Up to Date acts on
            // turning signing on or off, or changing the author, changes which of the player's own mods count as modified
            if (signingInputs != null && signingInputs != settings.SignMods + "|" + settings.AuthorName)
            {
                foreach (ModRowViewModel row in Mods.Where(r => !r.Mod.IsWorkshop)) EvaluatePublishState(row.Mod);
                ReapplyModifiedFilter();
            }
            foreach (ModRowViewModel row in Mods) row.RefreshPublishState();
            MarkUpToDateCommand?.RaiseCanExecuteChanged();
        }

        /// <summary>Stored the moment a preview image is picked, so the folder is remembered even if the publish dialog is then cancelled.</summary>
        private void RememberStatusExpanded(bool expanded)
        {
            settings.PublishStatusExpanded = expanded;
            SaveSettings();
        }

        private void RememberChangeNotesExpanded(bool expanded)
        {
            settings.PublishChangeNotesExpanded = expanded;
            SaveSettings();
        }

        private void RememberDependenciesExpanded(bool expanded)
        {
            settings.PublishDependenciesExpanded = expanded;
            SaveSettings();
        }

        private void RememberArtFolder(string folder)
        {
            settings.LastArtFolder = folder;
            SaveSettings();
        }

        public string ModsJsonPath() { return ModOrderStore.PathFor(settings.ManagedModsRoot, settings.GameRoot); }

        public bool IsSelected(ModInfo mod) { return modOrder.IsSelected(mod, settings); }

        // Problems found while loading or refreshing, shown together in one dialog once the window is up.
        private readonly List<string> problems = new List<string>();
        private bool windowShown;

        public void AddProblem(string text)
        {
            if (!problems.Contains(text)) problems.Add(text);
        }

        /// <summary>Called when the main window has opened: from now on problems are shown as they arise, and any found during construction now.</summary>
        public void WindowShown()
        {
            windowShown = true;
            StartCatalogRecheck();
            if (settingsStore.LoadError != null) AddProblem(settingsStore.LoadError);
            if (UserDataRoot.MigrationError != null) AddProblem(UserDataRoot.MigrationError);
            ReportProblems();
        }

        private void ReportProblems()
        {
            if (!windowShown || problems.Count == 0) return;
            string text = string.Join("\n\n", problems);
            problems.Clear();
            var _ = Dialogs.ShowMessageAsync(text, "DW2 Mod Launcher");
        }

        public void Refresh()
        {
            NormalizeSettings();
            modOrder = ModOrderStore.Read(ModsJsonPath());
            if (!modOrder.FileFound && !modOrder.ReadFailed) Logger.Log("Load order", "No mods.json at " + (ModsJsonPath() ?? "(no mods folder set)") + ": no mod is enabled.");
            Dictionary<string, ModInfo> workshopState = ModLibrary.IndexWorkshopById(workshopMods);
            try { managedMods = ModScanner.ScanMods(settings.ManagedModsRoot, false, key => T(key)) ?? new List<ModInfo>(); }
            catch (Exception ex)
            {
                Logger.LogException("Scan managed mods", ex);
                AddProblem(T("ModsFolderUnreadable", ("Folder", settings.ManagedModsRoot), ("Problem", ex.Message)));
                managedMods = new List<ModInfo>();
            }
            try { workshopMods = ModScanner.ScanMods(settings.EffectiveWorkshopRoot, true, key => T(key)) ?? new List<ModInfo>(); }
            catch (Exception ex)
            {
                Logger.LogException("Scan Workshop mods", ex);
                AddProblem(T("WorkshopFolderUnreadable", ("Folder", settings.WorkshopRoot), ("Problem", ex.Message)));
                workshopMods = new List<ModInfo>();
            }
            foreach (ModInfo bad in managedMods.Concat(workshopMods).Where(m => m.ModJsonError != null))
                AddProblem(T("LaunchDiagModJson", ("Mod", bad.DisplayName), ("Problem", bad.ModJsonError)));
            foreach (ModInfo bad in managedMods.Concat(workshopMods).Where(m => m.LauncherJsonError != null))
                AddProblem(T("LaunchDiagLauncherJson", ("Mod", bad.DisplayName), ("Problem", bad.LauncherJsonError)));
            ModLibrary.RestoreWorkshopRuntimeState(workshopMods, workshopState);
            SteamAuthors.Apply(workshopMods, settings.SteamNames ?? new Dictionary<string, string>());
            List<string> identityProblems = LocalModIdentity.Adopt(managedMods, settings, modOrder, ModsJsonPath(), out bool identityChanged);
            foreach (string problem in identityProblems) AddProblem(problem);
            if (identityChanged) SaveSettings();
            // after the renames above, so a renamed local mod keeps its entry; entries of mods that are not installed go from mods.json and every profile
            // not while a forced Workshop update has the mod out of its folder: its entry (enabled, load order) must survive
            if (ModsJsonPath() != null && !steamRefreshRunning)
            {
                MissingModReferences.Result missingMods = MissingModReferences.Prune(new GameProfileStore(Path.GetDirectoryName(ModsJsonPath())), modOrder, ModsJsonPath(),
                    settings.ManagedModsRoot, settings.EffectiveWorkshopRoot, settings.GameRoot);
                foreach (string problem in missingMods.Problems) AddProblem(problem);
                if (missingMods.Removed.Count > 0)
                {
                    Logger.Log("Missing mods", "Removed from mods.json and the profiles: " + string.Join(", ", missingMods.Removed));
                    AddProblem(T("MissingModReferencesRemoved", ("Count", missingMods.Removed.Count), ("Mods", string.Join(T("ListSeparator"), missingMods.Removed))));
                }
            }
            // the player's own mods get their identity on sight (not at their first publish), before dependencies are completed, so a mod that depends on another of them can name it by uid at once
            foreach ((string mod, string problem) in OwnModUids.Stamp(managedMods, settings.AuthorName))
                AddProblem(T("OwnUidNotStamped", ("Mod", mod), ("Problem", problem)));
            // a local mod's dependencies get the uid and the Workshop id of the mod they name as soon as that mod has them (Workshop mods' files are not touched)
            foreach ((string mod, string problem) in DependencyIds.Resolve(managedMods.Concat(workshopMods).ToList(), managedMods))
                AddProblem(T("DependencyIdsNotWritten", ("Mod", mod), ("Problem", problem)));
            managedMods = ModLibrary.OrderForDisplay(managedMods, modOrder);
            foreach (ModInfo mod in managedMods)
                if (catalogUpdates.TryGetValue(mod.Folder, out string waiting) && UpdateChecker.IsNewer(waiting, mod.Version)) mod.CatalogUpdateVersion = waiting;
            workshopMods = ModLibrary.OrderForDisplay(workshopMods, modOrder);
            // settings a mod gave to another follow the player, after the identities above are known and before any mod's settings are completed
            foreach (string problem in MigrateModSettings(managedMods.Concat(workshopMods).ToList())) AddProblem(problem);

            FindGrandfatherCandidates();
            Analyze();
            foreach (ModInfo unscanned in AllMods.Where(m => m.ScanError != null))
                AddProblem(T("ModFilesNotScanned", ("Mod", unscanned.DisplayName ?? unscanned.Id), ("Problem", unscanned.ScanError)));
            RebuildRows();
            Raise(nameof(NoGameFolder));
            SyncEnabledModSettings();
            Settings.LoadFromSettings();
            UpdateStatus();
            folderWatcher.Watch(settings.ManagedModsRoot, settings.EffectiveWorkshopRoot);
            ReportProblems();
        }

        // ---- Trust in Steam Workshop code mods (docs/plans/mod-catalog.md). Steam downloads them unasked, so the player is asked when they enable one.

        /// <summary>Whether the mod runs code. An unreadable mod is reported and counted as running code, so it is asked about rather than waved through.</summary>
        private bool RunsCode(ModInfo mod)
        {
            try { return InjectionScanner.TargetsFor(mod).Count > 0; }
            catch (Exception ex)
            {
                Logger.LogException("Look for code in " + mod.ActiveToken, ex);
                AddProblem(T("TrustCodeNotChecked", ("Mod", mod.DisplayName ?? mod.Id), ("Problem", ex.Message)));
                return true;
            }
        }

        /// <summary>The identity a trust record holds for this mod: a Workshop mod's item token, a local mod's uid (or mods-folder token).</summary>
        private static string TrustId(ModInfo mod) { return mod.IsWorkshop ? mod.ActiveToken : CatalogTrust.LocalId(mod); }

        private bool IsTrusted(ModInfo mod, string signerKeyId)
        {
            return mod.IsWorkshop ? CatalogTrust.IsSteamTrusted(settings.TrustedCatalogMods, mod, signerKeyId) : CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, mod, signerKeyId);
        }

        private TrustedCatalogMod KeyChangedFor(ModInfo mod, string signerKeyId)
        {
            return mod.IsWorkshop ? CatalogTrust.SteamKeyChanged(settings.TrustedCatalogMods, mod, signerKeyId) : CatalogTrust.LocalKeyChanged(settings.TrustedCatalogMods, mod, signerKeyId);
        }

        private void RecordTrust(ModInfo mod, string signerKeyId)
        {
            if (mod.IsWorkshop) CatalogTrust.TrustSteam(settings.TrustedCatalogMods, mod, signerKeyId);
            else CatalogTrust.TrustLocal(settings.TrustedCatalogMods, mod, signerKeyId);
        }

        /// <summary>The code mods in use that the first-run question is about; null when there is nothing to ask (already answered, or none).</summary>
        private List<ModInfo> grandfatherCandidates;

        /// <summary>
        /// Once, when the mods folder (and, with Steam on, the Workshop folder) was read: finds every code mod, from any source, that is enabled now or in any saved
        /// profile and not yet trusted (the player has been running them). It decides nothing: <see cref="ResolveGrandfatherAsync"/> asks the player, once, whether to trust them all or
        /// choose. One that is installed but enabled nowhere is not in the list: the player says yes when they first enable it. With nothing to ask, the
        /// question counts as answered.
        /// </summary>
        private void FindGrandfatherCandidates()
        {
            grandfatherCandidates = null;
            if (settings.SteamTrustGrandfathered) return;
            // Wait until what the question is about can be read: a folder that is not there yet would make "nothing in use" look final.
            if (string.IsNullOrWhiteSpace(settings.ManagedModsRoot) || !Directory.Exists(settings.ManagedModsRoot)) return;
            if (SteamEnabled && (string.IsNullOrWhiteSpace(settings.EffectiveWorkshopRoot) || !Directory.Exists(settings.EffectiveWorkshopRoot))) return;
            List<ModInfo> everyMod = workshopMods.Concat(managedMods).ToList();
            HashSet<string> inUse = new HashSet<string>(everyMod.Where(IsSelected).Select(m => m.ActiveToken), StringComparer.OrdinalIgnoreCase);
            if (ModsJsonPath() != null)
            {
                GameProfileStore profiles = new GameProfileStore(Path.GetDirectoryName(ModsJsonPath()));
                foreach (string profile in profiles.ListNames())
                {
                    ModOrderState state = profiles.Read(profile);
                    if (state.ReadFailed) { AddProblem(T("TrustProfileUnread", ("Profile", profile))); continue; }
                    foreach (string token in state.Order) inUse.Add(token);
                }
            }
            List<ModInfo> candidates = everyMod.Where(m => inUse.Contains(m.ActiveToken) && !IsTrusted(m, null) && RunsCode(m)).ToList();
            if (candidates.Count == 0)
            {
                settings.SteamTrustGrandfathered = true;
                SaveSettings();
                return;
            }
            grandfatherCandidates = candidates;
        }

        private bool grandfatherRunning;

        /// <summary>
        /// The first-run question: a warning that says what trusting a code mod means, with "trust all of them" or "no, I will choose". Choosing opens the trusted-mods
        /// list with nothing ticked; Cancel there trusts none. Either way the question is answered for good, and any enabled mod left untrusted is asked about next
        /// (<see cref="CheckEnabledTrustAsync"/>).
        /// </summary>
        private async Task ResolveGrandfatherAsync()
        {
            List<ModInfo> candidates = grandfatherCandidates;
            if (candidates == null || grandfatherRunning) return;
            grandfatherRunning = true;
            try
            {
                const int shown = 12;
                List<string> names = candidates.Select(m => m.DisplayName ?? m.Id).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
                string list = string.Join("\n", names.Take(shown).Select(n => "• " + n));
                if (names.Count > shown) list += "\n" + T("MoreItems", ("Count", names.Count - shown));
                GrandfatherPrompt prompt = new GrandfatherPrompt
                {
                    Title = T("GrandfatherTitle"),
                    Heading = T("GrandfatherHeading"),
                    Warning = T("GrandfatherWarning"),
                    Explain = T("GrandfatherExplain"),
                    Count = T("GrandfatherCount", ("Count", candidates.Count)),
                    Mods = list,
                    Question = T("GrandfatherQuestion"),
                    Footnote = T("GrandfatherFootnote"),
                    YesText = T("GrandfatherYes"),
                    NoText = T("GrandfatherNo")
                };
                List<ModInfo> trust;
                if (await Dialogs.ConfirmGrandfatherAsync(prompt)) trust = candidates;
                else
                {
                    List<TrustedCatalogMod> records = candidates.Select(m => new TrustedCatalogMod { Uid = TrustId(m), Author = (m.Author ?? "").Trim(), Source = m.IsWorkshop ? CatalogTrust.SteamSource : CatalogTrust.LocalSource }).ToList();
                    TrustedModsViewModel model = new TrustedModsViewModel(records, candidates, new List<KnownSigner>(), (key, args) => T(key, args), startTicked: false, showAuthors: false);
                    await Dialogs.ShowTrustedModsAsync(model, T("GrandfatherChooseTitle"), T("GrandfatherChooseNote"), T("TrustedModsNone"));
                    HashSet<string> ticked = new HashSet<string>(model.Ticked().Select(r => r.Uid), StringComparer.OrdinalIgnoreCase);
                    trust = candidates.Where(m => ticked.Contains(TrustId(m))).ToList();
                }
                foreach (ModInfo mod in trust) RecordTrust(mod, null);
                settings.SteamTrustGrandfathered = true;
                grandfatherCandidates = null;
                SaveSettings();
            }
            finally { grandfatherRunning = false; }
        }

        /// <summary>Shows what the player trusts; what they untick is untrusted (nothing is deleted), and is asked about again at the next scan or install.</summary>
        private async Task OpenTrustedModsAsync()
        {
            TrustedModsViewModel model = new TrustedModsViewModel(settings.TrustedCatalogMods, AllMods, settings.KnownSigners, (key, args) => T(key, args));
            if (!await Dialogs.ShowTrustedModsAsync(model, T("TrustedModsTitle"), T("TrustedModsNote"), T("TrustedModsNone"))) return;
            List<TrustedCatalogMod> untrusted = model.Untrusted();
            List<KnownSigner> forgotten = model.ForgottenAuthors();
            if (untrusted.Count == 0 && forgotten.Count == 0) return;
            foreach (TrustedCatalogMod record in untrusted) settings.TrustedCatalogMods.Remove(record);
            foreach (KnownSigner author in forgotten) settings.KnownSigners.Remove(author);
            SaveSettings();
            if (forgotten.Count == 0) SetStatus(T("TrustedModsRevokedStatus", ("Count", untrusted.Count)));
            else if (untrusted.Count == 0) SetStatus(T("KnownAuthorsForgottenStatus", ("Count", forgotten.Count)));
            else SetStatus(T("TrustedModsChangedStatus", ("Mods", untrusted.Count), ("Authors", forgotten.Count)));
        }

        private bool trustCheckRunning;

        /// <summary>
        /// At startup and on the Refresh button: the first-run question if it is still open, then every enabled code mod the player has not approved, whatever
        /// its source (a Workshop mod subscribed to while it was listed in mods.json or a profile, a folder copied into the mods folder, a catalog download from before
        /// trust existed, or one switched on by another tool), one dialog each. No switches it off. Not while the game runs (nothing can be switched off then,
        /// and it is already loaded).
        /// </summary>
        public async Task CheckEnabledTrustAsync()
        {
            if (trustCheckRunning || GameProcess.IsRunning(settings.GameRoot)) return;
            trustCheckRunning = true;
            try
            {
                await ResolveGrandfatherAsync();
                bool changed = false;
                // A trust record that holds a key only stands while the mod's files still verify against that key; that takes hashing them, off the UI thread.
                // Mods trusted without a key (the usual case) cost nothing here.
                List<ModInfo> enabled = workshopMods.Concat(managedMods).Where(IsSelected).ToList();
                Dictionary<string, SignatureCheck> checks = await Task.Run(() => enabled
                    .Where(m => settings.TrustedCatalogMods.Any(t => t.KeyId != null && string.Equals(t.Uid, TrustId(m), StringComparison.OrdinalIgnoreCase)))
                    .ToDictionary(m => m.ActiveToken, m => VerifyQuietly(m), StringComparer.OrdinalIgnoreCase));
                Dictionary<string, string> keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, SignatureCheck> pair in checks)
                {
                    SignatureCheck check = pair.Value;
                    if (check == null || check.Status != SignatureStatus.Valid) continue;
                    FollowKeySuccession(check.KeyId, check.Successions); // a handover to this key moves the trust held under the older one
                    keys[pair.Key] = check.KeyId;
                }
                foreach (ModInfo mod in enabled.Where(m => !IsTrusted(m, keys.GetValueOrDefault(m.ActiveToken))).ToList())
                {
                    if (await ConfirmCodeTrustAsync(mod, true)) continue;
                    SetEnabledResult result = ModLibrary.SetEnabled(mod, false, settings, modOrder);
                    changed = true;
                    if (result.Outcome == SetEnabledOutcome.Saved) continue;
                    string reason = result.Outcome == SetEnabledOutcome.ModsJsonInvalid ? T("ModsJsonInvalidWarning")
                        : result.Outcome == SetEnabledOutcome.GameRunning ? T("GameRunningWarning")
                        : result.Error != null ? result.Error.Message : T("ModsJsonERROR");
                    await Dialogs.ShowMessageAsync(T("ModsJsonSaveFailed", ("Problem", reason)), "DW2 Mod Launcher");
                }
                if (changed) { SaveSettings(); Refresh(); }
            }
            finally { trustCheckRunning = false; }
        }

        /// <summary>
        /// A verified key handover reached the key a mod is now signed with: the trust and the remembered authors held under the older key(s) move to it (the older key's
        /// holder chose it, which is proof), and the player is told. Safe to call with nothing: no signer or no statements changes nothing. UI thread only.
        /// </summary>
        public void FollowKeySuccession(string signerKeyId, IEnumerable<KeySuccession> verified)
        {
            if (signerKeyId == null || verified == null) return;
            List<string> moved = KeySuccession.Follow(settings.TrustedCatalogMods, settings.KnownSigners, signerKeyId, verified);
            if (moved.Count == 0) return;
            Logger.Log("Key succession", "Trust moved from " + string.Join(", ", moved) + " to " + signerKeyId + " (the older key signed the handover).");
            SaveSettings();
            SetStatus(T("KeySuccessionFollowed", ("Key", AuthorKey.Fingerprint(signerKeyId))));
        }

        /// <summary>What a mod's files say about its signature, or null when they cannot be read. Hashes the files: call off the UI thread.</summary>
        private static SignatureCheck VerifyQuietly(ModInfo mod)
        {
            try
            {
                return ModSignature.Verify(mod.ContentRoot ?? mod.Folder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Files that cannot be read cannot be vouched for: no key, so the trust tied to one is asked about again. Logged, never silent.
                Logger.LogException("Check signature of " + mod.ActiveToken, ex);
                return null;
            }
        }

        /// <summary>True when the mod may be enabled: it holds no code, it is already trusted, or the player just said yes. Workshop and local mods alike.</summary>
        private async Task<bool> ConfirmCodeTrustAsync(ModInfo mod, bool alreadyEnabled = false)
        {
            if (!RunsCode(mod)) return true;
            SignatureCheck signature;
            try { signature = await Task.Run(() => ModSignature.Verify(mod.ContentRoot ?? mod.Folder)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Files the launcher cannot read cannot be vouched for; the question is asked without a signer line, and the reason is logged.
                Logger.LogException("Check signature of " + mod.ActiveToken, ex);
                signature = new SignatureCheck { Status = SignatureStatus.Unsigned };
            }
            string signedBy = signature.Status == SignatureStatus.Valid ? signature.KeyId : null;
            if (signedBy != null) FollowKeySuccession(signedBy, signature.Successions);
            if (IsTrusted(mod, signedBy)) return true;
            string name = mod.DisplayName ?? mod.Id;
            string author = string.IsNullOrWhiteSpace(mod.Author) ? T("TrustAuthorUnknown") : mod.Author;
            SignerLines signer = TrustSignerText.Describe(this, name, signature.Author ?? author, signedBy, false, KeyChangedFor(mod, signedBy), TrustSignerText.ProblemOf(this, name, signature), signedBy == null ? null : signature.SteamId, mod.IsWorkshop && !string.IsNullOrWhiteSpace(mod.WorkshopCreator) ? mod.WorkshopCreator.Trim() : null);
            Bitmap cover = null;
            if (!string.IsNullOrWhiteSpace(mod.PreviewImage))
            {
                try { cover = ImageLoader.Load(mod.PreviewImage, 640); }
                catch (Exception ex) { Logger.LogException("Load preview of " + mod.ActiveToken, ex); }
            }
            TrustPrompt prompt = new TrustPrompt
            {
                Title = T("CatalogTrustTitle"),
                Heading = T("CatalogTrustHeading"),
                Name = name,
                Version = string.IsNullOrWhiteSpace(mod.Version) ? "" : T("CatalogTrustVersion", ("Version", mod.Version)),
                Author = T("CatalogTrustAuthor", ("Author", author)),
                Detail = mod.IsWorkshop ? T("SteamTrustDetail", ("Item", mod.Id)) : T("LocalTrustDetail", ("Folder", mod.Folder)),
                Description = mod.Description ?? "",
                Warning = T("CatalogTrustWarning", ("Author", author)),
                Notice = alreadyEnabled ? T(mod.IsWorkshop ? "SteamTrustEnabledNotice" : "LocalTrustEnabledNotice", ("Mod", name)) : "",
                Signer = signer.Signer,
                SignerNotice = signer.SignerNotice,
                SignerAlert = signer.SignerAlert,
                Question = T(alreadyEnabled ? "SteamTrustQuestionEnabled" : "SteamTrustQuestion", ("Author", author), ("Mod", name)),
                Footnote = T("CatalogTrustFootnote"),
                YesText = T(alreadyEnabled ? "SteamTrustYesEnabled" : "SteamTrustYes"),
                NoText = T("CatalogTrustNo"),
                Cover = cover
            };
            if (!await Dialogs.ConfirmTrustAsync(prompt)) return false;
            RecordTrust(mod, signedBy);
            if (signedBy != null) KnownSigners.Remember(settings.KnownSigners, signature.Author, signedBy, signature.SteamId);
            SaveSettings();
            return true;
        }

        /// <summary>Lets every enabled mod take the settings other mods gave it (docs/Settings Migration.md). Returns what the player should be told.</summary>
        private List<string> MigrateModSettings(IEnumerable<ModInfo> mods)
        {
            return ModSettingsMigration.Run(mods, IsSelected, key => T(key)).Problems;
        }

        /// <summary>Completes the settings file of every enabled mod (keys added by a mod update appear at their defaults).</summary>
        private void SyncEnabledModSettings()
        {
            foreach (ModInfo mod in AllMods)
            {
                if (!IsSelected(mod)) continue;
                try
                {
                    ModSettingsSchema schema = ModSettingsSchemaReader.Read(mod.ContentRoot ?? mod.Folder);
                    if (schema != null) ModSettingsStore.GetOrCreateValues(mod, schema);
                }
                catch (Exception ex)
                {
                    Logger.LogException("Sync mod settings", ex);
                    AddProblem(T("ModSettingsNotPrepared", ("Mod", mod.DisplayName ?? mod.Id), ("Problem", ex.Message)));
                }
            }
        }

        private void Analyze()
        {
            collisions = ConflictAnalyzer.Analyze(AllMods, m => modOrder.IsEnabledForConflict(m, settings));
            ConflictAnalyzer.AnalyzeEnabledCopies(AllMods, m => modOrder.IsEnabledForConflict(m, settings));
            AnalyzeDependencies();
            AnalyzeHooks();
        }

        /// <summary>Puts each enabled mod's unmet dw2modlauncher.json dependencies on the mod, so the list and details warn before launch (a mod that is not enabled has none).</summary>
        private void AnalyzeDependencies()
        {
            List<ModInfo> enabled = OrderedEnabledMods();
            foreach (ModInfo mod in AllMods) mod.DependencyProblems = enabled.Contains(mod) ? ModDependencies.ProblemsOf(mod, enabled, AllMods, key => T(key)) : new List<string>();
        }

        /// <summary>The last code-overlap analysis (docs/plans/hook-manifest.md): who patches the same game code, stale hook data, channel version mismatches.</summary>
        public HookAnalysis HookAnalysis { get; private set; } = new HookAnalysis();

        // what the loader recorded in earlier sessions, as last read by AnalyzeHooks (null: none yet)
        private ObservedHooksFile observedHooks;

        private void AnalyzeHooks()
        {
            // The history keeps what every session saw per mod, so a mod taken out of the launch list still has its record (and can be checked before it is added back).
            (ObservedHooksFile observed, string observedError) = HookFiles.UpdateObservedHistory(HookFiles.ObservedPath(), HookFiles.HistoryPath(), key => T(key));
            if (observedError != null) AddProblem(observedError);
            observedHooks = observed;
            // version-pinned "Compatible with" entries become claims about the hooks themselves, as soon as both sides' patches are known in full
            HookClaimMigrationResult migrated = HookClaimMigration.Run(AllMods.ToList(), observed, key => T(key), DateTime.Now);
            foreach (string problem in migrated.Problems) AddProblem(problem);
            foreach ((ModInfo mod, int claims) in migrated.Written) Logger.Log("Hook claims", (mod.DisplayName ?? mod.Id) + ": " + claims + " hook claims made from its Compatible with entries");
            HookAnalysis = HookOverlapAnalyzer.Analyze(OrderedEnabledMods(), observed, HookFiles.SettingIsOn, new HashSet<string>(settings.AcknowledgedHooks ?? new List<string>()), key => T(key),
                notEnabled: AllMods.Where(m => !IsSelected(m)));
            // a player who makes no mods sees real conflicts only; the cautions are for an author to look into
            if (!IsModAuthor) HookOverlapAnalyzer.HideCautions(HookAnalysis);
            HookOverlapAnalyzer.Apply(AllMods, HookAnalysis, key => T(key));
            // an unreadable hooks file is an error to show; stale data and overlaps are shown on the mods
            foreach (HookNote note in HookAnalysis.Notes.Where(n => n.Error)) AddProblem(note.Text);
        }

        /// <summary>
        /// The code-overlap analysis as it will read once <paramref name="mod"/> is at <paramref name="version"/>. A session record of a mod's patches only holds
        /// for the exact version that ran, so a publish that changes the version makes the launcher read the mod's hooks file instead; the Publish dialog
        /// asks here so it shows (and warns about) what the author will see afterwards, not what the old version's record says.
        /// </summary>
        private HookAnalysis AnalyzeAsVersion(ModInfo mod, string version)
        {
            string installed = mod.Version;
            mod.Version = version;
            try
            {
                return HookOverlapAnalyzer.Analyze(OrderedEnabledMods(), observedHooks, HookFiles.SettingIsOn, new HashSet<string>(settings.AcknowledgedHooks ?? new List<string>()), key => T(key),
                    notEnabled: AllMods.Where(m => !IsSelected(m)));
            }
            finally { mod.Version = installed; }
        }

        private void ApplySourceNames()
        {
            foreach (ModInfo mod in managedMods) mod.SourceName = T("GameModFolder");
            foreach (ModInfo mod in workshopMods) mod.SourceName = "Steam Workshop";
        }

        private void RebuildRows()
        {
            ModInfo keepSelected = selectedRow == null ? null : selectedRow.Mod;
            // A rescan replaces every row object, which would send the list back to the top and then re-centre the selection:
            // note where the list is, hold back the reveal scrolls that follow, and put it back once the new rows are laid out.
            Action restoreScroll = CaptureListScroll?.Invoke();
            if (restoreScroll != null) suppressReveal = true;
            foreach (ModInfo mod in AllMods)
            {
                EvaluatePublishState(mod);
                string id = mod.IsWorkshop ? null : ModDetails.WorkshopId(mod);
                mod.Visibility = id != null && visibilityCache.TryGetValue(id, out ModVisibility known) ? known : (ModVisibility?)null;
            }
            populating = true;
            // Rows are kept for mods that are still there (rebound to the new scan); only mods that came or went add or remove a row.
            List<ModInfo> scanned = ModLibrary.OrderForDisplay(AllMods, modOrder).ToList();
            List<ModRowViewModel> reused = new List<ModRowViewModel>();
            foreach (ModRowViewModel old in Mods.ToList())
            {
                ModInfo now = scanned.FirstOrDefault(m => SameMod(m, old.Mod));
                if (now == null) { Mods.Remove(old); continue; }
                old.Rebind(now);
                reused.Add(old);
            }
            foreach (ModInfo mod in scanned)
            {
                if (reused.Any(r => r.Mod == mod)) continue;
                Mods.Add(new ModRowViewModel(mod, RelayCommand.WithParameter(row => { var _ = ToggleAsync((ModRowViewModel)row); }), settings.ManagedModsRoot) { Strings = key => T(key), SteamOn = () => SteamEnabled, GitHubOn = () => settings.PublishToGitHub, AuthorName = () => settings.AuthorName, TrustCheck = IsTrusted, FromCatalog = mod => CatalogInstalls.IsFromCatalog(settings.CatalogInstalls, mod) });
            }
            populating = false;
            RefreshRowStates();
            ApplySort();
            ApplyFilter();
            // A refresh rescans the folders, so the selected mod is a new object: find it again by where it lives (or, failing that, its token).
            SelectedRow = keepSelected == null ? null : Mods.FirstOrDefault(r => r.Mod == keepSelected || SameMod(r.Mod, keepSelected));
            if (restoreScroll == null) return;
            // Queued after the posts ApplySort made, so it runs last.
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() => { suppressReveal = false; restoreScroll(); }, global::Avalonia.Threading.DispatcherPriority.Background);
        }

        private bool suppressReveal;

        /// <summary>Set by the view: notes the list's scroll position and returns the action that restores it (null when the list is not showing).</summary>
        public Func<Action> CaptureListScroll { get; set; }

        private void RaiseReveal()
        {
            if (!suppressReveal) RevealSelectionRequested?.Invoke();
        }

        private static bool SameMod(ModInfo a, ModInfo b)
        {
            if (a.IsWorkshop != b.IsWorkshop) return false;
            if (!string.IsNullOrEmpty(a.Folder) && !string.IsNullOrEmpty(b.Folder)) return string.Equals(a.Folder, b.Folder, StringComparison.OrdinalIgnoreCase);
            return !string.IsNullOrEmpty(a.ActiveToken) && string.Equals(a.ActiveToken, b.ActiveToken, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Recomputes enabled / health / load-order for the existing rows without rebuilding the list (keeps scroll position).</summary>
        private static string PlayedKey(ModInfo mod) { return !string.IsNullOrEmpty(mod.Uid) ? mod.Uid : mod.Id; }

        /// <summary>The game is running: note the version of every enabled mod it started with. They count as played only when the game exits (<see cref="CommitPlayedVersions"/>).</summary>
        private void SnapshotPlayedVersions()
        {
            Dictionary<string, string> pending = new Dictionary<string, string>();
            foreach (ModRowViewModel row in Mods)
            {
                string key = PlayedKey(row.Mod);
                if (row.Enabled && !string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(row.Mod.Version)) pending[key] = row.Mod.Version;
            }
            settings.PendingPlayedVersions = pending;
            SaveSettings();
        }

        /// <summary>The game has exited: the versions it started with are now the ones it has run with, so those mods stop being new.</summary>
        private void CommitPlayedVersions()
        {
            if (settings.PendingPlayedVersions == null || settings.PendingPlayedVersions.Count == 0) return;
            settings.PlayedVersions ??= new Dictionary<string, string>();
            foreach (KeyValuePair<string, string> played in settings.PendingPlayedVersions) settings.PlayedVersions[played.Key] = played.Value;
            settings.PendingPlayedVersions = null;
            SaveSettings();
            MarkUpdatedRows();
        }

        /// <summary>Sets each row's updated flag: it has a played version on record and that is not its version now. The first time, every mod's current version is taken as played.</summary>
        private void MarkUpdatedRows()
        {
            if (settings.PlayedVersions == null)
            {
                settings.PlayedVersions = new Dictionary<string, string>();
                foreach (ModRowViewModel row in Mods)
                {
                    string key = PlayedKey(row.Mod);
                    if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(row.Mod.Version)) settings.PlayedVersions[key] = row.Mod.Version;
                }
                SaveSettings();
            }
            foreach (ModRowViewModel row in Mods)
            {
                string key = PlayedKey(row.Mod);
                // New means a published version the player has not run: never run at all, or run with a different version.
                // The author's own mods never count as updated: their version moves with every build of work in progress, and publishing is no news to them.
                row.UpdatedSincePlayed = !string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(row.Mod.Version) && !row.IsOwnMod
                    && settings.PlayedVersions.TryGetValue(key, out string played) && played != row.Mod.Version;
                row.NeverPlayed = !string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(row.Mod.Version) && !settings.PlayedVersions.ContainsKey(key);
            }
            if (NewModsOnly && Mods.Any(r => r.IsMatch != RowMatches(r))) ApplyFilter();
            RefreshFilterCounts();
        }

        /// <summary>The open items of an own local mod's "Compatible with" list as a tooltip, or null when there are none (or the mod is not ours to mark).</summary>
        private string CompatIssueText(ModInfo mod)
        {
            if (mod.IsWorkshop || !CatalogAutoUpdate.IsOwn(mod, settings.AuthorName)) return null;
            try
            {
                CompatibleListViewModel list = new CompatibleListViewModel(Dialogs, L, mod, AllMods.ToList(), HookAnalysis);
                return list.HasCompatibleCaution ? list.CompatibleCautionTooltip : null;
            }
            catch (Exception ex)
            {
                Logger.LogException("Check the Compatible with list of " + (mod.DisplayName ?? mod.Id), ex);
                return null;
            }
        }

        private void RefreshRowStates()
        {
            Raise(nameof(HasSteamUpdate));
            MarkUpdatedRows();
            // mods.json can list mods that aren't installed (or aren't shown); the game skips those, so number only the ones we have.
            HashSet<string> shown = new HashSet<string>(Mods.Select(r => r.Mod.ActiveToken).Where(t => !string.IsNullOrEmpty(t)), StringComparer.OrdinalIgnoreCase);
            List<string> present = (modOrder.Order ?? new List<string>()).Where(shown.Contains).ToList();
            foreach (ModRowViewModel row in Mods)
            {
                bool enabled = IsSelected(row.Mod);
                row.Enabled = enabled;
                row.Mod.LoadOrderRank = present.FindIndex(t => string.Equals(t, row.Mod.ActiveToken, StringComparison.OrdinalIgnoreCase));
                int severity = ModHealth.Severity(row.Mod, enabled);
                row.HealthSeverity = severity;
                List<string> problems = severity >= 2 ? ModDetails.BuildProblems(row.Mod, severity, key => T(key), 6) : new List<string>();
                row.HealthTip = problems.Count == 0 ? null : (severity == 3 ? T("HealthConflict") : T("HealthCaution")) + "\n" + string.Join("\n", problems);
                row.LoadOrderIndex = present.FindIndex(t => string.Equals(t, row.Mod.ActiveToken, StringComparison.OrdinalIgnoreCase));
                row.RefreshFromMod();
                row.CompatIssueTip = CompatIssueText(row.Mod);
            }
            Settings?.RaiseDirty();
            ShowDetails();
        }

        // ---- order and filter: the list is always the enabled mods in load order, then the rest by name; the filter only hides rows

        private void ApplySort()
        {
            if (Mods.Count == 0) return;
            List<ModRowViewModel> sorted = Mods
                .OrderBy(r => r.LoadOrderIndex < 0 ? int.MaxValue : r.LoadOrderIndex)
                .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            ModRowViewModel keep = selectedRow;
            populating = true;
            for (int i = 0; i < sorted.Count; i++)
            {
                int from = Mods.IndexOf(sorted[i]);
                if (from != i) Mods.Move(from, i);
            }
            populating = false;
            SyncVisibleMods();
            SelectedRow = keep;
            if (keep == null) return;
            // The list control clears its selection when rows move and may do so after this method returns (on its next layout pass),
            // which would drop the selection the user had: put it back once that has happened.
            // Only when the list control dropped it (nothing selected): a row the user clicked in the meantime is their choice and stays.
            global::Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (Mods.Contains(keep) && selectedRow == null) SelectedRow = keep;
                RaiseReveal();
            }, global::Avalonia.Threading.DispatcherPriority.Background);
        }

        /// <summary>Text the mod list is narrowed to: a row stays when its name, author, source or folder contains it (any case).</summary>
        public string FilterText
        {
            get { return filterText; }
            set { if (Set(ref filterText, value ?? "")) { ApplyFilter(); Raise(nameof(IsFiltering)); Raise(nameof(HasFilterText)); } }
        }

        /// <summary>The search box has text: the clear button shows.</summary>
        public bool HasFilterText { get { return FilterText.Length > 0; } }

        /// <summary>Show only the mods in the game's mods folder (the ones the user makes), hiding Steam Workshop copies.</summary>
        public bool LocalModsOnly
        {
            get { return settings.LocalModsOnly; }
            set
            {
                if (settings.LocalModsOnly == value) return;
                settings.LocalModsOnly = value;
                if (value) ClearOtherFilters(nameof(LocalModsOnly));
                SaveSettings();
                Raise();
                ApplyFilter();
                Raise(nameof(IsFiltering));
            }
        }

        /// <summary>Show only local mods changed since their last publish (Steam or GitHub, whichever channel is on).</summary>
        public bool ModifiedModsOnly
        {
            get { return settings.ModifiedModsOnly; }
            set
            {
                if (settings.ModifiedModsOnly == value) return;
                settings.ModifiedModsOnly = value;
                if (value) ClearOtherFilters(nameof(ModifiedModsOnly));
                SaveSettings();
                Raise();
                ApplyFilter();
                Raise(nameof(IsFiltering));
            }
        }

        /// <summary>Show only new mods, the ones drawn in lime green: never run with the game, or not with their current version (<see cref="ModRowViewModel.IsNew"/>).</summary>
        public bool NewModsOnly
        {
            get { return settings.NewModsOnly; }
            set
            {
                if (settings.NewModsOnly == value) return;
                settings.NewModsOnly = value;
                if (value) ClearOtherFilters(nameof(NewModsOnly));
                SaveSettings();
                Raise();
                ApplyFilter();
                Raise(nameof(IsFiltering));
            }
        }

        /// <summary>Show only the player's own mods (local mods by the Author setting, or naming no author).</summary>
        public bool OwnModsOnly
        {
            get { return settings.OwnModsOnly; }
            set
            {
                if (settings.OwnModsOnly == value) return;
                settings.OwnModsOnly = value;
                if (value) ClearOtherFilters(nameof(OwnModsOnly));
                SaveSettings();
                Raise();
                ApplyFilter();
                Raise(nameof(IsFiltering));
            }
        }

        /// <summary>The four filter boxes act as radio buttons: ticking one clears the others (ticking it again shows every mod).</summary>
        private void ClearOtherFilters(string keep)
        {
            if (keep != nameof(LocalModsOnly) && settings.LocalModsOnly) { settings.LocalModsOnly = false; Raise(nameof(LocalModsOnly)); }
            if (keep != nameof(ModifiedModsOnly) && settings.ModifiedModsOnly) { settings.ModifiedModsOnly = false; Raise(nameof(ModifiedModsOnly)); }
            if (keep != nameof(NewModsOnly) && settings.NewModsOnly) { settings.NewModsOnly = false; Raise(nameof(NewModsOnly)); }
            if (keep != nameof(OwnModsOnly) && settings.OwnModsOnly) { settings.OwnModsOnly = false; Raise(nameof(OwnModsOnly)); }
        }

        /// <summary>Whether any filter hides rows; dragging is off then, since a drop position among hidden rows would be ambiguous.</summary>
        public bool IsFiltering { get { return FilterText.Trim().Length > 0 || LocalModsOnly || ModifiedModsOnly || NewModsOnly || OwnModsOnly; } }

        private bool RowMatches(ModRowViewModel row)
        {
            return row.Matches(FilterText.Trim(), LocalModsOnly, ModifiedModsOnly, NewModsOnly, OwnModsOnly);
        }

        private void ApplyFilter()
        {
            foreach (ModRowViewModel row in Mods) row.IsMatch = RowMatches(row);
            SyncVisibleMods();
            // Rows came or went around the selection: bring it back to the middle of the list.
            if (selectedRow != null && VisibleMods.Contains(selectedRow)) RaiseReveal();
            RefreshFilterCounts();
        }

        /// <summary>How many mods each filter would show on its own (whatever else is ticked or typed), for the labels beside the filter boxes.</summary>
        private void RefreshFilterCounts()
        {
            Raise(nameof(LocalFilterLabel));
            Raise(nameof(ModifiedFilterLabel));
            Raise(nameof(NewFilterLabel));
            Raise(nameof(OwnFilterLabel));
            Raise(nameof(NewPlaySubtitle));
            Raise(nameof(HasNewPlaySubtitle));
        }

        /// <summary>The small lime line under the Play label: how many mods are new (the same count as the New filter).</summary>
        public string NewPlaySubtitle { get { return T("NewPlaySubtitle", ("Count", Mods.Count(r => r.IsNew))); } }
        public bool HasNewPlaySubtitle { get { return IsGameIdle && Mods.Any(r => r.IsNew); } }

        public string LocalFilterLabel { get { return T("LocalFilterLabel", ("Count", Mods.Count(r => !r.Mod.IsWorkshop))); } }
        public string ModifiedFilterLabel { get { return T("ModifiedFilterLabel", ("Count", Mods.Count(r => r.IsModified))); } }
        public string NewFilterLabel { get { return T("NewFilterLabel", ("Count", Mods.Count(r => r.IsNew))); } }
        public string OwnFilterLabel { get { return T("OwnFilterLabel", ("Count", Mods.Count(r => r.IsOwnMod))); } }

        /// <summary>Makes VisibleMods the matching rows of Mods in Mods' order, with the fewest changes (so the list keeps its place).</summary>
        private void SyncVisibleMods()
        {
            List<ModRowViewModel> target = Mods.Where(r => r.IsMatch).ToList();
            foreach (ModRowViewModel gone in VisibleMods.Where(r => !target.Contains(r)).ToList()) VisibleMods.Remove(gone);
            for (int i = 0; i < target.Count; i++)
            {
                if (i < VisibleMods.Count && VisibleMods[i] == target[i]) continue;
                int at = VisibleMods.IndexOf(target[i]);
                if (at >= 0) VisibleMods.Move(at, i);
                else VisibleMods.Insert(i, target[i]);
            }
        }

        // ---- enabling and load order

        private async Task ToggleAsync(ModRowViewModel row)
        {
            if (row == null || populating) return;
            bool enable = !IsSelected(row.Mod);
            if (enable && !await ConfirmCodeTrustAsync(row.Mod))
            {
                Refresh();
                return;
            }
            // The new mod goes where its row sits among the enabled ones, so a position dragged while the game was running still counts.
            snapNote = "";
            if (enable) SnapToDependencyOrder(row);
            // Clicking the checkbox selects the row (after the snap, whose moves can drop the list's selection): ApplySort below keeps whatever is selected and follows it to its new place.
            SelectedRow = row;
            List<string> listOrder = Mods.Where(r => r == row || IsSelected(r.Mod)).Select(r => r.Mod.ActiveToken).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            SetEnabledResult result = ModLibrary.SetEnabled(row.Mod, enable, settings, modOrder, listOrder);
            SaveSettings();
            switch (result.Outcome)
            {
                case SetEnabledOutcome.ModsJsonInvalid:
                    await Dialogs.ShowMessageAsync(T("ModsJsonInvalidWarning"), "DW2 Mod Launcher");
                    Refresh();
                    return;
                case SetEnabledOutcome.GameRunning:
                    await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher");
                    Refresh();
                    return;
                case SetEnabledOutcome.NoModsFolder:
                    await Dialogs.ShowMessageAsync(T("ModsFolderMissingForEnable", ("Folder", settings.ManagedModsRoot ?? "")), "DW2 Mod Launcher");
                    Refresh();
                    return;
                case SetEnabledOutcome.WriteFailed:
                    Logger.LogException("Write DW2 mods.json", result.Error);
                    await Dialogs.ShowMessageAsync(T("ModsJsonSaveFailed", ("Problem", result.Error.Message)), "DW2 Mod Launcher");
                    modOrder = ModOrderStore.Read(ModsJsonPath());
                    break;
                case SetEnabledOutcome.Saved:
                    SetStatus(snapNote.Length > 0 ? T("DW2ModSettingsSavedAndMoved", ("Mod", snapNote)) : T("DW2ModSettingsSaved"));
                    if (result.SettingsError != null)
                        await Dialogs.ShowMessageAsync(T("ModEnabledSettingsFailed", ("Mod", row.Mod.DisplayName), ("Problem", result.SettingsError.Message)), "DW2 Mod Launcher");
                    // the mod just enabled may be the one that was given settings
                    if (enable)
                    {
                        List<string> migrationProblems = MigrateModSettings(AllMods);
                        if (migrationProblems.Count > 0) await Dialogs.ShowMessageAsync(string.Join("\n\n", migrationProblems), "DW2 Mod Launcher");
                    }
                    break;
            }
            Analyze();
            RefreshRowStates();
            // Enabling a mod gives it a load-order number and unchecking drops it below the last enabled one (unnumbered rows
            // sort last), so it changes place either way: follow it there and keep it selected.
            SelectedRow = row;
            ApplySort();
            RevealSelectionRequested?.Invoke();
            UpdateStatus();
            Settings.UpdateCommandPreview();
        }

        /// <summary>Before a row is enabled, moves it the least that its loadAfter / loadBefore rules need among the enabled rows, and says so.</summary>
        private string snapNote = "";
        private void SnapToDependencyOrder(ModRowViewModel row)
        {
            List<ModRowViewModel> enabledRows = Mods.Where(r => r != row && IsSelected(r.Mod)).ToList();
            int desired = Mods.Take(Mods.IndexOf(row)).Count(r => r != row && IsSelected(r.Mod));
            int snapped = ModDependencies.NearestValidIndex(enabledRows.Select(r => r.Mod).ToList(), row.Mod, desired);
            if (snapped == desired) return;
            // the row goes just before the enabled row now below it, or just after the last enabled row
            int target = snapped < enabledRows.Count ? Mods.IndexOf(enabledRows[snapped]) : Mods.IndexOf(enabledRows[enabledRows.Count - 1]) + 1;
            int from = Mods.IndexOf(row);
            if (from < target) target--;
            if (from != target) Mods.Move(from, target);
            snapNote = row.Name;
        }

        /// <summary>Raised when the view should scroll the selected row into view, centred where there is room.</summary>
        public event Action RevealSelectionRequested;

        /// <summary>The rows an enabled row may not be dragged past: those it must load after (above it) and before (below it). Both empty for a disabled row.</summary>
        public void DragLimits(ModRowViewModel row, out List<ModRowViewModel> mustFollow, out List<ModRowViewModel> mustPrecede)
        {
            mustFollow = new List<ModRowViewModel>();
            mustPrecede = new List<ModRowViewModel>();
            if (!IsSelected(row.Mod)) return;
            ModDependencies.Limits(Mods.Where(r => IsSelected(r.Mod)).Select(r => r.Mod).ToList(), row.Mod, out List<ModInfo> follow, out List<ModInfo> precede);
            mustFollow = Mods.Where(r => follow.Contains(r.Mod)).ToList();
            mustPrecede = Mods.Where(r => precede.Contains(r.Mod)).ToList();
        }

        /// <summary>
        /// The furthest insertion point (a gap index, before removing the row) that still changes an enabled mod's load order: just after the last other
        /// enabled mod, since only enabled mods are ordered. Null for a disabled mod, which may go anywhere.
        /// </summary>
        public int? DragInsertCeiling(ModRowViewModel row)
        {
            if (!IsSelected(row.Mod)) return null;
            int last = -1;
            for (int i = 0; i < Mods.Count; i++)
            {
                if (Mods[i] != row && IsSelected(Mods[i].Mod)) last = i;
            }
            return last + 1;
        }

        /// <summary>Moves a row (drag and drop) and writes the new load order.</summary>
        public void MoveRow(ModRowViewModel row, int toIndex)
        {
            int from = Mods.IndexOf(row);
            if (from < 0) return;
            toIndex = Math.Max(0, Math.Min(toIndex, Mods.Count - 1));
            // An enabled mod may not be dropped where a loadAfter / loadBefore rule of its own (or of another enabled mod) is broken; a disabled one goes anywhere.
            if (from != toIndex && IsSelected(row.Mod))
            {
                List<ModRowViewModel> proposed = Mods.ToList();
                proposed.RemoveAt(from);
                proposed.Insert(toIndex, row);
                List<string> broken = ModDependencies.Violations(proposed.Where(r => IsSelected(r.Mod)).Select(r => r.Mod).ToList(), row.Mod, key => T(key));
                if (broken.Count > 0)
                {
                    SetStatus(T("LoadOrderRuleBlocked", ("Mods", string.Join(T("ListSeparator"), broken))));
                    SelectedRow = row;
                    return;
                }
            }
            if (from == toIndex)
            {
                // Nothing moved (a click that wobbled into a drag): the sort order stays as the user set it.
                SelectedRow = row;
                return;
            }
            Mods.Move(from, toIndex);
            SelectedRow = row;
            CommitListOrder();
        }

        private void CommitListOrder()
        {
            if (GameProcess.IsRunning(settings.GameRoot)) return;
            List<string> ordered = Mods.Where(r => IsSelected(r.Mod)).Select(r => r.Mod.ActiveToken).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            try
            {
                List<string> written = ModOrderStore.Write(ModsJsonPath(), ModOrderStore.Reorder(modOrder.Order, ordered));
                if (written == null) return;
                modOrder.Order = written;
                modOrder.FileFound = true;
                SetStatus(T("LoadOrderSaved"));
                Settings.UpdateCommandPreview();
                RefreshRowStates();
            }
            catch (Exception ex)
            {
                Logger.LogException("Write load order", ex);
                var _ = Dialogs.ShowMessageAsync(T("LoadOrderSaveFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        // ---- details panel and toolbar

        private void ShowDetails()
        {
            Raise(nameof(HasSelection));
            Raise(nameof(HasSteamUpdate));
            ModInfo mod = selectedRow == null ? null : selectedRow.Mod;
            if (mod == null)
            {
                DetailTitle = "";
                DetailText = "";
                DetailDescription = "";
                DetailVersion = "";
                DetailSource = "";
                DetailWorkshopId = "";
                DetailPublishState = "";
                DetailPublishTip = null;
                DetailVisibility = "";
                DetailLinks = new List<DetailLine>();
                ConflictCallout.Clear();
                CautionCallout.Clear();
                Preview = null;
                return;
            }
            ReloadLocalFiles(mod);
            // The author edits a local mod's folder at any time, so the selected mod is compared again each time its details are shown.
            EvaluatePublishState(mod);
            selectedRow.RefreshPublishState();
            ReapplyModifiedFilter();
            MarkUpToDateCommand.RaiseCanExecuteChanged();
            RaiseFinishGitHub();
            DetailPublishState = ModDetails.PublishStatusShort(mod, key => T(key));
            DetailPublishTip = ModDetails.PublishStatusTooltip(mod, key => T(key));
            DetailVisibility = VisibilityLine(mod);
            StartVisibilityLookup(mod);
            bool selected = IsSelected(mod);
            // a mod that is not enabled has no health, but what its code would clash with is shown so the player knows before adding it
            int severity = selected ? ModHealth.Severity(mod, true) : ModHealth.HookSeverityIfEnabled(mod);
            DetailTitle = mod.DisplayName ?? "";
            DetailVersion = string.IsNullOrWhiteSpace(mod.Version) ? "" : T("VersionLine", ("Version", mod.Version));
            DetailDescription = ModDetails.Description(mod);
            DetailText = ModDetails.BuildText(mod, selected, key => T(key));
            DetailSource = T("SourceLine", ("Source", ModDetails.SourceText(mod, settings.ManagedModsRoot)));
            DetailWorkshopId = SteamEnabled ? T("WorkshopIdLine", ("Id", ModDetails.WorkshopId(mod) ?? "—")) : "";
            DetailLinks = ModDetails.BuildLinkLines(mod, OrderedEnabledMods(), key => T(key), m => HookFiles.ReadManifest(m, key => T(key)).Manifest, observedHooks);
            (List<string> conflicts, List<string> cautions) = ModDetails.BuildProblemGroups(mod, severity, key => T(key));
            ConflictCallout.Show(conflicts.Count == 0 ? "" : ProblemsHeader("HealthConflict", conflicts.Count, mod.HookConflictMods, mod.HookConflictMethods, mod.HookConflictNotes.Count, mod.HighRiskConflictCount > 0 ? mod : null),
                string.Join("\n", conflicts), mod.HookConflictNotes.Count > 0, mod.HighRiskConflictCount > 0 ? T("ConflictWinnerExplain") : null);
            CautionCallout.Show(cautions.Count == 0 ? "" : ProblemsHeader("HealthCaution", cautions.Count, mod.HookCautionMods, mod.HookCautionMethods, mod.HookNotes.Count - mod.HookConflictNotes.Count, mod.HighRiskConflictCount == 0 && mod.LowRiskConflictCount > 0 ? mod : null),
                string.Join("\n", cautions), mod.HookNotes.Count - mod.HookConflictNotes.Count > 0, mod.HighRiskConflictCount == 0 && mod.LowRiskConflictCount > 0 ? T("ConflictWinnerExplain") : null);
            Preview = ImageLoader.Load(mod.PreviewImage, 0);
        }

        /// <summary>"Conflict: 3 mods, 5 hooks" when everything listed is a code-hook overlap, else "Conflict (N)" with N the lines listed.</summary>
        private string ProblemsHeader(string headingKey, int listed, int mods, int methods, int hookLines, ModInfo fileConflicts = null)
        {
            string heading = T(headingKey);
            // only file conflicts listed: "Caution: 2 files, 1 mod"
            if (fileConflicts != null && listed == 1 && hookLines == 0 && fileConflicts.ConflictCount > 0)
                return T("ConflictFilesSummary", ("Heading", heading),
                    ("Files", T(fileConflicts.ConflictCount == 1 ? "ConflictCountFilesOne" : "ConflictCountFiles", ("Count", fileConflicts.ConflictCount))),
                    ("Mods", T(fileConflicts.ConflictMods.Count == 1 ? "HookCountModsOne" : "HookCountMods", ("Count", fileConflicts.ConflictMods.Count))));
            if (mods == 0 || mods != listed) return T("HookProblemsCount", ("Heading", heading), ("Count", listed));
            return T("HookProblemsSummary", ("Heading", heading), ("Mods", T(mods == 1 ? "HookCountModsOne" : "HookCountMods", ("Count", mods))), ("Hooks", T(methods == 1 ? "HookCountHooksOne" : "HookCountHooks", ("Count", methods))));
        }

        private string VisibilityLine(ModInfo mod)
        {
            return mod.Visibility.HasValue ? T("VisibilityLine", ("Visibility", T(PublishDialogViewModel.LabelKey(mod.Visibility.Value)))) : "";
        }

        /// <summary>
        /// Asks Steam, once per session per item, what visibility a published local mod has, and fills it into the list and details pane when the
        /// answer arrives. Only runs for the selected mod, so the list fills in as the author clicks through it. No answer (Steam not running)
        /// leaves it blank and the next selection tries again.
        /// </summary>
        private void StartVisibilityLookup(ModInfo mod)
        {
            string id = mod.IsWorkshop ? null : ModDetails.WorkshopId(mod);
            if (id == null || !long.TryParse(id, out long itemId) || mod.Visibility.HasValue || !SteamEnabled || publishRunning || steamUnavailable || !visibilityLookups.Add(id)) return;
            var _ = LookupVisibilityAsync(id, itemId);
        }

        private async Task LookupVisibilityAsync(string id, long itemId)
        {
            ModVisibility? found = null;
            try
            {
                IModPublisher reader = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                found = await Task.Run(() => reader.GetVisibility(itemId));
            }
            catch (Exception ex) { Logger.LogException("Look up Steam visibility of " + id, ex); }
            visibilityLookups.Remove(id);
            if (!found.HasValue)
            {
                steamUnavailable = true;
                return;
            }
            ApplyVisibility(id, found.Value);
        }

        /// <summary>Remembers an item's Steam visibility and shows it on every row of that item and in the details pane if it is selected.</summary>
        private void ApplyVisibility(string id, ModVisibility visibility)
        {
            visibilityCache[id] = visibility;
            foreach (ModRowViewModel row in Mods)
            {
                if (row.Mod.IsWorkshop || ModDetails.WorkshopId(row.Mod) != id) continue;
                row.Mod.Visibility = visibility;
                row.RefreshPublishState();
            }
            RefreshFilterCounts();
            if (selectedRow != null && !selectedRow.Mod.IsWorkshop && ModDetails.WorkshopId(selectedRow.Mod) == id) DetailVisibility = VisibilityLine(selectedRow.Mod);
        }

        /// <summary>Forgets what Steam last said about a mod's visibility (a dialog or publish may have changed it) and shows the details again, which asks afresh.</summary>
        private void ForgetVisibility(ModInfo mod)
        {
            string id = mod == null || mod.IsWorkshop ? null : ModDetails.WorkshopId(mod);
            if (id != null) visibilityCache.Remove(id);
            if (mod != null) mod.Visibility = null;
            ShowDetails();
        }

        /// <summary>Compares a published local mod's folder with its record. An unreadable record or folder is logged and leaves the mod's state unknown.</summary>
        private void EvaluatePublishState(ModInfo mod)
        {
            try { PublishedState.Evaluate(mod); }
            catch (Exception ex)
            {
                Logger.LogException("Compare " + (mod.DisplayName ?? mod.Id) + " with its last publish", ex);
                mod.PublishStatus = PublishStatus.Unknown;
                mod.UnpublishedChanges = new List<string>();
            }
            try { PublishedState.EvaluateGitHub(mod); }
            catch (Exception ex)
            {
                Logger.LogException("Compare " + (mod.DisplayName ?? mod.Id) + " with its last GitHub release", ex);
                mod.GitHubStatus = PublishStatus.Unknown;
                mod.GitHubChanges = new List<string>();
            }
            try { if (ModSigningState.Evaluate(mod, settings.SignMods, settings.AuthorName)) QueueSignatureCheck(mod); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Check the signature of " + (mod.DisplayName ?? mod.Id), ex);
                mod.Signature = null;
            }
            signingInputs = settings.SignMods + "|" + settings.AuthorName;
        }

        private string signingInputs;

        // Downloaded mods that carry a signature are checked in full (every file hashed) one after another off the UI thread; each result is shown as it arrives.
        private readonly System.Collections.Concurrent.ConcurrentQueue<ModInfo> signatureQueue = new System.Collections.Concurrent.ConcurrentQueue<ModInfo>();
        private int signatureWorkerRunning;

        private void QueueSignatureCheck(ModInfo mod)
        {
            signatureQueue.Enqueue(mod);
            if (Interlocked.Exchange(ref signatureWorkerRunning, 1) == 1) return;
            Task.Run(() =>
            {
                try
                {
                    while (signatureQueue.TryDequeue(out ModInfo next))
                    {
                        SignatureCheck check = null;
                        try { check = ModSigningState.CheckDownloaded(next); }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            Logger.LogException("Check the signature of " + (next.DisplayName ?? next.Id), ex);
                        }
                        if (check == null) continue;
                        ModInfo done = next;
                        Dispatcher.UIThread.Post(() =>
                        {
                            done.Signature = check;
                            Mods.FirstOrDefault(r => ReferenceEquals(r.Mod, done))?.RefreshPublishState();
                            RefreshFilterCounts();
                        });
                    }
                }
                finally { Interlocked.Exchange(ref signatureWorkerRunning, 0); }
            });
        }

        /// <summary>Compares the mod's folder with its record right now, so a dialog about to open shows the folder as it is and not as of the last scan.</summary>
        private void FreshenPublishState(ModInfo mod)
        {
            EvaluatePublishState(mod);
            Mods.FirstOrDefault(r => ReferenceEquals(r.Mod, mod))?.RefreshPublishState();
            ReapplyModifiedFilter();
        }

        /// <summary>A mod's publish state just changed: with the Modified filter on, rows may need to appear or go.</summary>
        private void ReapplyModifiedFilter()
        {
            if (ModifiedModsOnly && Mods.Any(r => r.IsMatch != RowMatches(r))) ApplyFilter();
            RefreshFilterCounts();
        }

        /// <summary>
        /// A local mod's files are the author's to edit at any time, so the details pane re-reads what it shows (names, description,
        /// preview, included tools/documents) instead of trusting the last scan. Conflict and state fields are left alone.
        /// </summary>
        private void ReloadLocalFiles(ModInfo mod)
        {
            if (mod.IsWorkshop || string.IsNullOrWhiteSpace(mod.ModJsonPath) || !File.Exists(mod.ModJsonPath)) return;
            try
            {
                ModInfo fresh = ModScanner.ReadModInfo(mod.Folder, mod.ModJsonPath, false, key => T(key));
                mod.DisplayName = fresh.DisplayName;
                mod.Version = fresh.Version;
                mod.Description = fresh.Description;
                mod.DescriptionOverride = fresh.DescriptionOverride;
                mod.PreviewImage = fresh.PreviewImage;
                mod.IncludedTools = fresh.IncludedTools;
                mod.IncludedDocuments = fresh.IncludedDocuments;
                mod.DocsUrl = fresh.DocsUrl;
            }
            catch (Exception ex) { Logger.LogException("Reload mod files for details", ex); }
        }

        /// <summary>The Workshop item id behind a row: the folder name for a Workshop copy, or the id written into mod.json by a publish.</summary>
        private string SteamPageId(ModRowViewModel row)
        {
            if (row == null || !SteamEnabled) return null;
            string id = row.Mod.IsWorkshop ? row.Mod.Id : row.Mod.WorkshopId;
            return long.TryParse(id, out long _) ? id : null;
        }

        private void OpenSteamPage()
        {
            string id = SteamPageId(selectedRow);
            if (id != null) OpenSteamPage(id);
        }

        /// <summary>Opens the item in the Steam client, falling back to the default browser if the steam:// link can't be handled.</summary>
        private void OpenSteamPage(string id)
        {
            try { PlatformShell.Create().OpenUrl("steam://url/CommunityFilePage/" + id); }
            catch
            {
                try { PlatformShell.Create().OpenUrl("https://steamcommunity.com/sharedfiles/filedetails/?id=" + id); }
                catch (Exception ex) { var _ = Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher"); }
            }
        }

        private void OpenModFolder()
        {
            if (selectedRow == null) return;
            string path = selectedRow.Mod.Folder;
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) { var _ = Dialogs.ShowMessageAsync(T("FolderNotFound"), "DW2 Mod Launcher"); return; }
                PlatformShell.Create().OpenFolder(path);
            }
            catch (Exception ex) { var _ = Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher"); }
        }

        /// <summary>Where the saves are: the folder an enabled save-managing mod names, else the game's own.</summary>
        private string SaveFolder()
        {
            bool manages = OrderedEnabledMods().Any(m => LauncherMetaReader.Read(m)?.managesSaves == true);
            return SaveGames.Folder(settings.GameRoot, manages, out bool _);
        }

        private void OpenSaveGameFolder()
        {
            string path = SaveFolder();
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) { var _ = Dialogs.ShowMessageAsync(T("FolderNotFound"), "DW2 Mod Launcher"); return; }
                PlatformShell.Create().OpenFolder(path);
            }
            catch (Exception ex)
            {
                Logger.LogException("Open save game folder", ex);
                var _ = Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        private void OpenLogFolder()
        {
            string path = BugReport.LogFolder(settings.LogDirectory, settings.GameRoot);
            try
            {
                if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) { var _ = Dialogs.ShowMessageAsync(T("FolderNotFound"), "DW2 Mod Launcher"); return; }
                PlatformShell.Create().OpenFolder(path);
            }
            catch (Exception ex)
            {
                Logger.LogException("Open log folder", ex);
                var _ = Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        /// <summary>The recent log files, and the summary text built from them.</summary>
        private (List<BugReport.Source> Logs, string Summary) BuildBugSummary()
        {
            string logFolder = BugReport.LogFolder(settings.LogDirectory, settings.GameRoot);
            List<BugReport.Source> logs = BugReport.LogSources(logFolder, Logger.CrashLogPath, DateTime.Now);
            List<ModInfo> enabled = OrderedEnabledMods();
            List<string> header = new List<string>
            {
                "DW2 Mod Launcher " + AppVersion.Display,
                System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                "Game folder: " + settings.GameRoot,
                "Saves folder: " + SaveFolder(),
                "Enabled mods (" + enabled.Count + "): " + string.Join(", ", enabled.Select(m => (m.DisplayName ?? m.Id) + (string.IsNullOrEmpty(m.Version) ? "" : " " + m.Version))),
            };
            return (logs, BugReport.Summary(header, logs, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        }

        private async Task CopyBugSummaryAsync()
        {
            try
            {
                await Dialogs.CopyTextAsync(BuildBugSummary().Summary);
                await Dialogs.ShowMessageAsync(T("BugSummaryCopied"), "DW2 Mod Launcher");
            }
            catch (Exception ex)
            {
                Logger.LogException("Copy bug report summary", ex);
                await Dialogs.ShowMessageAsync(T("BugReportFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        /// <summary>The enabled mods, one per line in load order, on the clipboard.</summary>
        private async Task CopyModListAsync()
        {
            try
            {
                IEnumerable<string> lines = OrderedEnabledMods().Select(m => (m.DisplayName ?? m.Id) + (string.IsNullOrEmpty(m.Version) ? "" : " " + m.Version));
                await Dialogs.CopyTextAsync(string.Join(Environment.NewLine, lines));
                await Dialogs.ShowMessageAsync(T("ModListCopied"), "DW2 Mod Launcher");
            }
            catch (Exception ex)
            {
                Logger.LogException("Copy mod list", ex);
                await Dialogs.ShowMessageAsync(T("ModListCopyFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        private async Task CreateBugReportAsync()
        {
            try
            {
                string downloads = await Dialogs.DownloadsFolderAsync();
                if (string.IsNullOrEmpty(downloads) || !Directory.Exists(downloads)) { await Dialogs.ShowMessageAsync(T("BugReportNoDownloads"), "DW2 Mod Launcher"); return; }
                var (logs, summary) = BuildBugSummary();
                List<BugReport.Source> files = new List<BugReport.Source>(logs);
                string modsJson = ModsJsonPath();
                if (File.Exists(modsJson)) files.Add(new BugReport.Source { Path = modsJson, EntryName = "Mods/" + Path.GetFileName(modsJson) });
                if (settings.BugReportIncludesSave)
                {
                    FileInfo save = SaveGames.Latest(SaveFolder());
                    if (save == null) { await Dialogs.ShowMessageAsync(T("BugReportNoSave"), "DW2 Mod Launcher"); return; }
                    files.Add(new BugReport.Source { Path = save.FullName, EntryName = "Saves/" + save.Name });
                }
                string zipPath = Path.Combine(downloads, BugReport.ZipName(DateTime.Now));
                long size = BugReport.WriteZip(zipPath, summary, files);
                string message = T("BugReportCreated", ("Size", ByteSize.Format(size)));
                if (size > BugReport.DiscordLimitBytes) message += "\n\n" + T("BugReportTooLarge", ("Limit", ByteSize.Format(BugReport.DiscordLimitBytes)));
                await Dialogs.ShowLinkMessageAsync(message, "DW2 Mod Launcher", new List<DialogLink>
                {
                    new DialogLink { Text = zipPath, Tooltip = T("BugReportShowFileTooltip"), Open = () => PlatformShell.Create().RevealFile(zipPath) },
                    new DialogLink { Text = BugReport.DiscordInvite, Tooltip = T("DiscordLinkTooltip"), Open = () => PlatformShell.Create().OpenUrl(BugReport.DiscordInvite) },
                });
            }
            catch (Exception ex)
            {
                Logger.LogException("Create bug report", ex);
                await Dialogs.ShowMessageAsync(T("BugReportFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        /// <summary>Opens a link clicked in the description.</summary>
        public void OpenDescriptionLink(string url)
        {
            try { PlatformShell.Create().OpenUrl(url); }
            catch (Exception ex)
            {
                Logger.LogException("Open description link " + url, ex);
                var _ = Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        /// <summary>Opens the mod's online guide (dw2modlauncher.json "docsUrl") in the default browser.</summary>
        private void OpenGuide()
        {
            string url = selectedRow?.Mod.DocsUrl;
            if (url == null) return;
            try { PlatformShell.Create().OpenUrl(url); }
            catch (Exception ex)
            {
                Logger.LogException("Open mod guide", ex);
                var _ = Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        private async Task OpenDocsAsync()
        {
            if (selectedRow == null) return;
            ModInfo mod = selectedRow.Mod;
            string chosen = mod.IncludedDocuments.Count == 1
                ? mod.IncludedDocuments[0]
                : await Dialogs.PickFromListAsync(T("OpenDocs"), mod.DisplayName ?? mod.Id, mod.IncludedDocuments);
            if (chosen == null) return;
            try
            {
                string full = ModDocuments.ResolveSafe(mod, chosen);
                if (full == null) { await Dialogs.ShowMessageAsync(T("DocumentMissingWarning"), "DW2 Mod Launcher"); return; }
                PlatformShell.Create().OpenFile(full);
            }
            catch (Exception ex)
            {
                Logger.LogException("Open included document", ex);
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        // ---- creating and deleting local mods

        /// <summary>Disables every mod by writing an empty load order to mods.json, or only the mods picked in the list when several are (refused while the game runs).</summary>
        private async Task ClearAsync()
        {
            if (modOrder.Order == null || modOrder.Order.Count == 0) return;
            if (GameProcess.IsRunning(settings.GameRoot)) { await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher"); return; }
            List<string> keep = new List<string>();
            if (SelectedRows.Count > 1)
            {
                HashSet<string> picked = new HashSet<string>(SelectedRows.Select(r => r.Mod.ActiveToken).Where(t => !string.IsNullOrWhiteSpace(t)), StringComparer.OrdinalIgnoreCase);
                keep = modOrder.Order.Where(t => !picked.Contains(t)).ToList();
                if (keep.Count == modOrder.Order.Count) return;
            }
            try
            {
                ModOrderStore.Write(ModsJsonPath(), keep);
                Refresh();
                SetStatus(T("DW2ModSettingsSaved"));
            }
            catch (Exception ex)
            {
                Logger.LogException("Clear mods.json", ex);
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        /// <summary>Enables every listed mod (or only the mods picked in the list when several are) by appending the ones not yet in mods.json to the load order (existing order kept).</summary>
        private async Task EnableAllAsync()
        {
            if (modOrder.ReadFailed) { await Dialogs.ShowMessageAsync(T("ModsJsonInvalidWarning"), "DW2 Mod Launcher"); return; }
            if (GameProcess.IsRunning(settings.GameRoot)) { await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher"); return; }
            List<string> order = new List<string>(modOrder.Order ?? new List<string>());
            foreach (ModInfo mod in (SelectedRows.Count > 1 ? SelectedRows : Mods).Select(r => r.Mod))
                if (!string.IsNullOrWhiteSpace(mod.ActiveToken) && !order.Contains(mod.ActiveToken, StringComparer.OrdinalIgnoreCase)) order.Add(mod.ActiveToken);
            if (order.Count == (modOrder.Order?.Count ?? 0)) return;
            try
            {
                List<string> written = ModOrderStore.Write(ModsJsonPath(), order);
                if (written == null) return;
                modOrder.Order = written;
                modOrder.FileFound = true;
            }
            catch (Exception ex)
            {
                Logger.LogException("Enable all mods", ex);
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                return;
            }
            // Everything is enabled at once; the conflict analysis that follows is slow, so it runs behind the busy overlay.
            RefreshRowStates();
            SetStatus(T("DW2ModSettingsSaved"));
            Settings.UpdateCommandPreview();
            await AnalyzeInBackgroundAsync();
        }

        private volatile bool launcherUpdateRunning;
        private bool isBusy;
        private string busyText = "";
        /// <summary>True while a long job runs: the window shows a darkened, non-dismissable overlay with <see cref="BusyText"/>.</summary>
        public bool IsBusy { get { return isBusy; } private set { Set(ref isBusy, value); } }
        public string BusyText { get { return busyText; } private set { Set(ref busyText, value); } }

        /// <summary>Runs the conflict analysis off the UI thread behind the busy overlay, then refreshes the rows' health.</summary>
        private async Task AnalyzeInBackgroundAsync()
        {
            BusyText = T("AnalyzingConflicts");
            IsBusy = true;
            try { await Task.Run(() => Analyze()); }
            catch (Exception ex) { Logger.LogException("Analyze conflicts", ex); }
            finally { IsBusy = false; }
            RefreshRowStates();
            UpdateStatus();
        }

        // Labels are translated when the selected launcher pack provides a name; other packs keep the existing English labels.
        // The code stays at the start so LanguageCodeFrom can extract it regardless of the display language.
        private static readonly (string Code, string English, string NameKey)[] LanguageChoices =
        {
            ("ja", "Japanese", "LocalizationLanguageNameJa"), ("ru", "Russian", "LocalizationLanguageNameRu"),
            ("de", "German", "LocalizationLanguageNameDe"), ("fr", "French", "LocalizationLanguageNameFr"),
            ("es", "Spanish", "LocalizationLanguageNameEs"), ("it", "Italian", "LocalizationLanguageNameIt"),
            ("pt", "Portuguese", "LocalizationLanguageNamePt"), ("pl", "Polish", "LocalizationLanguageNamePl"),
            ("zh", "Chinese", "LocalizationLanguageNameZh"), ("ko", "Korean", "LocalizationLanguageNameKo"),
            ("tr", "Turkish", "LocalizationLanguageNameTr"), ("nl", "Dutch", "LocalizationLanguageNameNl"),
            ("cs", "Czech", "LocalizationLanguageNameCs"), ("uk", "Ukrainian", "LocalizationLanguageNameUk"),
            ("sv", "Swedish", "LocalizationLanguageNameSv"), ("hu", "Hungarian", "LocalizationLanguageNameHu")
        };

        private IList<string> LocalizedLanguageChoices()
        {
            return LanguageChoices.Select(choice =>
            {
                string name = T(choice.NameKey);
                return choice.Code + " - " + (name == choice.NameKey ? choice.English : name);
            }).ToList();
        }

        /// <summary>"ja - Japanese" or "ja" gives "ja".</summary>
        private static string LanguageCodeFrom(string text)
        {
            string typed = (text ?? "").Trim();
            int space = typed.IndexOf(' ');
            return (space < 0 ? typed : typed.Substring(0, space)).ToLowerInvariant();
        }

        private static bool IsLanguageCode(string code)
        {
            return code.Length >= 2 && code.Length <= 3 && code.All(c => c >= 'a' && c <= 'z');
        }

        /// <summary>What a translation collects text from: the base game (when IncludeBase), or the chosen Mods.</summary>
        private sealed class TranslationSource
        {
            public bool IncludeBase;
            public List<ModInfo> Mods = new List<ModInfo>();
            public string Label;
        }

        private string ModLabel(ModInfo m)
        {
            return m.DisplayName ?? m.Id ?? Path.GetFileName(m.Folder);
        }

        /// <summary>Mods offered for translating, sorted by name, with the folder name added to labels that would otherwise look alike.</summary>
        private List<ModInfo> TranslatableMods(out List<string> labels)
        {
            List<ModInfo> candidates = Mods.Select(r => r.Mod).Where(m => !string.IsNullOrWhiteSpace(m.ContentRoot ?? m.Folder))
                .OrderBy(ModLabel, StringComparer.CurrentCultureIgnoreCase).ToList();
            List<string> names = candidates.Select(ModLabel).ToList();
            labels = new List<string>(names);
            for (int i = 0; i < names.Count; i++)
            {
                if (names.Count(l => l == names[i]) > 1) labels[i] += " (" + (candidates[i].Id ?? Path.GetFileName(candidates[i].Folder)) + ")";
            }
            return candidates;
        }

        /// <summary>
        /// Asks what to translate, in the order of the buttons: the base game, the selected Mod or Mods (only when something is selected), or Mods the player chooses from the list.
        /// Only the Mods named are collected, never the base game with them. Null if cancelled or nothing can be collected.
        /// </summary>
        private async Task<TranslationSource> ChooseTranslationSourceAsync()
        {
            List<ModInfo> selection = SelectedRows.Select(r => r.Mod).Where(m => !string.IsNullOrWhiteSpace(m.ContentRoot ?? m.Folder)).ToList();
            List<string> names = new List<string>(), tips = new List<string>();
            List<string> kinds = new List<string>();
            names.Add(T("LocalizationScopeBaseOnly")); tips.Add(T("LocalizationScopeBaseOnlyTip")); kinds.Add("base");
            if (selection.Count > 0)
            {
                bool one = selection.Count == 1;
                names.Add(T(one ? "LocalizationScopeThisMod" : "LocalizationScopeSelectedMods"));
                tips.Add(T(one ? "LocalizationScopeThisModTip" : "LocalizationScopeSelectedModsTip"));
                kinds.Add("selected");
            }
            names.Add(T("LocalizationScopeChosen")); tips.Add(T("LocalizationScopeChosenTip")); kinds.Add("chosen");
            names.Add(T("Cancel")); tips.Add(null);
            int scope = await Dialogs.ChooseAsync(T("LocalizationScopePrompt"), T("CreateModKindLocalization"), names.ToArray(), tips.ToArray());
            if (scope < 0 || scope >= kinds.Count) return null;
            string kind = kinds[scope];
            TranslationSource source = new TranslationSource { IncludeBase = kind == "base" };
            if (kind == "selected")
            {
                // text is merged in load order (a later Mod's line replaces an earlier one's)
                source.Mods = Mods.Select(r => r.Mod).Where(selection.Contains).ToList();
                source.Label = source.Mods.Count == 1 ? ModLabel(source.Mods[0]) : T("LocalizationLabelChosen", ("Count", source.Mods.Count));
                return source;
            }
            if (source.IncludeBase)
            {
                if (!Directory.Exists(Path.Combine(settings.GameRoot ?? "", "data")))
                {
                    await Dialogs.ShowMessageAsync(T("LocalizationNoGameData"), "DW2 Mod Launcher");
                    return null;
                }
                source.Label = T("LocalizationLabelBase");
                return source;
            }
            List<ModInfo> candidates = TranslatableMods(out List<string> labels);
            if (labels.Count == 0)
            {
                await Dialogs.ShowMessageAsync(T("LocalizationNoMods"), "DW2 Mod Launcher");
                return null;
            }
            IList<string> picked = await Dialogs.PickManyFromListAsync(T("CreateModKindLocalization"), T("LocalizationPickMods"), labels);
            if (picked == null || picked.Count == 0) return null;
            // the list is by name, but text is merged in load order (a later Mod's line replaces an earlier one's)
            List<ModInfo> chosen = candidates.Where((m, i) => picked.Contains(labels[i])).ToList();
            source.Mods = Mods.Select(r => r.Mod).Where(chosen.Contains).ToList();
            source.Label = source.Mods.Count == 1 ? ModLabel(source.Mods[0]) : T("LocalizationLabelChosen", ("Count", source.Mods.Count));
            return source;
        }

        /// <summary>
        /// Asks for a new translation Mod's language and name in one dialog. Returns the language code (the two- or three-letter code the game's "_ja" text files
        /// and the Mod's language setting use) and the name, or null if cancelled.
        /// </summary>
        private async Task<(string Code, string Name)?> PromptTranslationModAsync()
        {
            string[] answer = await Dialogs.PromptTranslationModAsync(T("CreateModKindLocalization"), T("LocalizationLanguagePrompt"), LocalizedLanguageChoices(), T("CreateModPrompt"),
                text => !IsLanguageCode(LanguageCodeFrom(text)),
                text => T("LocalizationCodePreview", ("Code", LanguageCodeFrom(text))),
                text => T("CreateModFolderPreview", ("Folder", LocalModManager.FolderNameFor(text))));
            return answer == null ? ((string, string)?)null : (LanguageCodeFrom(answer[0]), answer[1]);
        }

        private Task<LocalizationResult> BuildTranslationAsync(string folder, TranslationSource source, string languageCode, bool keepExisting)
        {
            string gameRoot = settings.GameRoot;
            return Task.Run(() => LocalizationModBuilder.Build(folder, LocalizationModBuilder.CollectDataFiles(gameRoot, source.Mods, source.IncludeBase),
                LocalizationModBuilder.CollectTextFiles(gameRoot, source.Mods, source.IncludeBase), languageCode, keepExisting));
        }

        /// <summary>Right-click Add translation / Add to existing translation: one Mod is selected and has a folder to take text from.</summary>
        private bool CanTranslate()
        {
            return selectedRow != null && SelectedRows.Count <= 1 && !string.IsNullOrWhiteSpace(selectedRow.Mod.ContentRoot ?? selectedRow.Mod.Folder);
        }

        /// <summary>
        /// Right-click a Mod, Add to existing translation: the clicked Mod is the source, and the player picks which of their own translation Mods
        /// (those with a language) receives its text. What the translation already has is left alone, so translated text is never overwritten.
        /// </summary>
        private async Task AddToTranslationAsync()
        {
            if (selectedRow == null) return;
            ModInfo source = selectedRow.Mod;
            List<ModInfo> translations = Mods.Select(r => r.Mod).Where(m => m != source && IsOwnLocal(m) && !string.IsNullOrWhiteSpace(m.ModJsonPath)
                && !string.IsNullOrWhiteSpace(LauncherMetaReader.Read(m)?.language)).OrderBy(ModLabel, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (translations.Count == 0)
            {
                await Dialogs.ShowMessageAsync(T("LocalizationNoTranslationMods"), "DW2 Mod Launcher");
                return;
            }
            List<string> labels = translations.Select(m => ModLabel(m) + " (" + LauncherMetaReader.Read(m).language + ")").ToList();
            string picked = await Dialogs.PickFromListAsync(T("AddToTranslation"), T("LocalizationPickTranslationMod", ("Mod", ModLabel(source))), labels);
            int at = picked == null ? -1 : labels.IndexOf(picked);
            if (at < 0) return;
            ModInfo target = translations[at];
            string languageCode = LauncherMetaReader.Read(target).language;
            TranslationSource text = new TranslationSource { IncludeBase = false, Mods = new List<ModInfo> { source }, Label = ModLabel(source) };
            try
            {
                IsBusy = true;
                LocalizationResult built;
                try { built = await BuildTranslationAsync(target.Folder, text, languageCode, true); }
                finally { IsBusy = false; }
                if (built.Files == 0 && built.TextFiles == 0 && built.Skipped == 0)
                {
                    await Dialogs.ShowMessageAsync(T("LocalizationNothing", ("Target", text.Label)), "DW2 Mod Launcher");
                    return;
                }
                await Dialogs.ShowMessageAsync(T("LocalizationAdded", ("Mod", ModLabel(target)), ("Strings", built.Strings), ("Files", built.Files), ("TextFiles", built.TextFiles), ("Skipped", built.Skipped), ("Unreadable", built.Unreadable.Count)), "DW2 Mod Launcher");
                Refresh();
            }
            catch (Exception ex)
            {
                Logger.LogException("Add to translation", ex);
                await Dialogs.ShowMessageAsync(T("CreateModFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        /// <summary>
        /// Create Mod. With <paramref name="translate"/> (right-click a Mod, Add translation) the new Mod is a localization of that Mod: nothing is asked
        /// about the kind or the source, the clicked Mod is the source and the text goes into a new Mod of its own.
        /// </summary>
        private async Task CreateModAsync(ModInfo translate = null)
        {
            if (string.IsNullOrWhiteSpace(settings.ManagedModsRoot))
            {
                await Dialogs.ShowMessageAsync(T("CreateModNoFolder"), "DW2 Mod Launcher");
                return;
            }
            int kind = 1;
            if (translate == null)
            {
                kind = await Dialogs.ChooseAsync(T("CreateModKindPrompt"), T("CreateModTitle"),
                    new[] { T("CreateModKindEmpty"), T("CreateModKindLocalization"), T("Cancel") });
                if (kind < 0 || kind > 1) return;
            }
            bool localization = kind == 1;

            // Localization: the base game, or the Mods the player chooses.
            TranslationSource source = null;
            if (translate != null) source = new TranslationSource { IncludeBase = false, Mods = new List<ModInfo> { translate }, Label = ModLabel(translate) };
            else if (localization)
            {
                source = await ChooseTranslationSourceAsync();
                if (source == null) return;
            }
            string targetLabel = source?.Label;

            string name, languageCode = null;
            if (localization)
            {
                (string Code, string Name)? answer = await PromptTranslationModAsync();
                if (answer == null) return;
                languageCode = answer.Value.Code;
                name = answer.Value.Name;
            }
            else
            {
                name = await Dialogs.PromptTextAsync(T("CreateModTitle"), T("CreateModPrompt"), "", T("OK"), T("Cancel"),
                    text => string.IsNullOrWhiteSpace(text) ? "" : T("CreateModFolderPreview", ("Folder", LocalModManager.FolderNameFor(text))));
                if (name == null) return;
            }
            try
            {
                string folder = LocalModManager.Create(settings.ManagedModsRoot, name, localization ? T("LocalizationModDescription") : "");
                LauncherMetaWriter.StampAuthor(folder, settings.AuthorName, true);
                string madeUid = LauncherMetaWriter.StampUid(folder); // the mod's identity from its first moment, so it never slips
                // A mod made here is the player's own, so it is trusted from the start (not by its author name, which any mod could copy).
                settings.TrustedCatalogMods.Add(new TrustedCatalogMod { Uid = madeUid, Author = (settings.AuthorName ?? "").Trim(), Source = CatalogTrust.LocalSource });
                SaveSettings();
                // A language the launcher has a pack for is recorded, so the in-game widget speaks it while this mod is enabled.
                if (localization)
                {
                    LauncherMetaWriter.StampLanguage(folder, Localization.CodeFor(languageCode), true);
                    LauncherMetaWriter.StampPatchMissing(folder, "info", true); // a translation's entity may be absent because another mod replaced it
                }
                if (localization)
                {
                    IsBusy = true;
                    LocalizationResult built;
                    try { built = await BuildTranslationAsync(folder, source, languageCode, false); }
                    finally { IsBusy = false; }
                    if (built.Files == 0 && built.TextFiles == 0)
                    {
                        // Nothing to translate (e.g. a Mod without data files): do not leave an empty Mod behind.
                        Directory.Delete(folder, true);
                        await Dialogs.ShowMessageAsync(T("LocalizationNothing", ("Target", targetLabel ?? "")), "DW2 Mod Launcher");
                        return;
                    }
                    await Dialogs.ShowMessageAsync(T("LocalizationDone", ("Strings", built.Strings), ("Files", built.Files), ("Unreadable", built.Unreadable.Count), ("TextFiles", built.TextFiles)), "DW2 Mod Launcher");
                }
                Refresh();
                SelectedRow = Mods.FirstOrDefault(r => !r.Mod.IsWorkshop && string.Equals(r.Mod.Folder, folder, StringComparison.OrdinalIgnoreCase));
                SetStatus(T("ModCreatedStatus", ("Mod", name)));
                // Straight into the properties dialog so the author can fill in the rest of mod.json.
                if (SelectedRow != null) await EditPropertiesAsync(SelectedRow.Mod);
            }
            catch (Exception ex)
            {
                Logger.LogException("Create local Mod", ex);
                await Dialogs.ShowMessageAsync(T("CreateModFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
            }
        }

        /// <summary>The publishing targets Mark Up to Date acts on from the mod list: every channel the player publishes to (Steam when it is on, GitHub when it is on and the mod names a repository) that has something to mark.</summary>
        /// <summary>A local mod that is the player's own. Anything else (a Workshop copy, or a catalog download by someone else) is not theirs to edit, rename, publish or mark.</summary>
        private bool IsOwnLocal(ModInfo mod)
        {
            return mod != null && !mod.IsWorkshop && CatalogAutoUpdate.IsOwn(mod, settings.AuthorName);
        }

        private PublishChannels MarkChannels(ModInfo mod)
        {
            if (!IsOwnLocal(mod)) return PublishChannels.None;
            return MarkUpToDate.Eligible(mod, SteamEnabled, settings.PublishToGitHub);
        }

        /// <summary>The owner's override: the mod's folder as it is now counts as what each target it publishes to has (Steam, GitHub), so only later edits show as modified.</summary>
        private async Task MarkUpToDateAsync()
        {
            if (selectedRow == null) return;
            if (SelectedRows.Count > 1)
            {
                await MarkManyUpToDateAsync();
                return;
            }
            ModInfo mod = selectedRow.Mod;
            string name = mod.DisplayName ?? mod.Id ?? Path.GetFileName(mod.Folder);
            PublishChannels channels = MarkChannels(mod);
            if (channels == PublishChannels.None)
            {
                await Dialogs.ShowMessageAsync(T("MarkUpToDateNothingToMark", ("Mod", name)), "DW2 Mod Launcher");
                return;
            }
            int count = MarkUpToDate.ChangedFileCount(mod, channels);
            if (!await Dialogs.ConfirmAsync(T(count > 0 ? "ConfirmMarkUpToDateCount" : "ConfirmMarkUpToDate", ("Mod", name), ("Targets", MarkUpToDateText.Targets(channels, key => T(key))), ("Count", count)), T("MarkUpToDate"), T("MarkUpToDate"), T("Cancel"))) return;
            string folder = mod.ContentRoot ?? mod.Folder;
            List<(PublishChannels Channel, Exception Error)> failures = MarkUpToDate.Apply(mod, channels, folder);
            foreach ((PublishChannels channel, Exception error) in failures) Logger.LogException("Mark " + name + " up to date (" + channel + ")", error);
            Logger.Log("Mark up to date", name + ": recorded " + folder + " as what " + (channels & ~failures.Aggregate(PublishChannels.None, (all, f) => all | f.Channel)) + " has");
            FreshenPublishState(mod);
            ShowDetails();
            if (failures.Count > 0)
            {
                await Dialogs.ShowMessageAsync(T("MarkUpToDateFailed", ("Problem", string.Join("\n", failures.Select(f => f.Error.Message)))), "DW2 Mod Launcher");
                return;
            }
            // The records were just taken from this folder, so anything still listed changed since (or the folder it compares is not the one recorded).
            List<string> still = new List<string>();
            if (channels.HasFlag(PublishChannels.Steam) && mod.PublishStatus != PublishStatus.Current) still.AddRange(mod.UnpublishedChanges);
            if (channels.HasFlag(PublishChannels.GitHub) && mod.GitHubStatus != PublishStatus.Current) still.AddRange(mod.GitHubChanges);
            if (still.Count > 0)
            {
                await Dialogs.ShowMessageAsync(T("MarkUpToDateStillChanged", ("Mod", name), ("Files", string.Join("\n", still.Distinct()))), "DW2 Mod Launcher");
                return;
            }
            SetStatus(T("MarkedUpToDateStatus", ("Mod", name)));
        }

        /// <summary>Mark Up to Date for every picked mod that has something to mark: one question for all, one report.</summary>
        private async Task MarkManyUpToDateAsync()
        {
            List<(ModInfo Mod, string Name, PublishChannels Channels)> targets = SelectedRows
                .Select(r => (r.Mod, r.Mod.DisplayName ?? r.Mod.Id ?? Path.GetFileName(r.Mod.Folder), MarkChannels(r.Mod)))
                .Where(t => t.Item3 != PublishChannels.None).ToList();
            if (targets.Count == 0)
            {
                await Dialogs.ShowMessageAsync(T("MarkUpToDateManyNothing"), "DW2 Mod Launcher");
                return;
            }
            if (!await Dialogs.ConfirmAsync(T("ConfirmMarkUpToDateMany", ("Count", targets.Count), ("Mods", string.Join("\n", targets.Select(t => t.Name)))), T("MarkUpToDate"), T("MarkUpToDate"), T("Cancel"))) return;
            List<string> problems = new List<string>();
            foreach ((ModInfo mod, string name, PublishChannels channels) in targets)
            {
                string folder = mod.ContentRoot ?? mod.Folder;
                List<(PublishChannels Channel, Exception Error)> failures = MarkUpToDate.Apply(mod, channels, folder);
                foreach ((PublishChannels channel, Exception error) in failures)
                {
                    Logger.LogException("Mark " + name + " up to date (" + channel + ")", error);
                    problems.Add(name + ": " + error.Message);
                }
                Logger.Log("Mark up to date", name + ": recorded " + folder + " as what " + (channels & ~failures.Aggregate(PublishChannels.None, (all, f) => all | f.Channel)) + " has");
                FreshenPublishState(mod);
                if (failures.Count > 0) continue;
                List<string> still = new List<string>();
                if (channels.HasFlag(PublishChannels.Steam) && mod.PublishStatus != PublishStatus.Current) still.AddRange(mod.UnpublishedChanges);
                if (channels.HasFlag(PublishChannels.GitHub) && mod.GitHubStatus != PublishStatus.Current) still.AddRange(mod.GitHubChanges);
                if (still.Count > 0) problems.Add(T("MarkUpToDateStillChanged", ("Mod", name), ("Files", string.Join("\n", still.Distinct()))));
            }
            ShowDetails();
            if (problems.Count > 0)
            {
                await Dialogs.ShowMessageAsync(T("MarkUpToDateFailed", ("Problem", string.Join("\n\n", problems))), "DW2 Mod Launcher");
                return;
            }
            SetStatus(T("MarkedUpToDateManyStatus", ("Count", targets.Count)));
        }

        /// <summary>Takes one local mod out of mods.json, settings and trust, and deletes its folder. Returns what went wrong (a sentence), or null when it is gone.</summary>
        private string DeleteOne(ModInfo mod)
        {
            try
            {
                // Take it out of mods.json first so DW2 is never left pointing at a folder that no longer exists.
                if (IsSelected(mod))
                {
                    SetEnabledResult result = ModLibrary.SetEnabled(mod, false, settings, modOrder);
                    if (result.Outcome != SetEnabledOutcome.Saved)
                    {
                        string reason = result.Outcome == SetEnabledOutcome.ModsJsonInvalid ? T("ModsJsonInvalidWarning")
                            : result.Error != null ? result.Error.Message : T("ModsJsonERROR");
                        return T("DeleteModFailed", ("Problem", reason));
                    }
                }
                settings.SelectedMods.Remove(mod.Key);
                SaveSettings();
                LocalModManager.Delete(mod, settings.ManagedModsRoot);
                // Deleting a mod forgets the trust given to it, without asking: downloading it again asks again.
                if (CatalogTrust.Revoke(settings.TrustedCatalogMods, mod.Uid) + CatalogTrust.Revoke(settings.TrustedCatalogMods, mod.ActiveToken) > 0) SaveSettings();
                return null;
            }
            catch (Exception ex)
            {
                Logger.LogException("Delete local Mod", ex);
                return T("DeleteModFailed", ("Problem", ex.Message));
            }
        }

        /// <summary>Deletes every picked mod that can be deleted, after one question naming them all.</summary>
        private async Task DeleteManyAsync()
        {
            List<ModInfo> mods = SelectedRows.Select(r => r.Mod).Where(m => LocalModManager.CanDelete(m, settings.ManagedModsRoot)).ToList();
            if (mods.Count == 0) return;
            string Name(ModInfo m) { return m.DisplayName ?? m.Id ?? Path.GetFileName(m.Folder); }
            if (!await Dialogs.ConfirmAsync(T("ConfirmDeleteMods", ("Count", mods.Count), ("Mods", string.Join("\n", mods.Select(Name)))), T("DeleteModTitle"), T("Delete"), T("Cancel"))) return;
            if (GameProcess.IsRunning(settings.GameRoot))
            {
                await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher");
                return;
            }
            List<string> problems = new List<string>();
            foreach (ModInfo mod in mods)
            {
                string problem = DeleteOne(mod);
                if (problem != null) problems.Add(Name(mod) + ": " + problem);
            }
            Refresh();
            if (problems.Count > 0)
            {
                await Dialogs.ShowMessageAsync(T("DeleteModsFailed", ("Problems", string.Join("\n\n", problems))), "DW2 Mod Launcher");
                return;
            }
            SetStatus(T("ModsDeletedStatus", ("Count", mods.Count)));
        }

        private async Task DeleteModAsync()
        {
            if (selectedRow == null) return;
            if (SelectedRows.Count > 1)
            {
                await DeleteManyAsync();
                return;
            }
            ModInfo mod = selectedRow.Mod;
            if (!LocalModManager.CanDelete(mod, settings.ManagedModsRoot)) return;
            string name = mod.DisplayName ?? mod.Id ?? Path.GetFileName(mod.Folder);
            string message = string.IsNullOrWhiteSpace(mod.WorkshopId)
                ? T("ConfirmDeleteMod", ("Mod", name), ("Folder", mod.Folder))
                : T("ConfirmDeleteModPublished", ("Mod", name), ("Folder", mod.Folder), ("Item", mod.WorkshopId));
            if (!await Dialogs.ConfirmAsync(message, T("DeleteModTitle"), T("Delete"), T("Cancel"))) return;
            if (GameProcess.IsRunning(settings.GameRoot))
            {
                await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher");
                return;
            }
            string problem = DeleteOne(mod);
            Refresh();
            if (problem != null)
            {
                await Dialogs.ShowMessageAsync(problem, "DW2 Mod Launcher");
                return;
            }
            SetStatus(T("ModDeletedStatus", ("Mod", name)));
        }

        /// <summary>Unsubscribes the account from the selected Steam Workshop mod; Steam then removes the files on its own schedule.</summary>
        private async Task UnsubscribeAsync()
        {
            if (selectedRow == null || !selectedRow.Mod.IsWorkshop) return;
            string id = SteamPageId(selectedRow);
            if (id == null) return;
            ModInfo mod = selectedRow.Mod;
            string name = mod.DisplayName ?? mod.Id ?? Path.GetFileName(mod.Folder);
            if (GameProcess.IsRunning(settings.GameRoot))
            {
                await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher");
                return;
            }
            if (!await Dialogs.ConfirmAsync(T("ConfirmUnsubscribe", ("Mod", name), ("Item", id)), T("UnsubscribeTitle"), T("UnsubscribeTitle"), T("Cancel"))) return;
            unsubscribeRunning = true;
            UnsubscribeCommand.RaiseCanExecuteChanged();
            SetStatus(T("UnsubscribeRunning", ("Mod", name)));
            try
            {
                IModPublisher publisher = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                string problem = await Task.Run(() => publisher.Unsubscribe(long.Parse(id)));
                if (problem != null)
                {
                    await Dialogs.ShowMessageAsync(T("UnsubscribeFailed", ("Mod", name), ("Problem", problem)), "DW2 Mod Launcher");
                    SetStatus(T("UnsubscribeFailedStatus", ("Mod", name)));
                    return;
                }
                // Unsubscribing forgets the trust given to the mod, as deleting a local one does.
                if (CatalogTrust.Revoke(settings.TrustedCatalogMods, mod.ActiveToken) > 0) SaveSettings();
                SetStatus(T("UnsubscribedStatus", ("Mod", name)));
                await Dialogs.ShowMessageAsync(T("UnsubscribedNotice", ("Mod", name)), "DW2 Mod Launcher");
            }
            catch (Exception ex)
            {
                Logger.LogException("Unsubscribe from Workshop item", ex);
                await Dialogs.ShowMessageAsync(T("UnsubscribeFailed", ("Mod", name), ("Problem", ex.Message)), "DW2 Mod Launcher");
                SetStatus(T("UnsubscribeFailedStatus", ("Mod", name)));
            }
            finally
            {
                unsubscribeRunning = false;
                UnsubscribeCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>
        /// For a Workshop mod Steam has lost track of: asks Steam to download it, and if the files still are not the Workshop's, unsubscribes and subscribes again.
        /// The scans are held off meanwhile, so the mod keeps its place in mods.json and the profiles while its folder is gone.
        /// </summary>
        private async Task ForceWorkshopUpdateAsync()
        {
            if (selectedRow == null || !selectedRow.Mod.IsWorkshop) return;
            string id = SteamPageId(selectedRow);
            if (id == null) return;
            ModInfo mod = selectedRow.Mod;
            string name = mod.DisplayName ?? mod.Id ?? Path.GetFileName(mod.Folder);
            if (GameProcess.IsRunning(settings.GameRoot))
            {
                await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher");
                return;
            }
            steamRefreshRunning = true;
            ForceUpdateCommand.RaiseCanExecuteChanged();
            try
            {
                SetStatus(T("ForceUpdateChecking", ("Mod", name)));
                if (!await WorkshopCopyIsOlderAsync(mod))
                {
                    SetStatus(T("ForceUpdateNotNeeded", ("Mod", name)));
                    return;
                }
                IModPublisher publisher = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                long item = long.Parse(id);
                SetStatus(T("ForceUpdateDownloading", ("Mod", name)));
                string problem = await Task.Run(() => publisher.DownloadNow(item));
                if (problem != null)
                {
                    await Dialogs.ShowMessageAsync(T("ForceUpdateFailed", ("Mod", name), ("Problem", problem)), "DW2 Mod Launcher");
                    SetStatus(T("ForceUpdateFailedStatus", ("Mod", name)));
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(3));
                if (!await WorkshopCopyIsOlderAsync(mod))
                {
                    SetStatus(T("ForceUpdateDone", ("Mod", name)));
                    return;
                }
                // Steam took the request and changed nothing: it has lost track of the item. Subscribing again is what makes it look.
                SetStatus(T("ForceUpdateResubscribing", ("Mod", name)));
                problem = await Task.Run(() => publisher.Resubscribe(item));
                if (problem != null)
                {
                    await Dialogs.ShowMessageAsync(T("ForceUpdateFailed", ("Mod", name), ("Problem", problem)), "DW2 Mod Launcher");
                    SetStatus(T("ForceUpdateFailedStatus", ("Mod", name)));
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(3));
                SetStatus(await WorkshopCopyIsOlderAsync(mod) ? T("ForceUpdateStillOld", ("Mod", name)) : T("ForceUpdateDone", ("Mod", name)));
            }
            catch (Exception ex)
            {
                Logger.LogException("Force Workshop update", ex);
                await Dialogs.ShowMessageAsync(T("ForceUpdateFailed", ("Mod", name), ("Problem", ex.Message)), "DW2 Mod Launcher");
                SetStatus(T("ForceUpdateFailedStatus", ("Mod", name)));
            }
            finally
            {
                steamRefreshRunning = false;
                ForceUpdateCommand.RaiseCanExecuteChanged();
                Refresh();
                var _ = BeginWorkshopUpdateCheck(false);
            }
        }

        /// <summary>Asks Steam and reads Steam's manifest for this one mod: whether the Workshop has a newer version than the files installed. Throws when Steam cannot be asked.</summary>
        private async Task<bool> WorkshopCopyIsOlderAsync(ModInfo mod)
        {
            string root = settings.EffectiveWorkshopRoot;
            List<ModInfo> one = new List<ModInfo> { mod };
            WorkshopUpdateCheckResult result = await Task.Run(() => WorkshopUpdateService.Check(root, one));
            if (!string.IsNullOrWhiteSpace(result.Error)) throw new InvalidOperationException(result.Error);
            WorkshopUpdateService.Apply(result, one);
            return mod.UpdateState == "update";
        }

        private async Task RenameModAsync()
        {
            if (selectedRow == null) return;
            ModInfo mod = selectedRow.Mod;
            if (!LocalModManager.CanRename(mod, settings.ManagedModsRoot)) return;
            string oldName = mod.DisplayName ?? mod.Id ?? Path.GetFileName(mod.Folder);
            if (GameProcess.IsRunning(settings.GameRoot))
            {
                await Dialogs.ShowMessageAsync(T("GameRunningWarning"), "DW2 Mod Launcher");
                return;
            }
            string currentFolder = Path.GetFileName(mod.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Func<string, bool> taken = folder => !string.Equals(folder, currentFolder, StringComparison.OrdinalIgnoreCase) && Directory.Exists(Path.Combine(settings.ManagedModsRoot, folder));
            string[] picked = await Dialogs.PromptRenameAsync(T("RenameModTitle"), T("RenameModLabel", ("Mod", oldName)), T("RenameModTitleField"), T("RenameModFolderField"), oldName, currentFolder,
                LocalModManager.FolderNameFor,
                folder => taken(folder) ? T("RenameModFolderTaken", ("Folder", folder)) : T("RenameModFolderPreview", ("Folder", folder)),
                taken);
            if (picked == null) return;
            string typed = picked[0];
            string plannedFolder = picked[1];
            if (string.Equals(typed, oldName, StringComparison.Ordinal) && string.Equals(plannedFolder, currentFolder, StringComparison.Ordinal)) return;
            if (!string.Equals(plannedFolder, currentFolder, StringComparison.Ordinal))
            {
                List<string> oldDlls = ModRenamer.DllsMovedByRename(mod);
                string confirm = oldDlls.Count == 0
                    ? T("RenameModConfirm", ("OldName", oldName), ("NewName", typed.Trim()), ("Folder", plannedFolder))
                    : T("RenameModConfirmWithDlls", ("OldName", oldName), ("NewName", typed.Trim()), ("Folder", plannedFolder), ("Dlls", string.Join(T("ListSeparator"), oldDlls)));
                if (!await Dialogs.ConfirmAsync(confirm, T("RenameModConfirmTitle"), T("OK"), T("Cancel"))) return;
            }
            try
            {
                ModRenameResult result = ModRenamer.Rename(mod, typed, settings, modOrder, AllMods, null, plannedFolder);
                if (result.SettingsChanged) SaveSettings();
                Refresh();
                SelectedRow = Mods.FirstOrDefault(r => string.Equals(r.Mod.ActiveToken, result.NewToken, StringComparison.OrdinalIgnoreCase)) ?? SelectedRow;
                SetStatus(T("ModRenamedStatus", ("Mod", typed.Trim())));
                List<string> notes = new List<string>(result.Problems);
                if (result.DllBackupFolder != null) notes.Add(T("RenameModDllMoved", ("Folder", result.DllBackupFolder)));
                if (result.BrokenDependents.Count > 0) notes.Add(T("RenameModBrokenDependents", ("Mods", string.Join(T("ListSeparator"), result.BrokenDependents))));
                if (notes.Count > 0) await Dialogs.ShowMessageAsync(T("RenameModProblems", ("Problems", string.Join("\n", notes))), "DW2 Mod Launcher");
            }
            catch (Exception ex)
            {
                Logger.LogException("Rename local Mod", ex);
                await Dialogs.ShowMessageAsync(T("RenameModFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
                Refresh();
            }
        }

        // ---- mod settings editor

        private static bool HasModSettings(ModRowViewModel row)
        {
            if (row == null) return false;
            ModSettingsSchema schema;
            // A broken schema still enables the button: clicking it reports the error instead of the mod silently having no settings.
            try { schema = ModSettingsSchemaReader.Read(row.Mod.ContentRoot ?? row.Mod.Folder); }
            catch (InvalidDataException) { return true; }
            return schema != null && schema.VisibleFields(row.Mod).Any(f => !string.IsNullOrWhiteSpace(f.Key));
        }

        public async Task OpenModSettingsAsync()
        {
            if (selectedRow == null) return;
            ModInfo mod = selectedRow.Mod;
            try
            {
                ModSettingsSchema schema = ModSettingsSchemaReader.Read(mod.ContentRoot ?? mod.Folder);
                if (schema == null || !schema.VisibleFields(mod).Any()) { await Dialogs.ShowMessageAsync(T("NoConfigurableSettings"), "DW2 Mod Launcher"); return; }
                JsonObject values = ModSettingsStore.GetOrCreateValues(mod, schema);
                string modKey = mod.StateKey;
                if (settings.CollapsedSettingGroups == null) settings.CollapsedSettingGroups = new Dictionary<string, List<string>>();
                List<string> collapsedGroups = settings.CollapsedSettingGroups.TryGetValue(modKey, out List<string> saved0) ? saved0 : new List<string>();
                ModSettingsEditorViewModel editor = new ModSettingsEditorViewModel(
                    T("ModSettingsTitle", ("Mod", mod.DisplayName ?? mod.Id ?? Path.GetFileName(mod.Folder))), schema, mod, values, L, Dialogs, settings.ShowHiddenSettings, collapsedGroups,
                    // the dialog is the launcher's own window, so a mod's sidecar is picked by the launcher's language; enabled translation packs go over it
                    ModSettingsTranslation.Read(mod.ContentRoot ?? mod.Folder, settings.Language,
                        TranslationPacks.FilesFor(OrderedEnabledMods(), mod, TranslationPacks.SettingsSchema, settings.Language)), settings.GameRoot);
                if (settings.SettingsScrollOffsets == null) settings.SettingsScrollOffsets = new Dictionary<string, double>();
                editor.ScrollOffset = settings.SettingsScrollOffsets.TryGetValue(modKey, out double savedOffset) ? savedOffset : 0;
                bool saved = await Dialogs.EditModSettingsAsync(editor);
                bool dirty = false;
                double nowOffset = Math.Round(editor.ScrollOffset);
                if (nowOffset != (settings.SettingsScrollOffsets.TryGetValue(modKey, out double was) ? was : 0))
                {
                    if (nowOffset <= 0) settings.SettingsScrollOffsets.Remove(modKey);
                    else settings.SettingsScrollOffsets[modKey] = nowOffset;
                    dirty = true;
                }
                if (editor.CanShowHidden && editor.ShowHidden != settings.ShowHiddenSettings)
                {
                    settings.ShowHiddenSettings = editor.ShowHidden;
                    dirty = true;
                }
                List<string> nowCollapsed = editor.CollapsedGroups;
                if (!nowCollapsed.SequenceEqual(collapsedGroups))
                {
                    if (nowCollapsed.Count == 0) settings.CollapsedSettingGroups.Remove(modKey);
                    else settings.CollapsedSettingGroups[modKey] = nowCollapsed;
                    dirty = true;
                }
                if (dirty) SaveSettings();
                if (!saved) return;
                ModSettingsStore.SaveValues(mod, editor.Apply());
                SetStatus(T("ModSettingsSaved"));
            }
            catch (Exception ex)
            {
                Logger.LogException("Mod settings editor", ex);
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        // ---- Workshop publishing

        /// <summary>
        /// One background sweep over every published local mod, in a single Steam query (nothing waits on it; the list fills in as it answers):
        /// erases the id of any item deleted on Steam, so the list shows the truth and the Mod can be published as new, and learns each
        /// item's visibility. Silent if Steam can't be asked. Runs at startup and on Refresh. New per-item facts belong in
        /// <see cref="SteamItemStatus"/> and are applied here. Runs in the Steam helper process, so DW2 only looks "running" to Steam
        /// for the second or so it takes.
        /// </summary>
        private async Task RefreshSteamStatusAsync()
        {
            if (!SteamEnabled || publishRunning || refreshingSteamStatus) return;
            List<ModInfo> published = managedMods.Where(m => !string.IsNullOrWhiteSpace(m.WorkshopId) && !string.IsNullOrWhiteSpace(m.ModJsonPath)).ToList();
            List<long> ids = published.Select(m => long.TryParse(m.WorkshopId, out long id) ? id : 0).Where(id => id != 0).Distinct().ToList();
            if (ids.Count == 0) return;
            refreshingSteamStatus = true;
            try
            {
                IModPublisher publisher = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                List<SteamItemStatus> items = await Task.Run(() => publisher.QueryItems(ids));
                if (publishRunning) return;
                steamUnavailable = items.Count == 0;
                foreach (SteamItemStatus item in items.Where(i => i.Visibility.HasValue))
                    ApplyVisibility(item.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), item.Visibility.Value);
                HashSet<long> deleted = new HashSet<long>(items.Where(i => i.Deleted).Select(i => i.Id));
                int cleared = 0;
                foreach (ModInfo mod in published)
                {
                    if (!long.TryParse(mod.WorkshopId, out long id) || !deleted.Contains(id)) continue;
                    try
                    {
                        Logger.Log("Workshop item deleted on Steam", "Erasing workshopId " + id + " from " + mod.ModJsonPath);
                        ModJsonWorkshopIdWriter.Clear(mod.ModJsonPath);
                        cleared++;
                    }
                    catch (Exception ex) { Logger.LogException("Clear deleted Workshop id for " + mod.Folder, ex); }
                }
                if (cleared == 0) return;
                Refresh();
                SetStatus(T("WorkshopItemsDeletedStatus", ("Count", cleared)));
            }
            catch (Exception ex) { Logger.LogException("Refresh Steam status of published mods", ex); }
            finally { refreshingSteamStatus = false; }
        }

        /// <summary>The item's visibility on Steam, or null when it isn't published or Steam can't be asked.</summary>
        private async Task<ModVisibility?> ReadVisibilityAsync(ModInfo mod)
        {
            if (!long.TryParse(mod.WorkshopId, out long publishedId)) return null;
            return await ReadVisibilityAsync(publishedId);
        }

        private async Task<ModVisibility?> ReadVisibilityAsync(long publishedId)
        {
            SetStatus(T("PublishReadingVisibility"));
            IModPublisher reader = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
            return await Task.Run(() => reader.GetVisibility(publishedId));
        }

        /// <summary>The mod's version policy: its dw2modlauncher.json "versionBump", else the entry an older launcher kept in launcher_settings.json (moved into the file when the dialog is accepted), else patch.</summary>
        private VersionBumpPolicy BumpPolicyFor(ModInfo mod, string bumpKey)
        {
            LauncherMeta meta = LauncherMetaReader.Read(mod);
            return string.IsNullOrWhiteSpace(meta?.versionBump) ? settings.VersionBumpFor(bumpKey) : new VersionBumpPolicy { Level = meta.versionBump };
        }

        private void RememberBumpPolicy(ModInfo mod, string bumpKey, VersionBumpPolicy policy)
        {
            LauncherMetaWriter.SetVersionBump(mod.Folder, policy.Level);
            if (settings.VersionBump != null && settings.VersionBump.Remove(bumpKey)) SaveSettings();
        }

        /// <summary>The publish dialog without the publishing: edits the Mod's mod.json fields and saves them. Choosing a different visibility there applies it to Steam at once.</summary>
        private async Task EditPropertiesAsync(ModInfo mod)
        {
            if (mod == null || mod.IsWorkshop || string.IsNullOrWhiteSpace(mod.ModJsonPath)) return;
            ModPublishMetadata metadata;
            try
            {
                // Naming the description file is housekeeping, not an edit: done before the dialog snapshots mod.json.
                ModDescriptionFile.EnsureKeyInModJson(mod.ModJsonPath, mod.ContentRoot ?? mod.Folder);
                metadata = ModPublishMetadataEditor.Read(mod.ModJsonPath);
            }
            catch (Exception ex)
            {
                Logger.LogException("Read mod.json for properties", ex);
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                return;
            }
            bool isPublished = !string.IsNullOrWhiteSpace(mod.WorkshopId);
            ModVisibility? currentVisibility = isPublished && SteamEnabled ? await ReadVisibilityAsync(mod) : null;
            string steamDescription = isPublished && SteamEnabled ? await Task.Run(() => WorkshopApiClient.FetchDescription(mod.WorkshopId.Trim())) : null;
            FreshenPublishState(mod);
            string bumpKey = mod.StateKey;
            PublishDialogViewModel editor;
            try { editor = new PublishDialogViewModel(Dialogs, L, mod, metadata, isPublished, currentVisibility, otherMods: AllMods.ToList(), hookAnalysis: HookAnalysis, propertiesOnly: true, steamDescription: steamDescription, bumpPolicy: BumpPolicyFor(mod, bumpKey), lastArtFolder: settings.LastArtFolder, rememberArtFolder: RememberArtFolder, descriptionExtension: settings.DescriptionExtension, statusExpanded: settings.PublishStatusExpanded, rememberStatusExpanded: RememberStatusExpanded, changeNotesExpanded: settings.PublishChangeNotesExpanded, rememberChangeNotesExpanded: RememberChangeNotesExpanded, dependenciesExpanded: settings.PublishDependenciesExpanded, rememberDependenciesExpanded: RememberDependenciesExpanded, knownCatalogTags: KnownCatalogTags, publishToSteam: settings.SteamEnabled == true, publishToGitHub: settings.PublishToGitHub && !string.IsNullOrWhiteSpace(mod.ReleaseRepo), githubEnabled: settings.PublishToGitHub, steamEnabled: SteamEnabled, linkOptionalOnSteam: settings.LinkOptionalModsOnSteam); }
            catch (IOException ex)
            {
                Logger.LogException("Open publish dialog", ex);
                await Dialogs.ShowMessageAsync(T("ModFolderUnreadable", ("Problem", ex.Message)), "DW2 Mod Launcher");
                return;
            }
            bool accepted = await Dialogs.EditPublishAsync(editor);
            ForgetVisibility(mod);
            if (!accepted) { UpdateStatus(); return; }
            // The version policy is kept in the mod's dw2modlauncher.json; it only takes effect at the next publish.
            RememberBumpPolicy(mod, bumpKey, editor.BumpPolicy);

            string folder = mod.Folder;
            Refresh();
            SelectedRow = Mods.FirstOrDefault(r => !r.Mod.IsWorkshop && string.Equals(r.Mod.Folder, folder, StringComparison.OrdinalIgnoreCase));
            SetStatus(T("PropertiesSavedStatus", ("Mod", mod.DisplayName ?? mod.Id)));
        }

        /// <summary>
        /// Replaces the mod's preview image with a smaller version under the same name (the original goes to the recycle bin; only the
        /// extension can change, e.g. a heavy PNG becomes a JPG) and points mod.json's previewImage at it; <paramref name="metadata"/>
        /// follows. Returns the new path, or null (after saying why) when the image could not be shrunk or saved, in which case the
        /// original is still in place.
        /// </summary>
        private async Task<string> ShrinkPreviewAsync(ModInfo mod, ModPublishMetadata metadata, string previewFile, string contentRoot)
        {
            FittedPreview fitted = await Task.Run(() => PreviewImageResizer.TryFit(previewFile));
            if (fitted == null)
            {
                await Dialogs.ShowMessageAsync(T("PublishPreviewResizeFailed", ("File", Path.GetFileName(previewFile))), "DW2 Mod Launcher");
                return null;
            }
            string previous = metadata.PreviewImage;
            try
            {
                string target = PreviewImageResizer.Replace(fitted, previewFile);
                metadata.PreviewImage = ModFileImporter.RelativePath(contentRoot, target);
                ModPublishMetadataEditor.Write(mod.ModJsonPath, metadata);
                return target;
            }
            catch (Exception ex)
            {
                Logger.LogException("Shrink preview image for publish", ex);
                metadata.PreviewImage = previous;
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
                return null;
            }
        }

        /// <summary>Republish: one pick or several, always run as a batch (the grid, the one up-front confirmation, then each mod as the version it already was).</summary>
        private async Task RepublishAsync()
        {
            if (selectedRow == null || publishRunning || batchRunning) return;
            await PublishBatchAsync(true);
        }

        private async Task PublishAsync()
        {
            if (selectedRow == null || publishRunning || batchRunning) return;
            if (SelectedRows.Count > 1)
            {
                await PublishBatchAsync();
                return;
            }
            (PublishPlan plan, string problem) = await PreparePublishAsync(selectedRow.Mod, true);
            if (plan == null)
            {
                await Dialogs.ShowMessageAsync(problem, "DW2 Mod Launcher");
                return;
            }
            bool accepted = await Dialogs.EditPublishAsync(plan.Editor);
            ForgetVisibility(plan.Mod);
            if (!accepted) return;
            await RunPublishAsync(plan, false);
        }

        /// <summary>An upload that created the item but failed afterwards: keep its id in mod.json and in the plan, so a retry updates that item instead of making a second one.</summary>
        private static void RememberCreatedItem(PublishPlan plan, long id)
        {
            ModJsonWorkshopIdWriter.Write(plan.Mod.ModJsonPath, id);
            plan.Mod.WorkshopId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
            plan.IsUpdate = true;
        }

        /// <summary>Everything a publish of one mod needs once its Publish dialog's model is built: the model holds the choices (targets, visibility, bumped version).</summary>
        private sealed class PublishPlan
        {
            public ModInfo Mod;
            public ModPublishMetadata Metadata;
            public PublishDialogViewModel Editor;
            public bool IsUpdate;
            public string BumpKey;
            /// <summary>Set for a Republish: the version that already went out, which the upload is made as (never the version being worked on).</summary>
            public string RepublishVersion;
            public bool IsRepublish { get { return RepublishVersion != null; } }
        }

        /// <summary>What a publish came to; <see cref="Text"/> is what the author should read (null when there is nothing to say).</summary>
        private sealed class PublishOutcome
        {
            public bool Published;
            public bool NeedsAttention;
            public string Text;
            /// <summary>Steam took the upload but the GitHub release failed: only the release is left to do, with <see cref="ReleaseId"/>.</summary>
            public bool ReleaseFailed;
            public string ReleaseId;
            public bool ReplaceApproved;
            public static PublishOutcome Stopped() { return new PublishOutcome(); }
            public static PublishOutcome Failure(string text) { return new PublishOutcome { Text = text, NeedsAttention = true }; }
        }

        /// <summary>Stands in for the steps box during a batch: step 0 (Steam) and step 1 (GitHub) land in this mod's row of the batch grid, which stays open and keeps its Cancel.</summary>
        private sealed class RowSteps : IStepsHandle
        {
            private readonly IBatchGridHandle grid;
            private readonly int row;
            public RowSteps(IBatchGridHandle grid, int row) { this.grid = grid; this.row = row; }
            public void Set(int index, StepState state) { grid?.Set(row, index == 0 ? BatchColumn.Steam : BatchColumn.GitHub, state); }
            public void HideCancel() { }
            public void Dispose() { }
        }

        /// <summary>Lets the window repaint: the scan below does long stretches of work on the UI thread.</summary>
        private static Task LetUiPaintAsync()
        {
            return Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background).GetTask();
        }

        /// <summary>Reports a failure: a single publish shows it in a dialog, a batch collects it for its summary.</summary>
        private async Task<PublishOutcome> StopWithMessageAsync(bool batch, string text)
        {
            if (!batch) await Dialogs.ShowMessageAsync(text, "DW2 Mod Launcher");
            return PublishOutcome.Failure(text);
        }

        /// <summary>Builds the Publish dialog's model for a mod without showing it. Returns the plan, or null and why the mod cannot be published.</summary>
        private async Task<(PublishPlan Plan, string Problem)> PreparePublishAsync(ModInfo mod, bool refreshSteam)
        {
            if (mod.IsWorkshop || string.IsNullOrWhiteSpace(mod.ModJsonPath)) return (null, T("PublishNotLocalMod"));
            if (string.IsNullOrWhiteSpace(settings.AuthorName)) return (null, T("PublishNeedsAuthor"));
            ModPublishMetadata metadata;
            try
            {
                ModDescriptionFile.EnsureKeyInModJson(mod.ModJsonPath, mod.ContentRoot ?? mod.Folder);
                metadata = ModPublishMetadataEditor.Read(mod.ModJsonPath);
            }
            catch (Exception ex)
            {
                Logger.LogException("Read mod.json for publish", ex);
                return (null, ex.Message);
            }
            if (refreshSteam && !string.IsNullOrWhiteSpace(mod.WorkshopId))
            {
                // The item may have been deleted on Steam since the last check; if so the id is erased and this becomes a new publish.
                string folder = mod.Folder;
                await RefreshSteamStatusAsync();
                mod = managedMods.FirstOrDefault(m => string.Equals(m.Folder, folder, StringComparison.OrdinalIgnoreCase)) ?? mod;
            }
            bool isUpdate = !string.IsNullOrWhiteSpace(mod.WorkshopId);
            ModVisibility? currentVisibility = isUpdate && SteamEnabled ? await ReadVisibilityAsync(mod) : null;
            // On an update, ask Steam what the description says now, to tell whether someone edited it there since we last sent it.
            string steamDescription = isUpdate && SteamEnabled ? await Task.Run(() => WorkshopApiClient.FetchDescription(mod.WorkshopId.Trim())) : null;
            FreshenPublishState(mod);
            string bumpKey = mod.StateKey;
            PublishDialogViewModel editor;
            try { editor = new PublishDialogViewModel(Dialogs, L, mod, metadata, isUpdate, currentVisibility, otherMods: AllMods.ToList(), hookAnalysis: HookAnalysis, steamDescription: steamDescription, autoUpdateDescription: settings.AutoUpdateDescription, bumpPolicy: BumpPolicyFor(mod, bumpKey), lastArtFolder: settings.LastArtFolder, rememberArtFolder: RememberArtFolder, descriptionExtension: settings.DescriptionExtension, statusExpanded: settings.PublishStatusExpanded, rememberStatusExpanded: RememberStatusExpanded, changeNotesExpanded: settings.PublishChangeNotesExpanded, rememberChangeNotesExpanded: RememberChangeNotesExpanded, dependenciesExpanded: settings.PublishDependenciesExpanded, rememberDependenciesExpanded: RememberDependenciesExpanded, knownCatalogTags: KnownCatalogTags, publishToSteam: settings.SteamEnabled == true, publishToGitHub: settings.PublishToGitHub && !string.IsNullOrWhiteSpace(mod.ReleaseRepo), githubEnabled: settings.PublishToGitHub, steamEnabled: SteamEnabled, linkOptionalOnSteam: settings.LinkOptionalModsOnSteam, analyzeAsVersion: v => AnalyzeAsVersion(mod, v)); }
            catch (IOException ex)
            {
                Logger.LogException("Open publish dialog", ex);
                return (null, T("ModFolderUnreadable", ("Problem", ex.Message)));
            }
            return (new PublishPlan { Mod = mod, Metadata = metadata, Editor = editor, IsUpdate = isUpdate, BumpKey = bumpKey }, null);
        }

        /// <summary>
        /// Builds a Republish: the same plan as a Publish, but sent as the version that already went out, to the targets that already hold it. Never the
        /// version being worked on (mod.json may already say 1.2.0 while 1.1.0 is what is out: the upload is made as 1.1.0, then mod.json goes back to 1.2.0).
        /// </summary>
        private async Task<(PublishPlan Plan, string Problem)> PrepareRepublishAsync(ModInfo mod)
        {
            (PublishPlan plan, string problem) = await PreparePublishAsync(mod, false);
            if (plan == null) return (null, problem);
            ModInfo m = plan.Mod;
            PublishDialogViewModel editor = plan.Editor;
            string steamVersion = null, gitHubVersion = null;
            bool steam = false, gitHub = false;
            try
            {
                string id = ModDetails.WorkshopId(m);
                PublishedManifest steamRecord = plan.IsUpdate && SteamEnabled && id != null ? PublishedState.Load(id) : null;
                if (steamRecord != null) { steam = true; steamVersion = string.IsNullOrWhiteSpace(steamRecord.Version) ? editor.OriginalVersion : steamRecord.Version; }
                PublishedManifest gitHubRecord = editor.ToGitHub && !string.IsNullOrWhiteSpace(m.Uid) ? PublishedState.LoadGitHub(m.Uid) : null;
                if (gitHubRecord != null) { gitHub = true; gitHubVersion = string.IsNullOrWhiteSpace(gitHubRecord.Version) ? editor.OriginalVersion : gitHubRecord.Version; }
            }
            catch (Exception ex)
            {
                Logger.LogException("Read the recorded version for a republish", ex);
                return (null, T("RepublishRecordUnreadable", ("Problem", ex.Message)));
            }
            if (!steam && !gitHub) return (null, T("RepublishNothingPublished"));
            if (steam && gitHub && !string.Equals(steamVersion.Trim(), gitHubVersion.Trim(), StringComparison.OrdinalIgnoreCase))
                return (null, T("RepublishVersionsDiffer", ("Steam", steamVersion.Trim()), ("GitHub", gitHubVersion.Trim())));
            string version = (steam ? steamVersion : gitHubVersion).Trim();
            // A target that never held this mod is left out; unticking GitHub empties the repository box, so it is put back.
            string repo = editor.ReleaseRepo;
            editor.ToSteam = steam;
            if (editor.ToGitHub != gitHub)
            {
                editor.ToGitHub = gitHub;
                editor.ReleaseRepo = repo;
            }
            editor.Version = version;
            plan.RepublishVersion = version;
            return (plan, null);
        }

        /// <summary>
        /// The publish after the dialog was accepted. In a <paramref name="batch"/> the dialog never showed, so its choices are committed here and
        /// nothing is asked or announced: what a single publish says in dialogs goes into the outcome instead (the batch scan has cleared every question first).
        /// </summary>
        /// <summary>Publishes, and a mod the author just published counts as run with that version: publishing is no news to the one who did it.</summary>
        private async Task<PublishOutcome> RunPublishAsync(PublishPlan plan, bool batch, CancellationTokenSource batchCancel = null, IStepsHandle batchSteps = null)
        {
            PublishOutcome outcome = await RunPublishCoreAsync(plan, batch, batchCancel, batchSteps);
            if (outcome != null && outcome.Published && plan.IsRepublish)
            {
                // The upload went out as the old version; the folder goes back to the version being worked on, which is still unpublished.
                // Only if the file still holds what the republish wrote, so a version edited by hand meanwhile stays.
                RollBackVersion(plan.Mod, plan.Editor.OriginalVersion, plan.RepublishVersion);
            }
            if (outcome != null && outcome.Published)
            {
                string key = PlayedKey(plan.Mod);
                string version = plan.Mod.Version;
                if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(version))
                {
                    settings.PlayedVersions ??= new Dictionary<string, string>();
                    settings.PlayedVersions[key] = version;
                    SaveSettings();
                    MarkUpdatedRows();
                }
            }
            return outcome;
        }

        private async Task<PublishOutcome> RunPublishCoreAsync(PublishPlan plan, bool batch, CancellationTokenSource batchCancel = null, IStepsHandle batchSteps = null)
        {
            ModInfo mod = plan.Mod;
            ModPublishMetadata metadata = plan.Metadata;
            PublishDialogViewModel editor = plan.Editor;
            bool isUpdate = plan.IsUpdate;
            string bumpKey = plan.BumpKey;
            if (batch)
            {
                string commitProblem = editor.Commit();
                if (commitProblem != null) return PublishOutcome.Failure(commitProblem);
            }
            // The version policy is remembered in the mod's dw2modlauncher.json.
            RememberBumpPolicy(mod, bumpKey, editor.BumpPolicy);
            // Accepting the dialog wrote the (possibly bumped) version to mod.json; any exit below that doesn't publish undoes it.
            string versionBefore = editor.OriginalVersion;
            string versionWritten = metadata.Version;
            // A mod that holds nothing the game loads is almost always a mistake to publish, so its first publish to a target needs a yes.
            bool firstSteam = editor.ToSteam && !isUpdate;
            bool firstGitHub = editor.ToGitHub && (mod.GitHubStatus == PublishStatus.Unpublished || mod.GitHubStatus == PublishStatus.Unknown);
            if (firstSteam || firstGitHub)
            {
                LauncherMeta emptyMeta = LauncherMetaReader.TryRead(mod, out string emptyMetaError);
                if (emptyMetaError == null && ReleasePackager.IsEmpty(mod.ContentRoot ?? mod.Folder, emptyMeta)
                    && !await Dialogs.ConfirmAsync(T("PublishEmptyConfirm", ("Mod", mod.DisplayName ?? mod.Id ?? "")), "DW2 Mod Launcher", T("Yes"), T("No")))
                {
                    RollBackVersion(mod, versionBefore, versionWritten);
                    return PublishOutcome.Stopped();
                }
            }

            // Not going to Steam for this publish: no Steam checks or upload, just the identity stamp, the release and the changelog stamp.
            if (!editor.ToSteam)
            {
                return await PublishToGitHubOnlyAsync(mod, metadata, versionBefore, versionWritten, batch, batchSteps, plan.IsRepublish);
            }

            // Publishing a version that already went out, without raising it, replaces that version's content for everyone who has it: make sure that is meant.
            // With a GitHub release to follow, this one question covers it too: the release step is then told it may replace the old release unasked.
            bool replaceApproved = false;
            // A Republish was confirmed for every mod before anything went out, so it is not asked again here.
            if (plan.IsRepublish) replaceApproved = editor.ToGitHub;
            else if (isUpdate && VersionAlreadyPublished(mod, metadata.Version))
            {
                int overwrite = await Dialogs.ChooseAsync(T(editor.ToGitHub ? "PublishOverwriteBothWarning" : "PublishOverwriteWarning", ("Mod", mod.DisplayName ?? mod.Id ?? ""), ("Version", metadata.Version)), T("PublishOverwriteTitle"),
                    new[] { T("PublishOverwriteYes", ("Version", metadata.Version)), T("Cancel") });
                if (overwrite != 0)
                {
                    RollBackVersion(mod, versionBefore, versionWritten);
                    return PublishOutcome.Stopped();
                }
                replaceApproved = editor.ToGitHub;
            }

            // Steam can reject a preview image over 1 MiB: offer to fix it with a smaller copy (the original stays, mod.json is pointed at
            // the copy), or let the author try anyway.
            if (!string.IsNullOrWhiteSpace(metadata.PreviewImage))
            {
                string previewRoot = mod.ContentRoot ?? mod.Folder;
                FileInfo preview = new FileInfo(Path.Combine(previewRoot, metadata.PreviewImage));
                if (preview.Exists && PreviewImagePlan.NeedsResize(preview.Length))
                {
                    string size = (preview.Length / 1048576.0).ToString("0.##");
                    int choice = await Dialogs.ChooseAsync(T("PublishImageTooLargeFix", ("File", metadata.PreviewImage), ("Size", size)), "DW2 Mod Launcher",
                        new[] { T("PublishShrinkAndPublish"), T("PublishAnyway"), T("Cancel") });
                    if (choice == 0)
                    {
                        string shrunk = await ShrinkPreviewAsync(mod, metadata, preview.FullName, previewRoot);
                        if (shrunk == null && !await Dialogs.ConfirmAsync(T("PublishImageTooLarge", ("File", metadata.PreviewImage), ("Size", size)), "DW2 Mod Launcher", T("Yes"), T("No")))
                        {
                            RollBackVersion(mod, versionBefore, versionWritten);
                            return PublishOutcome.Stopped();
                        }
                    }
                    else if (choice != 1)
                    {
                        RollBackVersion(mod, versionBefore, versionWritten);
                        return PublishOutcome.Stopped();
                    }
                }
            }

            // Other content files (except .bundle) over 5 MiB get the same warn-and-ask treatment.
            string contentRoot = mod.ContentRoot ?? mod.Folder;
            List<string> bigFiles = FindBigFiles(mod, metadata);
            if (bigFiles.Count > 0)
            {
                string list = string.Join("\n", bigFiles.Take(10)) + (bigFiles.Count > 10 ? "\n..." : "");
                if (!await Dialogs.ConfirmAsync(T("PublishFilesTooLarge", ("Files", list)), "DW2 Mod Launcher", T("Yes"), T("No")))
                {
                    RollBackVersion(mod, versionBefore, versionWritten);
                    return PublishOutcome.Stopped();
                }
            }

            try
            {
                LauncherMetaWriter.StampAuthor(mod.Folder, settings.AuthorName, true);
                LauncherMetaWriter.StampUid(mod.Folder); // a mod made before identities existed gets its one here, at the origin
            }
            catch (Exception ex)
            {
                Logger.LogException("Stamp author and uid in " + mod.Folder, ex);
                RollBackVersion(mod, versionBefore, versionWritten);
                return await StopWithMessageAsync(batch, T("AuthorStampFailed", ("Problem", ex.Message)));
            }

            string contentFolder = mod.ContentRoot ?? mod.Folder;
            // The description edits below change files the signature covers, so the signature is made after them (see SignForPublish below).
            // Someone edited the description on Steam and this publish would replace it: the author decides whose copy wins.
            bool useSteamDescription = false;
            if (editor.ReplaceDescription && editor.ShowDescriptionEditedOnSteam)
            {
                int pick = await Dialogs.ChooseAsync(T("PublishDescriptionConflict"), "DW2 Mod Launcher",
                    new[] { T("PublishDescriptionUseLocal"), T("PublishDescriptionUseSteam"), T("Cancel") });
                if (pick == 1) useSteamDescription = true;
                else if (pick != 0)
                {
                    RollBackVersion(mod, versionBefore, versionWritten);
                    return PublishOutcome.Stopped();
                }
            }
            string newDescription;
            try
            {
                if (useSteamDescription)
                {
                    // Steam's text becomes the local file (so the uploaded content has it) and the page is left as it is.
                    ModDescriptionFile.Save(contentFolder, editor.DescriptionFileName, editor.SteamDescriptionText);
                    newDescription = null;
                }
                else newDescription = editor.ReplaceDescription ? ModPublishMetadataEditor.ResolveSteamDescription(contentFolder, metadata) : null;
            }
            catch (FormatException ex)
            {
                RollBackVersion(mod, versionBefore, versionWritten);
                return await StopWithMessageAsync(batch, T("PublishFailed", ("Problem", ex.Message)));
            }
            // Steam rejects a description past its limit (the size is that of the text as sent, placeholders filled in): say so before anything goes out.
            if (newDescription != null && SteamDescriptionLimit.Over(newDescription) > 0)
            {
                RollBackVersion(mod, versionBefore, versionWritten);
                return await StopWithMessageAsync(batch, PublishDialogViewModel.DescriptionTooLongText(L, newDescription, editor.DescriptionFileName));
            }
            string signProblem = SignForPublish(mod, contentFolder, metadata.Version);
            if (signProblem != null)
            {
                RollBackVersion(mod, versionBefore, versionWritten);
                return await StopWithMessageAsync(batch, signProblem);
            }
            publishRunning = true;
            PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
            SetStatus(T("PublishRunning"));
            SteamLinkPlan linkPlan = SteamLinks.Plan(mod, AllMods.ToList(), settings.LinkOptionalModsOnSteam);
            ModPublishRequest request = new ModPublishRequest
            {
                DependencyIds = linkPlan.Wanted,
                TrimDependencies = settings.TrimSteamLinks,
                ContentFolder = contentFolder,
                Title = metadata.DisplayName,
                // Null leaves the Steam page's description untouched.
                Description = newDescription,
                PreviewImagePath = string.IsNullOrWhiteSpace(metadata.PreviewImage) ? null : Path.Combine(contentFolder, metadata.PreviewImage),
                ExistingWorkshopId = long.TryParse(mod.WorkshopId, out long existingId) ? existingId : (long?)null,
                Visibility = editor.SelectedVisibility,
                ChangeNote = ModChangelog.ChangeNote(contentFolder, metadata.Version)
            };
            // In a batch the progress window's Cancel is this publish's Cancel.
            CancellationTokenSource cancel = batchCancel ?? new CancellationTokenSource();
            request.Cancel = cancel.Token;
            // The new version inherits what was already reviewed for the old one (acknowledged overlaps, "Compatible with" pins), before anything goes out.
            // A Republish goes to the version it already was, so nothing is carried to a new one.
            ReviewCarryOver carryOver = ReviewCarryOver.Apply(settings, mod, AllMods.ToList(), plan.IsRepublish ? metadata.Version : versionBefore, metadata.Version);
            if (carryOver.SettingsChanged) SaveSettings();
            // With a GitHub release to follow, one box lists both steps (hourglass, spinner, then a check) and stays open across them.
            IStepsHandle steps = null;
            try
            {
                IModPublisher publisher = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                ModPublishResult result;
                // Stay modal until Steam answers; Cancel only appears if that takes a while.
                steps = batch ? batchSteps : editor.ToGitHub ? Dialogs.ShowSteps(new[] { T("PublishRunning"), T("ReleaseRunning") }, T("PublishTitle"), T("Cancel"), TimeSpan.FromSeconds(15), cancel) : null;
                steps?.Set(0, StepState.Running);
                IDisposable busy = steps == null ? Dialogs.ShowBusy(T("PublishRunning"), T("PublishTitle"), T("Cancel"), TimeSpan.FromSeconds(15), cancel) : null;
                try { result = await Task.Run(() => publisher.Publish(request)); }
                finally { busy?.Dispose(); }
                bool steamWorked = !cancel.IsCancellationRequested && result.WorkshopId.HasValue && string.IsNullOrEmpty(result.ErrorMessage);
                steps?.Set(0, steamWorked ? StepState.Done : StepState.Failed);
                if (steamWorked) steps?.HideCancel();
                else
                {
                    steps?.Dispose();
                    steps = null;
                }
                if (cancel.IsCancellationRequested)
                {
                    if (result.WorkshopId.HasValue) RememberCreatedItem(plan, result.WorkshopId.Value);
                    RollBackVersion(mod, versionBefore, versionWritten);
                    SetStatus(T("PublishCancelledStatus"));
                    return PublishOutcome.Stopped();
                }
                if (!result.WorkshopId.HasValue || !string.IsNullOrEmpty(result.ErrorMessage))
                {
                    // A created-but-failed upload still has an id: keep it so a retry updates instead of duplicating.
                    if (result.WorkshopId.HasValue) RememberCreatedItem(plan, result.WorkshopId.Value);
                    RollBackVersion(mod, versionBefore, versionWritten);
                    SetStatus(T("PublishFailedStatus"));
                    return await StopWithMessageAsync(batch, T("PublishFailed", ("Problem", result.ErrorMessage ?? "")));
                }
                ModJsonWorkshopIdWriter.Write(mod.ModJsonPath, result.WorkshopId.Value);
                carryOver.PruneOld();
                // The published notes are now history: the Unreleased heading takes this version (changelog.txt).
                string stampProblem = null;
                // A Republish leaves the changelog alone: its Unreleased notes belong to the version still being worked on, not to the one sent again.
                try { if (!plan.IsRepublish) ModChangelog.Stamp(contentFolder, metadata.Version, DateTime.Now); }
                catch (Exception ex)
                {
                    Logger.LogException("Stamp changelog of " + mod.DisplayName, ex);
                    stampProblem = T("PublishChangelogStampFailed", ("Problem", ex.Message));
                }
                // After every write the publish itself makes to the folder (version bump, author stamp, the id just written), so it starts clean.
                string recordProblem = null;
                try { PublishedState.Record(result.WorkshopId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), contentFolder, sentDescription: useSteamDescription ? editor.SteamDescriptionText : newDescription, version: metadata.Version); }
                catch (Exception ex)
                {
                    Logger.LogException("Record published state of " + mod.DisplayName, ex);
                    recordProblem = T("PublishStateRecordFailed", ("Problem", ex.Message));
                }
                // The same folder, now exactly as uploaded, is released on GitHub when asked. A failure here never undoes the Steam publish.
                string releaseId = result.WorkshopId.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                ReleaseReport release = editor.ToGitHub
                    ? await ReleaseToGitHubAsync(mod, metadata, contentFolder, releaseId, true, steps, replaceApproved)
                    : null;
                // The Steam upload stands; a failed release is offered again on the spot instead of sending the author back through the whole publish.
                while (!batch && release != null && release.Failed)
                {
                    steps?.Dispose();
                    steps = null;
                    if (await Dialogs.ChooseAsync(release.Text, T("PublishTitle"), new[] { T("ReleaseRetry"), T("Close") }) != 0) break;
                    release = await ReleaseToGitHubAsync(mod, metadata, contentFolder, releaseId, true, null, replaceApproved);
                }
                steps?.Dispose();
                steps = null;
                string url = "https://steamcommunity.com/sharedfiles/filedetails/?id=" + result.WorkshopId.Value;
                string message = batch ? "" : T("PublishCapturedIdMessage", ("Id", result.WorkshopId.Value), ("Url", url));
                if (release != null) message += "\n\n" + release.Text;
                if (result.NeedsWorkshopAgreement) message += "\n\n" + T("PublishNeedsWorkshopAgreement");
                string linkReport = SteamLinkReport(result, linkPlan, AllMods.ToList());
                if (linkReport != null) message += "\n\n" + linkReport;
                if (stampProblem != null) message += "\n\n" + stampProblem;
                if (recordProblem != null) message += "\n\n" + recordProblem;
                if (carryOver.Problems.Count > 0) message += "\n\n" + T("PublishCarryOverFailed", ("Problem", string.Join("\n", carryOver.Problems)));
                // Steam can quietly hold an item private (e.g. until the Workshop agreement is accepted), so check it took the setting.
                ModVisibility? requested = editor.SelectedVisibility;
                ModVisibility? actual = requested.HasValue ? await ReadVisibilityAsync(result.WorkshopId.Value) : null;
                if (requested.HasValue && actual.HasValue && actual != requested)
                    message += "\n\n" + T("PublishVisibilityDiffers", ("Requested", T(PublishDialogViewModel.LabelKey(requested.Value))), ("Actual", T(PublishDialogViewModel.LabelKey(actual.Value))));
                SetStatus(T("WorkshopIdSaved"));
                string workshopId = result.WorkshopId.Value.ToString();
                bool hasWarnings = (release != null && release.NeedsAttention) || result.NeedsWorkshopAgreement || result.LinkProblems.Count > 0 || linkPlan.Unlinkable.Count > 0 || stampProblem != null || recordProblem != null || carryOver.Problems.Count > 0
                    || (requested.HasValue && actual.HasValue && actual != requested);
                if (batch) return new PublishOutcome
                {
                    Published = true,
                    NeedsAttention = hasWarnings,
                    Text = hasWarnings ? message.Trim() : null,
                    ReleaseFailed = release != null && release.Failed,
                    ReleaseId = releaseId,
                    ReplaceApproved = replaceApproved
                };
                switch (LauncherSettings.OpenSteamPageAfterPublish)
                {
                    case OpenSteamPageAfterPublish.Always:
                        OpenSteamPage(workshopId);
                        // Problems still need reading; a plain success does not.
                        if (hasWarnings) await Dialogs.ShowMessageAsync(message, T("PublishTitle"));
                        break;
                    case OpenSteamPageAfterPublish.Never:
                        if (hasWarnings) await Dialogs.ShowMessageAsync(message, T("PublishTitle"));
                        break;
                    default:
                        if (await Dialogs.ConfirmAsync(message, T("PublishTitle"), T("SteamPage"), T("Close")))
                            OpenSteamPage(workshopId);
                        break;
                }
                Refresh();
                return new PublishOutcome { Published = true };
            }
            catch (Exception ex)
            {
                Logger.LogException("Publish Mod to Workshop", ex);
                RollBackVersion(mod, versionBefore, versionWritten);
                SetStatus(T("PublishFailedStatus"));
                return await StopWithMessageAsync(batch, T("PublishFailed", ("Problem", ex.Message)));
            }
            finally
            {
                steps?.Dispose();
                publishRunning = false;
                PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
                ForgetVisibility(mod);
            }
        }

        /// <summary>The content files over 5 MiB (asset bundles and the preview image excepted, which have their own rules), as "name (size)" lines.</summary>
        private static List<string> FindBigFiles(ModInfo mod, ModPublishMetadata metadata)
        {
            const long MaxFileBytes = 5L * 1024 * 1024;
            string contentRoot = mod.ContentRoot ?? mod.Folder;
            string previewFull = string.IsNullOrWhiteSpace(metadata.PreviewImage) ? null : Path.GetFullPath(Path.Combine(contentRoot, metadata.PreviewImage));
            List<string> bigFiles = new List<string>();
            try
            {
                foreach (string file in Directory.EnumerateFiles(contentRoot, "*", SearchOption.AllDirectories))
                {
                    if (previewFull != null && string.Equals(Path.GetFullPath(file), previewFull, StringComparison.OrdinalIgnoreCase)) continue;
                    // Asset bundles are legitimately huge and publish fine.
                    if (string.Equals(Path.GetExtension(file), ".bundle", StringComparison.OrdinalIgnoreCase)) continue;
                    long length = new FileInfo(file).Length;
                    if (length > MaxFileBytes)
                        bigFiles.Add(file.Substring(contentRoot.Length).TrimStart('\\', '/') + " (" + (length / 1048576.0).ToString("0.##") + " MiB)");
                }
            }
            catch (Exception ex) { Logger.LogException("Scan mod for large files", ex); }
            return bigFiles;
        }

        // ---- Publishing several mods at once

        private bool batchRunning;
        private List<ModRowViewModel> selectedRows = new List<ModRowViewModel>();

        /// <summary>The rows picked in the list, in list order (the one selected row when the list holds a single pick).</summary>
        public IReadOnlyList<ModRowViewModel> SelectedRows
        {
            get { return selectedRows.Count > 0 ? selectedRows : selectedRow != null ? new List<ModRowViewModel> { selectedRow } : new List<ModRowViewModel>(); }
        }

        /// <summary>Called by the list when its picks change.</summary>
        public void SetSelectedRows(IEnumerable<ModRowViewModel> rows)
        {
            selectedRows = rows.Where(r => r != null).OrderBy(r => VisibleMods.IndexOf(r)).ToList();
            // With several picks the one-mod actions step aside and the group ones (publish, mark up to date, delete) take over.
            PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
            EditPropertiesCommand.RaiseCanExecuteChanged();
            DeleteModCommand.RaiseCanExecuteChanged();
            UnsubscribeCommand.RaiseCanExecuteChanged();
            AddTranslationCommand.RaiseCanExecuteChanged();
            AddToTranslationCommand.RaiseCanExecuteChanged();
            RenameModCommand.RaiseCanExecuteChanged();
            NewIdentityCommand.RaiseCanExecuteChanged();
            MarkUpToDateCommand.RaiseCanExecuteChanged();
            RaiseFinishGitHub();
            ModSettingsCommand.RaiseCanExecuteChanged();
            RaiseGroupTooltips();
        }

        /// <summary>The toolbar tooltips that name what a click does: for one pick (or none) the usual text, for several the count they act on.</summary>
        public string EnableAllTooltip { get { return L[SelectedRows.Count > 1 ? "EnableSelectedTooltip" : "EnableAllModsTooltip"]; } }
        public string ClearTooltip { get { return L[SelectedRows.Count > 1 ? "ClearSelectedTooltip" : "ClearModListTooltip"]; } }
        public string PublishButtonTooltip { get { return SelectedRows.Count > 1 ? T("PublishManyTooltip", ("Count", SelectedRows.Count)) : L["PublishTooltip"]; } }
        public string DeleteButtonTooltip { get { return SelectedRows.Count > 1 ? T("DeleteManyTooltip", ("Count", SelectedRows.Count)) : L["DeleteModTooltip"]; } }

        private void RaiseGroupTooltips()
        {
            Raise(nameof(EnableAllTooltip)); Raise(nameof(ClearTooltip)); Raise(nameof(PublishButtonTooltip)); Raise(nameof(DeleteButtonTooltip));
        }

        /// <summary>
        /// Publishes every picked mod with the choices its Publish dialog would open with, without showing any dialog. All of them are scanned first
        /// (what the dialog would warn or ask about, plus the mod list's own warnings and errors); one problem anywhere and nothing is published, the
        /// problems are listed, and the author deals with them first. A failure while publishing does not stop the run; the grid lists it at the end and offers to retry.
        /// </summary>
        private async Task PublishBatchAsync(bool republish = false)
        {
            if (batchRunning || publishRunning) return;
            batchRunning = true;
            publishRunning = true;
            PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
            List<PublishPlan> plans = new List<PublishPlan>();
            // One grid lists the mods for the whole run: a Check column ticks down every row first, then each row's Steam and GitHub marks follow in turn, with the version being sent. Its Cancel stops the run.
            CancellationTokenSource cancel = new CancellationTokenSource();
            IBatchGridHandle progress = null;
            try
            {
                List<ModRowViewModel> rows = SelectedRows.ToList();
                SetStatus(T("BatchPublishScanning", ("Count", rows.Count)));
                string NameOf(ModInfo m) { return m.DisplayName ?? m.Id ?? m.Folder; }
                // A Republish overwrites what is out there: one yes, naming every mod, asked before anything is read or checked.
                if (republish && await Dialogs.ChooseAsync(T("RepublishWarning", ("List", string.Join("\n", rows.Select(r => NameOf(r.Mod))))), T("RepublishTitle"), new[] { T("RepublishYes"), T("Cancel") }) != 0)
                {
                    SetStatus(T("BatchPublishCancelledStatus"));
                    return;
                }
                progress = Dialogs.ShowBatchGrid(rows.Select(r => NameOf(r.Mod)).ToList(), new[] { L["ModName"], T("BatchColCheck"), T("BatchColSteam"), L["MarkUpToDateTargetGitHub"], L["Version"] }, T("BatchPublishTitle"), T("Cancel"), TimeSpan.FromSeconds(1), cancel);
                await LetUiPaintAsync();
                if (rows.Any(r => !r.Mod.IsWorkshop && !string.IsNullOrWhiteSpace(r.Mod.WorkshopId))) await RefreshSteamStatusAsync();
                List<string> problems = new List<string>();
                List<string> skipped = new List<string>();
                List<int> planRow = new List<int>();
                bool cancelledScan = false;
                for (int r = 0; r < rows.Count; r++)
                {
                    if (cancel.IsCancellationRequested) { cancelledScan = true; break; }
                    ModRowViewModel row = rows[r];
                    progress.Set(r, BatchColumn.Check, StepState.Running);
                    await LetUiPaintAsync();
                    ModInfo mod = managedMods.FirstOrDefault(m => !m.IsWorkshop && !row.Mod.IsWorkshop && string.Equals(m.Folder, row.Mod.Folder, StringComparison.OrdinalIgnoreCase)) ?? row.Mod;
                    string name = NameOf(mod);
                    int before = problems.Count;
                    if (mod.IsWorkshop || !CatalogAutoUpdate.IsOwn(mod, settings.AuthorName))
                        problems.Add(T("BatchProblemLine", ("Mod", name), ("Problem", T("PublishNotLocalMod"))));
                    else
                    {
                        (PublishPlan plan, string problem) = republish ? await PrepareRepublishAsync(mod) : await PreparePublishAsync(mod, false);
                        if (plan == null) problems.Add(T("BatchProblemLine", ("Mod", name), ("Problem", problem)));
                        else if (!republish && plan.Editor.NothingToPublish)
                        {
                            skipped.Add(name);
                            progress.Set(r, BatchColumn.Steam, StepState.NotApplicable);
                            progress.Set(r, BatchColumn.GitHub, StepState.NotApplicable);
                        }
                        else
                        {
                            foreach (string found in BatchProblems(plan, row))
                                problems.Add(T("BatchProblemLine", ("Mod", name), ("Problem", found)));
                            plans.Add(plan);
                            planRow.Add(r);
                        }
                    }
                    progress.Set(r, BatchColumn.Check, problems.Count > before ? StepState.Failed : StepState.Done);
                }
                if (cancelledScan)
                {
                    SetStatus(T("BatchPublishCancelledStatus"));
                    return;
                }
                if (problems.Count > 0)
                {
                    SetStatus(T("BatchPublishAborted"));
                    await progress.WaitForChoiceAsync(T("BatchPublishProblems", ("Problems", string.Join("\n\n", problems))), null, T("Close"));
                    return;
                }

                // Checked: the mods that are to be sent wait their turn, each with the version it will go out as.
                for (int i = 0; i < plans.Count; i++)
                {
                    progress.SetVersion(planRow[i], plans[i].Metadata.Version);
                    progress.Set(planRow[i], BatchColumn.Steam, plans[i].Editor.ToSteam ? StepState.Waiting : StepState.NotApplicable);
                    progress.Set(planRow[i], BatchColumn.GitHub, plans[i].Editor.ToGitHub ? StepState.Waiting : StepState.NotApplicable);
                }
                PublishOutcome[] results = new PublishOutcome[plans.Count];
                List<int> pending = Enumerable.Range(0, plans.Count).ToList();
                // One pass over everything, then one more over what failed for each press of Retry failed. A failure never stops the run or opens a box.
                while (true)
                {
                    foreach (int i in pending)
                    {
                        if (cancel.IsCancellationRequested) break;
                        PublishPlan plan = plans[i];
                        string name = NameOf(plan.Mod);
                        SetStatus(T("BatchPublishRunning", ("Mod", name), ("Index", i + 1), ("Total", plans.Count)));
                        await LetUiPaintAsync();
                        RowSteps steps = new RowSteps(progress, planRow[i]);
                        try
                        {
                            results[i] = results[i] != null && results[i].ReleaseFailed
                                ? await RetryReleaseAsync(plan, results[i], steps)
                                : await RunPublishAsync(plan, true, cancel, steps);
                        }
                        catch (Exception ex)
                        {
                            Logger.LogException("Publish " + name + " in a batch", ex);
                            PublishOutcome before = results[i];
                            results[i] = PublishOutcome.Failure(ex.Message);
                            if (before != null && before.ReleaseFailed) { before.Text = ex.Message; results[i] = before; }
                        }
                        if (!results[i].Published && plan.Editor.ToSteam) progress.Set(planRow[i], BatchColumn.Steam, StepState.Failed);
                        if (!results[i].Published && !plan.Editor.ToSteam) progress.Set(planRow[i], BatchColumn.GitHub, StepState.Failed);
                    }

                    List<int> failed = new List<int>();
                    List<string> lines = new List<string>();
                    int done = 0, notRun = 0;
                    for (int i = 0; i < plans.Count; i++)
                    {
                        PublishOutcome outcome = results[i];
                        string name = NameOf(plans[i].Mod);
                        if (outcome == null) { notRun++; continue; }
                        if (!outcome.Published)
                        {
                            failed.Add(i);
                            lines.Add(T("BatchFailedLine", ("Mod", name), ("Problem", outcome.Text ?? T("PublishCancelledStatus"))));
                            continue;
                        }
                        if (outcome.ReleaseFailed) failed.Add(i);
                        else done++;
                        if (outcome.Text != null) lines.Add(T("BatchProblemLine", ("Mod", name), ("Problem", outcome.Text)));
                    }
                    if (notRun > 0) lines.Add(T("BatchNotRun", ("Count", notRun)));
                    foreach (string name in skipped) lines.Add(T("BatchSkippedLine", ("Mod", name)));
                    string summary = T("BatchPublishDoneStatus", ("Done", done), ("Total", plans.Count));
                    Refresh();
                    SetStatus(summary);
                    if (lines.Count > 0) summary += "\n\n" + string.Join("\n\n", lines);
                    // The grid stays up with every mark as it ended; it closes only when the author says so.
                    string retry = failed.Count > 0 ? T("BatchRetryFailed", ("Count", failed.Count)) : null;
                    if (!await progress.WaitForChoiceAsync(summary, retry, T("Close"))) break;

                    pending = failed;
                    cancel = new CancellationTokenSource();
                    progress.Resume(T("Cancel"), cancel);
                    foreach (int i in pending)
                    {
                        bool releaseOnly = results[i].ReleaseFailed;
                        if (!releaseOnly && plans[i].Editor.ToSteam) progress.Set(planRow[i], BatchColumn.Steam, StepState.Waiting);
                        if (plans[i].Editor.ToGitHub) progress.Set(planRow[i], BatchColumn.GitHub, StepState.Waiting);
                    }
                }
            }
            finally
            {
                progress?.Dispose();
                foreach (PublishPlan plan in plans) ForgetVisibility(plan.Mod);
                batchRunning = false;
                publishRunning = false;
                PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
            }
        }

        /// <summary>A batch mod whose Steam upload worked and GitHub release did not: makes just the release, at the version Steam got.</summary>
        private async Task<PublishOutcome> RetryReleaseAsync(PublishPlan plan, PublishOutcome last, IStepsHandle steps)
        {
            ModInfo mod = plan.Mod;
            // A Republish put mod.json back to the version being worked on; the release is of the version that was sent.
            string working = null;
            if (plan.IsRepublish)
            {
                working = ModPublishMetadataEditor.Read(mod.ModJsonPath).Version;
                ModPublishMetadataEditor.WriteVersion(mod.ModJsonPath, plan.RepublishVersion);
            }
            ReleaseReport report;
            try { report = await ReleaseToGitHubAsync(mod, plan.Metadata, mod.ContentRoot ?? mod.Folder, last.ReleaseId, true, steps, last.ReplaceApproved); }
            finally { if (plan.IsRepublish) RollBackVersion(mod, working, plan.RepublishVersion); }
            return new PublishOutcome
            {
                Published = true,
                NeedsAttention = report.NeedsAttention,
                Text = report.NeedsAttention ? report.Text : null,
                ReleaseFailed = report.Failed,
                ReleaseId = last.ReleaseId,
                ReplaceApproved = last.ReplaceApproved
            };
        }

        /// <summary>A mod of the player's own whose Steam upload is current while its GitHub release is not: the release is all that is left.</summary>
        private bool CanFinishGitHubRelease(ModInfo mod)
        {
            return mod != null && settings.PublishToGitHub && IsOwnLocal(mod) && mod.PublishStatus == PublishStatus.Current && mod.GitHubStatus != PublishStatus.Current
                && !string.IsNullOrWhiteSpace(LauncherMetaReader.TryRead(mod, out string _)?.releaseRepo);
        }

        public bool SelectedNeedsGitHubRelease { get { return SelectedRows.Count <= 1 && CanFinishGitHubRelease(selectedRow?.Mod); } }

        private void RaiseFinishGitHub()
        {
            Raise(nameof(SelectedNeedsGitHubRelease));
            FinishGitHubCommand.RaiseCanExecuteChanged();
        }

        private async Task FinishGitHubReleaseAsync()
        {
            ModInfo mod = selectedRow?.Mod;
            if (publishRunning || !CanFinishGitHubRelease(mod)) return;
            publishRunning = true;
            PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged(); FinishGitHubCommand.RaiseCanExecuteChanged();
            try
            {
                ModPublishMetadata metadata = ModPublishMetadataEditor.Read(mod.ModJsonPath);
                while (true)
                {
                    ReleaseReport report = await ReleaseToGitHubAsync(mod, metadata, mod.ContentRoot ?? mod.Folder, mod.WorkshopId, true);
                    if (report.Failed)
                    {
                        if (await Dialogs.ChooseAsync(report.Text, T("PublishTitle"), new[] { T("ReleaseRetry"), T("Close") }) == 0) continue;
                    }
                    else if (report.NeedsAttention) await Dialogs.ShowMessageAsync(report.Text, T("PublishTitle"));
                    else SetStatus(report.Text);
                    break;
                }
            }
            catch (Exception ex)
            {
                Logger.LogException("Finish the GitHub release of " + mod.DisplayName, ex);
                await Dialogs.ShowMessageAsync(T("PublishFailed", ("Problem", ex.Message)), T("PublishTitle"));
            }
            finally
            {
                publishRunning = false;
                PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
                Refresh();
                RaiseFinishGitHub();
            }
        }

        /// <summary>
        /// What would stop a publish of this mod, as whole sentences: the same warnings and questions the Publish dialog raises, plus the mod list's own
        /// warning or error mark. A single publish asks the author about these; a batch has nobody to ask, so any of them stops it.
        /// </summary>
        private List<string> BatchProblems(PublishPlan plan, ModRowViewModel row)
        {
            ModInfo mod = plan.Mod;
            ModPublishMetadata metadata = plan.Metadata;
            PublishDialogViewModel editor = plan.Editor;
            string contentFolder = mod.ContentRoot ?? mod.Folder;
            List<string> problems = new List<string>();
            if (row != null && (row.IsCaution || row.IsConflict) && !string.IsNullOrWhiteSpace(row.HealthTip)) problems.Add(row.HealthTip);
            if (editor.HasBlockedReason) problems.Add(editor.PublishBlockedReason);
            if (editor.MissingBundles.Count > 0) problems.Add(T("BatchProblemMissingBundles", ("Bundles", string.Join(", ", editor.MissingBundles))));
            if (editor.HasStrayImages) problems.Add(T("BatchProblemStrayImages", ("Count", editor.StrayImageCount)));
            List<string> stale = editor.StaleCompatible();
            if (stale.Count > 0) problems.Add(T("BatchProblemStaleCompatible", ("Marks", string.Join("; ", stale))));
            List<string> unmarked = editor.UnmarkedOverlaps();
            if (unmarked.Count > 0) problems.Add(T("BatchProblemUnmarkedOverlap", ("Mods", string.Join("; ", unmarked))));
            if (stale.Count == 0 && unmarked.Count == 0 && editor.Compatible.HasCompatibleCaution) problems.Add(T("BatchProblemHookCaution"));

            string next = (editor.Version ?? "").Trim();
            if (editor.ReplaceDescription)
            {
                if (editor.ShowDescriptionEditedOnSteam) problems.Add(T("BatchProblemDescriptionEdited"));
                else
                {
                    // The text as it will be sent: placeholders filled in for the version this publish makes.
                    ModPublishMetadata asSent = new ModPublishMetadata { DisplayName = metadata.DisplayName, ShortDescription = metadata.ShortDescription, DescriptionFile = metadata.DescriptionFile, Description = metadata.Description, PreviewImage = metadata.PreviewImage, Version = next, Bundles = metadata.Bundles };
                    try
                    {
                        string text = ModPublishMetadataEditor.ResolveSteamDescription(contentFolder, asSent);
                        if (text != null && SteamDescriptionLimit.Over(text) > 0) problems.Add(PublishDialogViewModel.DescriptionTooLongText(L, text, editor.DescriptionFileName));
                    }
                    catch (FormatException ex) { problems.Add(T("BatchProblemDescription", ("Problem", ex.Message))); }
                }
            }

            bool firstSteam = editor.ToSteam && !plan.IsUpdate;
            bool firstGitHub = editor.ToGitHub && (mod.GitHubStatus == PublishStatus.Unpublished || mod.GitHubStatus == PublishStatus.Unknown);
            if (firstSteam || firstGitHub)
            {
                LauncherMeta emptyMeta = LauncherMetaReader.TryRead(mod, out string emptyMetaError);
                if (emptyMetaError == null && ReleasePackager.IsEmpty(contentFolder, emptyMeta)) problems.Add(T("BatchProblemEmpty"));
            }
            if (editor.ToSteam)
            {
                if (plan.IsUpdate && !plan.IsRepublish && VersionAlreadyPublished(mod, next)) problems.Add(T("BatchProblemVersionPublished", ("Version", next)));
                if (!string.IsNullOrWhiteSpace(metadata.PreviewImage))
                {
                    FileInfo preview = new FileInfo(Path.Combine(contentFolder, metadata.PreviewImage));
                    if (preview.Exists && PreviewImagePlan.NeedsResize(preview.Length))
                        problems.Add(T("BatchProblemPreviewLarge", ("File", metadata.PreviewImage), ("Size", (preview.Length / 1048576.0).ToString("0.##"))));
                }
                List<string> big = FindBigFiles(mod, metadata);
                if (big.Count > 0) problems.Add(T("BatchProblemFilesLarge", ("Files", string.Join(", ", big.Take(10)) + (big.Count > 10 ? ", ..." : ""))));
            }
            return problems;
        }

        /// <summary>What the publish did to the Steam page's dependency links, as whole sentences; null when there is nothing to say.</summary>
        private string SteamLinkReport(ModPublishResult result, SteamLinkPlan plan, IList<ModInfo> all)
        {
            List<string> lines = new List<string>();
            if (result.LinkedIds.Count > 0) lines.Add(T("PublishLinked", ("Mods", NamesOf(result.LinkedIds, all))));
            if (result.UnlinkedIds.Count > 0) lines.Add(T("PublishUnlinked", ("Mods", NamesOf(result.UnlinkedIds, all))));
            if (plan.Unlinkable.Count > 0) lines.Add(T("PublishUnlinkable", ("Mods", string.Join(", ", plan.Unlinkable))));
            foreach (string problem in result.LinkProblems) lines.Add(T("PublishLinkProblem", ("Problem", problem)));
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }

        private static string NamesOf(IEnumerable<long> ids, IList<ModInfo> all)
        {
            return string.Join(", ", ids.Select(id =>
            {
                string text = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                ModInfo known = all.FirstOrDefault(m => m != null && (m.IsWorkshop ? m.Id : m.WorkshopId)?.Trim() == text);
                return known == null ? text : known.DisplayName ?? known.Id;
            }));
        }

        /// <summary>What a GitHub release attempt has to say, and whether the author must read it.</summary>
        private class ReleaseReport
        {
            public string Text;
            public bool NeedsAttention;
            /// <summary>The release exists on GitHub with these files (made now, replaced, or already there).</summary>
            public bool Released;
            /// <summary>The release could not be made (as opposed to the author declining to replace one): worth offering "Try again".</summary>
            public bool Failed;
        }

        /// <summary>
        /// A publish that does not go to Steam (the Publish dialog's Steam box is off): stamp the author and identity, make the GitHub release,
        /// then stamp the changelog. Anything that stops the release puts the version back, as a failed Steam upload does.
        /// </summary>
        private async Task<PublishOutcome> PublishToGitHubOnlyAsync(ModInfo mod, ModPublishMetadata metadata, string versionBefore, string versionWritten, bool batch, IStepsHandle batchSteps = null, bool republish = false)
        {
            string contentFolder = mod.ContentRoot ?? mod.Folder;
            try
            {
                LauncherMetaWriter.StampAuthor(mod.Folder, settings.AuthorName, true);
                LauncherMetaWriter.StampUid(mod.Folder);
            }
            catch (Exception ex)
            {
                Logger.LogException("Stamp author and uid in " + mod.Folder, ex);
                RollBackVersion(mod, versionBefore, versionWritten);
                return await StopWithMessageAsync(batch, T("AuthorStampFailed", ("Problem", ex.Message)));
            }
            publishRunning = true;
            PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
            ReviewCarryOver carryOver = ReviewCarryOver.Apply(settings, mod, AllMods.ToList(), republish ? metadata.Version : versionBefore, metadata.Version);
            if (carryOver.SettingsChanged) SaveSettings();
            try
            {
                ReleaseReport report = await ReleaseToGitHubAsync(mod, metadata, contentFolder, mod.WorkshopId, false, batch ? batchSteps : null, republish);
                // A failure is offered again on the spot; only a declined or abandoned release puts the version back.
                bool failureShown = false;
                while (!batch && report.Failed)
                {
                    failureShown = true;
                    if (await Dialogs.ChooseAsync(report.Text, T("PublishTitle"), new[] { T("ReleaseRetry"), T("Close") }) != 0) break;
                    failureShown = false;
                    report = await ReleaseToGitHubAsync(mod, metadata, contentFolder, mod.WorkshopId, false, batch ? batchSteps : null, republish);
                }
                if (!report.Released)
                {
                    RollBackVersion(mod, versionBefore, versionWritten);
                    if (!failureShown && !batch) await Dialogs.ShowMessageAsync(report.Text, T("PublishTitle"));
                    SetStatus(T("PublishFailedStatus"));
                    return PublishOutcome.Failure(report.Text);
                }
                carryOver.PruneOld();
                string text = report.Text;
                bool attention = report.NeedsAttention;
                try { if (!republish) ModChangelog.Stamp(contentFolder, metadata.Version, DateTime.Now); }
                catch (Exception ex)
                {
                    Logger.LogException("Stamp changelog of " + mod.DisplayName, ex);
                    text += "\n\n" + T("PublishChangelogStampFailed", ("Problem", ex.Message));
                    attention = true;
                }
                if (carryOver.Problems.Count > 0)
                {
                    text += "\n\n" + T("PublishCarryOverFailed", ("Problem", string.Join("\n", carryOver.Problems)));
                    attention = true;
                }
                if (batch) return new PublishOutcome { Published = true, NeedsAttention = attention, Text = attention ? text : null };
                if (attention) await Dialogs.ShowMessageAsync(text, T("PublishTitle"));
                else SetStatus(text);
                Refresh();
                return new PublishOutcome { Published = true };
            }
            finally
            {
                publishRunning = false;
                PublishCommand.RaiseCanExecuteChanged(); RepublishCommand?.RaiseCanExecuteChanged();
            }
        }

        private const int ReleaseAttempts = 3;

        /// <summary>
        /// Makes the mod's GitHub release (ReleasePublisher) behind a busy dialog; reports every expected failure in the result instead of throwing.
        /// <paramref name="afterSteam"/> words a failure as "the Steam upload worked, but...".
        /// </summary>
        private async Task<ReleaseReport> ReleaseToGitHubAsync(ModInfo mod, ModPublishMetadata metadata, string contentFolder, string workshopId, bool afterSteam, IStepsHandle steps = null, bool replaceApproved = false)
        {
            string name = mod.DisplayName ?? mod.Id ?? "";
            string FailureText(string problem) => T(afterSteam ? "ReleaseFailedSteamDone" : "ReleaseFailed", ("Problem", problem));
            LauncherMeta meta = LauncherMetaReader.TryRead(mod, out string metaError);
            if (metaError != null || string.IsNullOrWhiteSpace(meta?.releaseRepo)) steps?.Set(1, StepState.Failed);
            if (metaError != null) return new ReleaseReport { Text = FailureText(T("ReleaseLauncherJson", ("Mod", name), ("Problem", metaError))), NeedsAttention = true, Failed = true };
            string repo = (meta?.releaseRepo ?? "").Trim();
            if (repo.Length == 0) return new ReleaseReport { Text = FailureText(T("ReleaseNoRepo", ("Mod", name))), NeedsAttention = true, Failed = true };
            // The folder changed since the Steam upload (its Workshop id was written), so the release gets its own signature.
            string signProblem = SignForPublish(mod, contentFolder, metadata.Version);
            if (signProblem != null)
            {
                steps?.Set(1, StepState.Failed);
                return new ReleaseReport { Text = FailureText(signProblem), NeedsAttention = true, Failed = true };
            }
            string work = Path.Combine(UserDataRoot.GetCache(), "Releases");
            try
            {
                SetStatus(T("ReleaseRunning"));
                // gh runs off the UI thread; the question about replacing a release is put to the player on it.
                Func<string, IList<string>, bool> confirmReplace = (tag, differences) =>
                {
                    if (replaceApproved) return true; // already agreed to in the publish's overwrite question, or on an earlier attempt
                    string list = string.Join("\n", differences.Take(12)) + (differences.Count > 12 ? "\n..." : "");
                    replaceApproved = global::Avalonia.Threading.Dispatcher.UIThread
                        .InvokeAsync(() => Dialogs.ConfirmAsync(T("ReleaseReplaceConfirm", ("Tag", tag), ("Differences", list)), "DW2 Mod Launcher", T("Yes"), T("No")))
                        .GetAwaiter().GetResult();
                    return replaceApproved;
                };
                ReleaseResult result;
                // After a Steam upload the steps box (its second line) is already open; on its own the release gets a busy box.
                IDisposable busy = steps == null ? Dialogs.ShowBusy(T("ReleaseRunning"), T("PublishTitle"), T("Cancel"), TimeSpan.FromMinutes(10), new CancellationTokenSource()) : null;
                steps?.Set(1, StepState.Running);
                try
                {
                    // GitHub answers with a passing error now and then (HTTP 500, a dropped connection): those are tried again before they count.
                    for (int attempt = 1; ; attempt++)
                    {
                        try
                        {
                            result = await Task.Run(() => ReleasePublisher.Publish(new GitHubReleaseHost(), repo, contentFolder, work, metadata, meta, workshopId, DateTime.UtcNow, confirmReplace));
                            break;
                        }
                        catch (ReleaseHostException ex) when (attempt < ReleaseAttempts && GitHubReleaseHost.IsTransient(ex.Message))
                        {
                            Logger.LogException("GitHub release of " + name + ", attempt " + attempt, ex);
                            SetStatus(T("ReleaseRetrying", ("Attempt", attempt + 1), ("Total", ReleaseAttempts)));
                            await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
                        }
                    }
                }
                finally { busy?.Dispose(); }
                steps?.Set(1, result.Outcome == ReleaseOutcome.Declined ? StepState.Failed : StepState.Done);
                string key = result.Outcome == ReleaseOutcome.Created ? "ReleaseCreated"
                    : result.Outcome == ReleaseOutcome.Replaced ? "ReleaseReplaced"
                    : result.Outcome == ReleaseOutcome.AlreadyCurrent ? "ReleaseAlreadyCurrent" : "ReleaseDeclined";
                string text = T(key, ("Tag", result.Tag), ("Repo", result.Repo));
                if (result.Warnings.Count > 0) text += "\n\n" + string.Join("\n", result.Warnings);
                if (result.Outcome != ReleaseOutcome.Declined)
                {
                    // the folder now matches what GitHub holds: the second dot beside the mod's name turns green
                    try
                    {
                        PublishedState.RecordGitHub(meta.uid, contentFolder, metadata.Version);
                        FreshenPublishState(mod);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                    {
                        Logger.LogException("Record GitHub release of " + name, ex);
                        text += "\n\n" + T("PublishStateRecordFailed", ("Problem", ex.Message));
                    }
                }
                return new ReleaseReport { Text = text, NeedsAttention = result.Warnings.Count > 0 || result.Outcome == ReleaseOutcome.Declined, Released = result.Outcome != ReleaseOutcome.Declined };
            }
            catch (Exception ex) when (ex is ReleaseHostException || ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("GitHub release of " + name, ex);
                steps?.Set(1, StepState.Failed);
                return new ReleaseReport { Text = FailureText(ex.Message), NeedsAttention = true, Failed = true };
            }
        }

        /// <summary>
        /// Signs the mod's folder as it is now when the author turned signing on (docs/plans/mod-signing.md), just before something is sent: the Steam upload
        /// and the GitHub release each see the folder at their own moment, so each gets its own signature (a valid one already there is kept). Returns null
        /// when publishing may go on, or the sentence saying why it must stop: signing on with no usable key, signing off while the folder carries a
        /// signature (it would ship stale or under someone else's name), or a mod that cannot be signed.
        /// </summary>
        private string SignForPublish(ModInfo mod, string contentFolder, string version)
        {
            string signatureFile = Path.Combine(contentFolder, ModSignature.FileName);
            if (!settings.SignMods)
                return File.Exists(signatureFile) ? T("SigningOffButSigned", ("File", ModSignature.FileName)) : null;
            AuthorKey key;
            try { key = AuthorKeyStore.Load(UserDataRoot.Get()); }
            catch (InvalidDataException ex)
            {
                Logger.LogException("Load author key", ex);
                return T("SigningKeyBroken", ("Problem", ex.Message));
            }
            if (key == null) return T("SigningNoKey");
            LauncherMeta meta = LauncherMetaReader.TryRead(mod, out string metaError);
            if (metaError != null) return T("ReleaseLauncherJson", ("Mod", mod.DisplayName ?? mod.Id ?? ""), ("Problem", metaError));
            try
            {
                ModSignature.EnsureSigned(contentFolder, key, meta?.uid, meta?.author, version, DateTime.UtcNow);
                return null;
            }
            catch (Exception ex) when (ex is InvalidDataException || ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogException("Sign " + mod.DisplayName, ex);
                return T("SigningFailed", ("Mod", mod.DisplayName ?? mod.Id ?? ""), ("Problem", ex.Message));
            }
        }

        /// <summary>
        /// Puts mod.json's version back after a publish that didn't happen. Only if the file still holds the value this
        /// publish wrote, so a version the author edited by hand in the meantime is never overwritten.
        /// </summary>
        private static void RollBackVersion(ModInfo mod, string before, string written)
        {
            if (string.Equals(before, written, StringComparison.Ordinal)) return;
            try
            {
                if (ModPublishMetadataEditor.Read(mod.ModJsonPath).Version == written)
                    ModPublishMetadataEditor.WriteVersion(mod.ModJsonPath, before ?? "");
            }
            catch (Exception ex) { Logger.LogException("Roll back mod.json version", ex); }
        }

        // ---- Launcher self-update

        private string UpdateWorkDir { get { return Path.Combine(appRoot, "Updates"); } }

        /// <summary>Drags a mod list column to a new place (<paramref name="index"/> columns before it, not counting itself) and remembers the order.</summary>
        public void MoveColumn(string id, int index)
        {
            List<string> order = ModListColumns.Move(Views.ModColumnLayout.Order, id, index);
            settings.ModListColumnOrder = order;
            Views.ModColumnLayout.Set(order);
            SaveSettings();
        }

        /// <summary>The details pane's share of the list-and-details width (0 to 1), or null for the default split.</summary>
        public double? DetailsFraction { get { return settings.DetailsFraction; } }

        /// <summary>Whether the details pane was hidden when the launcher last closed. Independent of <see cref="DetailsFraction"/>.</summary>
        public bool DetailsCollapsed { get { return settings.DetailsCollapsed; } }

        public void SetDetailsFraction(double fraction)
        {
            if (settings.DetailsFraction == fraction) return;
            settings.DetailsFraction = fraction;
            SaveSettings();
        }

        public void SetDetailsCollapsed(bool collapsed)
        {
            if (settings.DetailsCollapsed == collapsed) return;
            settings.DetailsCollapsed = collapsed;
            SaveSettings();
        }

        /// <summary>The settings box choosing whether the in-game widget follows the translation mod (true) or the launcher's language.</summary>
        public bool WidgetLanguageFromMods
        {
            get { return settings.WidgetLanguageFromMods; }
            set
            {
                if (settings.WidgetLanguageFromMods == value) return;
                settings.WidgetLanguageFromMods = value;
                SaveSettings();
                Raise();
            }
        }

        /// <summary>The About box's "Check for updates at startup" box.</summary>
        public bool CheckForLauncherUpdates
        {
            get { return settings.CheckForLauncherUpdates; }
            set
            {
                if (settings.CheckForLauncherUpdates == value) return;
                settings.CheckForLauncherUpdates = value;
                SaveSettings();
                Raise();
            }
        }

        /// <summary>The About box's "Include my latest save in the bug report" box.</summary>
        public bool BugReportIncludesSave
        {
            get { return settings.BugReportIncludesSave; }
            set
            {
                if (settings.BugReportIncludesSave == value) return;
                settings.BugReportIncludesSave = value;
                SaveSettings();
                Raise();
            }
        }

        /// <summary>Removes the work folder of an earlier update (its helper copy was still running when the new launcher started).</summary>
        public void CleanUpFinishedUpdate()
        {
            Task.Run(async delegate
            {
                await Task.Delay(TimeSpan.FromSeconds(5));
                // An update the player started in the meantime is downloading into this very folder; wait for it to finish or be declined.
                while (launcherUpdateRunning) await Task.Delay(TimeSpan.FromSeconds(5));
                LauncherUpdater.CleanUp(UpdateWorkDir);
            });
        }

        /// <summary>Looks for a newer launcher release on GitHub and, if the user agrees, downloads it and restarts into it.</summary>
        public async Task CheckForLauncherUpdateAsync(bool manual)
        {
            if (launcherUpdateRunning) return;
            if (!manual && (!settings.CheckForLauncherUpdates || !LauncherUpdater.CanSelfUpdate)) return;
            launcherUpdateRunning = true;
            try
            {
                if (manual && !LauncherUpdater.CanSelfUpdate)
                {
                    await Dialogs.ShowMessageAsync(T("LauncherUpdateNotSupported", ("Url", AppVersion.ReleasesUrl)), T("LauncherUpdateTitle"));
                    return;
                }
                LauncherRelease release;
                try { release = await UpdateChecker.FindNewerAsync(AppVersion.Current, CancellationToken.None); }
                catch (Exception ex)
                {
                    Logger.LogException("Launcher update check", ex);
                    if (manual) await Dialogs.ShowMessageAsync(T("LauncherUpdateCheckFailed", ("Problem", ex.Message)), T("LauncherUpdateTitle"));
                    return;
                }
                if (release == null)
                {
                    if (manual) await Dialogs.ShowMessageAsync(T("LauncherUpdateUpToDate", ("Version", AppVersion.Display)), T("LauncherUpdateTitle"));
                    return;
                }
                if (!manual && string.Equals(settings.SkippedLauncherVersion, release.Version, StringComparison.Ordinal)) return;

                string notes = release.Notes.Trim();
                if (notes.Length > 700) notes = notes.Substring(0, 700).TrimEnd() + "...";
                string message = T("LauncherUpdateAvailable", ("Version", release.Version), ("Current", AppVersion.Display)) + (notes.Length > 0 ? "\n\n" + notes : "");
                int choice = await Dialogs.ChooseAsync(message, T("LauncherUpdateTitle"), new[] { T("LauncherUpdateNow"), T("LauncherUpdateSkip"), T("LauncherUpdateLater") });
                if (choice == 1)
                {
                    settings.SkippedLauncherVersion = release.Version;
                    SaveSettings();
                }
                if (choice != 0) return;
                await InstallLauncherUpdateAsync(release);
            }
            finally { launcherUpdateRunning = false; }
        }

        private async Task InstallLauncherUpdateAsync(LauncherRelease release)
        {
            CancellationTokenSource cancel = new CancellationTokenSource();
            string staged;
            using (IProgressHandle box = Dialogs.ShowProgress(T("LauncherUpdateDownloading", ("Version", release.Version)), T("LauncherUpdateTitle"), T("Cancel"), cancel))
            {
                // Progress<T> built here posts back to the UI thread, which is where the box must be touched.
                Progress<UpdateProgress> progress = new Progress<UpdateProgress>(delegate (UpdateProgress p)
                {
                    if (p.Extracting) box.Report(null, T("LauncherUpdateExtracting"));
                    else if (p.Total > 0) box.Report((double)p.Done / p.Total, ByteSize.Format(p.Done) + " / " + ByteSize.Format(p.Total));
                    else box.Report(null, ByteSize.Format(p.Done));
                });
                try { staged = await LauncherUpdater.DownloadAndStageAsync(release, UpdateWorkDir, progress, cancel.Token); }
                catch (OperationCanceledException)
                {
                    SetStatus(T("LauncherUpdateCancelled"));
                    return;
                }
                catch (Exception ex)
                {
                    Logger.LogException("Launcher update download", ex);
                    box.Dispose();
                    await Dialogs.ShowMessageAsync(T("LauncherUpdateFailed", ("Problem", ex.Message)), T("LauncherUpdateTitle"));
                    return;
                }
            }

            // Last chance to back out: the helper starts waiting for this process to exit.
            if (!await Settings.ConfirmSaveForExitAsync())
            {
                LauncherUpdater.CleanUp(UpdateWorkDir);
                return;
            }
            try { LauncherUpdater.StartInstall(staged, UpdateWorkDir); }
            catch (Exception ex)
            {
                Logger.LogException("Launcher update start", ex);
                await Dialogs.ShowMessageAsync(T("LauncherUpdateFailed", ("Problem", ex.Message)), T("LauncherUpdateTitle"));
                return;
            }
            Dialogs.RequestExit();
        }

        // ---- Workshop updates

        public async Task BeginWorkshopUpdateCheck(bool manual)
        {
            if (updateCheckRunning || workshopMods.Count == 0) return;
            updateCheckRunning = true;
            CheckUpdatesCommand.RaiseCanExecuteChanged();
            SetStatus(T("CheckingSteamWorkshopUpdates"));
            try
            {
                string root = settings.EffectiveWorkshopRoot;
                List<ModInfo> snapshot = workshopMods.ToList();
                WorkshopUpdateCheckResult result = await Task.Run(() => WorkshopUpdateService.Check(root, snapshot));
                int updates = WorkshopUpdateService.Apply(result, workshopMods);
                await NameWorkshopAuthorsAsync(snapshot);
                settings.LastWorkshopUpdateCheckUtc = DateTime.UtcNow.ToString("o");
                SaveSettings();
                RefreshRowStates();
                if (!string.IsNullOrWhiteSpace(result.Error)) SetStatus(T("WorkshopCheckSteamFailed", ("Problem", result.Error)));
                else if (updates > 0)
                {
                    SetStatus(T("WorkshopUpdatesAvailableStatus", ("Count", updates)));
                    if (manual && await Dialogs.ConfirmAsync(T("BackupBeforeUpdatePrompt"), T("PreUpdateBackup"), T("Yes"), T("No")))
                        await BackupAsync(workshopMods.Where(m => m.UpdateState == "update").ToList());
                }
                else SetStatus(T("SteamWorkshopNoUpdatesFound"));
            }
            catch (Exception ex)
            {
                Logger.LogException("Workshop update check", ex);
                SetStatus(T("WorkshopCheckFailed"));
            }
            finally
            {
                updateCheckRunning = false;
                CheckUpdatesCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>Gives the Workshop mods that state no author the Steam handle of their creator (cached in the settings), then grades the code overlaps again, since "same author" may now hold.</summary>
        private async Task NameWorkshopAuthorsAsync(List<ModInfo> mods)
        {
            if (settings.SteamNames == null) settings.SteamNames = new Dictionary<string, string>();
            Dictionary<string, string> names = settings.SteamNames;
            List<string> failures = await Task.Run(() => SteamAuthors.Resolve(mods, names));
            foreach (string failure in failures) Logger.Log("Name Workshop authors", failure);
            SteamAuthors.Apply(workshopMods, names);
            AnalyzeHooks();
        }

        // ---- Catalog updates (what Steam does for subscriptions, for mods installed from the catalog)

        private bool catalogCheckRunning;

        /// <summary>The launcher just installed or updated this catalog mod: remember that it came from the catalog, and when.</summary>
        public void NoteCatalogInstall(CatalogEntry entry, string folder)
        {
            settings.CatalogInstalls ??= new Dictionary<string, CatalogInstallRecord>();
            if (CatalogInstalls.RecordInstall(settings.CatalogInstalls, entry.Uid, folder, entry.Version, DateTime.UtcNow)) SaveSettings();
        }

        /// <summary>A local mod by someone else whose uid the catalog lists is the catalog's, even if it was installed before records were kept: record it (install time unknown).</summary>
        private void NoteRecognizedCatalogMods(CatalogIndex index)
        {
            settings.CatalogInstalls ??= new Dictionary<string, CatalogInstallRecord>();
            bool changed = false;
            foreach (CatalogEntry entry in index.Entries)
            {
                CatalogStatus status = CatalogStatusFinder.Find(entry, managedMods);
                if (status.Installed == null || status.Installed.IsWorkshop || CatalogAutoUpdate.IsOwn(status.Installed, settings.AuthorName)) continue;
                if (string.IsNullOrWhiteSpace(status.Installed.Uid)) continue;
                changed |= CatalogInstalls.RecordRecognized(settings.CatalogInstalls, status.Installed);
            }
            if (changed) { SaveSettings(); RefreshRowStates(); }
        }
        private DispatcherTimer catalogRecheckTimer;
        /// <summary>How often a launcher left open looks in the catalog again (the startup check is the first; see <see cref="BeginCatalogUpdateCheckAsync"/>).</summary>
        private static readonly TimeSpan CatalogRecheckEvery = TimeSpan.FromHours(1);

        private void StartCatalogRecheck()
        {
            if (catalogRecheckTimer != null) return;
            catalogRecheckTimer = new DispatcherTimer { Interval = CatalogRecheckEvery };
            catalogRecheckTimer.Tick += async (sender, e) =>
            {
                // never while the game runs: the check is put off and made as soon as the game has closed (RefreshAfterGame)
                bool gameRunning = gameState != GameState.Idle || await Task.Run(() => GameProcess.IsRunning(settings.GameRoot));
                if (gameRunning) { catalogRecheckPending = true; return; }
                await BeginCatalogUpdateCheckAsync();
            };
            catalogRecheckTimer.Start();
        }

        // the hourly check came due while the game was running
        private bool catalogRecheckPending;
        /// <summary>Mod folder to the catalog version waiting for it; reapplied to the mods after every scan (a scan makes new <see cref="ModInfo"/> objects).</summary>
        private readonly Dictionary<string, string> catalogUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Looks in the catalog for newer releases of the local mods someone else made, marks those mods, and (when the player has chosen automatic updates and the game is
        /// not running) installs them. Needs the catalog switched on and at least one such mod, so a player who downloaded nothing never causes a request.
        /// A mod's missing required mods are not fetched here; only Browse offers those.
        /// </summary>
        public async Task BeginCatalogUpdateCheckAsync()
        {
            if (catalogCheckRunning || !settings.CatalogEnabled) return;
            string modsRoot = settings.ManagedModsRoot;
            if (string.IsNullOrWhiteSpace(modsRoot) || !CatalogAutoUpdate.HasCandidates(managedMods, settings.AuthorName)) return;
            catalogCheckRunning = true;
            try
            {
                string url = CatalogClient.ResolveUrl(settings.CatalogUrl);
                CatalogLoad load;
                try { load = await CatalogClient.LoadAsync(url, Path.Combine(UserDataRoot.GetCache(), "Catalog"), CancellationToken.None); }
                catch (Exception ex)
                {
                    Logger.LogException("Check the mod catalog for updates " + url, ex);
                    SetStatus(T("CatalogCheckFailed", ("Problem", ex.Message)));
                    return;
                }
                NoteRecognizedCatalogMods(load.Index);
                List<CatalogPendingUpdate> pending = CatalogAutoUpdate.Find(load.Index, managedMods, modsRoot, settings.AuthorName, AppVersion.Current);
                catalogUpdates.Clear();
                foreach (CatalogPendingUpdate p in pending)
                {
                    catalogUpdates[p.Installed.Folder] = p.Entry.Version;
                    p.Installed.CatalogUpdateVersion = p.Entry.Version;
                }
                RefreshRowStates();
                if (pending.Count == 0) return;
                if (!settings.CatalogAutoUpdate) { SetStatus(T("CatalogUpdatesAvailableStatus", ("Count", pending.Count))); return; }
                if (GameProcess.IsRunning(settings.GameRoot)) { SetStatus(T("CatalogUpdatesWaitForGame", ("Count", pending.Count))); return; }

                string work = Path.Combine(UserDataRoot.GetCache(), "Catalog", "Downloads");
                int updated = 0;
                int needTrust = 0;
                foreach (CatalogPendingUpdate p in pending)
                {
                    // New code from an author the player never said they trust is never installed unasked; Browse asks.
                    FollowKeySuccession(p.Entry.Signer?.KeyId, p.Entry.Signer?.Successions);
                    if (CatalogTrust.MustAsk(settings.TrustedCatalogMods, p.Entry)) { needTrust++; continue; }
                    string zip = null;
                    try
                    {
                        SetStatus(T("CatalogUpdatingStatus", ("Mod", p.Entry.Name), ("Version", p.Entry.Version)));
                        zip = await CatalogInstaller.DownloadAsync(p.Entry, AppVersion.Current, work, null, CancellationToken.None);
                        string stage = Path.Combine(work, "stage");
                        string folder = await Task.Run(() => CatalogInstaller.Install(zip, p.Entry.Name, modsRoot, p.Installed.Folder, stage, p.Entry));
                        LauncherMetaWriter.StampAuthor(folder, p.Entry.Author, false);
                        NoteCatalogInstall(p.Entry, folder);
                        catalogUpdates.Remove(p.Installed.Folder);
                        updated++;
                    }
                    catch (Exception ex)
                    {
                        Logger.LogException("Update catalog mod " + p.Entry.Id, ex);
                        AddProblem(T("CatalogInstallFailed", ("Mod", p.Entry.Name), ("Problem", ex.Message)));
                    }
                    finally
                    {
                        if (zip != null && File.Exists(zip)) File.Delete(zip);
                    }
                }
                Refresh();
                if (updated > 0) SetStatus(T("CatalogAutoUpdatedStatus", ("Count", updated)));
                else if (needTrust > 0) SetStatus(T("CatalogUpdatesNeedTrust", ("Count", needTrust)));
            }
            finally { catalogCheckRunning = false; }
        }

        private async Task BackupAsync(List<ModInfo> mods)
        {
            string root = Path.Combine(appRoot, "WorkshopBackups", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            try
            {
                int count = await Task.Run(() => WorkshopUpdateService.Backup(root, mods));
                await Dialogs.ShowMessageAsync(T("WorkshopBackupsSaved", ("Count", count), ("Folder", root)), "DW2 Mod Launcher");
            }
            catch (Exception ex)
            {
                Logger.LogException("Workshop backup", ex);
                await Dialogs.ShowMessageAsync(ex.Message, "DW2 Mod Launcher");
            }
        }

        private void UpdateStatus()
        {
            int updates = workshopMods.Count(m => m.UpdateState == "update") + managedMods.Count(m => m.CatalogUpdateVersion != null);
            int selected = AllMods.Count(IsSelected);
            string conflictText = collisions.Count == 0 ? T("NoConflictsStatus") : T("ConflictFiles", ("Count", collisions.Count));
            string updateText = updates == 0 ? T("NoUpdatesUnchecked") : T("Updates", ("Count", updates));
            if (modOrder.ReadFailed) updateText = T("ModsJsonERROR");
            else if (!modOrder.FileFound) updateText = T("ModsJsonMissing");
            SetStatus(T("DW2ModsWorkshopEnabled", ("Local", managedMods.Count), ("Workshop", workshopMods.Count), ("Enabled", selected), ("Conflicts", conflictText), ("Updates", updateText)));
        }

        public List<ModInfo> OrderedEnabledMods()
        {
            return GameLauncher.OrderedEnabled(AllMods, modOrder, settings);
        }

        private async Task PlayAsync()
        {
            Settings.CommitToSettings();
            Analyze();
            RefreshRowStates();
            // dw2modlauncher.json dependency rules decide the load order: put the enabled mods in an order that meets them (and mods.json with it)
            ModLibrary.DependencyOrderResult dependencyOrder = ModLibrary.ApplyDependencyOrder(OrderedEnabledMods(), settings, modOrder, key => T(key));
            if (dependencyOrder.Written)
            {
                Logger.Log("Load order", "Moved to meet dependency rules: " + string.Join("; ", dependencyOrder.Moves));
                RebuildRows();
            }
            List<ModInfo> enabled = AllMods.Where(IsSelected).ToList();
            List<string> diagnostics;
            try
            {
                diagnostics = LaunchDiagnostics.Build(enabled, AllMods, modOrder, GameLauncher.LoaderDllPath(),
                    LoaderManifestBuilder.Build(OrderedEnabledMods(), null, settings.GameRoot).Entries, key => T(key));
                diagnostics.AddRange(dependencyOrder.Problems.Select(p => "⚠ " + p));
                WidgetLanguage.Choose(OrderedEnabledMods(), settings, out string unknownLanguage);
                if (unknownLanguage != null) diagnostics.Add("⚠ " + T("LaunchWidgetLanguageUnknown", ("Language", unknownLanguage)));
            }
            catch (Exception ex)
            {
                Logger.LogException("Pre-launch check", ex);
                await Dialogs.ShowMessageAsync(ex is PathTokenException ? LaunchPathProblemText((PathTokenException)ex) : T("LaunchSettingsUnreadable", ("Problem", ex.Message)), "DW2 Mod Launcher");
                return;
            }
            if (diagnostics.Count > 0 && !await Dialogs.ConfirmAsync(
                T("LaunchDiagnosticsQuestion", ("Issues", string.Join("\n", diagnostics.Take(30)))),
                T("PreLaunchDiagnostics"), T("Yes"), T("No"))) return;
            Dictionary<string, List<ModInfo>> pendingCollisions = ConflictAcknowledgement.Pending(collisions, settings.AcknowledgedFileConflicts);
            if (pendingCollisions.Count > 0)
            {
                int answer = await Dialogs.ChooseAsync(LaunchDiagnostics.BuildConflictWarning(pendingCollisions, key => T(key)), T("ModConflictWarning"),
                    new[] { T("Yes"), T("ConflictLaunchRemember"), T("No") });
                if (answer < 0 || answer > 1) return;
                if (answer == 1)
                {
                    if (settings.AcknowledgedFileConflicts == null) settings.AcknowledgedFileConflicts = new List<string>();
                    ConflictAcknowledgement.Acknowledge(pendingCollisions, settings.AcknowledgedFileConflicts);
                    SaveSettings();
                }
            }
            if (GameProcess.IsRunning(settings.GameRoot)) { SetGameState(GameState.Running); return; }
            if (!GameLauncher.CanStart(SteamEnabled))
            {
                await Dialogs.ShowMessageAsync(T("LinuxPlayNeedsSteam"), "DW2 Mod Launcher");
                return;
            }
            if (!GameFolder.IsGameRoot(settings.GameRoot))
            {
                await Dialogs.ShowMessageAsync(T("GameExeNotFound"), "DW2 Mod Launcher");
                return;
            }
            if (!await Settings.ConfirmSaveForLaunchAsync()) return;
            if (settings.ClearCrashIndication)
            {
                try
                {
                    if (CrashMarker.Clear(settings.GameRoot)) Logger.Log("Launch game", "Cleared the crash marker " + CrashMarker.PathFor(settings.GameRoot));
                }
                catch (Exception ex)
                {
                    Logger.LogException("Clear crash marker", ex);
                    await Dialogs.ShowMessageAsync(T("ClearCrashIndicationFailed", ("Problem", ex.Message)), "DW2 Mod Launcher");
                }
            }
            try
            {
                foreach (string line in ModChannels.Describe(OrderedEnabledMods())) Logger.Log("Channel data", line);
                string inGameLanguage = WidgetLanguage.Choose(OrderedEnabledMods(), settings, out _);
                LoaderManifest launchManifest = GameLauncher.WriteLoaderManifest(OrderedEnabledMods(), settings.LogDirectory,
                    WidgetLanguage.Strings(inGameLanguage), inGameLanguage, settings.GameRoot, gameMonitor: settings.GameMonitor, gameVideoCard: settings.GameVideoCard);
                Process.Start(GameLauncher.BuildStartInfo(settings.GameRoot, GameLauncher.BuildArguments(LaunchMode, launchManifest.Fonts.LastOrDefault()?.Name, skipSplash: settings.SkipSplash, graphics: settings.Graphics)));
                SetStatus(dependencyOrder.Written ? T("DistantWorlds2LaunchedAdjusted", ("Moves", string.Join(T("ListSeparator"), dependencyOrder.Moves))) : T("DistantWorlds2Launched"));
                launchStartedUtc = DateTime.UtcNow;
                SetGameState(GameState.Launching);
            }
            catch (Exception ex)
            {
                Logger.LogException("Launch game", ex);
                await Dialogs.ShowMessageAsync(ex is PathTokenException ? LaunchPathProblemText((PathTokenException)ex) : ex.Message, "DW2 Mod Launcher");
            }
        }

        /// <summary>Whether this version of a published mod already went out: its last publish's record holds it, or its changelog section is stamped.</summary>
        private static bool VersionAlreadyPublished(ModInfo mod, string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return false;
            if (ModChangelog.IsStamped(mod.ContentRoot ?? mod.Folder, version)) return true;
            try { return PublishedState.VersionWentOut(ModDetails.WorkshopId(mod), version); }
            catch (Exception ex)
            {
                Logger.LogException("Read the recorded version", ex);
                return false;
            }
        }

        /// <summary>The launch-stopped message for a mod setting whose %FOLDER% name cannot be resolved, in the launcher's language.</summary>
        private string LaunchPathProblemText(PathTokenException ex)
        {
            return T("LaunchPathTokenProblem", ("Mod", ex.Mod), ("Setting", ex.Setting), ("Value", ex.Text), ("Problem", T("PathProblem" + ex.Problem.Problem, ("Token", ex.Problem.Detail), ("Known", PathTokens.KnownList))));
        }
    }
}
