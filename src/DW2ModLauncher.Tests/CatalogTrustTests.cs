using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class CatalogTrustTests
    {
        private const string Uid = "6f1c2a3e-8b4d-4e5f-9a60-7b1d2c3e4f50";

        private static CatalogEntry Entry(string author = "someone", string repo = "owner/mods", params string[] kinds)
        {
            CatalogEntry entry = new CatalogEntry
            {
                Id = "a",
                Uid = Uid,
                Name = "A",
                Version = "1.0.0",
                Author = author,
                DownloadUrl = "https://github.com/" + repo + "/releases/download/A-v1.0.0/A-v1.0.0.zip"
            };
            entry.Kinds.AddRange(kinds.Length == 0 ? new[] { "code" } : kinds);
            return entry;
        }

        private static LauncherSettings Settings(params CatalogEntry[] trusted)
        {
            LauncherSettings settings = new LauncherSettings();
            foreach (CatalogEntry e in trusted) CatalogTrust.Trust(settings.TrustedCatalogMods, e);
            return settings;
        }

        [Fact]
        public void SourceIsHostAndRepoInLowerCase()
        {
            Assert.Equal("github.com/owner/mods", CatalogTrust.SourceOf(Entry(repo: "Owner/Mods")));
        }

        [Fact]
        public void CodeModNotYetTrustedMustBeAsked()
        {
            Assert.True(CatalogTrust.MustAsk(Settings().TrustedCatalogMods, Entry()));
        }

        [Fact]
        public void ModWithoutCodeIsNeverAsked()
        {
            Assert.False(CatalogTrust.MustAsk(Settings().TrustedCatalogMods, Entry("someone", "owner/mods", "xml", "art", "translation")));
        }

        [Fact]
        public void TrustedModIsNotAskedAgainEvenInANewVersion()
        {
            CatalogEntry newer = Entry();
            newer.Version = "2.0.0";
            newer.DownloadUrl = newer.DownloadUrl.Replace("v1.0.0", "v2.0.0");
            Assert.False(CatalogTrust.MustAsk(Settings(Entry()).TrustedCatalogMods, newer));
        }

        [Fact]
        public void SameIdFromAnotherAuthorIsAskedAgain()
        {
            Assert.True(CatalogTrust.MustAsk(Settings(Entry("someone")).TrustedCatalogMods, Entry("somebody else")));
        }

        [Fact]
        public void SameIdAtAnotherSourceIsAskedAgain()
        {
            LauncherSettings settings = Settings(Entry());
            CatalogEntry moved = Entry(repo: "someone-else/fork");
            Assert.True(CatalogTrust.MustAsk(settings.TrustedCatalogMods, moved));
            Assert.Equal("github.com/owner/mods", CatalogTrust.PreviousElsewhere(settings.TrustedCatalogMods, moved).Source);
        }

        [Fact]
        public void NoNoticeWhenTheModWasNeverTrustedAnywhere()
        {
            Assert.Null(CatalogTrust.PreviousElsewhere(Settings().TrustedCatalogMods, Entry()));
        }

        [Fact]
        public void EarlierPlaceStaysTrustedAfterTrustingAnother()
        {
            LauncherSettings settings = Settings(Entry());
            CatalogTrust.Trust(settings.TrustedCatalogMods, Entry(repo: "someone-else/fork"));
            Assert.False(CatalogTrust.MustAsk(settings.TrustedCatalogMods, Entry()));
            Assert.False(CatalogTrust.MustAsk(settings.TrustedCatalogMods, Entry(repo: "someone-else/fork")));
        }

        [Fact]
        public void RevokingForgetsEveryPlaceTheModWasTrusted()
        {
            LauncherSettings settings = Settings(Entry(), Entry(repo: "someone-else/fork"));
            Assert.Equal(2, CatalogTrust.Revoke(settings.TrustedCatalogMods, Uid.ToUpperInvariant()));
            Assert.Empty(settings.TrustedCatalogMods);
            Assert.True(CatalogTrust.MustAsk(settings.TrustedCatalogMods, Entry()));
        }

        [Fact]
        public void RevokingAModWithNoIdForgetsNothing()
        {
            LauncherSettings settings = Settings(Entry());
            Assert.Equal(0, CatalogTrust.Revoke(settings.TrustedCatalogMods, null));
            Assert.Single(settings.TrustedCatalogMods);
        }

        private static ModInfo Workshop(string id, string author = "") { return new ModInfo { Id = id, ActiveToken = "steam/" + id, IsWorkshop = true, Author = author }; }

        [Fact]
        public void WorkshopModIsTrustedByItsItemWhoeverTheAuthorIs()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.TrustSteam(settings.TrustedCatalogMods, Workshop("123", "old name"));
            Assert.True(CatalogTrust.IsSteamTrusted(settings.TrustedCatalogMods, Workshop("123", "new name")));
            Assert.False(CatalogTrust.IsSteamTrusted(settings.TrustedCatalogMods, Workshop("124")));
        }

        [Fact]
        public void WorkshopTrustIsForgottenWhenUnsubscribing()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.TrustSteam(settings.TrustedCatalogMods, Workshop("123"));
            Assert.Equal(1, CatalogTrust.Revoke(settings.TrustedCatalogMods, "steam/123"));
            Assert.False(CatalogTrust.IsSteamTrusted(settings.TrustedCatalogMods, Workshop("123")));
        }

        [Fact]
        public void WorkshopTrustNeverCountsForACatalogEntry()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.TrustSteam(settings.TrustedCatalogMods, Workshop(Uid));
            Assert.True(CatalogTrust.MustAsk(settings.TrustedCatalogMods, Entry()));
        }

        [Fact]
        public void TrustingTwiceKeepsOneRecord()
        {
            LauncherSettings settings = Settings(Entry(), Entry("SOMEONE", "Owner/Mods"));
            Assert.Single(settings.TrustedCatalogMods);
        }

        [Fact]
        public void TrustSurvivesTheSettingsFile()
        {
            LauncherSettings settings = Settings(Entry());
            LauncherSettings back = System.Text.Json.JsonSerializer.Deserialize<LauncherSettings>(System.Text.Json.JsonSerializer.Serialize(settings));
            Assert.False(CatalogTrust.MustAsk(back.TrustedCatalogMods, Entry()));
            Assert.True(CatalogTrust.MustAsk(back.TrustedCatalogMods, Entry(repo: "someone-else/fork")));
        }

        // ---- local mods, whatever their source

        private static ModInfo LocalMod(string uid = Uid, string author = "someone", string folder = "A") { return new ModInfo { Id = folder, Uid = uid, ActiveToken = "mods/" + folder, Folder = "x/" + folder, Author = author }; }

        [Fact]
        public void LocalMod_IsAskedAbout_UntilThePlayerTrustsIt()
        {
            LauncherSettings settings = new LauncherSettings();
            Assert.False(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod()));

            CatalogTrust.TrustLocal(settings.TrustedCatalogMods, LocalMod());

            Assert.True(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod()));
            Assert.Equal(CatalogTrust.LocalSource, settings.TrustedCatalogMods[0].Source);
        }

        [Fact]
        public void LocalMod_ByAnotherAuthor_IsANewQuestion()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.TrustLocal(settings.TrustedCatalogMods, LocalMod(author: "someone"));
            Assert.False(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(author: "somebody else")));
            Assert.True(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(author: " SOMEONE ")));
        }

        [Fact]
        public void LocalMod_WithNoUid_IsKnownByItsFolderToken()
        {
            LauncherSettings settings = new LauncherSettings();
            ModInfo plain = LocalMod(uid: null, author: "", folder: "HandCopied");
            CatalogTrust.TrustLocal(settings.TrustedCatalogMods, plain);

            Assert.Equal("mods/HandCopied", settings.TrustedCatalogMods[0].Uid);
            Assert.True(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, plain));
            Assert.False(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(uid: null, author: "", folder: "Other")));
        }

        [Fact]
        public void LocalMod_DownloadedFromTheCatalog_IsTrustedByThatEarlierAnswer()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.Trust(settings.TrustedCatalogMods, Entry("someone"));

            Assert.True(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(author: "someone")));
        }

        [Fact]
        public void LocalMod_IsNotTrustedByASteamRecordOfTheSameId()
        {
            LauncherSettings settings = new LauncherSettings();
            settings.TrustedCatalogMods.Add(new TrustedCatalogMod { Uid = Uid, Author = "someone", Source = CatalogTrust.SteamSource });
            Assert.False(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod()));
        }

        [Fact]
        public void LocalMod_TrustTiedToAKey_HoldsOnlyForThatKey()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.TrustLocal(settings.TrustedCatalogMods, LocalMod(), "aaaa");

            Assert.True(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(), "aaaa"));
            Assert.False(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(), "bbbb"));
            Assert.False(CatalogTrust.IsLocalTrusted(settings.TrustedCatalogMods, LocalMod(), null));
            Assert.Equal("aaaa", CatalogTrust.LocalKeyChanged(settings.TrustedCatalogMods, LocalMod(), null).KeyId);
        }

        [Fact]
        public void LocalMod_TrustIsForgottenOnRevoke_ByUidOrByToken()
        {
            LauncherSettings settings = new LauncherSettings();
            CatalogTrust.TrustLocal(settings.TrustedCatalogMods, LocalMod(uid: null, author: "", folder: "X"));
            Assert.Equal(1, CatalogTrust.Revoke(settings.TrustedCatalogMods, "mods/X"));
            Assert.Empty(settings.TrustedCatalogMods);
        }
    }
}
