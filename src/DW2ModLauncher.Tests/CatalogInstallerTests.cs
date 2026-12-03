using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DW2ModLauncher.Core.Services.Catalog;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class CatalogInstallerTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "dw2-installer-" + Guid.NewGuid().ToString("N"));

        public CatalogInstallerTests() { Directory.CreateDirectory(root); }

        public void Dispose() { Directory.Delete(root, true); }

        private string Zip(params string[] names)
        {
            string path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
                foreach (string name in names)
                    using (StreamWriter w = new StreamWriter(zip.CreateEntry(name).Open())) w.Write("x " + name);
            return path;
        }

        private string ZipWithLauncherJson(string json)
        {
            string path = Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip");
            using (ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                using (StreamWriter w = new StreamWriter(zip.CreateEntry("mod.json").Open())) w.Write("{}");
                using (StreamWriter w = new StreamWriter(zip.CreateEntry("dw2modlauncher.json").Open())) w.Write(json);
            }
            return path;
        }

        private static CatalogEntry Listed() { return new CatalogEntry { Uid = "6f1c2a3e-8b4d-4e5f-9a60-7b1d2c3e4f50", Author = "Mordachai" }; }

        [Fact]
        public void Install_WithEntry_AcceptsAMatchingOrAnUnstatedIdentity()
        {
            CatalogInstaller.Install(ZipWithLauncherJson("{ \"uid\": \"6F1C2A3E-8B4D-4E5F-9A60-7B1D2C3E4F50\", \"author\": \"mordachai\" }"), "A", Mods, null, Stage, Listed());
            CatalogInstaller.Install(ZipWithLauncherJson("{ \"tags\": [\"music\"] }"), "B", Mods, null, Stage, Listed());

            Assert.True(File.Exists(Path.Combine(Mods, "A", "mod.json")));
            Assert.True(File.Exists(Path.Combine(Mods, "B", "mod.json")));
        }

        [Fact]
        public void Install_WithEntry_RefusesAnotherUid_AndLeavesNothing()
        {
            CatalogInstallException error = Assert.Throws<CatalogInstallException>(() =>
                CatalogInstaller.Install(ZipWithLauncherJson("{ \"uid\": \"11111111-2222-4333-8444-555555555555\" }"), "A", Mods, null, Stage, Listed()));

            Assert.Contains("identity", error.Message);
            Assert.False(Directory.Exists(Path.Combine(Mods, "A")));
            Assert.False(Directory.Exists(Stage));
        }

        [Fact]
        public void Install_WithEntry_RefusesAnotherAuthor_AndKeepsTheInstalledCopyOnUpdate()
        {
            string installed = Path.Combine(Mods, "A");
            Directory.CreateDirectory(installed);
            File.WriteAllText(Path.Combine(installed, "old.txt"), "keep");

            CatalogInstallException error = Assert.Throws<CatalogInstallException>(() =>
                CatalogInstaller.Install(ZipWithLauncherJson("{ \"author\": \"Someone Else\" }"), "A", Mods, installed, Stage, Listed()));

            Assert.Contains("author", error.Message);
            Assert.Equal("keep", File.ReadAllText(Path.Combine(installed, "old.txt")));
        }

        [Fact]
        public void Install_WithEntry_AnUnreadableLauncherFileIsReported()
        {
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(ZipWithLauncherJson("{ not json"), "A", Mods, null, Stage, Listed()));
        }

        [Fact]
        public void Install_LeavesNoWorkFolderBehind_AndTheScannerIgnoresOne()
        {
            CatalogInstaller.Install(Zip("mod.json", "a.xml"), "My Mod", Mods, null, Stage);

            Assert.Equal(new[] { Path.Combine(Mods, "My Mod") }, Directory.GetDirectories(Mods));

            string work = Path.Combine(Mods, CatalogInstaller.WorkPrefix + "install-test");
            Directory.CreateDirectory(work);
            File.WriteAllText(Path.Combine(work, "mod.json"), "{ \"name\": \"Half\" }");
            Assert.All(DW2ModLauncher.Core.Services.ModScanner.ScanMods(Mods, false, key => key), m => Assert.DoesNotContain("install-test", m.Folder));
        }

        [Fact]
        public void Install_ABadZipLeavesNoWorkFolder()
        {
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("patches/a.xml"), "My Mod", Mods, null, Stage));

            Assert.Empty(Directory.GetDirectories(Mods));
        }

        private string Mods { get { string m = Path.Combine(root, "mods"); Directory.CreateDirectory(m); return m; } }

        private string Work { get { return Path.Combine(root, "work"); } }

        private string Stage { get { return Path.Combine(root, "stage"); } }

        [Fact]
        public void Install_ZipWithoutRootFolder()
        {
            string folder = CatalogInstaller.Install(Zip("mod.json", "patches/a.xml"), "My Mod", Mods, null, Stage);

            Assert.Equal(Path.Combine(Mods, "My Mod"), folder);
            Assert.True(File.Exists(Path.Combine(folder, "mod.json")));
            Assert.True(File.Exists(Path.Combine(folder, "patches", "a.xml")));
            Assert.False(Directory.Exists(Stage));
        }

        [Fact]
        public void Install_RootFolderOfAnyNameIsRemoved()
        {
            string folder = CatalogInstaller.Install(Zip("My Mod v1.2/mod.json", "My Mod v1.2/patches/a.xml"), "My Mod", Mods, null, Stage);

            Assert.True(File.Exists(Path.Combine(Mods, "My Mod", "mod.json")));
            Assert.True(File.Exists(Path.Combine(folder, "patches", "a.xml")));
            Assert.False(Directory.Exists(Path.Combine(Mods, "My Mod v1.2")));
        }

        [Fact]
        public void Install_ModWithOnlyAPatchesFolderIsNotMistakenForARoot()
        {
            // no mod.json at the top and none inside "patches": not a mod
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("patches/a.xml", "patches/b.xml"), "My Mod", Mods, null, Stage));
            Assert.False(Directory.Exists(Path.Combine(Mods, "My Mod")));
        }

        [Fact]
        public void Install_RefusesEntriesOutsideTheFolder()
        {
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json", "../evil.txt"), "My Mod", Mods, null, Stage));
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json", "/evil.txt"), "My Mod", Mods, null, Stage));
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json", "a/../../evil.txt"), "My Mod", Mods, null, Stage));
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json", "C:evil.txt"), "My Mod", Mods, null, Stage));
            Assert.False(Directory.Exists(Path.Combine(Mods, "My Mod")));
            Assert.False(File.Exists(Path.Combine(root, "evil.txt")));
        }

        [Fact]
        public void Install_LeavesAnUnrelatedFolderOfTheSameNameAlone()
        {
            string existing = Path.Combine(Mods, "My Mod");
            Directory.CreateDirectory(existing);
            File.WriteAllText(Path.Combine(existing, "mine.txt"), "keep");

            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json"), "My Mod", Mods, null, Stage));

            Assert.Equal("keep", File.ReadAllText(Path.Combine(existing, "mine.txt")));
        }

        [Fact]
        public void Install_RefusesAFolderNameThatIsAPath()
        {
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json"), "..", Mods, null, Stage));
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Install(Zip("mod.json"), "a/b", Mods, null, Stage));
        }

        [Fact]
        public void Verify_ChecksSizeAndHash()
        {
            CatalogEntry entry = new CatalogEntry { Size = 10, Sha256 = "ABCDEF" };

            CatalogInstaller.Verify(entry, 10, "abcdef");
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Verify(entry, 11, "abcdef"));
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.Verify(entry, 10, "abcdee"));
        }

        // ---- zips released in parts

        private static string Hex(byte[] bytes) { return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(); }

        /// <summary>An entry whose zip (the given bytes) is served as parts of <paramref name="partSize"/> bytes from fake addresses.</summary>
        private static (CatalogEntry Entry, Dictionary<string, byte[]> Served) SplitEntry(byte[] zip, int partSize)
        {
            CatalogEntry entry = new CatalogEntry { Id = "Big", Version = "1.0.0", Size = zip.Length, Sha256 = Hex(zip), DownloadUrl = "https://x/0" };
            Dictionary<string, byte[]> served = new Dictionary<string, byte[]>();
            for (int at = 0, n = 1; at < zip.Length; at += partSize, n++)
            {
                byte[] piece = zip.Skip(at).Take(partSize).ToArray();
                string url = "https://x/" + n;
                served[url] = piece;
                entry.Parts.Add(new CatalogPart { Url = url, Size = piece.Length, Sha256 = Hex(piece) });
            }
            return (entry, served);
        }

        private static CatalogInstaller.Fetcher Serve(Dictionary<string, byte[]> served, List<string> asked, Func<string, int, bool> fail = null)
        {
            return async (url, consume, token) =>
            {
                asked.Add(url);
                if (fail != null && fail(url, asked.Count(a => a == url))) throw new HttpRequestException("connection lost");
                using (MemoryStream stream = new MemoryStream(served[url])) await consume(stream);
            };
        }

        private static byte[] Bytes(int count) { return Enumerable.Range(0, count).Select(i => (byte)(i * 31 + 7)).ToArray(); }

        [Fact]
        public async Task Download_InParts_JoinsThemIntoTheZipAndLeavesNoParts()
        {
            byte[] zip = Bytes(1000);
            (CatalogEntry entry, Dictionary<string, byte[]> served) = SplitEntry(zip, 300);

            string path = await CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, new List<string>()));

            Assert.Equal(zip, File.ReadAllBytes(path));
            Assert.False(Directory.Exists(CatalogInstaller.PartsFolder(entry, Work)));
        }

        [Fact]
        public async Task Download_InParts_ARetriedPartSucceedsWithoutAskingThePlayer()
        {
            byte[] zip = Bytes(1000);
            (CatalogEntry entry, Dictionary<string, byte[]> served) = SplitEntry(zip, 300);
            List<string> asked = new List<string>();

            string path = await CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, asked, (url, time) => url == "https://x/2" && time == 1));

            Assert.Equal(zip, File.ReadAllBytes(path));
            Assert.Equal(new[] { "https://x/1", "https://x/2", "https://x/2", "https://x/3", "https://x/4" }, asked);
        }

        [Fact]
        public async Task Download_InParts_AFailedPartKeepsTheEarlierOnesAndTheNextTryStartsThere()
        {
            byte[] zip = Bytes(1000);
            (CatalogEntry entry, Dictionary<string, byte[]> served) = SplitEntry(zip, 300);
            List<string> asked = new List<string>();

            CatalogDownloadInterruptedException stopped = await Assert.ThrowsAsync<CatalogDownloadInterruptedException>(() =>
                CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, asked, (url, time) => url == "https://x/3")));

            Assert.Equal(3, stopped.Part);
            Assert.Equal(4, stopped.Total);
            Assert.Equal(2, stopped.Saved);
            Assert.Equal(new[] { "001.part", "002.part" }, Directory.GetFiles(CatalogInstaller.PartsFolder(entry, Work)).Select(Path.GetFileName).OrderBy(x => x));

            asked.Clear();
            string path = await CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, asked));

            Assert.Equal(new[] { "https://x/3", "https://x/4" }, asked);
            Assert.Equal(zip, File.ReadAllBytes(path));
            Assert.False(Directory.Exists(CatalogInstaller.PartsFolder(entry, Work)));
        }

        [Fact]
        public async Task Download_InParts_ASavedPartThatChangedOnDiskIsFetchedAgain()
        {
            byte[] zip = Bytes(1000);
            (CatalogEntry entry, Dictionary<string, byte[]> served) = SplitEntry(zip, 300);
            await Assert.ThrowsAsync<CatalogDownloadInterruptedException>(() =>
                CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, new List<string>(), (url, time) => url == "https://x/3")));
            File.WriteAllBytes(Path.Combine(CatalogInstaller.PartsFolder(entry, Work), "002.part"), new byte[300]);
            List<string> asked = new List<string>();

            string path = await CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, asked));

            Assert.Equal(new[] { "https://x/2", "https://x/3", "https://x/4" }, asked);
            Assert.Equal(zip, File.ReadAllBytes(path));
        }

        [Fact]
        public async Task Download_InParts_GivingUpDeletesTheSavedParts()
        {
            byte[] zip = Bytes(1000);
            (CatalogEntry entry, Dictionary<string, byte[]> served) = SplitEntry(zip, 300);
            await Assert.ThrowsAsync<CatalogDownloadInterruptedException>(() =>
                CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, new List<string>(), (url, time) => url == "https://x/2")));

            CatalogInstaller.DiscardParts(entry, Work);

            Assert.False(Directory.Exists(CatalogInstaller.PartsFolder(entry, Work)));
        }

        [Fact]
        public async Task Download_InParts_AWrongWholeChecksumIsRefusedAndNothingIsKept()
        {
            byte[] zip = Bytes(1000);
            (CatalogEntry entry, Dictionary<string, byte[]> served) = SplitEntry(zip, 300);
            entry.Sha256 = new string('a', 64);

            await Assert.ThrowsAsync<CatalogInstallException>(() => CatalogInstaller.DownloadAsync(entry, "9.9.9", Work, null, CancellationToken.None, Serve(served, new List<string>())));

            Assert.False(Directory.Exists(CatalogInstaller.PartsFolder(entry, Work)));
            Assert.Empty(Directory.GetFiles(Work));
        }
    }
}
