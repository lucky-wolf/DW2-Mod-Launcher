using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using DW2ModLauncher.Core;
using DW2ModLauncher.Core.Diagnostics;
using DW2ModLauncher.Core.Services.Updates;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services;
using DW2ModLauncher.Core.Services.Catalog;
using DW2ModLauncher.Core.Services.Publishing;
using DW2ModLauncher.Core.Services.Signing;
using DW2ModLauncher.Avalonia.Views;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    /// <summary>One line of the Browse window: a catalog entry and how it stands against what is installed.</summary>
    public class CatalogRowViewModel : ViewModelBase
    {
        private readonly string previewFolder;
        private Bitmap thumbnail;
        private bool thumbnailRequested;

        private string progressText = "";

        public CatalogRowViewModel(CatalogEntry entry, CatalogStatus status, Func<string, (string Name, object Value)[], string> text, string previewFolder, long? subscribers, Func<CatalogRowViewModel, Task> install)
        {
            this.previewFolder = previewFolder;
            Entry = entry;
            Status = status;
            // Download for a mod that is not installed, Update for an older local copy, nothing otherwise (current, or kept up to date by Steam).
            ActionText = status.State == CatalogInstallState.NotInstalled ? text("CatalogDownload", new (string, object)[0])
                : status.State == CatalogInstallState.UpdateAvailable ? text("CatalogUpdate", new (string, object)[] { ("Version", entry.Version) })
                : "";
            ActionTooltip = status.State == CatalogInstallState.NotInstalled ? text("CatalogDownloadTooltip", new (string, object)[0])
                : status.State == CatalogInstallState.UpdateAvailable ? text("CatalogUpdateTooltip", new (string, object)[0])
                : "";
            InstallCommand = new RelayCommand(() => install(this), () => HasAction);
            KindText = string.Join(text("ListSeparator", new (string, object)[0]), entry.Kinds.Select(k => text("CatalogKind_" + k, new (string, object)[0])));
            StateText = status.State switch
            {
                CatalogInstallState.UpToDate => text("CatalogStateUpToDate", new (string, object)[0]),
                CatalogInstallState.UpdateAvailable => text("CatalogStateUpdate", new (string, object)[] { ("Installed", status.Installed.Version) }),
                CatalogInstallState.FromSteam => text("CatalogStateFromSteam", new (string, object)[0]),
                _ => ""
            };
            SizeText = text("CatalogSizeLabel", new (string, object)[] { ("Size", FormatSize(entry.Size)) });
            // Steam's subscriber count when the launcher could ask Steam, else the catalog's downloads of its most downloaded release (the total counts every update again). Neither known is shown as nothing, never as 0.
            PopularityText = subscribers != null ? text("CatalogSubscribersLabel", new (string, object)[] { ("Count", subscribers.Value.ToString("N0", CultureInfo.CurrentCulture)) })
                : entry.PeakDownloads != null ? text("CatalogDownloadsLabel", new (string, object)[] { ("Count", entry.PeakDownloads.Value.ToString("N0", CultureInfo.CurrentCulture)) })
                : "";
            PublishedText = text("CatalogPublishedLabel", new (string, object)[] { ("Date", entry.PublishedUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture)) });
            TagsText = entry.Tags.Count == 0 ? "" : text("CatalogTagsLabel", new (string, object)[] { ("Tags", string.Join(text("ListSeparator", new (string, object)[0]), entry.Tags)) });
            AuthorText = entry.Author == null ? "" : text("CatalogAuthorLabel", new (string, object)[] { ("Author", entry.Author) });
        }

        public CatalogEntry Entry { get; }
        public CatalogStatus Status { get; }
        public string Name { get { return Entry.Name; } }
        public string Version { get { return Entry.Version; } }
        public string Description { get { return Entry.ShortDescription ?? ""; } }
        public string KindText { get; }
        public string StateText { get; }
        public string SizeText { get; }
        public string PopularityText { get; }
        public string PublishedText { get; }
        public string AuthorText { get; }
        public string TagsText { get; }
        public bool HasTags { get { return TagsText.Length > 0; } }
        public bool HasAuthor { get { return AuthorText.Length > 0; } }
        public bool HasState { get { return StateText.Length > 0; } }
        public bool HasPopularity { get { return PopularityText.Length > 0; } }
        public bool HasRelease { get { return Entry.ReleaseUrl != null; } }
        public string ActionText { get; }
        public string ActionTooltip { get; }
        public bool HasAction { get { return ActionText.Length > 0; } }
        public RelayCommand InstallCommand { get; }
        /// <summary>What an install in progress is doing ("Downloading... 40%"); empty otherwise.</summary>
        public string ProgressText { get { return progressText; } set { if (Set(ref progressText, value)) Raise(nameof(HasProgress)); } }
        public bool HasProgress { get { return progressText.Length > 0; } }

        /// <summary>The release's preview image, downloaded (once, then cached) the first time the row is shown. Null while loading, and when the release has none or it could not be fetched (logged); no other image is substituted.</summary>
        public Bitmap Thumbnail
        {
            get
            {
                if (!thumbnailRequested)
                {
                    thumbnailRequested = true;
                    var _ = LoadThumbnailAsync();
                }
                return thumbnail;
            }
        }

        private async Task LoadThumbnailAsync()
        {
            string url = Entry.PreviewUrl;
            if (url == null) return;
            try
            {
                string path = await CatalogPreviewCache.GetAsync(url, previewFolder, CancellationToken.None);
                thumbnail = ImageLoader.Load(path, 480);
                Raise(nameof(Thumbnail));
            }
            catch (Exception ex)
            {
                Logger.LogException("Load catalog preview " + url, ex);
            }
        }

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024 * 1024) return Math.Max(1, (bytes + 1023) / 1024).ToString("N0", CultureInfo.CurrentCulture) + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("N1", CultureInfo.CurrentCulture) + " MB";
        }
    }

    /// <summary>A choice in one of the Browse window's drop-downs.</summary>
    public class CatalogChoice
    {
        public string Text { get; set; }
        /// <summary>A catalog kind for the kind filter (null = all), or the <see cref="CatalogSort"/> for the sort.</summary>
        public object Value { get; set; }
        public override string ToString() { return Text; }
    }

    /// <summary>The Browse window: fetches the catalog once when opened, then filters and sorts the entries it holds. Read-only for now.</summary>
    public class CatalogViewModel : ViewModelBase
    {
        private readonly MainViewModel main;
        private CatalogIndex index;
        private string filterText = "";
        private CatalogChoice kind;
        private CatalogChoice sort;
        private CatalogChoice tag;
        private List<CatalogChoice> sortChoices;
        private readonly CatalogChoice subscribersChoice;
        private readonly CatalogChoice downloadsChoice;
        private bool sortPickedByUser;
        private readonly CatalogSort? savedSort;
        private List<CatalogChoice> tagChoices;
        private CatalogRowViewModel selected;
        private bool loading;
        private string summary = "";
        private string error = "";
        private string notice = "";
        // Steam subscriber counts by Workshop id, filled when Steam answers; empty when it can't be asked.
        private Dictionary<long, long> subscribers = new Dictionary<long, long>();

        public CatalogViewModel(MainViewModel main)
        {
            this.main = main;
            KindChoices = new List<CatalogChoice> { new CatalogChoice { Text = main.T("CatalogKindAll"), Value = null } };
            foreach (string k in new[] { "code", "xml", "translation", "font", "art", "empty" })
                KindChoices.Add(new CatalogChoice { Text = main.T("CatalogKind_" + k), Value = k });
            subscribersChoice = new CatalogChoice { Text = main.T("CatalogSortSubscribers"), Value = CatalogSort.MostSubscribers };
            downloadsChoice = new CatalogChoice { Text = main.T("CatalogSortDownloads"), Value = CatalogSort.MostDownloads };
            // "Most subscribers" is only offered once Steam has answered (see LoadSubscribersAsync); without Steam the catalog can only count downloads.
            sortChoices = new List<CatalogChoice>
            {
                downloadsChoice,
                new CatalogChoice { Text = main.T("CatalogSortRecent"), Value = CatalogSort.RecentlyReleased },
                new CatalogChoice { Text = main.T("CatalogSortName"), Value = CatalogSort.Name }
            };
            tagChoices = new List<CatalogChoice> { new CatalogChoice { Text = main.T("CatalogTagAll"), Value = null } };
            // what the window was left on last time; a tag is offered again once the catalog is loaded (OfferTags keeps it if the catalog still has it)
            LauncherSettings saved = main.LauncherSettings;
            tag = string.IsNullOrEmpty(saved.CatalogTag) ? tagChoices[0] : new CatalogChoice { Text = saved.CatalogTag, Value = saved.CatalogTag };
            kind = KindChoices.FirstOrDefault(c => (string)c.Value == saved.CatalogKind) ?? KindChoices[0];
            filterText = saved.CatalogFilterText ?? "";
            savedSort = Enum.TryParse(saved.CatalogSortName, out CatalogSort savedOrder) ? savedOrder : (CatalogSort?)null;
            sort = sortChoices.FirstOrDefault(c => savedSort.HasValue && (CatalogSort)c.Value == savedSort.Value) ?? sortChoices[0];
            sortPickedByUser = savedSort.HasValue;
            OpenReleaseCommand = new RelayCommand(OpenRelease, () => selected != null && selected.HasRelease);
            ReloadCommand = new RelayCommand(LoadAsync, () => !loading);
        }

        public LocalizedStrings L { get { return main.L; } }
        public string Url { get { return CatalogClient.ResolveUrl(main.LauncherSettings.CatalogUrl); } }
        /// <summary>Set when the list shows the last saved copy because the catalog could not be reached; says when it was saved and why.</summary>
        public string Notice { get { return notice; } private set { if (Set(ref notice, value)) Raise(nameof(HasNotice)); } }
        public bool HasNotice { get { return notice.Length > 0; } }
        public List<CatalogChoice> KindChoices { get; }
        public List<CatalogChoice> SortChoices { get { return sortChoices; } private set { Set(ref sortChoices, value); } }
        /// <summary>"All tags" and then every tag some mod in the loaded catalog has.</summary>
        public List<CatalogChoice> TagChoices { get { return tagChoices; } private set { Set(ref tagChoices, value); } }
        public ObservableCollection<CatalogRowViewModel> Rows { get; } = new ObservableCollection<CatalogRowViewModel>();
        /// <summary>Update the mods installed from the catalog by itself (the launcher's setting; turning it on also installs what is waiting).</summary>
        public bool AutoUpdate
        {
            get { return main.LauncherSettings.CatalogAutoUpdate; }
            set
            {
                if (main.LauncherSettings.CatalogAutoUpdate == value) return;
                main.LauncherSettings.CatalogAutoUpdate = value;
                main.SaveSettings();
                Raise(nameof(AutoUpdate));
                if (value) { var _ = main.BeginCatalogUpdateCheckAsync(); }
            }
        }
        public RelayCommand OpenReleaseCommand { get; }
        public RelayCommand ReloadCommand { get; }

        public string FilterText { get { return filterText; } set { if (Set(ref filterText, value ?? "")) { main.LauncherSettings.CatalogFilterText = filterText; main.SaveSettings(); Rebuild(); } } }
        public CatalogChoice Kind { get { return kind; } set { if (value != null && Set(ref kind, value)) { main.LauncherSettings.CatalogKind = (string)kind.Value; main.SaveSettings(); Rebuild(); } } }
        public CatalogChoice Tag { get { return tag; } set { if (value != null && Set(ref tag, value)) { main.LauncherSettings.CatalogTag = (string)tag.Value; main.SaveSettings(); Rebuild(); } } }
        public CatalogChoice Sort
        {
            get { return sort; }
            set
            {
                // null arrives while the drop-down's list is being replaced; it is not a choice.
                if (value == null) return;
                sortPickedByUser = true;
                if (Set(ref sort, value)) { main.LauncherSettings.CatalogSortName = ((CatalogSort)sort.Value).ToString(); main.SaveSettings(); Rebuild(); }
            }
        }

        public CatalogRowViewModel Selected
        {
            get { return selected; }
            set
            {
                if (!Set(ref selected, value)) return;
                OpenReleaseCommand.RaiseCanExecuteChanged();
            }
        }

        public bool IsLoading { get { return loading; } private set { if (Set(ref loading, value)) ReloadCommand.RaiseCanExecuteChanged(); } }
        /// <summary>How many mods are listed, as the window title.</summary>
        public string Summary { get { return summary; } private set { if (Set(ref summary, value)) Raise(nameof(Title)); } }
        /// <summary>The window's title: the count of mods shown once the catalog is listed, else just the name.</summary>
        public string Title { get { return summary.Length > 0 ? summary : main.T("CatalogTitle"); } }
        /// <summary>Why the catalog could not be shown; empty when it loaded.</summary>
        public string Error { get { return error; } private set { if (Set(ref error, value)) Raise(nameof(HasError)); } }
        public bool HasError { get { return error.Length > 0; } }

        public async Task LoadAsync()
        {
            IsLoading = true;
            Error = "";
            Notice = "";
            try
            {
                CatalogLoad load = await CatalogClient.LoadAsync(Url, System.IO.Path.Combine(UserDataRoot.GetCache(), "Catalog"), CancellationToken.None);
                index = load.Index;
                if (load.FromSavedCopy)
                    Notice = main.T("CatalogSavedCopy", ("Url", Url), ("Date", load.SavedUtc.Value.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)), ("Problem", load.Problem));
            }
            catch (Exception ex)
            {
                // Network, an unreadable file and a bad entry all end up here; the parser's message names the entry and field.
                Logger.LogException("Load mod catalog " + Url, ex);
                index = null;
                Error = main.T("CatalogLoadFailed", ("Url", Url), ("Problem", ex.Message));
            }
            finally { IsLoading = false; }
            OfferTags();
            Rebuild();
            if (index != null && main.SteamEnabled) { var _ = LoadSubscribersAsync(index); }
        }

        /// <summary>
        /// Asks Steam, through the same batched item query the launcher already makes, how many players subscribe to each catalog mod that
        /// has a Workshop item, and offers (and, unless the player already chose an order, uses) the Most subscribers order when it answers.
        /// Without Steam (not running, not logged in, no account) nothing changes: the list stays ordered by the catalog's own download counts.
        /// </summary>
        private async Task LoadSubscribersAsync(CatalogIndex loaded)
        {
            List<long> ids = loaded.Entries.Where(e => e.WorkshopId != null).Select(e => long.Parse(e.WorkshopId, CultureInfo.InvariantCulture)).Distinct().ToList();
            if (ids.Count == 0) return;
            List<SteamItemStatus> items;
            try
            {
                IModPublisher publisher = ModPublisherFactory.Create(uint.Parse(SteamLocator.AppId));
                items = await Task.Run(() => publisher.QueryItems(ids));
            }
            catch (Exception ex)
            {
                Logger.LogException("Ask Steam for catalog subscriber counts", ex);
                return;
            }
            if (index != loaded) return; // the catalog was reloaded meanwhile
            Dictionary<long, long> found = items.Where(i => i.Subscribers.HasValue).ToDictionary(i => i.Id, i => i.Subscribers.Value);
            if (found.Count == 0)
            {
                Logger.Log("Mod catalog", "Steam gave no subscriber counts; showing the catalog's download counts.");
                return;
            }
            subscribers = found;
            // Offer the subscriber sort, and make it the order unless the player already picked one.
            if (!sortPickedByUser || savedSort == CatalogSort.MostSubscribers) sort = subscribersChoice;
            SortChoices = new[] { subscribersChoice }.Concat(sortChoices).ToList();
            Raise(nameof(Sort));
            Rebuild();
        }

        private long? SubscribersOf(CatalogEntry entry)
        {
            return entry.WorkshopId != null && subscribers.TryGetValue(long.Parse(entry.WorkshopId, CultureInfo.InvariantCulture), out long count) ? count : (long?)null;
        }

        // The tag filter lists the tags the catalog has; one that is no longer there (after a reload) goes back to "All tags".
        private void OfferTags()
        {
            string keep = (string)tag.Value;
            List<CatalogChoice> choices = new List<CatalogChoice> { new CatalogChoice { Text = main.T("CatalogTagAll"), Value = null } };
            if (index != null)
                foreach (string name in CatalogBrowse.AllTags(index.Entries))
                    choices.Add(new CatalogChoice { Text = name, Value = name });
            TagChoices = choices;
            main.KnownCatalogTags = choices.Skip(1).Select(c => (string)c.Value).ToList();
            tag = choices.FirstOrDefault(c => (string)c.Value == keep) ?? choices[0];
            Raise(nameof(Tag));
        }

        private void Rebuild()
        {
            string keep = selected?.Entry.Id;
            Rows.Clear();
            if (index == null)
            {
                Summary = "";
                Selected = null;
                return;
            }
            List<ModInfo> installed = main.AllMods.ToList();
            string previewFolder = System.IO.Path.Combine(UserDataRoot.GetCache(), "Catalog", "Previews");
            foreach (CatalogEntry entry in CatalogBrowse.Apply(index.Entries, filterText, (string)kind.Value, (CatalogSort)sort.Value, SubscribersOf, (string)tag.Value))
                Rows.Add(new CatalogRowViewModel(entry, CatalogStatusFinder.Find(entry, installed), (key, args) => main.T(key, args), previewFolder, SubscribersOf(entry), InstallAsync));
            Summary = main.T("CatalogTitleCount", ("Shown", Rows.Count), ("Total", index.Entries.Count));
            Selected = Rows.FirstOrDefault(r => r.Entry.Id == keep);
        }

        private CancellationTokenSource installCancel;
        private TaskCompletionSource<bool> installDone;
        private string installingMod;
        private bool unpacking;

        /// <summary>Whether a download or install started from this window is running.</summary>
        public bool IsInstalling { get { return installCancel != null; } }

        /// <summary>
        /// Asked when the player closes the window. True when it may close: nothing is running, or the player chose to cancel the download and it has stopped.
        /// Unpacking and replacing the installed copy cannot be stopped partway, so then the window stays open and says why.
        /// </summary>
        public async Task<bool> ConfirmCloseAsync()
        {
            if (installCancel == null) return true;
            TaskCompletionSource<bool> done = installDone;
            string mod = installingMod;
            if (unpacking)
            {
                await main.Dialogs.ShowMessageAsync(main.T("CatalogCloseWhileUnpacking", ("Mod", mod)), "DW2 Mod Launcher");
                return false;
            }
            if (!await main.Dialogs.ConfirmAsync(main.T("CatalogCancelDownloadPrompt", ("Mod", mod)), "DW2 Mod Launcher", main.T("CatalogCancelDownload"), main.T("CatalogKeepDownloading"))) return false;
            if (installCancel == null) return true; // it finished while the question was open
            if (unpacking)
            {
                await main.Dialogs.ShowMessageAsync(main.T("CatalogCloseWhileUnpacking", ("Mod", mod)), "DW2 Mod Launcher");
                return false;
            }
            installCancel.Cancel();
            await done.Task;
            return true;
        }

        /// <summary>Download (or update) the row's mod: confirm, download and verify, unpack, replace the installed copy (to the recycle bin), refresh the launcher's list.</summary>
        private async Task InstallAsync(CatalogRowViewModel row)
        {
            CatalogEntry entry = row.Entry;
            string modsRoot = main.LauncherSettings.ManagedModsRoot;
            if (string.IsNullOrWhiteSpace(modsRoot)) { await main.Dialogs.ShowMessageAsync(main.T("CatalogInstallNeedsModsFolder"), "DW2 Mod Launcher"); return; }
            if (GameProcess.IsRunning(main.LauncherSettings.GameRoot)) { await main.Dialogs.ShowMessageAsync(main.T("CatalogGameRunning"), "DW2 Mod Launcher"); return; }

            bool update = row.Status.State == CatalogInstallState.UpdateAvailable;
            string existing = null;
            if (update)
            {
                if (!LocalModManager.CanDelete(row.Status.Installed, modsRoot))
                {
                    await main.Dialogs.ShowMessageAsync(main.T("CatalogInstallFailed", ("Mod", entry.Name), ("Problem", row.Status.Installed.Folder + " is not a mod folder inside " + modsRoot)), "DW2 Mod Launcher");
                    return;
                }
                existing = row.Status.Installed.Folder;
            }
            string size = CatalogRowViewModel.FormatSize(entry.Size);
            string message = update
                ? main.T("CatalogConfirmUpdate", ("Mod", entry.Name), ("Installed", row.Status.Installed.Version), ("Version", entry.Version), ("Size", size), ("Source", entry.DownloadUrl))
                : main.T("CatalogConfirmDownload", ("Mod", entry.Name), ("Version", entry.Version), ("Size", size), ("Source", entry.DownloadUrl));
            if (row.AuthorText.Length > 0) message += "\n\n" + row.AuthorText;

            // Dependencies the player lacks. Required ones the catalog lists are offered (the player decides whether they come along); the rest are only named.
            List<MissingDependency> missing = CatalogDependencies.Missing(entry, index.Entries, main.AllMods.ToList());
            List<CatalogEntry> offered = missing.Where(m => m.Required && m.Entry != null).Select(m => m.Entry).ToList();
            if (offered.Count > 0)
                message += "\n\n" + main.T("CatalogDepsOffered", ("Mods", string.Join("\n", offered.Select(c => "• " + c.Name + " " + c.Version + " (" + CatalogRowViewModel.FormatSize(c.Size) + ")"))));
            List<string> elsewhere = missing.Where(m => m.Required && m.Entry == null).Select(m => ModDependencies.Label(AsLauncherDependency(m.Dependency))).ToList();
            if (elsewhere.Count > 0)
                message += "\n\n" + main.T("CatalogDepsElsewhere", ("Mods", string.Join("\n", elsewhere.Select(n => "• " + n))));
            List<string> optional = missing.Where(m => !m.Required).Select(m => m.Entry?.Name ?? ModDependencies.Label(AsLauncherDependency(m.Dependency))).ToList();
            if (optional.Count > 0)
                message += "\n\n" + main.T("CatalogDepsOptional", ("Mods", string.Join("\n", optional.Select(n => "• " + n))));

            string title = main.T(update ? "CatalogConfirmUpdateTitle" : "CatalogConfirmTitle");
            List<CatalogEntry> companions;
            if (offered.Count > 0)
            {
                // Never forced: download with them, only this mod, or nothing.
                int choice = await main.Dialogs.ChooseAsync(message, title,
                    new[] { main.T(update ? "CatalogUpdateWithRequired" : "CatalogDownloadWithRequired"), main.T(update ? "CatalogUpdateOnly" : "CatalogDownloadOnly"), main.T("Cancel") });
                if (choice != 0 && choice != 1) return;
                companions = choice == 0 ? offered : new List<CatalogEntry>();
            }
            else
            {
                if (!await main.Dialogs.ConfirmAsync(message, title, main.T(update ? "CatalogUpdate" : "CatalogDownload", ("Version", entry.Version)), main.T("Cancel"))) return;
                companions = new List<CatalogEntry>();
            }

            // Code mods run on the player's computer: every one not yet trusted is asked about before anything is downloaded, and one No stops the whole install.
            if (!await ConfirmTrustAsync(new[] { entry }.Concat(companions).ToList())) return;

            string work = System.IO.Path.Combine(UserDataRoot.GetCache(), "Catalog", "Downloads");
            installCancel = new CancellationTokenSource();
            installDone = new TaskCompletionSource<bool>();
            installingMod = entry.Name;
            try
            {
                // Dependencies first, so the mod never lands in the mods folder ahead of what it needs; the first failure stops the rest.
                foreach (CatalogEntry companion in companions)
                    if (!await InstallOneAsync(companion, modsRoot, null, work, row)) return;
                await InstallOneAsync(entry, modsRoot, existing, work, row);
            }
            finally
            {
                row.ProgressText = "";
                installCancel.Dispose();
                installCancel = null;
                unpacking = false;
                installDone.TrySetResult(true);
                Rebuild();
            }
        }

        /// <summary>
        /// Asks, for each code mod in <paramref name="entries"/> the player has not trusted yet, whether they trust its author (see <see cref="CatalogTrust"/>),
        /// and records every Yes. False at the first No, with nothing installed.
        /// </summary>
        private async Task<bool> ConfirmTrustAsync(List<CatalogEntry> entries)
        {
            foreach (CatalogEntry e in entries)
            {
                main.FollowKeySuccession(e.Signer?.KeyId, e.Signer?.Successions);
                if (!CatalogTrust.MustAsk(main.LauncherSettings.TrustedCatalogMods, e)) continue;
                // The same ID turning up at another source or under another author is not the mod the player trusted, however it presents itself.
                TrustedCatalogMod before = CatalogTrust.PreviousElsewhere(main.LauncherSettings.TrustedCatalogMods, e);
                SignerLines signer = TrustSignerText.Describe(main, e.Name, e.Author, e.Signer?.KeyId, true, CatalogTrust.KeyChanged(main.LauncherSettings.TrustedCatalogMods, e), null, e.Signer?.SteamId);
                // The catalog's owner may have approved this key as the old one's successor. That is the owner's word, not proof from the old key, so it only adds a line: the question is still asked.
                TrustedCatalogMod keyChanged = CatalogTrust.KeyChanged(main.LauncherSettings.TrustedCatalogMods, e);
                if (keyChanged != null && e.Signer != null && index != null && index.KeySuccessors.TryGetValue(keyChanged.KeyId, out string approvedTo) && string.Equals(approvedTo, e.Signer.KeyId, StringComparison.OrdinalIgnoreCase))
                    signer.SignerNotice += (signer.SignerNotice.Length > 0 ? "\n\n" : "") + main.T("TrustKeySuccessorApproved", ("Mod", e.Name), ("OldKey", AuthorKey.Fingerprint(keyChanged.KeyId)), ("Key", AuthorKey.Fingerprint(e.Signer.KeyId)));
                TrustPrompt prompt = new TrustPrompt
                {
                    Signer = signer.Signer,
                    SignerNotice = signer.SignerNotice,
                    SignerAlert = signer.SignerAlert,
                    Notice = before == null ? "" : main.T("CatalogTrustMoved", ("Mod", e.Name), ("OldAuthor", before.Author), ("OldSource", before.Source), ("Author", e.Author), ("Source", CatalogTrust.SourceOf(e))),
                    Title = main.T("CatalogTrustTitle"),
                    Heading = main.T("CatalogTrustHeading"),
                    Name = e.Name,
                    Version = main.T("CatalogTrustVersion", ("Version", e.Version)),
                    Author = main.T("CatalogTrustAuthor", ("Author", e.Author)),
                    Detail = main.T("CatalogTrustDetail", ("Kinds", string.Join(main.T("ListSeparator"), e.Kinds.Select(k => main.T("CatalogKind_" + k)))), ("Size", CatalogRowViewModel.FormatSize(e.Size)), ("Source", e.DownloadUrl)),
                    Description = e.ShortDescription ?? "",
                    Warning = main.T("CatalogTrustWarning", ("Author", e.Author)),
                    Question = main.T("CatalogTrustQuestion", ("Author", e.Author), ("Mod", e.Name)),
                    Footnote = main.T("CatalogTrustFootnote"),
                    YesText = main.T("CatalogTrustYes"),
                    NoText = main.T("CatalogTrustNo"),
                    Cover = await LoadCoverAsync(e)
                };
                if (!await main.Dialogs.ConfirmTrustAsync(prompt)) return false;
                CatalogTrust.Trust(main.LauncherSettings.TrustedCatalogMods, e);
                if (e.Signer != null) KnownSigners.Remember(main.LauncherSettings.KnownSigners, e.Author, e.Signer.KeyId, e.Signer.SteamId);
                main.SaveSettings();
            }
            return true;
        }

        /// <summary>The entry's cover art for the trust question; null (an empty slot, logged) when it has none or could not be fetched.</summary>
        private async Task<Bitmap> LoadCoverAsync(CatalogEntry e)
        {
            if (e.PreviewUrl == null) return null;
            try
            {
                string path = await CatalogPreviewCache.GetAsync(e.PreviewUrl, System.IO.Path.Combine(UserDataRoot.GetCache(), "Catalog", "Previews"), CancellationToken.None);
                return ImageLoader.Load(path, 640);
            }
            catch (Exception ex)
            {
                Logger.LogException("Load catalog cover " + e.PreviewUrl, ex);
                return null;
            }
        }

        private static LauncherDependency AsLauncherDependency(CatalogDependency dep)
        {
            return new LauncherDependency { mod = dep.Mod, uid = dep.Uid };
        }

        /// <summary>Downloads, verifies and installs one entry (replacing <paramref name="existing"/> when updating). Failure is shown to the player and logged; returns whether it worked.</summary>
        private async Task<bool> InstallOneAsync(CatalogEntry entry, string modsRoot, string existing, string work, CatalogRowViewModel row)
        {
            string zip = null;
            try
            {
                Progress<UpdateProgress> progress = new Progress<UpdateProgress>(p =>
                    row.ProgressText = main.T("CatalogDownloadingProgress", ("Percent", p.Total > 0 ? (int)(p.Done * 100 / p.Total) : 0)));
                row.ProgressText = main.T("CatalogDownloadingProgress", ("Percent", 0));
                // A zip released in parts keeps the parts it has when one fails; the player chooses to carry on from there or to delete them.
                while (zip == null)
                {
                    try { zip = await CatalogInstaller.DownloadAsync(entry, AppVersion.Current, work, progress, installCancel.Token); }
                    catch (CatalogDownloadInterruptedException interrupted)
                    {
                        Logger.LogException("Download catalog mod " + entry.Id, interrupted);
                        bool again = await main.Dialogs.ConfirmAsync(main.T("CatalogPartFailed", ("Mod", entry.Name), ("Part", interrupted.Part), ("Total", interrupted.Total), ("Saved", interrupted.Saved), ("Problem", interrupted.Problem)),
                            "DW2 Mod Launcher", main.T("CatalogPartRetry"), main.T("CatalogPartDiscard"));
                        if (again) continue;
                        CatalogInstaller.DiscardParts(entry, work);
                        main.SetStatus(main.T("CatalogDownloadCancelledStatus", ("Mod", entry.Name)));
                        return false;
                    }
                }
                row.ProgressText = main.T("CatalogUnpacking");
                string stage = System.IO.Path.Combine(work, "stage");
                unpacking = true;
                string installed = await Task.Run(() => CatalogInstaller.Install(zip, entry.Name, modsRoot, existing, stage, entry));
                // A downloaded mod must say whose it is (that is how the launcher tells it from the player's own), so a mod that names no author gets the catalog's.
                LauncherMetaWriter.StampAuthor(installed, entry.Author, false);
                main.NoteCatalogInstall(entry, installed);
                main.Refresh();
                main.SetStatus(main.T(existing != null ? "CatalogUpdatedStatus" : "CatalogInstalledStatus", ("Mod", entry.Name), ("Version", entry.Version)));
                return true;
            }
            catch (OperationCanceledException)
            {
                // The player cancelled in the close question: the partial download and any saved parts go.
                CatalogInstaller.DiscardParts(entry, work);
                main.SetStatus(main.T("CatalogDownloadCancelledStatus", ("Mod", entry.Name)));
                return false;
            }
            catch (Exception ex)
            {
                Logger.LogException("Install catalog mod " + entry.Id, ex);
                await main.Dialogs.ShowMessageAsync(main.T("CatalogInstallFailed", ("Mod", entry.Name), ("Problem", ex.Message)), "DW2 Mod Launcher");
                return false;
            }
            finally
            {
                if (zip != null && System.IO.File.Exists(zip)) System.IO.File.Delete(zip);
            }
        }

        private void OpenRelease()
        {
            string url = selected.Entry.ReleaseUrl;
            try { PlatformShell.Create().OpenUrl(url); }
            catch (Exception ex)
            {
                Logger.LogException("Open release page " + url, ex);
                main.AddProblem(main.T("CatalogOpenFailed", ("Url", url), ("Problem", ex.Message)));
            }
        }
    }
}
