using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Media.Imaging;
using DW2ModLauncher.Core.Diagnostics;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;
using DW2ModLauncher.Core.Services.Signing;

namespace DW2ModLauncher.Avalonia.ViewModels
{
    /// <summary>One line of the trusted-mods window: a trust record and whether it is still ticked.</summary>
    public class TrustedModRowViewModel : ViewModelBase
    {
        private bool isTrusted = true;

        public TrustedModRowViewModel(TrustedCatalogMod record, string name, string author, string authorText, string detail, Bitmap icon)
        {
            Record = record;
            Name = name;
            AuthorName = author;
            Author = authorText;
            Detail = detail;
            Icon = icon;
        }

        public TrustedCatalogMod Record { get; }
        public string Name { get; }
        /// <summary>The author's name for sorting; empty when none is known.</summary>
        public string AuthorName { get; }
        /// <summary>What the Author column shows: the name, or "Author unknown".</summary>
        public string Author { get; }
        public string Detail { get; }
        /// <summary>The mod's small preview image; null (an empty slot) when it is not installed or has none.</summary>
        public Bitmap Icon { get; }
        public bool IsTrusted { get { return isTrusted; } set { Set(ref isTrusted, value); } }
    }

    /// <summary>One line of the Known authors tab: an author name, the key it is remembered with, and whether it is still ticked.</summary>
    public class KnownAuthorRowViewModel : ViewModelBase
    {
        private bool isKnown = true;

        public KnownAuthorRowViewModel(KnownSigner record, string key, string detail)
        {
            Record = record;
            Author = record.Author;
            Key = key;
            Detail = detail;
        }

        public KnownSigner Record { get; }
        public string Author { get; }
        /// <summary>The key's fingerprint, in groups of four.</summary>
        public string Key { get; }
        public string Detail { get; }
        public bool IsKnown { get { return isKnown; } set { Set(ref isKnown, value); } }
    }

    /// <summary>The mods the player trusts, each with a tick to take trust away. Nothing is deleted or uninstalled; an untrusted mod is simply asked about again.</summary>
    public class TrustedModsViewModel : ViewModelBase
    {
        private readonly List<TrustedModRowViewModel> all = new List<TrustedModRowViewModel>();
        private readonly List<KnownAuthorRowViewModel> authors = new List<KnownAuthorRowViewModel>();
        private readonly string nameLabel;
        private readonly string authorLabel;
        private bool byAuthor;
        private bool descending;

        public TrustedModsViewModel(IEnumerable<TrustedCatalogMod> trusted, IEnumerable<ModInfo> installed, IEnumerable<KnownSigner> knownAuthors, Func<string, (string Name, object Value)[], string> text, bool startTicked = true, bool showAuthors = true)
        {
            ShowAuthorsTab = showAuthors;
            ModsTabHeader = text("TrustedModsTabMods", new (string, object)[0]);
            AuthorsTabHeader = text("TrustedModsTabAuthors", new (string, object)[0]);
            AuthorsNote = text("KnownAuthorsNote", new (string, object)[0]);
            AuthorsEmpty = text("KnownAuthorsNone", new (string, object)[0]);
            AuthorColumnHeader = authorLabelFor(text);
            KeyColumnHeader = text("KnownAuthorsColumnKey", new (string, object)[0]);
            List<TrustedCatalogMod> records = trusted.ToList();
            foreach (KnownSigner signer in knownAuthors.OrderBy(k => k.Author, StringComparer.CurrentCultureIgnoreCase).ThenBy(k => k.KeyId, StringComparer.Ordinal))
            {
                int count = records.Count(t => string.Equals(t.KeyId, signer.KeyId, StringComparison.OrdinalIgnoreCase));
                authors.Add(new KnownAuthorRowViewModel(signer, AuthorKey.Fingerprint(signer.KeyId),
                    string.IsNullOrEmpty(signer.SteamId) ? text("KnownAuthorDetail", new (string, object)[] { ("Count", count) }) : text("KnownAuthorDetailSteam", new (string, object)[] { ("Count", count), ("SteamId", signer.SteamId) })));
            }
            trusted = records;
            nameLabel = text("TrustedModsColumnName", new (string, object)[0]);
            authorLabel = text("TrustedModsColumnAuthor", new (string, object)[0]);
            List<ModInfo> mods = installed.ToList();
            foreach (TrustedCatalogMod record in trusted)
            {
                bool steam = record.Source == CatalogTrust.SteamSource;
                ModInfo mod = steam
                    ? mods.FirstOrDefault(m => m.IsWorkshop && string.Equals(m.ActiveToken, record.Uid, StringComparison.OrdinalIgnoreCase))
                    : mods.FirstOrDefault(m => !m.IsWorkshop && (string.Equals(m.Uid, record.Uid, StringComparison.OrdinalIgnoreCase) || string.Equals(m.ActiveToken, record.Uid, StringComparison.OrdinalIgnoreCase)));
                string name = mod != null ? (mod.DisplayName ?? mod.Id) : text("TrustedModNotInstalled", new (string, object)[] { ("Id", record.Uid) });
                // The author the player was shown when they trusted it; for a Steam mod that had none, what the installed mod says now.
                string author = !string.IsNullOrWhiteSpace(record.Author) ? record.Author : mod?.Author;
                author = string.IsNullOrWhiteSpace(author) ? "" : author.Trim();
                string detail = steam
                    ? text("TrustedModDetailSteam", new (string, object)[] { ("Item", record.Uid.Substring(record.Uid.IndexOf('/') + 1)) })
                    : record.Source == CatalogTrust.LocalSource ? text("TrustedModDetailLocal", new (string, object)[0]) : text("TrustedModDetailCatalog", new (string, object)[] { ("Source", record.Source) });
                all.Add(new TrustedModRowViewModel(record, name, author, author.Length == 0 ? text("TrustedModAuthorUnknown", new (string, object)[0]) : author, detail, LoadIcon(mod)) { IsTrusted = startTicked });
            }
            Sort();
        }

        private static Bitmap LoadIcon(ModInfo mod)
        {
            if (mod == null || string.IsNullOrWhiteSpace(mod.PreviewImage)) return null;
            try { return ImageLoader.Load(mod.PreviewImage, 144); }
            catch (Exception ex)
            {
                Logger.LogException("Load preview of " + mod.ActiveToken, ex);
                return null;
            }
        }

        /// <summary>The mods in the current order: by name unless the player clicked the Author heading.</summary>
        public ObservableCollection<TrustedModRowViewModel> Rows { get; } = new ObservableCollection<TrustedModRowViewModel>();
        public bool IsEmpty { get { return all.Count == 0; } }

        /// <summary>False when the window is only picking mods to trust (the first-run question): there are no remembered authors to show.</summary>
        public bool ShowAuthorsTab { get; }
        public string ModsTabHeader { get; }
        public string AuthorsTabHeader { get; }
        public string AuthorsNote { get; }
        public string AuthorsEmpty { get; }
        public string AuthorColumnHeader { get; }
        public string KeyColumnHeader { get; }
        /// <summary>The remembered author keys, by author name.</summary>
        public List<KnownAuthorRowViewModel> Authors { get { return authors; } }
        public bool NoAuthors { get { return authors.Count == 0; } }

        private static string authorLabelFor(Func<string, (string Name, object Value)[], string> text) { return text("TrustedModsColumnAuthor", new (string, object)[0]); }

        /// <summary>The remembered author keys the player unticked.</summary>
        public List<KnownSigner> ForgottenAuthors()
        {
            return authors.Where(r => !r.IsKnown).Select(r => r.Record).ToList();
        }

        public RelayCommand SortByNameCommand { get { return sortByName ?? (sortByName = new RelayCommand(() => SortBy(false))); } }
        public RelayCommand SortByAuthorCommand { get { return sortByAuthor ?? (sortByAuthor = new RelayCommand(() => SortBy(true))); } }
        private RelayCommand sortByName;
        private RelayCommand sortByAuthor;

        public string NameHeader { get { return nameLabel + Arrow(false); } }
        public string AuthorHeader { get { return authorLabel + Arrow(true); } }

        private string Arrow(bool author)
        {
            return byAuthor == author ? (descending ? " ▼" : " ▲") : "";
        }

        /// <summary>Clicking the heading of the column already sorted on reverses it; the other column sorts ascending.</summary>
        private void SortBy(bool author)
        {
            descending = byAuthor == author && !descending;
            byAuthor = author;
            Sort();
            Raise(nameof(NameHeader));
            Raise(nameof(AuthorHeader));
        }

        private void Sort()
        {
            StringComparer compare = StringComparer.CurrentCultureIgnoreCase;
            IEnumerable<TrustedModRowViewModel> ordered = byAuthor
                ? (descending ? all.OrderByDescending(r => r.AuthorName, compare).ThenByDescending(r => r.Name, compare) : all.OrderBy(r => r.AuthorName, compare).ThenBy(r => r.Name, compare))
                : (descending ? all.OrderByDescending(r => r.Name, compare) : all.OrderBy(r => r.Name, compare));
            List<TrustedModRowViewModel> list = ordered.ToList();
            Rows.Clear();
            foreach (TrustedModRowViewModel row in list) Rows.Add(row);
        }

        /// <summary>The records the player left ticked (for the first-run pick, which starts with none).</summary>
        public List<TrustedCatalogMod> Ticked()
        {
            return all.Where(r => r.IsTrusted).Select(r => r.Record).ToList();
        }

        /// <summary>The records the player unticked.</summary>
        public List<TrustedCatalogMod> Untrusted()
        {
            return all.Where(r => !r.IsTrusted).Select(r => r.Record).ToList();
        }
    }
}
