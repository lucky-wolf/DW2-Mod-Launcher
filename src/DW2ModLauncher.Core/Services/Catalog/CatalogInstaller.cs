using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using DW2ModLauncher.Core.Services.Updates;

namespace DW2ModLauncher.Core.Services.Catalog
{
    /// <summary>Why a catalog mod could not be installed. The message is shown to the player.</summary>
    public class CatalogInstallException : Exception
    {
        public CatalogInstallException(string message) : base(message) { }
    }

    /// <summary>
    /// A part of a zip released in parts could not be downloaded, even after a second try. The parts before it are kept in <see cref="CatalogInstaller.PartsFolder"/>;
    /// downloading the entry again continues at this part, and <see cref="CatalogInstaller.DiscardParts"/> deletes them when the player gives up.
    /// </summary>
    public class CatalogDownloadInterruptedException : CatalogInstallException
    {
        /// <summary>The part that failed, counting from 1.</summary>
        public int Part { get; }
        public int Total { get; }
        /// <summary>How many parts are saved.</summary>
        public int Saved { get; }
        /// <summary>Why it failed.</summary>
        public string Problem { get; }

        public CatalogDownloadInterruptedException(int part, int total, int saved, string problem)
            : base("Part " + part + " of " + total + " could not be downloaded: " + problem + " (" + saved + " saved; trying again continues from this part.)")
        {
            Part = part;
            Total = total;
            Saved = saved;
            Problem = problem;
        }
    }

    /// <summary>
    /// Downloads a catalog entry's zip, checks it against the index (size and SHA-256), and installs it into the game's mods folder.
    /// Nothing in the mods folder changes until the zip has been downloaded, verified, unpacked and found to be a mod.
    /// </summary>
    public static class CatalogInstaller
    {
        /// <summary>Folders in the mods folder that start with this are the launcher's own work areas (a mod being installed): the mod scanner never lists them.</summary>
        public const string WorkPrefix = ".dw2ml-";

        /// <summary>Runs <paramref name="consume"/> on the bytes served at <paramref name="url"/>. Behind a delegate so tests need no network.</summary>
        public delegate Task Fetcher(string url, Func<Stream, Task> consume, CancellationToken token);

        private static async Task HttpFetch(string url, Func<Stream, Task> consume, CancellationToken token)
        {
            using (HttpResponseMessage response = await UpdateChecker.Client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token))
            {
                response.EnsureSuccessStatusCode();
                using (Stream source = await response.Content.ReadAsStreamAsync(token)) await consume(source);
            }
        }

        /// <summary>Where the parts of an entry's zip are kept while it downloads; a failed download leaves the finished parts here so the next try continues.</summary>
        public static string PartsFolder(CatalogEntry entry, string workDir)
        {
            return Path.Combine(workDir, entry.Id + "-" + entry.Version + ".parts");
        }

        /// <summary>Deletes what a download of this entry left behind (its saved parts).</summary>
        public static void DiscardParts(CatalogEntry entry, string workDir)
        {
            string folder = PartsFolder(entry, workDir);
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }

        /// <summary>
        /// Downloads the entry's zip into <paramref name="workDir"/> and returns its path. Throws <see cref="CatalogInstallException"/> if the launcher is too old for the mod or the file does not match the index.
        /// A zip released in parts is fetched part by part into <see cref="PartsFolder"/>; a part that fails is tried once more, and if it still fails the parts already fetched stay and
        /// <see cref="CatalogDownloadInterruptedException"/> is thrown, so a later call starts at the failed part. The parts are joined and the whole zip checked against the index.
        /// </summary>
        public static async Task<string> DownloadAsync(CatalogEntry entry, string launcherVersion, string workDir, IProgress<UpdateProgress> progress, CancellationToken token, Fetcher fetch = null)
        {
            if (entry.MinLauncherVersion != null && UpdateChecker.IsNewer(entry.MinLauncherVersion, launcherVersion))
                throw new CatalogInstallException("This mod needs launcher version " + entry.MinLauncherVersion + " or newer; this is " + launcherVersion + ".");
            Directory.CreateDirectory(workDir);
            fetch = fetch ?? HttpFetch;
            string zip = Path.Combine(workDir, entry.Id + "-" + entry.Version + ".zip");
            try
            {
                if (entry.Parts.Count == 0)
                {
                    (long size, string hash) = await DownloadFileAsync(fetch, entry.DownloadUrl, zip, 0, entry.Size, progress, token);
                    Verify(entry, size, hash);
                }
                else
                {
                    await DownloadPartsAsync(entry, workDir, progress, token, fetch);
                    JoinParts(entry, workDir, zip);
                }
                return zip;
            }
            catch
            {
                if (File.Exists(zip)) File.Delete(zip);
                throw;
            }
        }

        private static async Task<(long Size, string Sha256)> DownloadFileAsync(Fetcher fetch, string url, string path, long alreadyDone, long total, IProgress<UpdateProgress> progress, CancellationToken token)
        {
            long done = 0;
            string hash = null;
            await fetch(url, async source =>
            {
                using (FileStream target = File.Create(path))
                using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[81920];
                    int read;
                    while ((read = await source.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
                    {
                        await target.WriteAsync(buffer, 0, read, token);
                        sha.AppendData(buffer, 0, read);
                        done += read;
                        progress?.Report(new UpdateProgress { Done = alreadyDone + done, Total = total });
                    }
                    hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                }
            }, token);
            return (done, hash);
        }

        private static string PartPath(string folder, int index) { return Path.Combine(folder, (index + 1).ToString("000", System.Globalization.CultureInfo.InvariantCulture) + ".part"); }

        /// <summary>Whether a part kept from an earlier try is whole: right size, right hash. Checked again rather than trusted, since the file sat on disk between tries.</summary>
        private static bool PartIsIntact(string path, CatalogPart part)
        {
            if (new FileInfo(path).Length != part.Size) return false;
            using (FileStream stream = File.OpenRead(path))
                return string.Equals(Convert.ToHexString(SHA256.HashData(stream)), part.Sha256, StringComparison.OrdinalIgnoreCase);
        }

        private static async Task DownloadPartsAsync(CatalogEntry entry, string workDir, IProgress<UpdateProgress> progress, CancellationToken token, Fetcher fetch)
        {
            string folder = PartsFolder(entry, workDir);
            Directory.CreateDirectory(folder);
            long finished = 0;
            for (int i = 0; i < entry.Parts.Count; i++)
            {
                CatalogPart part = entry.Parts[i];
                string path = PartPath(folder, i);
                if (File.Exists(path))
                {
                    if (PartIsIntact(path, part))
                    {
                        finished += part.Size;
                        progress?.Report(new UpdateProgress { Done = finished, Total = entry.Size });
                        continue;
                    }
                    Diagnostics.Logger.Log("Catalog", "Saved part " + (i + 1) + " of " + entry.Id + " " + entry.Version + " is not whole; fetching it again.");
                    File.Delete(path);
                }
                string partial = path + ".partial";
                string problem = null;
                for (int attempt = 1; attempt <= 2; attempt++)
                {
                    try
                    {
                        (long size, string hash) = await DownloadFileAsync(fetch, part.Url, partial, finished, entry.Size, progress, token);
                        if (size != part.Size) throw new CatalogInstallException("it is " + size + " bytes but the catalog says " + part.Size);
                        if (!string.Equals(hash, part.Sha256, StringComparison.OrdinalIgnoreCase)) throw new CatalogInstallException("it does not match the catalog's checksum (got " + hash + ", expected " + part.Sha256 + ")");
                        File.Move(partial, path, true);
                        problem = null;
                        break;
                    }
                    catch (OperationCanceledException)
                    {
                        if (File.Exists(partial)) File.Delete(partial);
                        throw;
                    }
                    catch (Exception error) when (error is HttpRequestException || error is IOException || error is CatalogInstallException)
                    {
                        if (File.Exists(partial)) File.Delete(partial);
                        problem = error.Message;
                        Diagnostics.Logger.Log("Catalog", "Part " + (i + 1) + " of " + entry.Parts.Count + " of " + entry.Id + " " + entry.Version + ", try " + attempt + " of 2: " + error.Message);
                    }
                }
                if (problem != null) throw new CatalogDownloadInterruptedException(i + 1, entry.Parts.Count, i, problem);
                finished += part.Size;
            }
        }

        /// <summary>Joins the saved parts into <paramref name="zip"/> (each is deleted once copied, to save disk) and checks the whole against the index. Success or failure, the parts are gone afterwards.</summary>
        private static void JoinParts(CatalogEntry entry, string workDir, string zip)
        {
            string folder = PartsFolder(entry, workDir);
            try
            {
                long size = 0;
                string hash;
                using (FileStream target = File.Create(zip))
                using (IncrementalHash sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer = new byte[81920];
                    for (int i = 0; i < entry.Parts.Count; i++)
                    {
                        string path = PartPath(folder, i);
                        using (FileStream source = File.OpenRead(path))
                        {
                            int read;
                            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                target.Write(buffer, 0, read);
                                sha.AppendData(buffer, 0, read);
                                size += read;
                            }
                        }
                        File.Delete(path);
                    }
                    hash = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
                }
                Verify(entry, size, hash);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        /// <summary>Throws when the downloaded file is not the one the index describes.</summary>
        public static void Verify(CatalogEntry entry, long size, string sha256)
        {
            if (size != entry.Size)
                throw new CatalogInstallException("The download is " + size + " bytes but the catalog says " + entry.Size + ".");
            if (!string.Equals(sha256, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new CatalogInstallException("The download does not match the catalog's checksum (got " + sha256 + ", expected " + entry.Sha256 + ").");
        }

        /// <summary>
        /// Unpacks <paramref name="zip"/> and puts the mod in <paramref name="modsRoot"/>. The zip may hold the mod's files directly, or inside one folder of any name
        /// (a version may be part of it); either way they end up in a folder named <paramref name="modName"/>, or in <paramref name="existingFolder"/> when replacing
        /// an installed copy. The new mod is first copied completely into a work folder beside the target; only then does the old folder go to the recycle bin
        /// (so no old file is left behind) and the work folder is renamed into its place. Any failure before that leaves the installed copy untouched.
        /// The mod's own mod.json must be at the top.
        /// Returns the mod's folder. With <paramref name="entry"/>, the unpacked mod must not contradict it (see <see cref="VerifyIdentity"/>), checked before anything in the mods folder is touched.
        /// </summary>
        public static string Install(string zip, string modName, string modsRoot, string existingFolder, string stageDir, CatalogEntry entry = null)
        {
            if (string.IsNullOrWhiteSpace(modName) || modName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || modName == "." || modName == "..")
                throw new CatalogInstallException("\"" + modName + "\" cannot be used as a folder name.");
            string target = existingFolder ?? Path.Combine(modsRoot, modName);
            if (existingFolder == null && Directory.Exists(target))
                throw new CatalogInstallException("The folder " + target + " already exists and is not this mod, so it was left alone.");
            if (existingFolder != null && !Directory.Exists(existingFolder))
                throw new CatalogInstallException("The installed copy " + existingFolder + " is gone.");

            if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
            Directory.CreateDirectory(stageDir);
            string work = null;
            try
            {
                Extract(zip, stageDir);
                if (entry != null)
                {
                    VerifyIdentity(entry, stageDir);
                    VerifySignature(entry, stageDir);
                }
                // Copy the whole mod beside the target first (same volume, so the last step is a rename); nothing the game or launcher reads changes yet.
                work = Path.Combine(modsRoot, WorkPrefix + "install-" + Guid.NewGuid().ToString("N"));
                CopyTree(stageDir, work);
                if (existingFolder != null) RecycleBin.SendFolder(existingFolder);
                else if (Directory.Exists(target))
                    throw new CatalogInstallException("The folder " + target + " appeared while installing and is not this mod, so it was left alone.");
                Directory.Move(work, target);
                work = null;
                return target;
            }
            finally
            {
                if (work != null && Directory.Exists(work)) Directory.Delete(work, true);
                if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
            }
        }

        /// <summary>
        /// Throws when the unpacked mod's own dw2modlauncher.json names a <c>uid</c> or an <c>author</c> that differs from the catalog entry's: a zip that
        /// is not the mod the index described. A mod that names neither (released before identities existed) is accepted. An unreadable file is an error too.
        /// </summary>
        public static void VerifyIdentity(CatalogEntry entry, string folder)
        {
            string path = Path.Combine(folder, "dw2modlauncher.json");
            if (!File.Exists(path)) return;
            string uid = null;
            string author = null;
            try
            {
                using (JsonDocument document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
                {
                    if (document.RootElement.ValueKind != JsonValueKind.Object) throw new CatalogInstallException("The mod's dw2modlauncher.json is not a JSON object.");
                    foreach (JsonProperty property in document.RootElement.EnumerateObject())
                    {
                        if (property.Name.Equals("uid", StringComparison.OrdinalIgnoreCase)) uid = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString();
                        else if (property.Name.Equals("author", StringComparison.OrdinalIgnoreCase)) author = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.ToString();
                    }
                }
            }
            catch (JsonException error)
            {
                throw new CatalogInstallException("The mod's dw2modlauncher.json cannot be read: " + error.Message);
            }
            if (!string.IsNullOrWhiteSpace(uid) && !ModUid.Same(ModUid.Normalize(uid), entry.Uid))
                throw new CatalogInstallException("The download is not the mod the catalog lists: it names the identity " + uid.Trim() + " but the catalog says " + entry.Uid + ". Nothing was installed.");
            if (!string.IsNullOrWhiteSpace(author) && !string.Equals(author.Trim(), entry.Author?.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new CatalogInstallException("The download is not the mod the catalog lists: it names the author \"" + author.Trim() + "\" but the catalog says \"" + entry.Author + "\". Nothing was installed.");
        }

        /// <summary>
        /// Checks the unpacked mod's signature against what the catalog listed (docs/plans/mod-signing.md). A release the catalog lists as signed must carry a
        /// valid signature by exactly that key, for this uid, author and version. One the catalog lists as unsigned may carry none; but a signature that is
        /// there must be good, since a broken one means the files are not what their author published. Throws <see cref="CatalogInstallException"/>.
        /// </summary>
        public static void VerifySignature(CatalogEntry entry, string folder)
        {
            Signing.SignatureCheck check = Signing.ModSignature.Verify(folder);
            string Why() { return string.Join("; ", check.Problems.Take(5)) + (check.Problems.Count > 5 ? "; ..." : ""); }
            if (entry.Signer == null)
            {
                if (check.Status == Signing.SignatureStatus.Altered) throw new CatalogInstallException("The download carries a signature, but its files were changed after signing (" + Why() + "). Nothing was installed.");
                if (check.Status == Signing.SignatureStatus.Invalid) throw new CatalogInstallException("The download carries a signature that is not valid (" + Why() + "). Nothing was installed.");
                return;
            }
            string listed = "The catalog lists this release as signed by key " + Signing.AuthorKey.Fingerprint(entry.Signer.KeyId) + ", but ";
            if (check.Status == Signing.SignatureStatus.Unsigned) throw new CatalogInstallException(listed + "the download carries no signature. Nothing was installed.");
            if (check.Status == Signing.SignatureStatus.Invalid) throw new CatalogInstallException(listed + "its signature is not valid (" + Why() + "). Nothing was installed.");
            if (check.Status == Signing.SignatureStatus.Altered) throw new CatalogInstallException(listed + "its files were changed after signing (" + Why() + "). Nothing was installed.");
            if (!string.Equals(check.KeyId, entry.Signer.KeyId, StringComparison.OrdinalIgnoreCase))
                throw new CatalogInstallException(listed + "the download is signed by key " + Signing.AuthorKey.Fingerprint(check.KeyId) + ". Nothing was installed.");
            if (!ModUid.Same(check.Uid, entry.Uid)) throw new CatalogInstallException(listed + "the signature is for another mod (" + check.Uid + "). Nothing was installed.");
            if (!string.Equals(check.Author, entry.Author?.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new CatalogInstallException(listed + "the signature names the author \"" + check.Author + "\" and the catalog \"" + entry.Author + "\". Nothing was installed.");
            if (!string.Equals(check.SteamId, entry.Signer.SteamId, StringComparison.Ordinal))
                throw new CatalogInstallException(listed + "the signature names the Steam account " + (check.SteamId ?? "(none)") + " and the catalog " + (entry.Signer.SteamId ?? "(none)") + ". Nothing was installed.");
            if (!string.Equals(check.ModVersion, entry.Version?.Trim(), StringComparison.Ordinal))
                throw new CatalogInstallException(listed + "the signature is for version " + check.ModVersion + " and the catalog lists " + entry.Version + ". Nothing was installed.");
        }

        /// <summary>Unpacks the mod's files into <paramref name="destination"/> (without any wrapping folder), refusing anything that would land outside it.</summary>
        public static void Extract(string zip, string destination)
        {
            string root = Path.GetFullPath(destination).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            using (ZipArchive archive = ZipFile.OpenRead(zip))
            {
                List<(ZipArchiveEntry Entry, string[] Parts)> files = new List<(ZipArchiveEntry, string[])>();
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string name = entry.FullName;
                    if (name.Contains('\\')) throw new CatalogInstallException("The zip has an entry with a backslash in its name (" + name + ").");
                    if (name.EndsWith("/", StringComparison.Ordinal)) continue; // a folder; the files create theirs
                    string[] parts = name.Split('/');
                    if (name.StartsWith("/", StringComparison.Ordinal) || parts.Any(p => p.Length == 0 || p == ".." || p == "." || p.Contains(':')))
                        throw new CatalogInstallException("The zip has an unsafe entry name (" + name + ").");
                    files.Add((entry, parts));
                }

                int strip;
                if (files.Any(f => f.Parts.Length == 1 && string.Equals(f.Parts[0], "mod.json", StringComparison.OrdinalIgnoreCase))) strip = 0;
                else
                {
                    List<string> tops = files.Where(f => f.Parts.Length > 1).Select(f => f.Parts[0]).Distinct(StringComparer.Ordinal).ToList();
                    if (files.Any(f => f.Parts.Length == 1) || tops.Count != 1 || !files.Any(f => f.Parts.Length == 2 && string.Equals(f.Parts[1], "mod.json", StringComparison.OrdinalIgnoreCase)))
                        throw new CatalogInstallException("The zip is not a mod: there is no mod.json at its top, or inside its one folder.");
                    strip = 1;
                }

                foreach ((ZipArchiveEntry entry, string[] parts) in files)
                {
                    string path = Path.GetFullPath(Path.Combine(new[] { root }.Concat(parts.Skip(strip)).ToArray()));
                    if (!path.StartsWith(root, StringComparison.Ordinal))
                        throw new CatalogInstallException("The zip has an entry that would land outside the mod's folder (" + entry.FullName + ").");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    entry.ExtractToFile(path, false);
                }
            }
        }

        private static void CopyTree(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
            foreach (string file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), false);
        }
    }
}
