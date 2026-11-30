using System;
using System.Collections.Generic;
using System.IO;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class NoCodeKindsTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "dw2ml-nocode-" + Guid.NewGuid().ToString("N"));

        public NoCodeKindsTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }

        [Fact]
        public void NoDll_IsADataMod_UnlessTheLauncherFileSaysFontLanguageOrArt()
        {
            File.WriteAllText(Path.Combine(root, "mod.json"), "{}");

            Assert.Equal(NoCodeKinds.Data, NoCodeKinds.Of(root, null, false));
            Assert.Equal(NoCodeKinds.Font, NoCodeKinds.Of(root, new LauncherMeta { font = "XLJapaneseFont" }, false));
            Assert.Equal(NoCodeKinds.Translation, NoCodeKinds.Of(root, new LauncherMeta { language = "ja" }, false));
            Assert.Equal(NoCodeKinds.Art, NoCodeKinds.Of(root, new LauncherMeta { tags = new List<string> { " Art " } }, false));
        }

        [Fact]
        public void AnyDll_OrAnInjectionOverride_OrABrokenLauncherFile_MeansNoMark()
        {
            Directory.CreateDirectory(Path.Combine(root, "sub"));
            File.WriteAllBytes(Path.Combine(root, "sub", "Thing.dll"), new byte[] { 1 });
            Assert.Null(NoCodeKinds.Of(root, null, false));

            File.Delete(Path.Combine(root, "sub", "Thing.dll"));
            Assert.Equal(NoCodeKinds.Data, NoCodeKinds.Of(root, null, false));
            Assert.Null(NoCodeKinds.Of(root, new LauncherMeta { injection = new LauncherInjection { dll = "Missing.dll" } }, false));
            Assert.Null(NoCodeKinds.Of(root, null, true));
            Assert.Null(NoCodeKinds.Of(Path.Combine(root, "gone"), null, false));
        }
    }
}
