using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;
using DW2ModLauncher.Avalonia.ViewModels;
using DW2ModLauncher.Avalonia.Views;
using DW2ModLauncher.Core.Diagnostics;
using DW2ModLauncher.Core.Services;

namespace DW2ModLauncher.Avalonia.Services
{
    public class DialogService : IDialogService
    {
        private readonly Func<Window> mainWindow;
        private SettingsDialog settingsDialog;
        private ModSettingsDialog modSettingsDialog;
        private PublishDialog publishDialog;
        private CatalogDialog catalogDialog;

        public DialogService(Func<Window> owner)
        {
            mainWindow = owner;
        }

        // While the settings, publish or Browse window is open it is the window that is not blocked, so dialogs opened from it must belong to it.
        // Owned by the main window instead, a confirm raised from the publish window leaves focus on nothing when it closes,
        // and one raised from Browse (trust, download choices) opens behind it, already blocked, and is answered by nobody.
        private StepsDialog stepsDialog;
        private BatchGridDialog batchGridDialog;

        private Window owner()
        {
            return (Window)stepsDialog ?? batchGridDialog ?? catalogDialog ?? modSettingsDialog ?? publishDialog ?? settingsDialog ?? mainWindow();
        }

        public bool IsDialogOpen { get { return mainWindow().OwnedWindows.Count > 0; } }

        public async Task ShowSettingsAsync(SettingsViewModel settings, bool authoring)
        {
            if (settingsDialog != null) return;
            settings.RefreshMonitors();
            settingsDialog = new SettingsDialog(settings, authoring);
            try { await settingsDialog.ShowDialog(mainWindow()); }
            finally { settingsDialog = null; }
        }

        public async Task ShowCatalogAsync(CatalogViewModel catalog)
        {
            CatalogDialog dialog = new CatalogDialog(catalog);
            Window parent = owner();
            catalogDialog = dialog;
            try { await dialog.ShowDialog(parent); }
            finally { catalogDialog = null; }
        }

        public Task ShowAboutAsync(MainViewModel main)
        {
            return new AboutDialog(main).ShowDialog(owner());
        }

        public string OkText { get; set; } = "OK";

        public string CancelText { get; set; } = "Cancel";

        public string CopyText { get; set; } = "Copy to clipboard";

        public string OpenLogText { get; set; } = "Open log";

        public Task ShowMessageAsync(string message, string title)
        {
            return new MessageDialog(message, title, OkText, null, CopyText, OpenLogText).ShowDialog<bool>(owner());
        }

        public Task ShowLinkMessageAsync(string message, string title, IList<DialogLink> links)
        {
            return new LinkMessageDialog(message, title, links, OkText).ShowDialog(owner());
        }

        public Task<bool> ConfirmAsync(string message, string title, string yesText, string noText)
        {
            return new MessageDialog(message, title, yesText, noText, CopyText, OpenLogText).ShowDialog<bool>(owner());
        }

        public Task<bool> ConfirmTrustAsync(TrustPrompt prompt)
        {
            return new TrustDialog(prompt).ShowDialog<bool>(owner());
        }

        public Task<bool> ConfirmGrandfatherAsync(GrandfatherPrompt prompt)
        {
            return new GrandfatherDialog(prompt).ShowDialog<bool>(owner());
        }

        public Task<bool> ShowTrustedModsAsync(TrustedModsViewModel model, string title, string note, string empty)
        {
            return new TrustedModsDialog(model, title, note, empty, OkText, CancelText).ShowDialog<bool>(owner());
        }

        public async Task<int> ChooseAsync(string message, string title, IList<string> buttons, IList<string> tooltips = null)
        {
            int? choice = await new ChoiceDialog(message, title, buttons, tooltips).ShowDialog<int?>(owner());
            return choice ?? -1;
        }

        public Task<string> PickFromListAsync(string title, string note, IList<string> items, ISet<string> cautionItems = null, string cautionTooltip = null)
        {
            return new ListPickerDialog(title, note, items, OkText, CancelText, false, cautionItems, cautionTooltip).ShowDialog<string>(owner());
        }

        public async Task<IList<string>> PickManyFromListAsync(string title, string note, IList<string> items)
        {
            List<string> picked = await new ListPickerDialog(title, note, items, OkText, CancelText, true).ShowDialog<List<string>>(owner());
            return picked == null ? null : items.Where(picked.Contains).ToList();
        }

        public Task<string> PromptTextAsync(string title, string label, string initial, string okText, string cancelText, Func<string, string> hint, IList<string> choices = null, Func<string, bool> isInvalid = null, bool secret = false)
        {
            return new InputDialog(title, label, initial, okText, cancelText, hint, choices, isInvalid, secret).ShowDialog<string>(owner());
        }

        public Task<string[]> PromptTranslationModAsync(string title, string languageLabel, IList<string> languages, string nameLabel, Func<string, bool> languageInvalid, Func<string, string> languageHint, Func<string, string> nameHint)
        {
            return new TranslationModDialog(title, languageLabel, languages, nameLabel, OkText, CancelText, languageInvalid, languageHint, nameHint).ShowDialog<string[]>(owner());
        }

        public Task<string[]> PromptRenameAsync(string title, string intro, string titleLabel, string folderLabel, string initialTitle, string initialFolder, Func<string, string> folderFor, Func<string, string> hint, Func<string, bool> folderInvalid)
        {
            return new RenameDialog(title, intro, titleLabel, folderLabel, initialTitle, initialFolder, OkText, CancelText, folderFor, hint, folderInvalid).ShowDialog<string[]>(owner());
        }

        public Task<TagSelection> PickTagsAsync(string title, string note, string placeholder, IList<string> known, IList<string> selected, string addText)
        {
            return new TagPickerDialog(title, note, placeholder, known, selected, addText, OkText, CancelText).ShowDialog<TagSelection>(owner());
        }

        public async Task<string> PickFolderAsync(string title, string startFolder)
        {
            FolderPickerOpenOptions options = new FolderPickerOpenOptions { Title = title, AllowMultiple = false };
            if (!string.IsNullOrWhiteSpace(startFolder))
                options.SuggestedStartLocation = await owner().StorageProvider.TryGetFolderFromPathAsync(startFolder);
            IReadOnlyList<IStorageFolder> folders = await owner().StorageProvider.OpenFolderPickerAsync(options);
            return folders.Count == 0 ? null : folders[0].TryGetLocalPath();
        }

        public async Task<string> DownloadsFolderAsync()
        {
            string path = null;
            try
            {
                IStorageFolder folder = await owner().StorageProvider.TryGetWellKnownFolderAsync(WellKnownFolder.Downloads);
                path = folder?.TryGetLocalPath();
            }
            catch (Exception ex) { Logger.LogException("Find Downloads folder", ex); }
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path)) return path;
            return BugReport.FallbackDownloads(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.GetEnvironmentVariable("XDG_CONFIG_HOME"));
        }

        public async Task CopyTextAsync(string text)
        {
            var clipboard = owner().Clipboard ?? throw new InvalidOperationException("The system gave the launcher no clipboard.");
            await clipboard.SetTextAsync(text);
        }

        public async Task<string> PickFileAsync(string title, string startFolder, string filterName, params string[] patterns)
        {
            FilePickerOpenOptions options = new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new List<FilePickerFileType> { new FilePickerFileType(filterName) { Patterns = patterns } }
            };
            if (!string.IsNullOrWhiteSpace(startFolder))
                options.SuggestedStartLocation = await owner().StorageProvider.TryGetFolderFromPathAsync(startFolder);
            IReadOnlyList<IStorageFile> files = await owner().StorageProvider.OpenFilePickerAsync(options);
            return files.Count == 0 ? null : files[0].TryGetLocalPath();
        }

        public Task<bool> EditModSettingsAsync(ModSettingsEditorViewModel editor)
        {
            return ShowModSettingsAsync(editor);
        }

        private async Task<bool> ShowModSettingsAsync(ModSettingsEditorViewModel editor)
        {
            ModSettingsDialog dialog = new ModSettingsDialog(editor);
            Window parent = owner();
            modSettingsDialog = dialog;
            try { return await dialog.ShowDialog<bool>(parent); }
            finally { modSettingsDialog = null; }
        }

        public IDisposable ShowBusy(string message, string title, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel)
        {
            BusyDialog dialog = new BusyDialog(message, title, cancelText, cancelAfter, cancel);
            var shown = dialog.ShowDialog(owner());
            return new BusyHandle(dialog);
        }

        private sealed class BusyHandle : IDisposable
        {
            private readonly BusyDialog dialog;
            public BusyHandle(BusyDialog dialog) { this.dialog = dialog; }
            public void Dispose() { dialog.Finish(); }
        }

        public IStepsHandle ShowSteps(IReadOnlyList<string> labels, string title, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel)
        {
            StepsDialog dialog = new StepsDialog(title, labels, cancelText, cancelAfter, cancel);
            var shown = dialog.ShowDialog(owner());
            // Anything opened while it is up (a question, a message) belongs to it, or it would open behind it, already blocked.
            stepsDialog = dialog;
            dialog.Closed += delegate { if (stepsDialog == dialog) stepsDialog = null; };
            return dialog;
        }

        public IBatchGridHandle ShowBatchGrid(IReadOnlyList<string> names, IReadOnlyList<string> headers, string title, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel)
        {
            BatchGridDialog dialog = new BatchGridDialog(title, names, headers, cancelText, cancelAfter, cancel);
            var shown = dialog.ShowDialog(owner());
            batchGridDialog = dialog;
            dialog.Closed += delegate { if (batchGridDialog == dialog) batchGridDialog = null; };
            return dialog;
        }

        public IProgressHandle ShowProgress(string message, string title, string cancelText, CancellationTokenSource cancel)
        {
            ProgressDialog dialog = new ProgressDialog(message, title, cancelText, cancel);
            var shown = dialog.ShowDialog(owner());
            return dialog;
        }

        public void RequestExit()
        {
            mainWindow().Close();
        }

        public Task<bool> EditCompatibleAsync(CompatibleListViewModel list)
        {
            return new HookReviewDialog(list).ShowDialog<bool>(owner());
        }

        public async Task<bool> EditPublishAsync(PublishDialogViewModel editor)
        {
            PublishDialog dialog = new PublishDialog(editor, this);
            Window parent = owner();
            publishDialog = dialog;
            try { return await dialog.ShowDialog<bool>(parent); }
            finally { publishDialog = null; }
        }
    }
}
