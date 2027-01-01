using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Windows.Input;
using Avalonia.Media.Imaging;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services;
using DW2ModLauncher.Core.Services.Publishing;
using DW2ModLauncher.Core.Services.Signing;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    /// <summary>One row of the mod list.</summary>
    public class ModRowViewModel : ViewModelBase
    {
        private Bitmap thumbnail;
        private bool thumbnailLoaded;

        private readonly string managedModsRoot;

        public ModRowViewModel(ModInfo mod, ICommand toggleCommand, string managedModsRoot)
        {
            Mod = mod;
            ToggleCommand = toggleCommand;
            this.managedModsRoot = managedModsRoot;
        }

        public ModInfo Mod { get; private set; }

        /// <summary>Points the row at a freshly scanned copy of the same mod, so the list keeps its row objects (and its place) across a rescan.</summary>
        public void Rebind(ModInfo mod)
        {
            Mod = mod;
            thumbnail = null;
            thumbnailLoaded = false;
            unreleasedCount = null;
            Raise(string.Empty);
        }

        private bool isMatch = true;
        /// <summary>Whether the list's filter lets this row show.</summary>
        public bool IsMatch { get { return isMatch; } set { Set(ref isMatch, value); } }

        /// <summary>True when the row passes the filter: a blank needle matches all; otherwise name, author, source or folder name must contain it.</summary>
        public bool Matches(string needle, bool localOnly, bool modifiedOnly = false, bool newOnly = false, bool ownOnly = false, bool enabledOnly = false, bool disabledOnly = false, IReadOnlyCollection<string> anyTags = null)
        {
            if (anyTags != null && anyTags.Count > 0 && (Mod.Tags == null || !anyTags.Any(Mod.Tags.Contains))) return false;
            if (enabledOnly && !Enabled) return false;
            if (disabledOnly && Enabled) return false;
            if (localOnly && Mod.IsWorkshop) return false;
            if (modifiedOnly && !IsModified) return false;
            if (newOnly && !IsNew) return false;
            if (ownOnly && !IsOwnMod) return false;
            if (string.IsNullOrEmpty(needle)) return true;
            foreach (string field in new[] { Name, Author, Source, Mod.IsWorkshop ? null : Path.GetFileName(Mod.Folder ?? "") })
                if (field != null && field.IndexOf(needle, System.StringComparison.CurrentCultureIgnoreCase) >= 0) return true;
            return false;
        }
        /// <summary>A local mod with files changed since its last publish on a channel that is on (the same test as the list's gold dots), or one never published to Steam while Steam is on (unreleased). A mod marked never-publish is neither (its statuses are NotApplicable).</summary>
        public bool IsModified { get { return !Mod.IsWorkshop && !IsFromCatalog && ((SteamOn != null && SteamOn() && (Mod.PublishStatus == PublishStatus.Changed || Mod.PublishStatus == PublishStatus.Unpublished)) || (GitHubOn != null && GitHubOn() && Mod.GitHubStatus == PublishStatus.Changed)); } }
        /// <summary>The game has never run with this mod (no played version on record, set by the list's MarkUpdatedRows). A mod without a version cannot be tracked, so it is never new.</summary>
        public bool NeverPlayed { get { return neverPlayed; } set { if (Set(ref neverPlayed, value)) Raise(nameof(IsNew)); } }
        private bool neverPlayed;
        /// <summary>New to the player: the game has never run with the mod, or not with this version. The one test behind both the lime green name and the New only filter.</summary>
        public bool IsNew { get { return NeverPlayed || UpdatedSincePlayed; } }
        /// <summary>The player's Author setting, read live; what makes a local mod "mine".</summary>
        public System.Func<string> AuthorName { get; set; }
        /// <summary>A local mod that is the player's own (see <see cref="Core.Services.Catalog.CatalogAutoUpdate.IsOwn"/>).</summary>
        public bool IsOwnMod { get { return !Mod.IsWorkshop && Core.Services.Catalog.CatalogAutoUpdate.IsOwn(Mod, AuthorName?.Invoke()); } }
        public ICommand ToggleCommand { get; }

        public string Name { get { return Mod.DisplayName ?? Mod.Id ?? "Unknown"; } }
        /// <summary>Where the mod lives, as the folder name under the mods folder;the subtitle under the source (local mods only), so same-named copies (XL, XL.bak) can be told apart.</summary>
        /// <summary>The mod's folder under the mods folder, shown under "Local" for a local mod; not for a Workshop copy or a mod from GitHub, where the folder says nothing worth showing.</summary>
        public string FolderPath { get { return Mod.IsWorkshop || IsFromCatalog || string.IsNullOrWhiteSpace(Mod.Folder) ? "" : ModDetails.SourceText(Mod, managedModsRoot); } }
        private bool IsFromCatalog { get { return !Mod.IsWorkshop && !IsOwnMod && FromCatalog != null && FromCatalog(Mod); } }
        public bool HasFolderPath { get { return FolderPath.Length > 0; } }
        /// <summary>Whether the launcher has a record of this local mod coming from the mod catalog (see CatalogInstalls).</summary>
        public Func<ModInfo, bool> FromCatalog { get; set; }

        /// <summary>Where the mod came from, for the Source column: a local mod by someone else that the launcher took from the mod catalog says "Mod Catalog" instead of "Local".</summary>
        public string Source
        {
            get
            {
                if (IsFromCatalog && Strings != null) return Strings("SourceCatalog");
                return Mod.SourceName ?? "";
            }
        }
        public string Author { get { return Mod.Author ?? ""; } }

        /// <summary>Whether the Steam Workshop is a publishing channel the player uses (the Use Steam setting); the Steam dot shows only then. Read live, so a settings change needs only RefreshPublishState.</summary>
        public System.Func<bool> SteamOn { get; set; }
        /// <summary>Whether GitHub is a publishing channel the player uses (the Publish to GitHub setting); the GitHub dot shows only then, and only for a mod that names a release repository.</summary>
        public System.Func<bool> GitHubOn { get; set; }
        private bool UseSteam { get { return !IsFromCatalog && SteamOn != null && SteamOn(); } }
        private bool UseGitHub { get { return !IsFromCatalog && GitHubOn != null && GitHubOn() && Mod.GitHubStatus != PublishStatus.NotApplicable; } }

        // The first dot beside a mod's name is its Steam Workshop state, the second its GitHub state. Gold: the folder differs from the last publish to that channel.
        // Green: it matches. Gray: Steam, never published; GitHub, a release repository is named but no release was recorded here (tracked from the next one).
        public bool SteamDotChanged { get { return UseSteam && Mod.PublishStatus == PublishStatus.Changed; } }
        public bool SteamDotCurrent { get { return UseSteam && Mod.PublishStatus == PublishStatus.Current; } }
        public bool SteamDotNever { get { return UseSteam && Mod.PublishStatus == PublishStatus.Unpublished; } }
        public string SteamDotTip
        {
            get
            {
                if (Strings == null) return null;
                if (SteamDotChanged) return Strings("PublishDotSteamChanged");
                if (SteamDotCurrent) return Strings("PublishDotSteamCurrent");
                return SteamDotNever ? Strings("PublishStateUnpublishedDetail") : null;
            }
        }
        public bool GitHubDotChanged { get { return UseGitHub && Mod.GitHubStatus == PublishStatus.Changed; } }
        public bool GitHubDotCurrent { get { return UseGitHub && Mod.GitHubStatus == PublishStatus.Current; } }
        public bool GitHubDotUnknown { get { return UseGitHub && Mod.GitHubStatus == PublishStatus.Unknown; } }
        public string GitHubDotTip
        {
            get
            {
                if (Strings == null) return null;
                if (GitHubDotChanged) return Strings("PublishDotGitHubChanged");
                if (GitHubDotCurrent) return Strings("PublishDotGitHubCurrent");
                return GitHubDotUnknown ? Strings("PublishDotGitHubUnknown") : null;
            }
        }
        public System.Func<string, string> Strings { get; set; }

        private int? unreleasedCount;
        /// <summary>The "- " entries under Unreleased in the mod's changelog.txt (a local mod only); read once, re-read by <see cref="RefreshPublishState"/>.</summary>
        private int UnreleasedCount
        {
            get
            {
                if (Mod.IsWorkshop) return 0;
                if (unreleasedCount == null)
                    unreleasedCount = ModChangelog.Entries(ModChangelog.UnreleasedText(Mod.ContentRoot ?? Mod.Folder)).Count;
                return unreleasedCount.Value;
            }
        }
        public bool HasUnreleasedCount { get { return UnreleasedCount > 0; } }

        private string compatIssueTip;
        /// <summary>What the "Compatible with" list of an own mod still has open (hooks overlapping another mod's that are not marked, or marks gone stale), for the warning icon's tooltip; null when nothing is.</summary>
        public string CompatIssueTip { get { return compatIssueTip; } set { if (Set(ref compatIssueTip, value)) Raise(nameof(HasCompatIssue)); } }
        public bool HasCompatIssue { get { return !string.IsNullOrEmpty(compatIssueTip); } }
        public string UnreleasedCountText { get { return "(" + UnreleasedCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")"; } }

        /// <summary>Whether the player trusts a mod (the mod, and the key its files verify against, or null): the launcher's own trust test, read live.</summary>
        public System.Func<ModInfo, string, bool> TrustCheck { get; set; }
        /// <summary>The player trusted this mod. A record tied to a signing key holds only while the mod's files verify against that key (so a mod whose check is still running shows no mark yet).</summary>
        public bool IsTrusted { get { return TrustCheck != null && TrustCheck(Mod, SignedGreen ? Sig.KeyId : null); } }
        /// <summary>The gold shield: you trusted this mod, and it runs code (a mod with no code shows the other mark instead).</summary>
        public bool ShowTrusted { get { return !IsNoCode && IsTrusted; } }
        public string TrustedTip { get { return Strings == null || !ShowTrusted ? null : Strings("TrustedMarkTip"); } }

        /// <summary>The light-green shield outline with a check: the mod runs no code of its own, so there is nothing to trust and it is trusted automatically.</summary>
        public bool IsNoCode { get { return Mod.NoCodeKind != null; } }
        public string NoCodeTip
        {
            get
            {
                if (Strings == null) return null;
                switch (Mod.NoCodeKind)
                {
                    case NoCodeKinds.Font: return Strings("NoCodeTipFont");
                    case NoCodeKinds.Translation: return Strings("NoCodeTipTranslation");
                    case NoCodeKinds.Art: return Strings("NoCodeTipArt");
                    case NoCodeKinds.Data: return Strings("NoCodeTipData");
                    default: return null;
                }
            }
        }

        private SignatureCheck Sig { get { return Mod.Signature; } }
        /// <summary>The signed mark beside the name, for the player's own mods only: green when the signature is valid and the files are as signed.</summary>
        public bool SignedGood { get { return ModSigningState.IsGood(Sig); } }
        /// <summary>
        /// The mark is green for a signature that holds, and also for one of your own mods edited since it was signed: that is the same signed version, modified, and the
        /// modified marks beside it say so; the next publish signs the new files. (A downloaded mod whose files differ from its signature is not shown that way.)
        /// </summary>
        public bool SignedGreen { get { return SignedGood || (Mod.SignatureIsOwn && Sig != null && Sig.Status == SignatureStatus.Altered); } }
        /// <summary>Red: a signature is there but is not usable (it does not verify), or a downloaded mod's files differ from what was signed. A mod with no signature shows no mark at all.</summary>
        public bool SignedBad { get { return Sig != null && !SignedGreen && Sig.Status != SignatureStatus.Unsigned; } }
        public string SignedTip
        {
            get
            {
                if (Strings == null || Sig == null) return null;
                bool own = Mod.SignatureIsOwn;
                if (SignedGood) return NamedText.Fill(Strings(own ? "SignedTipGood" : "SignedTipGoodOther"), ("Author", Sig.Author), ("Version", Sig.ModVersion), ("Date", Sig.SignedUtc));
                if (Sig.Status == SignatureStatus.Altered) return NamedText.Fill(Strings(own ? "SignedTipAltered" : "SignedTipAlteredOther"), ("Count", Sig.Problems.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                if (Sig.Status == SignatureStatus.Invalid) return NamedText.Fill(Strings(own ? "SignedTipInvalid" : "SignedTipInvalidOther"), ("Problem", string.Join(" ", Sig.Problems)));
                return null;
            }
        }

        /// <summary>The visibility icon beside the source, once looked up (see MainViewModel.StartVisibilityLookup).</summary>
        public bool IsVisPublic { get { return Mod.Visibility == DW2ModLauncher.Core.Services.Publishing.ModVisibility.Public; } }
        public bool IsVisPrivate { get { return Mod.Visibility == DW2ModLauncher.Core.Services.Publishing.ModVisibility.Private; } }
        public bool IsVisFriends { get { return Mod.Visibility == DW2ModLauncher.Core.Services.Publishing.ModVisibility.FriendsOnly; } }
        public bool IsVisUnlisted { get { return Mod.Visibility == DW2ModLauncher.Core.Services.Publishing.ModVisibility.Unlisted; } }
        /// <summary>A local mod that was never published gets a cloud-with-slash instead, so the column is never empty for a mod we know about.</summary>
        public bool IsNotPublished { get { return Mod.PublishStatus == PublishStatus.Unpublished; } }
        /// <summary>The Steam visibility mark is for the player's own mods; someone else's mod (a catalog download) says nothing about it.</summary>
        public bool HasVisibility { get { return IsOwnMod && (Mod.Visibility.HasValue || IsNotPublished); } }
        public string VisibilityTip
        {
            get
            {
                if (Strings == null) return null;
                if (IsNotPublished) return Strings("PublishStateUnpublishedDetail");
                return Mod.Visibility.HasValue ? Strings(PublishDialogViewModel.LabelKey(Mod.Visibility.Value)) : null;
            }
        }

        public void RefreshPublishState()
        {
            Raise(nameof(IsVisPublic));
            Raise(nameof(IsVisPrivate));
            Raise(nameof(IsVisFriends));
            Raise(nameof(IsVisUnlisted));
            Raise(nameof(IsNotPublished));
            Raise(nameof(HasVisibility));
            Raise(nameof(VisibilityTip));
            Raise(nameof(SteamDotChanged));
            Raise(nameof(SteamDotCurrent));
            Raise(nameof(SteamDotNever));
            Raise(nameof(SteamDotTip));
            Raise(nameof(GitHubDotChanged));
            Raise(nameof(GitHubDotCurrent));
            Raise(nameof(GitHubDotUnknown));
            Raise(nameof(GitHubDotTip));
            unreleasedCount = null;
            Raise(nameof(HasUnreleasedCount));
            Raise(nameof(UnreleasedCountText));
            Raise(nameof(SignedGood));
            Raise(nameof(SignedGreen));
            Raise(nameof(SignedBad));
            Raise(nameof(SignedTip));
            Raise(nameof(IsTrusted));
            Raise(nameof(ShowTrusted));
            Raise(nameof(TrustedTip));
            Raise(nameof(IsNoCode));
            Raise(nameof(NoCodeTip));
        }

        /// <summary>Re-reads fields the Workshop check or a language change can alter on the underlying mod.</summary>
        public void RefreshFromMod()
        {
            Raise(nameof(Name));
            Raise(nameof(Source));
            RefreshPublishState();
        }

        private bool enabled;
        public bool Enabled
        {
            get { return enabled; }
            set { if (Set(ref enabled, value)) Raise(nameof(StateGlyph)); }
        }
        public string StateGlyph { get { return enabled ? "☑" : "☐"; } }

        private string healthTip;
        /// <summary>What is wrong with an enabled mod, for the tooltip on its checkbox: Caution or Conflict, then the problems. Null when there is nothing to say.</summary>
        public string HealthTip { get { return healthTip; } set { Set(ref healthTip, value); } }

        private int healthSeverity;
        public int HealthSeverity
        {
            get { return healthSeverity; }
            set
            {
                if (!Set(ref healthSeverity, value)) return;
                Raise(nameof(IsConflict));
                Raise(nameof(IsCaution));
                Raise(nameof(IsOk));
            }
        }
        public bool IsConflict { get { return healthSeverity == 3; } }
        private bool updatedSincePlayed;
        /// <summary>The mod's version differs from the one the game last ran with (its name is drawn in lime green until the game runs with it).</summary>
        public bool UpdatedSincePlayed { get { return updatedSincePlayed; } set { if (Set(ref updatedSincePlayed, value)) Raise(nameof(IsNew)); } }
        public bool IsCaution { get { return healthSeverity == 2; } }
        public bool IsOk { get { return healthSeverity == 1; } }

        private int loadOrderIndex = -1;
        public int LoadOrderIndex
        {
            get { return loadOrderIndex; }
            set { if (Set(ref loadOrderIndex, value)) Raise(nameof(LoadOrderNumber)); }
        }
        /// <summary>The load-order number next to the checkbox; blank for a mod that is not enabled.</summary>
        public string LoadOrderNumber { get { return loadOrderIndex < 0 ? "" : (loadOrderIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture); } }

        /// <summary>Small preview for the list; loaded on first use (rows are only realised when scrolled into view).</summary>
        public Bitmap Thumbnail
        {
            get
            {
                if (!thumbnailLoaded)
                {
                    thumbnailLoaded = true;
                    thumbnail = ImageLoader.Load(Mod.PreviewImage, 96);
                }
                return thumbnail;
            }
        }
    }

    public static class ImageLoader
    {
        /// <summary>Loads an image without keeping the file open (so Steam can still replace it). Null if missing or unreadable.</summary>
        public static Bitmap Load(string path, int decodeWidth)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                using (MemoryStream ms = new MemoryStream(File.ReadAllBytes(path)))
                    return decodeWidth > 0 ? Bitmap.DecodeToWidth(ms, decodeWidth) : new Bitmap(ms);
            }
            catch (System.Exception ex)
            {
                // Shows no image; the log says why, for the mod author.
                DW2ModLauncher.Core.Diagnostics.Logger.LogException("Load preview image: " + path, ex);
                return null;
            }
        }
    }
}
