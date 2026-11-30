using System;
using System.Collections.Generic;
using System.IO;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Signing;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class ModSigningStateTests : IDisposable
    {
        private const string Uid = "6f1c2a3e-8b4d-4e5f-9a60-7b1d2c3e4f50";
        private static readonly AuthorKey Key = AuthorKey.Generate("Mordachai");
        private readonly string root = Path.Combine(Path.GetTempPath(), "dw2ml-signstate-" + Guid.NewGuid().ToString("N"));

        public ModSigningStateTests()
        {
            Directory.CreateDirectory(root);
            ModSigningState.UseCacheFile(Path.Combine(root, "SignatureChecks.json"));
        }
        public void Dispose() { ModSigningState.UseCacheFile(null); Directory.Delete(root, true); }

        private ModInfo OwnMod(PublishStatus steam = PublishStatus.Current, PublishStatus gitHub = PublishStatus.Current, string author = "Mordachai")
        {
            string folder = Path.Combine(root, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "mod.json"), "{ \"version\": \"1.0.0\" }");
            File.WriteAllBytes(Path.Combine(folder, "Thing.dll"), new byte[] { 1, 2, 3 });
            return new ModInfo { Folder = folder, Author = author, PublishStatus = steam, GitHubStatus = gitHub, UnpublishedChanges = new List<string>(), GitHubChanges = new List<string>() };
        }

        private static void Sign(ModInfo mod, DateTime signedUtc) { ModSignature.Sign(mod.Folder, Key, Uid, "Mordachai", "1.0.0", signedUtc); }

        [Fact]
        public void UnsignedOwnMod_WithSigningOn_CountsAsModifiedOnBothChannels()
        {
            ModInfo mod = OwnMod();

            ModSigningState.Evaluate(mod, true, "Mordachai");

            Assert.Equal(SignatureStatus.Unsigned, mod.Signature.Status);
            Assert.Equal(PublishStatus.Changed, mod.PublishStatus);
            Assert.Equal(PublishStatus.Changed, mod.GitHubStatus);
            Assert.Equal(new[] { "+ " + ModSignature.FileName }, mod.UnpublishedChanges);
            Assert.Equal(new[] { "+ " + ModSignature.FileName }, mod.GitHubChanges);
        }

        [Fact]
        public void UnsignedOwnMod_WithSigningOff_IsLeftAlone()
        {
            ModInfo mod = OwnMod();

            ModSigningState.Evaluate(mod, false, "Mordachai");

            Assert.Equal(PublishStatus.Current, mod.PublishStatus);
            Assert.Empty(mod.UnpublishedChanges);
        }

        [Fact]
        public void SignedOwnMod_StaysCurrent()
        {
            ModInfo mod = OwnMod();
            Sign(mod, DateTime.UtcNow.AddMinutes(5));

            ModSigningState.Evaluate(mod, true, "Mordachai");

            Assert.True(ModSigningState.IsGood(mod.Signature));
            Assert.Equal(PublishStatus.Current, mod.PublishStatus);
            Assert.Empty(mod.UnpublishedChanges);
        }

        [Fact]
        public void NeverPublishedAndUnknownStates_AreNotTurnedIntoChanged()
        {
            ModInfo never = OwnMod(PublishStatus.Unpublished, PublishStatus.NotApplicable);
            ModInfo unknown = OwnMod(PublishStatus.Unknown, PublishStatus.Unknown);

            ModSigningState.Evaluate(never, true, "Mordachai");
            ModSigningState.Evaluate(unknown, true, "Mordachai");

            Assert.Equal(PublishStatus.Unpublished, never.PublishStatus);
            Assert.Equal(PublishStatus.NotApplicable, never.GitHubStatus);
            Assert.Equal(PublishStatus.Unknown, unknown.PublishStatus);
        }

        [Fact]
        public void AlreadyChanged_GainsTheSignatureLineOnce()
        {
            ModInfo mod = OwnMod(PublishStatus.Changed, PublishStatus.NotApplicable);
            mod.UnpublishedChanges.Add("≠ Thing.dll");

            ModSigningState.Evaluate(mod, true, "Mordachai");
            ModSigningState.Evaluate(mod, true, "Mordachai");

            Assert.Equal(new[] { "≠ Thing.dll", "+ " + ModSignature.FileName }, mod.UnpublishedChanges);
        }

        [Fact]
        public void SomeoneElsesMod_IsNotChecked()
        {
            ModInfo mod = OwnMod(author: "Someone Else");

            ModSigningState.Evaluate(mod, true, "Mordachai");

            Assert.Null(mod.Signature);
            Assert.Equal(PublishStatus.Current, mod.PublishStatus);
        }

        [Fact]
        public void DownloadedMod_UnsignedGetsNoMark_SignedIsCheckedOnceThenRemembered()
        {
            ModInfo unsigned = OwnMod(author: "Someone Else");
            ModInfo signed = OwnMod(author: "Someone Else");
            Sign(signed, DateTime.UtcNow.AddMinutes(5));

            Assert.False(ModSigningState.Evaluate(unsigned, true, "Mordachai"));
            Assert.Null(unsigned.Signature);
            Assert.True(ModSigningState.Evaluate(signed, true, "Mordachai"));
            Assert.Null(signed.Signature);
            Assert.True(ModSigningState.IsGood(ModSigningState.CheckDownloaded(signed)));
            Assert.False(ModSigningState.Evaluate(signed, true, "Mordachai"));
            Assert.True(ModSigningState.IsGood(signed.Signature));
            Assert.False(signed.SignatureIsOwn);
            Assert.Equal(PublishStatus.Current, signed.PublishStatus);
        }

        [Fact]
        public void DownloadedMod_CheckSurvivesARestart_UntilTheFilesChange()
        {
            ModInfo mod = OwnMod(author: "Someone Else");
            Sign(mod, DateTime.UtcNow.AddMinutes(5));
            Assert.True(ModSigningState.IsGood(ModSigningState.CheckDownloaded(mod)));
            Assert.True(File.Exists(Path.Combine(root, "SignatureChecks.json")));

            ModSigningState.UseCacheFile(Path.Combine(root, "SignatureChecks.json")); // a new session: nothing in memory
            Assert.False(ModSigningState.Evaluate(mod, true, "Mordachai"));
            Assert.True(ModSigningState.IsGood(mod.Signature));
            Assert.Equal("Mordachai", mod.Signature.Author);

            File.WriteAllBytes(Path.Combine(mod.Folder, "Thing.dll"), new byte[] { 5, 5, 5, 5, 5, 5 });
            Assert.True(ModSigningState.Evaluate(mod, true, "Mordachai"));
        }

        [Fact]
        public void BrokenCacheFile_IsIgnored_AndCheckedAgain()
        {
            File.WriteAllText(Path.Combine(root, "SignatureChecks.json"), "{ not json");
            ModInfo mod = OwnMod(author: "Someone Else");
            Sign(mod, DateTime.UtcNow.AddMinutes(5));

            Assert.True(ModSigningState.Evaluate(mod, true, "Mordachai"));
            Assert.True(ModSigningState.IsGood(ModSigningState.CheckDownloaded(mod)));
        }

        [Fact]
        public void DownloadedMod_ChangedAfterSigning_IsCheckedAgain()
        {
            ModInfo mod = OwnMod(author: "Someone Else");
            Sign(mod, DateTime.UtcNow.AddMinutes(5));
            Assert.True(ModSigningState.IsGood(ModSigningState.CheckDownloaded(mod)));
            File.WriteAllBytes(Path.Combine(mod.Folder, "Thing.dll"), new byte[] { 7, 7, 7, 7, 7 });

            Assert.True(ModSigningState.Evaluate(mod, true, "Mordachai"));
            Assert.Equal(SignatureStatus.Altered, ModSigningState.CheckDownloaded(mod).Status);
        }

        [Fact]
        public void ChangedAfterSigning_IsAltered_ButNotHeldBackBySigning()
        {
            ModInfo mod = OwnMod();
            Sign(mod, DateTime.UtcNow.AddMinutes(-5));
            File.WriteAllBytes(Path.Combine(mod.Folder, "Thing.dll"), new byte[] { 9, 9, 9 });

            ModSigningState.Evaluate(mod, true, "Mordachai");

            Assert.Equal(SignatureStatus.Altered, mod.Signature.Status);
            Assert.Equal(PublishStatus.Current, mod.PublishStatus);
            Assert.Empty(mod.UnpublishedChanges);
        }

        [Fact]
        public void MarkUpToDate_HasNothingToMark_WhenOnlyTheSignatureIsMissing()
        {
            ModInfo unsigned = OwnMod(PublishStatus.Current, PublishStatus.NotApplicable);
            unsigned.WorkshopId = "123";
            ModSigningState.Evaluate(unsigned, true, "Mordachai");
            Assert.Equal(PublishStatus.Changed, unsigned.PublishStatus);
            Assert.Equal(DW2ModLauncher.Core.Services.Publishing.PublishChannels.None, DW2ModLauncher.Core.Services.Publishing.MarkUpToDate.Eligible(unsigned, true, false));

            unsigned.UnpublishedChanges.Add("≠ description.bbcode");
            Assert.Equal(DW2ModLauncher.Core.Services.Publishing.PublishChannels.Steam, DW2ModLauncher.Core.Services.Publishing.MarkUpToDate.Eligible(unsigned, true, false));
        }

        [Fact]
        public void VerifyQuick_SkipsFilesOlderThanTheSignature_WhereVerifyDoesNot()
        {
            ModInfo mod = OwnMod();
            Sign(mod, DateTime.UtcNow.AddMinutes(5));
            string dll = Path.Combine(mod.Folder, "Thing.dll");
            File.WriteAllBytes(dll, new byte[] { 9, 9, 9 });
            File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddHours(-1));

            Assert.Equal(SignatureStatus.Valid, ModSignature.VerifyQuick(mod.Folder).Status);
            Assert.Equal(SignatureStatus.Altered, ModSignature.Verify(mod.Folder).Status);

            File.SetLastWriteTimeUtc(dll, DateTime.UtcNow.AddHours(1));
            Assert.Equal(SignatureStatus.Altered, ModSignature.VerifyQuick(mod.Folder).Status);
        }

        [Fact]
        public void VerifyQuick_StillSeesAddedAndRemovedFiles()
        {
            ModInfo mod = OwnMod();
            Sign(mod, DateTime.UtcNow.AddMinutes(5));
            File.WriteAllText(Path.Combine(mod.Folder, "extra.txt"), "x");

            SignatureCheck added = ModSignature.VerifyQuick(mod.Folder);
            File.Delete(Path.Combine(mod.Folder, "extra.txt"));
            File.Delete(Path.Combine(mod.Folder, "Thing.dll"));
            SignatureCheck removed = ModSignature.VerifyQuick(mod.Folder);

            Assert.Contains("+ extra.txt", added.Problems);
            Assert.Contains("- Thing.dll", removed.Problems);
        }
    }
}
