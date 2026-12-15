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
