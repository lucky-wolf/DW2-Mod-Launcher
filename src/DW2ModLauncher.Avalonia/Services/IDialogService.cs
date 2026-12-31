using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using DW2ModLauncher.Avalonia.ViewModels;

namespace DW2ModLauncher.Avalonia.Services
{
    /// <summary>An open progress box. Call <see cref="Report"/> on the UI thread.</summary>
    public interface IProgressHandle : IDisposable
    {
        /// <summary>A fraction in 0..1, or null for "working, no measurable progress"; <paramref name="detail"/> is the line under the bar.</summary>
        void Report(double? fraction, string detail);
    }

    /// <summary>Where one step of a multi-step job stands.</summary>
    public enum StepState { Waiting, Running, Done, Failed, None, NotApplicable }

    /// <summary>An open steps box. Call <see cref="Set"/> on the UI thread.</summary>
    public interface IStepsHandle : IDisposable
    {
        void Set(int index, StepState state);
        /// <summary>Takes the Cancel button away (and keeps it away) once nothing left can be cancelled.</summary>
        void HideCancel();
    }

    /// <summary>The columns of the batch publish grid, after the mod's name and before its version.</summary>
    public enum BatchColumn { Check, Steam, GitHub }

    /// <summary>An open batch publish grid: one row per mod, a column each for the check, the Steam upload and the GitHub release. Call on the UI thread.</summary>
    public interface IBatchGridHandle : IDisposable
    {
        void Set(int row, BatchColumn column, StepState state);
        void SetVersion(int row, string version);
        /// <summary>
        /// The run is over: the grid stays up with <paramref name="summary"/> under it, a <paramref name="retryText"/> button (none when null) and a
        /// <paramref name="closeText"/> button. True when the author chose to retry, false when they closed it.
        /// </summary>
        Task<bool> WaitForChoiceAsync(string summary, string retryText, string closeText);
        /// <summary>Back to running after a retry was chosen: the summary and Retry go, the button cancels <paramref name="cancel"/> again.</summary>
        void Resume(string cancelText, CancellationTokenSource cancel);
        /// <summary>Takes the Cancel button away once nothing left can be cancelled.</summary>
        void HideCancel();
    }

    /// <summary>The few things view models need from the windowing layer, kept out of the view models themselves.</summary>
    public interface IDialogService
    {
        /// <summary>Label of the single button on message boxes; the main view model keeps it in the current language.</summary>
        /// <summary>Whether any window is open over the main one (settings, publish, a message): the list must not be rebuilt under it.</summary>
        bool IsDialogOpen { get; }
        string OkText { get; set; }
        string CancelText { get; set; }
        string CopyText { get; set; }
        string OpenLogText { get; set; }
        Task ShowMessageAsync(string message, string title);
        /// <summary>A message box with clickable links under the text, one line each.</summary>
        Task ShowLinkMessageAsync(string message, string title, IList<DialogLink> links);
        Task<bool> ConfirmAsync(string message, string title, string yesText, string noText);
        /// <summary>Shows one button per entry (<paramref name="tooltips"/>, when given, has one tooltip per button); returns the clicked index, or -1 if dismissed. The last button is the cancel button (Esc).</summary>
        Task<int> ChooseAsync(string message, string title, IList<string> buttons, IList<string> tooltips = null);
        /// <summary>The trust question for a downloaded code mod (author, name, version, cover art, the warning); true only when the player chose Yes.</summary>
        Task<bool> ConfirmTrustAsync(Views.TrustPrompt prompt);
        /// <summary>The first-run question: trust every Workshop code mod already in use, or choose. True only for "trust all".</summary>
        Task<bool> ConfirmGrandfatherAsync(Views.GrandfatherPrompt prompt);
        /// <summary>The window listing trusted mods with a tick each; true when the player pressed OK (read what they unticked from the view model).</summary>
        Task<bool> ShowTrustedModsAsync(TrustedModsViewModel model, string title, string note, string empty);
        /// <summary>Null if the user cancelled.</summary>
        Task<string> PickFromListAsync(string title, string note, IList<string> items, ISet<string> cautionItems = null, string cautionTooltip = null);
        /// <summary>Pick one or more strings from a list (click to toggle); the chosen ones in list order, or null if the user cancelled.</summary>
        Task<IList<string>> PickManyFromListAsync(string title, string note, IList<string> items);
        /// <summary>The entered text (never blank), or null if the user cancelled. <paramref name="hint"/> turns the text typed so far into a note shown under the box.</summary>
        Task<string> PromptTextAsync(string title, string label, string initial, string okText, string cancelText, Func<string, string> hint, IList<string> choices = null, Func<string, bool> isInvalid = null, bool secret = false);
        /// <summary>The rename prompt: a title box and a folder box (the folder follows the title until edited). { title, folder }, or null if the user cancelled.</summary>
        /// <summary>The language and the name of a new translation Mod, asked together. Returns { language text, name }, or null if cancelled.</summary>
        Task<string[]> PromptTranslationModAsync(string title, string languageLabel, IList<string> languages, string nameLabel, Func<string, bool> languageInvalid, Func<string, string> languageHint, Func<string, string> nameHint);

        Task<string[]> PromptRenameAsync(string title, string intro, string titleLabel, string folderLabel, string initialTitle, string initialFolder, Func<string, string> folderFor, Func<string, string> hint, Func<string, bool> folderInvalid);
        /// <summary>Checks off topic tags from <paramref name="known"/> (the <paramref name="selected"/> ones start checked) and lets new ones be typed in (see TagPickerDialog); null if the user cancelled.</summary>
        Task<Views.TagSelection> PickTagsAsync(string title, string note, string placeholder, IList<string> known, IList<string> selected, string addText);
        /// <summary>Null if the user cancelled.</summary>
        Task<string> PickFolderAsync(string title, string startFolder);
        /// <summary>The user's Downloads folder as the system reports it (a redirected one is followed), or null if the system has none.</summary>
        Task<string> DownloadsFolderAsync();
        /// <summary>Puts the text on the clipboard; throws when the system has no clipboard to give.</summary>
        Task CopyTextAsync(string text);
        /// <summary>Null if the user cancelled.</summary>
        Task<string> PickFileAsync(string title, string startFolder, string filterName, params string[] patterns);
        /// <summary>Shows the launcher settings in a modal window (the page for mod authors when <paramref name="authoring"/>); completes when it is closed. Pickers and messages opened from it sit on top of it.</summary>
        Task ShowSettingsAsync(SettingsViewModel settings, bool authoring);
        /// <summary>Shows the mod catalog's Browse window; completes when it is closed.</summary>
        Task ShowCatalogAsync(CatalogViewModel catalog);
        /// <summary>Shows the About box (version and a link to the releases page); completes when it is closed.</summary>
        Task ShowAboutAsync(MainViewModel main);
        /// <summary>True if the user saved.</summary>
        Task<bool> EditModSettingsAsync(ModSettingsEditorViewModel editor);
        /// <summary>
        /// Shows a modal spinner box that the user can't dismiss; dispose the result to close it. A Cancel button appears
        /// after <paramref name="cancelAfter"/> and, when clicked, cancels <paramref name="cancel"/>.
        /// </summary>
        IDisposable ShowBusy(string message, string title, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel);
        /// <summary>
        /// Shows a modal box listing <paramref name="labels"/>, one per step, each with a mark the caller moves through <see cref="IStepsHandle.Set"/>
        /// (all start waiting); dispose the result to close it. Cancel behaves as in <see cref="ShowBusy"/>.
        /// </summary>
        IStepsHandle ShowSteps(IReadOnlyList<string> labels, string title, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel);
        /// <summary>
        /// Shows a modal grid for a batch publish: one row per name in <paramref name="names"/>, with the five <paramref name="headers"/> (name, check, Steam,
        /// GitHub, version). Every mark starts empty; dispose the result to close it. Cancel behaves as in <see cref="ShowBusy"/>.
        /// </summary>
        IBatchGridHandle ShowBatchGrid(IReadOnlyList<string> names, IReadOnlyList<string> headers, string title, string cancelText, TimeSpan cancelAfter, CancellationTokenSource cancel);
        /// <summary>
        /// Shows a modal progress bar with a Cancel button that cancels <paramref name="cancel"/>; dispose the result to close it.
        /// </summary>
        IProgressHandle ShowProgress(string message, string title, string cancelText, CancellationTokenSource cancel);
        /// <summary>Closes the main window (and so the launcher), going through the usual exit checks.</summary>
        void RequestExit();
        /// <summary>True if the user chose to publish.</summary>
        Task<bool> EditPublishAsync(PublishDialogViewModel editor);
        /// <summary>The author's checkable list of a mod's overlapping hooks; true when saved.</summary>
        Task<bool> EditCompatibleAsync(CompatibleListViewModel list);
    }
}
