using System;
using System.IO;
using System.Linq;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services;
using DW2ModLauncher.Core.Services.Publishing;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class PublishedStateTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "dw2-published-" + Guid.NewGuid().ToString("N"));
        private string Content { get { return Path.Combine(root, "mod"); } }
        private string Data { get { return Path.Combine(root, "data"); } }

        public PublishedStateTests()
        {
            Directory.CreateDirectory(Path.Combine(Content, "sub"));
            File.WriteAllText(Path.Combine(Content, "mod.json"), "{}");
            File.WriteAllText(Path.Combine(Content, "sub", "a.txt"), "alpha");
        }

        public void Dispose() { Directory.Delete(root, true); }

        [Fact]
        public void Compare_IsClean_RightAfterCapture()
        {
            Assert.True(PublishedState.Compare(Content, PublishedState.Capture(Content)).IsClean);
        }

        [Fact]
        public void Compare_IgnoresTheHookManifest()
        {
            string hooks = Path.Combine(Content, "dw2modlauncher.hooks.json");
            File.WriteAllText(hooks, "{\"modVersion\":\"1.0.0\"}");
            PublishedManifest manifest = PublishedState.Capture(Content);
            Assert.DoesNotContain("dw2modlauncher.hooks.json", manifest.Files.Keys);

            // a record made before the file was ignored still lists it
            manifest.Files["dw2modlauncher.hooks.json"] = new PublishedFile { Size = 1, ModifiedUtcTicks = 1, Hash = "old" };
            File.WriteAllText(hooks, "{\"modVersion\":\"1.0.1\"}");
            Assert.True(PublishedState.Compare(Content, manifest).IsClean);
            File.Delete(hooks);
            Assert.True(PublishedState.Compare(Content, manifest).IsClean);
        }

        [Fact]
        public void Compare_IgnoresAChangedSignature()
        {
            string sig = Path.Combine(Content, "dw2modlauncher.sig.json");
            File.WriteAllText(sig, "{\"version\":\"1.0.69\"}");
            PublishedManifest manifest = PublishedState.Capture(Content);
            File.WriteAllText(sig, "{\"version\":\"1.0.70\",\"signedUtc\":\"later\"}");
            Assert.True(PublishedState.Compare(Content, manifest).IsClean);
        }

        [Fact]
        public void Compare_ReportsAddedRemovedAndModified()
        {
            PublishedManifest manifest = PublishedState.Capture(Content);
            File.WriteAllText(Path.Combine(Content, "new.txt"), "n");
            File.Delete(Path.Combine(Content, "mod.json"));
            File.WriteAllText(Path.Combine(Content, "sub", "a.txt"), "ALPHA");
            File.SetLastWriteTimeUtc(Path.Combine(Content, "sub", "a.txt"), DateTime.UtcNow.AddHours(1));

            PublishedChanges changes = PublishedState.Compare(Content, manifest);

            Assert.Equal(new[] { "new.txt" }, changes.Added);
            Assert.Equal(new[] { "mod.json" }, changes.Removed);
            Assert.Equal(new[] { "sub/a.txt" }, changes.Modified);
            Assert.Equal(3, changes.Count);
        }

        [Fact]
        public void MarkCurrent_AcceptsTheFolderButKeepsThePublishTime()
        {
            PublishedManifest recorded = PublishedState.Capture(Content);
            recorded.PublishedUtc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            PublishedState.Save("77", recorded, Data);
            File.WriteAllText(Path.Combine(Content, "sub", "a.txt"), "changed afterwards");
            Assert.False(PublishedState.Compare(Content, PublishedState.Load("77", Data)).IsClean);

            PublishedState.MarkCurrent("77", Content, Data);

            PublishedManifest after = PublishedState.Load("77", Data);
            Assert.True(PublishedState.Compare(Content, after).IsClean);
            Assert.Equal(recorded.PublishedUtc, after.PublishedUtc);
            File.WriteAllText(Path.Combine(Content, "sub", "b.txt"), "later still");
            Assert.Equal(new[] { "sub/b.txt" }, PublishedState.Compare(Content, after).Added);
        }

        [Fact]
        public void MarkCurrent_WithoutARecordThrows()
        {
            Assert.Throws<InvalidOperationException>(() => PublishedState.MarkCurrent("404", Content, Data));
        }

        [Fact]
        public void Compare_IgnoresTouchWithIdenticalContent()
        {
            PublishedManifest manifest = PublishedState.Capture(Content);
            File.SetLastWriteTimeUtc(Path.Combine(Content, "sub", "a.txt"), DateTime.UtcNow.AddHours(1));
            Assert.True(PublishedState.Compare(Content, manifest).IsClean);
        }

        [Fact]
        public void Compare_DetectsSameSizeEditWithNewTime()
        {
            PublishedManifest manifest = PublishedState.Capture(Content);
            string file = Path.Combine(Content, "sub", "a.txt");
            File.WriteAllText(file, "omega");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddHours(1));
            Assert.Equal(new[] { "sub/a.txt" }, PublishedState.Compare(Content, manifest).Modified);
        }

        [Fact]
        public void Compare_IgnoresLineEndingChangesInTextFiles_ButNotInBinaryFiles()
        {
            string text = Path.Combine(Content, "text.json");
            string binary = Path.Combine(Content, "data.bin");
            File.WriteAllBytes(text, System.Text.Encoding.UTF8.GetBytes("{\r\n  \"a\": 1\r\n}"));
            File.WriteAllBytes(binary, new byte[] { 0, 13, 10, 7 });
            PublishedManifest manifest = PublishedState.Capture(Content);

            File.WriteAllBytes(text, System.Text.Encoding.UTF8.GetBytes("{\n  \"a\": 1\n}"));
            File.SetLastWriteTimeUtc(text, DateTime.UtcNow.AddHours(1));
            File.WriteAllBytes(binary, new byte[] { 0, 10, 7 });
            File.SetLastWriteTimeUtc(binary, DateTime.UtcNow.AddHours(1));

            PublishedChanges changes = PublishedState.Compare(Content, manifest);
            Assert.Equal(new[] { "data.bin" }, changes.Modified);
        }

        [Fact]
        public void Compare_IgnoresHowJsonIsWritten_AndTheVersionInModJson()
        {
            string modJson = Path.Combine(Content, "mod.json");
            string other = Path.Combine(Content, "dw2modlauncher.json");
            File.WriteAllText(modJson, "{\"workshopId\":1,\"version\":\"1.0.2\",\"displayName\":\"A\"}");
            File.WriteAllText(other, "{\"uid\":\"x\",\"author\":\"me\"}");
            PublishedManifest manifest = PublishedState.Capture(Content);

            // another layout, key order, a byte order mark and no final newline; a new version number in mod.json
            File.WriteAllText(modJson, "{\n  \"displayName\": \"A\",\n  \"version\": \"1.0.3\",\n  \"workshopId\": 1\n}\n");
            File.WriteAllText(other, "﻿{ \"author\": \"me\", \"uid\": \"x\" }");
            File.SetLastWriteTimeUtc(modJson, DateTime.UtcNow.AddHours(1));
            File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddHours(1));
            Assert.True(PublishedState.Compare(Content, manifest).IsClean);

            // a real change still counts: a value, and a version in a json that is not the root mod.json
            File.WriteAllText(modJson, "{\"workshopId\":1,\"version\":\"1.0.3\",\"displayName\":\"B\"}");
            File.WriteAllText(other, "{\"uid\":\"y\",\"author\":\"me\"}");
            File.SetLastWriteTimeUtc(modJson, DateTime.UtcNow.AddHours(2));
            File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddHours(2));
            Assert.Equal(new[] { "dw2modlauncher.json", "mod.json" }, PublishedState.Compare(Content, manifest).Modified);
        }

        [Fact]
        public void Load_ReturnsNull_WithoutRecord_AndRoundTripsARecord()
        {
            Assert.Null(PublishedState.Load("123", Data));
            PublishedState.Record("123", Content, Data);
            PublishedManifest loaded = PublishedState.Load("123", Data);
            Assert.Equal(new[] { "mod.json", "sub/a.txt" }, loaded.Files.Keys.OrderBy(k => k, StringComparer.Ordinal));
            Assert.True(PublishedState.Compare(Content, loaded).IsClean);
        }

        [Fact]
        public void VersionWentOut_FollowsTheRecordedVersion()
        {
            Assert.False(PublishedState.VersionWentOut("55", "1.0.0", Data));
            PublishedState.Record("55", Content, Data, version: "1.0.0");
            Assert.True(PublishedState.VersionWentOut("55", "1.0.0", Data));
            Assert.False(PublishedState.VersionWentOut("55", "1.0.1", Data));
            PublishedState.Record("55", Content, Data);
            Assert.Equal("1.0.0", PublishedState.Load("55", Data).Version);
            PublishedState.MarkCurrent("55", Content, Data);
            Assert.Equal("1.0.0", PublishedState.Load("55", Data).Version);
        }

        [Fact]
        public void VersionWentOut_TakesARecordWithoutAVersionAsTheCurrentOne()
        {
            PublishedState.Record("56", Content, Data);
            Assert.True(PublishedState.VersionWentOut("56", "1.0.0", Data));
        }

        [Fact]
        public void Load_Throws_OnCorruptRecord()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PublishedState.GetRecordPath("9", Data)));
            File.WriteAllText(PublishedState.GetRecordPath("9", Data), "not json");
            Assert.Throws<InvalidDataException>(() => PublishedState.Load("9", Data));
        }

        [Fact]
        public void Evaluate_NeverPublishHasNoStatusOnAnyChannel()
        {
            ModInfo tool = new ModInfo { Folder = Content, NeverPublish = true, ReleaseRepo = "o/n", Uid = "6f9619ff-8b86-d011-b42d-00c04fc964ff" };
            Assert.Equal(PublishStatus.NotApplicable, PublishedState.Evaluate(tool, Data));
            Assert.Equal(PublishStatus.NotApplicable, PublishedState.EvaluateGitHub(tool, Data));
        }

        [Fact]
        public void Evaluate_ReportsEachStatus()
        {
            ModInfo local = new ModInfo { Folder = Content, WorkshopId = "77" };
            Assert.Equal(PublishStatus.Unpublished, PublishedState.Evaluate(new ModInfo { Folder = Content }, Data));
            Assert.Equal(PublishStatus.NotApplicable, PublishedState.Evaluate(new ModInfo { Folder = Content, IsWorkshop = true, Id = "77" }, Data));
            Assert.Equal(PublishStatus.Unknown, PublishedState.Evaluate(local, Data));

            PublishedState.Record("77", Content, Data);
            Assert.Equal(PublishStatus.Current, PublishedState.Evaluate(local, Data));

            File.WriteAllText(Path.Combine(Content, "new.txt"), "n");
            Assert.Equal(PublishStatus.Changed, PublishedState.Evaluate(local, Data));
            Assert.Equal(new[] { "+ new.txt" }, local.UnpublishedChanges);
        }
    }
}
