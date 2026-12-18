using System;
using System.IO;
using DW2ModLauncher.Core.Services;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class SaveGamesTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "dw2-savegames-" + Guid.NewGuid().ToString("N"));

        public SaveGamesTests() { Directory.CreateDirectory(root); }

        public void Dispose() { Directory.Delete(root, true); }

        private string Note(string text)
        {
            string own = Path.Combine(root, "data", "SavedGames");
            Directory.CreateDirectory(own);
            File.WriteAllText(Path.Combine(own, SaveGames.NoteName), text);
            return own;
        }

        [Fact]
        public void ManagedFolderIsTheOneTheNoteNames()
        {
            Note("Saves folder: D:/Vault\r\n\r\nSave Vault keeps them there.\r\n");
            Assert.Equal("D:/Vault", SaveGames.Folder(root, true, out bool managed));
            Assert.True(managed);
        }

        [Theory]
        [InlineData(@"Z:\home\me\Saved Games", "/home/me/Saved Games")]
        [InlineData(@"C:\users\steamuser\Documents\DW2\Saved Games", "compatdata/1531540/pfx/drive_c/users/steamuser/Documents/DW2/Saved Games")]
        [InlineData(@"D:\Vault", "compatdata/1531540/pfx/dosdevices/d:/Vault")]
        [InlineData("/already/a/host/path", "/already/a/host/path")]
        public void UnderProtonTheNotesWindowsPathIsMappedToTheHost(string named, string expected)
        {
            string mapped = SaveGames.ToHostPath(named, "/s/steamapps/common/Distant Worlds 2", hostIsWindows: false).Replace('\\', '/');
            // the prefix part is found with the test machine's path rules (a Windows machine puts a drive letter in front), so only what follows steamapps/ is compared
            Assert.Equal(expected, mapped.Contains("steamapps/") ? mapped.Substring(mapped.IndexOf("steamapps/") + "steamapps/".Length) : mapped);
        }

        [Fact]
        public void OnWindowsThePathIsLeftAlone()
        {
            Assert.Equal(@"D:\Vault", SaveGames.ToHostPath(@"D:\Vault", "C:/Steam/steamapps/common/Distant Worlds 2", hostIsWindows: true));
        }

        [Fact]
        public void WithoutAManagingModOrANoteTheGamesOwnFolderIsUsed()
        {
            string own = Note("Saves folder: D:/Vault");
            Assert.Equal(own, SaveGames.Folder(root, false, out bool managed));
            Assert.False(managed);
            File.Delete(Path.Combine(own, SaveGames.NoteName));
            Assert.Equal(own, SaveGames.Folder(root, true, out managed));
            Assert.False(managed);
        }

        [Fact]
        public void LatestIsTheNewestSaveOnly()
        {
            File.WriteAllText(Path.Combine(root, "a.DWGame"), "x");
            File.SetLastWriteTimeUtc(Path.Combine(root, "a.DWGame"), DateTime.UtcNow.AddDays(-2));
            File.WriteAllText(Path.Combine(root, "b.DWGame"), "x");
            File.WriteAllText(Path.Combine(root, "c.zip"), "x");
            Assert.Equal("b", SaveGames.LatestName(root));
        }
    }
}
