using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using DW2ModLauncher.Core.Models;
using DW2ModLauncher.Core.Services.Catalog;
using DW2ModLauncher.Core.Services.Publishing;
using DW2ModLauncher.Core.Services.Signing;
using Xunit;

namespace DW2ModLauncher.Tests
{
    public class ModSigningTests : IDisposable
    {
        private const string Uid = "6f1c2a3e-8b4d-4e5f-9a60-7b1d2c3e4f50";
        private static readonly DateTime When = new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);
        private readonly string root = Path.Combine(Path.GetTempPath(), "dw2ml-sign-" + Guid.NewGuid().ToString("N"));
        // One key for the whole class: generating one is cheap, but it keeps the intent plain.
        private static readonly AuthorKey Key = AuthorKey.Generate("Mordachai");

        public ModSigningTests() { Directory.CreateDirectory(root); }
        public void Dispose() { Directory.Delete(root, true); }

        private string MakeMod(string name = "Mod")
        {
            string folder = Path.Combine(root, name);
            Directory.CreateDirectory(Path.Combine(folder, "sub"));
            File.WriteAllText(Path.Combine(folder, "mod.json"), "{ \"name\": \"M\", \"version\": \"1.0.0\" }");
            File.WriteAllText(Path.Combine(folder, "dw2modlauncher.json"), "{ \"uid\": \"" + Uid + "\", \"author\": \"Mordachai\" }");
            File.WriteAllText(Path.Combine(folder, "sub", "data.xml"), "<a/>");
            File.WriteAllBytes(Path.Combine(folder, "Thing.dll"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllText(Path.Combine(folder, "changelog.txt"), "## Unreleased\n- x\n");
            return folder;
        }

        private static void Sign(string folder, AuthorKey key = null, string version = "1.0.0") { ModSignature.Sign(folder, key ?? Key, Uid, "Mordachai", version, When); }

        // ---- the key

        [Fact]
        public void Key_HasAStableIdFromItsPublicKey_AndReadsAsGroupsOfFour()
        {
            Assert.Equal(32, Key.KeyId.Length);
            Assert.Equal(Key.KeyId, AuthorKey.KeyIdOf(Key.PublicKey));
            Assert.Equal(Key.KeyId.Substring(0, 4) + " " + Key.KeyId.Substring(4, 4), AuthorKey.Fingerprint(Key.KeyId).Substring(0, 9));
        }

        [Fact]
        public void Export_ThenImport_GivesTheSameKey_AndTheOneThatSigns()
        {
            string file = Key.ExportEncrypted("correct horse battery");

            AuthorKey back = AuthorKey.Import(file, "correct horse battery");

            Assert.Equal(Key.KeyId, back.KeyId);
            Assert.Equal(Key.PublicKey, back.PublicKey);
            Assert.Equal("Mordachai", back.Author);
            string folder = MakeMod();
            Sign(folder, back);
            Assert.Equal(SignatureStatus.Valid, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void Export_NeverHoldsThePrivateKeyInTheClear()
        {
            string file = Key.ExportEncrypted("correct horse battery");
            Assert.DoesNotContain(Key.PrivateKey, file);
            Assert.Contains(Key.PublicKey, file);
        }

        [Fact]
        public void Export_RefusesAShortPassphrase()
        {
            Assert.Throws<ArgumentException>(() => Key.ExportEncrypted("short"));
            Assert.NotNull(AuthorKey.PassphraseProblem(""));
            Assert.Null(AuthorKey.PassphraseProblem("long enough"));
        }

        [Fact]
        public void Import_WrongPassphrase_SaysSo()
        {
            string file = Key.ExportEncrypted("correct horse battery");
            InvalidDataException error = Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file, "wrong horse battery"));
            Assert.Contains("passphrase is wrong", error.Message);
        }

        [Fact]
        public void Import_RefusesAFileWhoseKeyIdOrPublicKeyIsNotTheKeys()
        {
            AuthorKey other = AuthorKey.Generate("Other");
            JsonNode file = JsonNode.Parse(Key.ExportEncrypted("correct horse battery"));
            file["keyId"] = other.KeyId;
            Assert.Contains("key id", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), "correct horse battery")).Message);
            file = JsonNode.Parse(Key.ExportEncrypted("correct horse battery"));
            file["publicKey"] = other.PublicKey;
            Assert.Contains("public key", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), "correct horse battery")).Message);
        }

        [Fact]
        public void Import_RefusesOtherFormatsAndAlgorithms()
        {
            JsonNode file = JsonNode.Parse(Key.ExportEncrypted("correct horse battery"));
            file["alg"] = "RS256";
            Assert.Contains("RS256", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), "correct horse battery")).Message);
            Assert.Throws<InvalidDataException>(() => AuthorKey.Import("{ \"format\": \"something-else\" }", "correct horse battery"));
            Assert.Throws<InvalidDataException>(() => AuthorKey.Import("not json", "correct horse battery"));
        }

        [Fact]
        public void Store_SavesAndLoads_AndNoKeyIsNull_AndABrokenFileThrows()
        {
            string data = Path.Combine(root, "data");
            Assert.Null(AuthorKeyStore.Load(data));

            AuthorKeyStore.Save(data, Key);
            Assert.Equal(Key.KeyId, AuthorKeyStore.Load(data).KeyId);

            File.WriteAllText(AuthorKeyStore.PathIn(data), "{}");
            Assert.Throws<InvalidDataException>(() => AuthorKeyStore.Load(data));
        }

        // ---- signing and verifying

        [Fact]
        public void Unsigned_IsUnsigned_NotAProblem()
        {
            SignatureCheck check = ModSignature.Verify(MakeMod());
            Assert.Equal(SignatureStatus.Unsigned, check.Status);
            Assert.False(check.IsSigned);
        }

        [Fact]
        public void SignedFolder_Verifies_AndReportsWhoSignedIt()
        {
            string folder = MakeMod();
            Sign(folder);

            SignatureCheck check = ModSignature.Verify(folder);

            Assert.Equal(SignatureStatus.Valid, check.Status);
            Assert.True(check.Checked);
            Assert.Equal(Key.KeyId, check.KeyId);
            Assert.Equal("Mordachai", check.Author);
            Assert.Equal(Uid, check.Uid);
            Assert.Equal("1.0.0", check.ModVersion);
            Assert.Contains("sub/data.xml", check.Files.Keys);
            Assert.DoesNotContain(ModSignature.FileName, check.Files.Keys);
            Assert.DoesNotContain("changelog.txt", check.Files.Keys);
        }

        [Fact]
        public void ChangelogEditsAfterSigning_DoNotBreakIt()
        {
            string folder = MakeMod();
            Sign(folder);
            File.WriteAllText(Path.Combine(folder, "changelog.txt"), "## 1.0.0 (2026-11-30)\n- x\n");
            Assert.Equal(SignatureStatus.Valid, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void ChangedMissingAndExtraFiles_AreAltered_AndListed()
        {
            string folder = MakeMod();
            Sign(folder);
            File.WriteAllBytes(Path.Combine(folder, "Thing.dll"), new byte[] { 9 });
            File.Delete(Path.Combine(folder, "sub", "data.xml"));
            File.WriteAllText(Path.Combine(folder, "new.xml"), "<b/>");

            SignatureCheck check = ModSignature.Verify(folder);

            Assert.Equal(SignatureStatus.Altered, check.Status);
            Assert.Equal(new[] { "+ new.xml", "- sub/data.xml", "≠ Thing.dll" }.OrderBy(x => x, StringComparer.Ordinal), check.Problems.OrderBy(x => x, StringComparer.Ordinal));
            Assert.Equal(Key.KeyId, check.KeyId);
        }

        [Fact]
        public void EditedSignatureFields_AreInvalid()
        {
            foreach (string field in new[] { "author", "modVersion", "uid", "signedUtc" })
            {
                string folder = MakeMod(field);
                Sign(folder);
                string path = Path.Combine(folder, ModSignature.FileName);
                JsonNode json = JsonNode.Parse(File.ReadAllText(path));
                json[field] = field == "uid" ? "11111111-2222-4333-8444-555555555555" : json[field] + "x";
                File.WriteAllText(path, json.ToJsonString());

                Assert.Equal(SignatureStatus.Invalid, ModSignature.Verify(folder).Status);
            }
        }

        [Fact]
        public void ASignatureTransplantedToAnotherKeysClaim_IsInvalid()
        {
            string folder = MakeMod();
            Sign(folder);
            AuthorKey other = AuthorKey.Generate("Other");
            string path = Path.Combine(folder, ModSignature.FileName);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path));
            json["publicKey"] = other.PublicKey;
            json["keyId"] = other.KeyId;
            File.WriteAllText(path, json.ToJsonString());

            SignatureCheck check = ModSignature.Verify(folder);

            Assert.Equal(SignatureStatus.Invalid, check.Status);
            Assert.Contains("does not match", check.Problems[0]);
        }

        [Fact]
        public void AKeyIdThatIsNotThePublicKeys_IsInvalid()
        {
            string folder = MakeMod();
            Sign(folder);
            string path = Path.Combine(folder, ModSignature.FileName);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path));
            json["keyId"] = AuthorKey.Generate("Other").KeyId;
            File.WriteAllText(path, json.ToJsonString());

            Assert.Equal(SignatureStatus.Invalid, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void OtherAlgorithms_AreInvalid_NeverUnsigned()
        {
            string folder = MakeMod();
            Sign(folder);
            string path = Path.Combine(folder, ModSignature.FileName);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path));
            json["alg"] = "RS256";
            File.WriteAllText(path, json.ToJsonString());

            SignatureCheck check = ModSignature.Verify(folder);

            Assert.Equal(SignatureStatus.Invalid, check.Status);
            Assert.Contains("RS256", check.Problems[0]);
        }

        [Fact]
        public void GarbageSignatureFile_IsInvalid()
        {
            string folder = MakeMod();
            File.WriteAllText(Path.Combine(folder, ModSignature.FileName), "not json");
            Assert.Equal(SignatureStatus.Invalid, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void ReadClaim_HashesNothing_SoItNeverSeesAlteredFiles()
        {
            string folder = MakeMod();
            Sign(folder);
            File.WriteAllBytes(Path.Combine(folder, "Thing.dll"), new byte[] { 9 });

            SignatureCheck claim = ModSignature.ReadClaim(folder);

            Assert.False(claim.Checked);
            Assert.Equal(Key.KeyId, claim.KeyId);
            Assert.Equal("Mordachai", claim.Author);
            Assert.Equal(SignatureStatus.Altered, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void Sign_RefusesWhatCannotBeSigned()
        {
            string folder = MakeMod();
            Assert.Throws<InvalidDataException>(() => ModSignature.Sign(folder, Key, "not-a-uid", "Mordachai", "1.0.0", When));
            Assert.Throws<InvalidDataException>(() => ModSignature.Sign(folder, Key, Uid, " ", "1.0.0", When));
            Assert.Throws<InvalidDataException>(() => ModSignature.Sign(folder, Key, Uid, "Mordachai", "", When));
            Assert.Throws<InvalidDataException>(() => ModSignature.Sign(folder, Key, Uid, "Mord\nachai", "1.0.0", When));
            Assert.False(File.Exists(Path.Combine(folder, ModSignature.FileName)));
        }

        [Fact]
        public void EnsureSigned_KeepsAGoodSignatureAndResignsWhenAnythingChanged()
        {
            string folder = MakeMod();
            Assert.True(ModSignature.EnsureSigned(folder, Key, Uid, "Mordachai", "1.0.0", When));
            string first = File.ReadAllText(Path.Combine(folder, ModSignature.FileName));

            Assert.False(ModSignature.EnsureSigned(folder, Key, Uid, "Mordachai", "1.0.0", When.AddHours(1)));
            Assert.Equal(first, File.ReadAllText(Path.Combine(folder, ModSignature.FileName)));

            Assert.True(ModSignature.EnsureSigned(folder, Key, Uid, "Mordachai", "1.0.1", When));
            File.WriteAllText(Path.Combine(folder, "sub", "data.xml"), "<changed/>");
            Assert.True(ModSignature.EnsureSigned(folder, Key, Uid, "Mordachai", "1.0.1", When));
            Assert.True(ModSignature.EnsureSigned(folder, AuthorKey.Generate("Other"), Uid, "Mordachai", "1.0.1", When));
            Assert.Equal(SignatureStatus.Valid, ModSignature.Verify(folder).Status);
        }

        // ---- known signers

        [Fact]
        public void KnownSigners_FlagAnotherKeyUnderTheSameName_OnlyAfterTheFirstWasTrusted()
        {
            System.Collections.Generic.List<KnownSigner> known = new System.Collections.Generic.List<KnownSigner>();
            Assert.Empty(KnownSigners.OtherKeys(known, "Mordachai", "aaaa"));

            KnownSigners.Remember(known, "Mordachai", "aaaa");
            KnownSigners.Remember(known, "mordachai", "aaaa"); // same name, same key: once
            Assert.Single(known);
            Assert.Empty(KnownSigners.OtherKeys(known, "MORDACHAI", "aaaa"));
            Assert.Equal(new[] { "aaaa" }, KnownSigners.OtherKeys(known, "Mordachai", "bbbb"));
            Assert.Empty(KnownSigners.OtherKeys(known, "Someone else", "bbbb"));
        }

        // ---- installer

        private static CatalogEntry EntryFor(AuthorKey key, string version = "1.0.0", bool listSigned = true)
        {
            CatalogEntry entry = new CatalogEntry { Id = "mod", Uid = Uid, Name = "Mod", Version = version, Author = "Mordachai", DownloadUrl = "https://github.com/o/r/releases/download/x/x.zip" };
            entry.Kinds.Add("code");
            if (listSigned) entry.Signer = new CatalogSigner { Alg = "ES256", KeyId = key.KeyId, PublicKey = key.PublicKey };
            return entry;
        }

        [Fact]
        public void Installer_AcceptsASignedReleaseThatMatchesTheListing()
        {
            string folder = MakeMod();
            Sign(folder);
            CatalogInstaller.VerifySignature(EntryFor(Key), folder);
        }

        [Fact]
        public void Installer_RefusesAListedSignatureThatIsMissingWrongKeyOrAltered()
        {
            string unsigned = MakeMod("unsigned");
            Assert.Contains("no signature", Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(EntryFor(Key), unsigned)).Message);

            string signed = MakeMod("signed");
            Sign(signed);
            Assert.Contains("signed by key", Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(EntryFor(AuthorKey.Generate("Other")), signed)).Message);
            Assert.Contains("version 1.0.0", Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(EntryFor(Key, "2.0.0"), signed)).Message);

            File.WriteAllBytes(Path.Combine(signed, "Thing.dll"), new byte[] { 9 });
            Assert.Contains("changed after signing", Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(EntryFor(Key), signed)).Message);
        }

        [Fact]
        public void Installer_AnUnlistedSignature_MayBeAbsentOrGood_ButNeverBroken()
        {
            string plain = MakeMod("plain");
            CatalogInstaller.VerifySignature(EntryFor(Key, listSigned: false), plain);

            string good = MakeMod("good");
            Sign(good);
            CatalogInstaller.VerifySignature(EntryFor(Key, listSigned: false), good);

            File.WriteAllBytes(Path.Combine(good, "Thing.dll"), new byte[] { 9 });
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(EntryFor(Key, listSigned: false), good));
        }

        // ---- the index

        private static string IndexWith(string signedBy)
        {
            return "{ \"schema\": 1, \"generated\": \"2026-11-30T00:00:00Z\", \"mods\": [ { \"id\": \"mod\", \"uid\": \"" + Uid + "\", \"name\": \"Mod\", \"version\": \"1.0.0\", \"author\": \"Mordachai\","
                + " \"kinds\": [\"code\"], \"size\": 5, \"sha256\": \"" + new string('a', 64) + "\", \"downloadUrl\": \"https://github.com/o/r/x.zip\", \"publishedAt\": \"2026-11-30T00:00:00Z\"" + signedBy + " } ] }";
        }

        [Fact]
        public void Parser_ReadsSignedBy_AndAnEntryWithoutOneIsUnsigned()
        {
            CatalogEntry signed = CatalogParser.Parse(IndexWith(", \"signedBy\": { \"alg\": \"ES256\", \"keyId\": \"" + Key.KeyId + "\", \"publicKey\": \"" + Key.PublicKey + "\" }")).Entries[0];
            Assert.Equal(Key.KeyId, signed.Signer.KeyId);
            Assert.Null(CatalogParser.Parse(IndexWith("")).Entries[0].Signer);
        }

        [Fact]
        public void Parser_RejectsASignerThatIsOffAlgorithmOrKeyIdMismatch()
        {
            string other = AuthorKey.Generate("Other").KeyId;
            Assert.Contains("does not accept", Assert.Throws<FormatException>(() => CatalogParser.Parse(IndexWith(", \"signedBy\": { \"alg\": \"RS256\", \"keyId\": \"" + Key.KeyId + "\", \"publicKey\": \"" + Key.PublicKey + "\" }"))).Message);
            Assert.Contains("not the id", Assert.Throws<FormatException>(() => CatalogParser.Parse(IndexWith(", \"signedBy\": { \"alg\": \"ES256\", \"keyId\": \"" + other + "\", \"publicKey\": \"" + Key.PublicKey + "\" }"))).Message);
        }

        // ---- trust

        private static TrustedCatalogMod Record(CatalogEntry entry)
        {
            System.Collections.Generic.List<TrustedCatalogMod> list = new System.Collections.Generic.List<TrustedCatalogMod>();
            CatalogTrust.Trust(list, entry);
            return list[0];
        }

        [Fact]
        public void Trust_OfASignedMod_HoldsForThatKeyOnly()
        {
            AuthorKey other = AuthorKey.Generate("Other");
            System.Collections.Generic.List<TrustedCatalogMod> trusted = new System.Collections.Generic.List<TrustedCatalogMod>();
            CatalogTrust.Trust(trusted, EntryFor(Key));

            Assert.False(CatalogTrust.MustAsk(trusted, EntryFor(Key, "2.0.0")));
            Assert.True(CatalogTrust.MustAsk(trusted, EntryFor(other)));
            Assert.True(CatalogTrust.MustAsk(trusted, EntryFor(Key, listSigned: false)));
            Assert.Equal(Key.KeyId, CatalogTrust.KeyChanged(trusted, EntryFor(other)).KeyId);
            Assert.Equal(Key.KeyId, CatalogTrust.KeyChanged(trusted, EntryFor(Key, listSigned: false)).KeyId);
            Assert.Null(CatalogTrust.KeyChanged(trusted, EntryFor(Key)));
            Assert.Null(CatalogTrust.PreviousElsewhere(trusted, EntryFor(other))); // same source and author: a key change, not a move
        }

        [Fact]
        public void Trust_OfAnUnsignedMod_StillHoldsWhenItBecomesSigned()
        {
            System.Collections.Generic.List<TrustedCatalogMod> trusted = new System.Collections.Generic.List<TrustedCatalogMod>();
            CatalogTrust.Trust(trusted, EntryFor(Key, listSigned: false));

            Assert.False(CatalogTrust.MustAsk(trusted, EntryFor(Key)));
            Assert.Null(CatalogTrust.KeyChanged(trusted, EntryFor(Key)));
        }

        [Fact]
        public void Trust_AfterAKeyChange_KeepsBothAnswers()
        {
            AuthorKey other = AuthorKey.Generate("Other");
            System.Collections.Generic.List<TrustedCatalogMod> trusted = new System.Collections.Generic.List<TrustedCatalogMod>();
            CatalogTrust.Trust(trusted, EntryFor(Key));
            CatalogTrust.Trust(trusted, EntryFor(other));

            Assert.Equal(2, trusted.Count);
            Assert.False(CatalogTrust.MustAsk(trusted, EntryFor(Key)));
            Assert.False(CatalogTrust.MustAsk(trusted, EntryFor(other)));
        }

        [Fact]
        public void Trust_RecordKeepsItsKeyThroughSettingsRoundTrip()
        {
            Assert.Equal(Key.KeyId, Record(EntryFor(Key)).KeyId);
            Assert.Null(Record(EntryFor(Key, listSigned: false)).KeyId);
        }

        [Fact]
        public void SteamTrust_HoldsForTheKeyItWasGivenFor()
        {
            ModInfo mod = new ModInfo { Id = "123", ActiveToken = "steam/123", IsWorkshop = true };
            System.Collections.Generic.List<TrustedCatalogMod> trusted = new System.Collections.Generic.List<TrustedCatalogMod>();
            CatalogTrust.TrustSteam(trusted, mod, Key.KeyId);

            Assert.True(CatalogTrust.IsSteamTrusted(trusted, mod, Key.KeyId));
            Assert.False(CatalogTrust.IsSteamTrusted(trusted, mod, null));
            Assert.False(CatalogTrust.IsSteamTrusted(trusted, mod, AuthorKey.Generate("Other").KeyId));
            Assert.Equal(Key.KeyId, CatalogTrust.SteamKeyChanged(trusted, mod, null).KeyId);

            System.Collections.Generic.List<TrustedCatalogMod> old = new System.Collections.Generic.List<TrustedCatalogMod>();
            CatalogTrust.TrustSteam(old, mod);
            Assert.True(CatalogTrust.IsSteamTrusted(old, mod, Key.KeyId)); // trusted unsigned: signing later changes nothing
        }

        // ---- the release

        private static LauncherMeta Meta() { return new LauncherMeta { uid = Uid, author = "Mordachai" }; }
        private static ModPublishMetadata Metadata() { return new ModPublishMetadata { Version = "1.0.0", DisplayName = "Mod", ShortDescription = "d" }; }

        [Fact]
        public void Release_OfASignedFolder_CarriesTheSignatureAndNamesTheSigner()
        {
            string folder = MakeMod();
            Sign(folder);

            ReleasePackage package = ReleasePackager.Package(folder, Path.Combine(root, "out"), Metadata(), Meta(), null, When);

            JsonNode manifest = JsonNode.Parse(File.ReadAllText(package.ManifestPath));
            Assert.Equal(Key.KeyId, (string)manifest["signedBy"]["keyId"]);
            Assert.Equal("ES256", (string)manifest["signedBy"]["alg"]);
            Assert.Equal(Key.PublicKey, (string)manifest["signedBy"]["publicKey"]);
            // the whole signature rides along so the catalog can verify it without downloading the zip
            Assert.Equal(Key.KeyId, (string)manifest["signature"]["keyId"]);
            Assert.NotNull(manifest["signature"]["signature"]);
            Assert.NotNull(manifest["signature"]["files"]["mod.json"]);
            using (System.IO.Compression.ZipArchive zip = System.IO.Compression.ZipFile.OpenRead(package.ZipPath))
                Assert.Contains(zip.Entries, e => e.FullName == "Mod/" + ModSignature.FileName);
        }

        [Fact]
        public void Release_OfAnUnsignedFolder_HasNoSignedBy()
        {
            ReleasePackage package = ReleasePackager.Package(MakeMod(), Path.Combine(root, "out"), Metadata(), Meta(), null, When);
            Assert.Null(JsonNode.Parse(File.ReadAllText(package.ManifestPath))["signedBy"]);
        }

        [Fact]
        public void Release_RefusesAFolderWhoseSignatureNoLongerHolds()
        {
            string folder = MakeMod();
            Sign(folder);
            File.WriteAllBytes(Path.Combine(folder, "Thing.dll"), new byte[] { 9 });

            InvalidDataException error = Assert.Throws<InvalidDataException>(() => ReleasePackager.Package(folder, Path.Combine(root, "out"), Metadata(), Meta(), null, When));

            Assert.Contains("≠ Thing.dll", error.Message);
        }

        [Fact]
        public void ARealPackageVerifiesAfterInstallStyleUnpacking()
        {
            string folder = MakeMod();
            Sign(folder);
            ReleasePackage package = ReleasePackager.Package(folder, Path.Combine(root, "out"), Metadata(), Meta(), null, When);
            string unpacked = Path.Combine(root, "unpacked");

            CatalogInstaller.Extract(package.ZipPath, unpacked);

            Assert.Equal(SignatureStatus.Valid, ModSignature.Verify(unpacked).Status);
            CatalogInstaller.VerifySignature(EntryFor(Key), unpacked);
        }

        // ---- the Steam account a key can be linked to

        private const string SteamA = "76561198000000001";
        private const string SteamB = "76561198000000002";

        [Fact]
        public void Key_LinkedToSteam_CarriesItThroughExportImportAndTheStore()
        {
            AuthorKey linked = AuthorKey.Generate("Mordachai", SteamA);
            Assert.Equal(SteamA, linked.SteamId);

            Assert.Equal(SteamA, AuthorKey.Import(linked.ExportEncrypted("correct horse battery"), "correct horse battery").SteamId);
            string data = Path.Combine(root, "data");
            AuthorKeyStore.Save(data, linked);
            Assert.Equal(SteamA, AuthorKeyStore.Load(data).SteamId);
            Assert.Null(AuthorKey.Import(Key.ExportEncrypted("correct horse battery"), "correct horse battery").SteamId);
        }

        [Fact]
        public void Key_CanBeLinkedLater_ButNeverToAnotherAccount()
        {
            AuthorKey plain = AuthorKey.Generate("Mordachai");
            AuthorKey linked = plain.WithSteamId(SteamA);

            Assert.Equal(plain.KeyId, linked.KeyId);
            Assert.Same(linked, linked.WithSteamId(SteamA));
            Assert.Throws<InvalidOperationException>(() => linked.WithSteamId(SteamB));
            Assert.Throws<ArgumentException>(() => plain.WithSteamId("not-an-id"));
            Assert.Throws<ArgumentException>(() => AuthorKey.Generate("Mordachai", "123"));
        }

        [Fact]
        public void Import_RefusesASteamIdThatIsNotOne()
        {
            JsonNode file = JsonNode.Parse(Key.ExportEncrypted("correct horse battery"));
            file["steamId"] = "abc";
            Assert.Contains("steamId", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), "correct horse battery")).Message);
        }

        [Fact]
        public void Signature_NamesTheSteamAccount_AndCannotBeEditedToAnother()
        {
            AuthorKey linked = AuthorKey.Generate("Mordachai", SteamA);
            string folder = MakeMod();
            Sign(folder, linked);

            SignatureCheck check = ModSignature.Verify(folder);
            Assert.Equal(SignatureStatus.Valid, check.Status);
            Assert.Equal(SteamA, check.SteamId);

            string path = Path.Combine(folder, ModSignature.FileName);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path));
            json["steamId"] = SteamB;
            File.WriteAllText(path, json.ToJsonString());
            Assert.Equal(SignatureStatus.Invalid, ModSignature.Verify(folder).Status);

            ((JsonObject)json).Remove("steamId");
            File.WriteAllText(path, json.ToJsonString());
            Assert.Equal(SignatureStatus.Invalid, ModSignature.Verify(folder).Status); // taking the account out breaks it too
        }

        [Fact]
        public void LinkingTheKeyAfterSigning_MakesTheNextPublishSignAnew()
        {
            string folder = MakeMod();
            Assert.True(ModSignature.EnsureSigned(folder, Key, Uid, "Mordachai", "1.0.0", When));
            Assert.False(ModSignature.EnsureSigned(folder, Key, Uid, "Mordachai", "1.0.0", When));

            AuthorKey linked = Key.WithSteamId(SteamA);
            Assert.True(ModSignature.EnsureSigned(folder, linked, Uid, "Mordachai", "1.0.0", When));
            Assert.Equal(SteamA, ModSignature.Verify(folder).SteamId);
        }

        [Fact]
        public void Release_OfALinkedKey_NamesTheAccountInSignedBy()
        {
            AuthorKey linked = AuthorKey.Generate("Mordachai", SteamA);
            string folder = MakeMod();
            Sign(folder, linked);

            ReleasePackage package = ReleasePackager.Package(folder, Path.Combine(root, "out"), Metadata(), Meta(), null, When);

            Assert.Equal(SteamA, (string)JsonNode.Parse(File.ReadAllText(package.ManifestPath))["signedBy"]["steamId"]);
        }

        [Fact]
        public void Installer_RefusesAListingThatNamesAnotherSteamAccountThanTheSignature()
        {
            AuthorKey linked = AuthorKey.Generate("Mordachai", SteamA);
            string folder = MakeMod();
            Sign(folder, linked);
            CatalogEntry entry = EntryFor(linked);
            entry.Signer.SteamId = SteamA;
            CatalogInstaller.VerifySignature(entry, folder);

            entry.Signer.SteamId = SteamB;
            Assert.Contains("Steam account", Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(entry, folder)).Message);
            entry.Signer.SteamId = null;
            Assert.Throws<CatalogInstallException>(() => CatalogInstaller.VerifySignature(entry, folder));
        }

        [Fact]
        public void Parser_ReadsTheSteamAccountOfSignedBy_AndRefusesABadOne()
        {
            string good = ", \"signedBy\": { \"alg\": \"ES256\", \"keyId\": \"" + Key.KeyId + "\", \"publicKey\": \"" + Key.PublicKey + "\", \"steamId\": \"" + SteamA + "\" }";
            Assert.Equal(SteamA, CatalogParser.Parse(IndexWith(good)).Entries[0].Signer.SteamId);
            Assert.Contains("steamId", Assert.Throws<FormatException>(() => CatalogParser.Parse(IndexWith(good.Replace(SteamA, "12")))).Message);
        }

        [Fact]
        public void KnownSigners_SeeASteamAccountClaimedByAnotherKey_AndAKeyThatChangedAccounts()
        {
            System.Collections.Generic.List<KnownSigner> known = new System.Collections.Generic.List<KnownSigner>();
            KnownSigners.Remember(known, "Mordachai", "aaaa", SteamA);

            Assert.Empty(KnownSigners.OtherKeysForSteamId(known, SteamA, "aaaa"));
            Assert.Equal(new[] { "aaaa" }, KnownSigners.OtherKeysForSteamId(known, SteamA, "bbbb"));
            Assert.Empty(KnownSigners.OtherSteamIdsForKey(known, "aaaa", SteamA));
            Assert.Equal(new[] { SteamA }, KnownSigners.OtherSteamIdsForKey(known, "aaaa", SteamB));
            Assert.Empty(KnownSigners.OtherSteamIdsForKey(known, "cccc", SteamB));
        }

        [Fact]
        public void KnownSigners_AKeyRememberedWithoutAnAccount_GetsOneWhenItFirstNamesOne_NeverChangedAfter()
        {
            System.Collections.Generic.List<KnownSigner> known = new System.Collections.Generic.List<KnownSigner>();
            KnownSigners.Remember(known, "Mordachai", "aaaa");
            KnownSigners.Remember(known, "mordachai", "aaaa", SteamA);
            KnownSigners.Remember(known, "Mordachai", "aaaa", SteamB);

            Assert.Single(known);
            Assert.Equal(SteamA, known[0].SteamId);
        }

        // ---- key succession

        private static readonly DateTime Later = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void Handover_IsSignedByTheOldKey_AndVerifiesOnItsOwn()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey newKey = AuthorKey.Generate("Mordachai");

            KeySuccession handover = KeySuccession.Create(oldKey, newKey, Later);

            Assert.True(handover.Verifies(out string problem), problem);
            Assert.Equal(oldKey.KeyId, handover.FromKeyId);
            Assert.Equal(newKey.KeyId, handover.ToKeyId);
            Assert.Throws<InvalidOperationException>(() => KeySuccession.Create(oldKey, oldKey, Later));
        }

        [Fact]
        public void Handover_CannotBeRedirectedToAnotherKeyOrAltered()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            KeySuccession handover = KeySuccession.Create(oldKey, AuthorKey.Generate("Mordachai"), Later);

            handover.ToKeyId = AuthorKey.Generate("Thief").KeyId;
            Assert.False(handover.Verifies(out string redirected));
            Assert.Contains("signature", redirected);

            KeySuccession other = KeySuccession.Create(oldKey, AuthorKey.Generate("Mordachai"), Later);
            other.Author = "Someone else";
            Assert.False(other.Verifies(out _));

            KeySuccession wrongKey = KeySuccession.Create(oldKey, AuthorKey.Generate("Mordachai"), Later);
            wrongKey.FromPublicKey = AuthorKey.Generate("Thief").PublicKey;
            Assert.False(wrongKey.Verifies(out string id));
            Assert.Contains("id", id);
        }

        [Fact]
        public void Handover_ChainsAreFollowedBackToEveryEarlierKey()
        {
            AuthorKey k0 = AuthorKey.Generate("M");
            AuthorKey k1 = AuthorKey.Generate("M").TakingOverFrom(k0, Later);
            AuthorKey k2 = AuthorKey.Generate("M").TakingOverFrom(k1, Later);

            Assert.Equal(2, k2.Successions.Count); // the one that led to k1 comes along
            Assert.Equal(new[] { k1.KeyId, k0.KeyId }, KeySuccession.PredecessorsOf(k2.KeyId, k2.Successions));
            Assert.Equal(new[] { k0.KeyId }, KeySuccession.PredecessorsOf(k1.KeyId, k2.Successions));
            Assert.Empty(KeySuccession.PredecessorsOf(k0.KeyId, k2.Successions));
            Assert.Empty(KeySuccession.PredecessorsOf(AuthorKey.Generate("Other").KeyId, k2.Successions));
        }

        [Fact]
        public void Key_KeepsItsHandoversThroughExportImportAndTheStore()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey next = AuthorKey.Generate("Mordachai", SteamA).TakingOverFrom(oldKey, Later);

            AuthorKey imported = AuthorKey.Import(next.ExportEncrypted("correct horse battery"), "correct horse battery");
            Assert.Equal(next.KeyId, imported.KeyId);
            Assert.Single(imported.Successions);
            Assert.Equal(oldKey.KeyId, imported.Successions[0].FromKeyId);

            string data = Path.Combine(root, "data");
            AuthorKeyStore.Save(data, next);
            Assert.Equal(oldKey.KeyId, AuthorKeyStore.Load(data).Successions[0].FromKeyId);
            Assert.Equal(SteamA, AuthorKeyStore.Load(data).WithSteamId(SteamA).SteamId);
            Assert.Single(AuthorKeyStore.Load(data).Successions);
        }

        [Fact]
        public void Key_RefusesAFileWhoseHandoverDoesNotHoldOrDoesNotLeadToIt()
        {
            AuthorKey oldKey = AuthorKey.Generate("M");
            AuthorKey next = AuthorKey.Generate("M").TakingOverFrom(oldKey, Later);
            JsonNode file = JsonNode.Parse(next.ExportEncrypted("correct horse battery"));
            file["successions"][0]["signature"] = Convert.ToBase64String(new byte[64]);
            Assert.Contains("does not hold", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), "correct horse battery")).Message);

            JsonNode elsewhere = JsonNode.Parse(AuthorKey.Generate("M").ExportEncrypted("correct horse battery"));
            elsewhere["successions"] = JsonNode.Parse(next.ExportEncrypted("correct horse battery"))["successions"].DeepClone();
            Assert.Contains("lead to this key", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(elsewhere.ToJsonString(), "correct horse battery")).Message);
        }

        [Fact]
        public void Signature_CarriesTheHandovers_AndABadOneProvesNothingButDoesNotBreakIt()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey next = AuthorKey.Generate("Mordachai").TakingOverFrom(oldKey, Later);
            string folder = MakeMod();
            Sign(folder, next);

            SignatureCheck check = ModSignature.Verify(folder);
            Assert.Equal(SignatureStatus.Valid, check.Status);
            Assert.Single(check.Successions);
            Assert.Empty(check.SuccessionProblems);

            string path = Path.Combine(folder, ModSignature.FileName);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path));
            json["successions"][0]["toKeyId"] = AuthorKey.Generate("Thief").KeyId;
            File.WriteAllText(path, json.ToJsonString());

            SignatureCheck tampered = ModSignature.Verify(folder);
            Assert.Equal(SignatureStatus.Valid, tampered.Status); // the mod's own signature still holds
            Assert.Empty(tampered.Successions);
            Assert.Single(tampered.SuccessionProblems);
        }

        [Fact]
        public void Signature_AHandoverToSomeoneElsesKeyIsNotUsed()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey theirs = AuthorKey.Generate("Other").TakingOverFrom(oldKey, Later);
            string folder = MakeMod();
            Sign(folder, Key);
            string path = Path.Combine(folder, ModSignature.FileName);
            JsonNode json = JsonNode.Parse(File.ReadAllText(path));
            json["successions"] = new JsonArray(theirs.Successions[0].ToJson()); // a real handover, but to another key than the one that signed
            File.WriteAllText(path, json.ToJsonString());

            SignatureCheck check = ModSignature.Verify(folder);

            Assert.Empty(check.Successions);
            Assert.Contains("not to the signing key", check.SuccessionProblems[0]);
        }

        [Fact]
        public void EnsureSigned_SignsAnewWhenTheKeyGainedAHandover()
        {
            string folder = MakeMod();
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            Assert.True(ModSignature.EnsureSigned(folder, oldKey, Uid, "Mordachai", "1.0.0", When));
            AuthorKey next = AuthorKey.Generate("Mordachai").TakingOverFrom(oldKey, Later);
            Assert.True(ModSignature.EnsureSigned(folder, next, Uid, "Mordachai", "1.0.0", When));
            Assert.False(ModSignature.EnsureSigned(folder, next, Uid, "Mordachai", "1.0.0", When));
            Assert.Single(ModSignature.Verify(folder).Successions);
        }

        [Fact]
        public void Follow_MovesTrustAndKnownAuthorsToTheNewKey_AndOnlyThoseOfTheOldOne()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey next = AuthorKey.Generate("Mordachai").TakingOverFrom(oldKey, Later);
            System.Collections.Generic.List<TrustedCatalogMod> trusted = new System.Collections.Generic.List<TrustedCatalogMod>
            {
                new TrustedCatalogMod { Uid = "a", Author = "Mordachai", Source = "x", KeyId = oldKey.KeyId },
                new TrustedCatalogMod { Uid = "b", Author = "Someone", Source = "x", KeyId = "cccc" },
                new TrustedCatalogMod { Uid = "c", Author = "Mordachai", Source = "x" }
            };
            System.Collections.Generic.List<KnownSigner> known = new System.Collections.Generic.List<KnownSigner>
            {
                new KnownSigner { Author = "Mordachai", KeyId = oldKey.KeyId, SteamId = SteamA },
                new KnownSigner { Author = "Someone", KeyId = "cccc" }
            };

            System.Collections.Generic.List<string> moved = KeySuccession.Follow(trusted, known, next.KeyId, next.Successions);

            Assert.Equal(new[] { oldKey.KeyId }, moved);
            Assert.Equal(next.KeyId, trusted[0].KeyId);
            Assert.Equal("cccc", trusted[1].KeyId);
            Assert.Null(trusted[2].KeyId);
            Assert.Equal(next.KeyId, known[0].KeyId);
            Assert.Equal(SteamA, known[0].SteamId);
            Assert.Equal("cccc", known[1].KeyId);
            Assert.Empty(KeySuccession.Follow(trusted, known, next.KeyId, next.Successions)); // nothing left to move: nothing to say
        }

        [Fact]
        public void Follow_MergesWithAnAuthorEntryTheNewKeyAlreadyHas()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey next = AuthorKey.Generate("Mordachai").TakingOverFrom(oldKey, Later);
            System.Collections.Generic.List<KnownSigner> known = new System.Collections.Generic.List<KnownSigner>
            {
                new KnownSigner { Author = "Mordachai", KeyId = oldKey.KeyId, SteamId = SteamA },
                new KnownSigner { Author = "Mordachai", KeyId = next.KeyId }
            };

            KeySuccession.Follow(new System.Collections.Generic.List<TrustedCatalogMod>(), known, next.KeyId, next.Successions);

            Assert.Single(known);
            Assert.Equal(next.KeyId, known[0].KeyId);
            Assert.Equal(SteamA, known[0].SteamId);
        }

        [Fact]
        public void Release_NamesTheHandoversInSignedBy_AndTheIndexReadsThem()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey next = AuthorKey.Generate("Mordachai").TakingOverFrom(oldKey, Later);
            string folder = MakeMod();
            Sign(folder, next);
            ReleasePackage package = ReleasePackager.Package(folder, Path.Combine(root, "out"), Metadata(), Meta(), null, When);
            JsonNode manifest = JsonNode.Parse(File.ReadAllText(package.ManifestPath));
            Assert.Equal(oldKey.KeyId, (string)manifest["signedBy"]["successions"][0]["fromKeyId"]);

            string signedBy = ", \"signedBy\": " + manifest["signedBy"].ToJsonString();
            CatalogEntry entry = CatalogParser.Parse(IndexWith(signedBy)).Entries[0];
            Assert.Single(entry.Signer.Successions);

            JsonNode bad = JsonNode.Parse(manifest["signedBy"].ToJsonString());
            bad["successions"][0]["toKeyId"] = AuthorKey.Generate("Thief").KeyId;
            Assert.Empty(CatalogParser.Parse(IndexWith(", \"signedBy\": " + bad.ToJsonString())).Entries[0].Signer.Successions); // proves nothing, so it is left out
        }

        [Fact]
        public void Index_ReadsTheOwnersApprovedKeyMoves_AndRefusesBadOnes()
        {
            string with(string moves) { return IndexWith("").Replace("\"mods\"", "\"keySuccessors\": " + moves + ", \"mods\""); }
            string a = new string('a', 32), b = new string('b', 32);

            Assert.Equal(b, CatalogParser.Parse(with("{ \"" + a + "\": \"" + b + "\" }")).KeySuccessors[a]);
            Assert.Throws<FormatException>(() => CatalogParser.Parse(with("{ \"nope\": \"" + b + "\" }")));
        }

        // ---- the key at rest: encrypted for the Windows user on Windows, owner-only plain text elsewhere

        [Fact]
        public void Store_OnWindows_IsEncryptedAtRest_AndLoadsBack()
        {
            if (!OperatingSystem.IsWindows()) return; // DPAPI is Windows only; the plain path is tested below
            string data = Path.Combine(root, "data");
            AuthorKey linked = AuthorKey.Generate("Mordachai", SteamA);
            AuthorKeyStore.Save(data, linked);

            string onDisk = File.ReadAllText(AuthorKeyStore.PathIn(data));
            Assert.True(AuthorKeyStore.IsProtected(data));
            Assert.DoesNotContain(linked.PrivateKey, onDisk);
            Assert.DoesNotContain(linked.PublicKey, onDisk); // the whole record is sealed, not just the private half
            AuthorKey back = AuthorKeyStore.Load(data);
            Assert.Equal(linked.KeyId, back.KeyId);
            Assert.Equal(SteamA, back.SteamId);
            string folder = MakeMod();
            ModSignature.Sign(folder, back, Uid, "Mordachai", "1.0.0", When);
            Assert.Equal(SignatureStatus.Valid, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void Store_OnWindows_ProtectsAPlainFileFromAnEarlierVersionTheFirstTimeItLoads()
        {
            if (!OperatingSystem.IsWindows()) return;
            string data = Path.Combine(root, "data");
            Directory.CreateDirectory(Path.GetDirectoryName(AuthorKeyStore.PathIn(data)));
            File.WriteAllText(AuthorKeyStore.PathIn(data), Key.GetType().GetMethod("ToStoreText", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(Key, null).ToString());
            Assert.False(AuthorKeyStore.IsProtected(data));

            Assert.Equal(Key.KeyId, AuthorKeyStore.Load(data).KeyId);

            Assert.True(AuthorKeyStore.IsProtected(data));
            Assert.DoesNotContain(Key.PrivateKey, File.ReadAllText(AuthorKeyStore.PathIn(data)));
        }

        [Fact]
        public void Store_OnWindows_DamagedProtectedDataIsAnErrorThatPointsToImport_NeverNoKey()
        {
            if (!OperatingSystem.IsWindows()) return;
            string data = Path.Combine(root, "data");
            AuthorKeyStore.Save(data, Key);
            JsonNode file = JsonNode.Parse(File.ReadAllText(AuthorKeyStore.PathIn(data)));
            file["data"] = Convert.ToBase64String(new byte[64]);
            File.WriteAllText(AuthorKeyStore.PathIn(data), file.ToJsonString());

            InvalidDataException error = Assert.Throws<InvalidDataException>(() => AuthorKeyStore.Load(data));

            Assert.Contains("Import key", error.Message);
        }

        [Fact]
        public void Store_OffWindows_IsPlainText_ReadableOnlyByItsOwner()
        {
            if (OperatingSystem.IsWindows()) return;
            string data = Path.Combine(root, "data");
            AuthorKeyStore.Save(data, Key);

            Assert.False(AuthorKeyStore.IsProtected(data));
            Assert.Contains(Key.PrivateKey, File.ReadAllText(AuthorKeyStore.PathIn(data)));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(AuthorKeyStore.PathIn(data)));
            Assert.Equal(Key.KeyId, AuthorKeyStore.Load(data).KeyId);
        }

        [Fact]
        public void Store_OffWindows_ARestoredWindowsFileIsRefusedWithAWayOut()
        {
            if (OperatingSystem.IsWindows()) return;
            string data = Path.Combine(root, "data");
            Directory.CreateDirectory(Path.GetDirectoryName(AuthorKeyStore.PathIn(data)));
            File.WriteAllText(AuthorKeyStore.PathIn(data), "{ \"format\": \"" + AuthorKeyStore.ProtectedFormat + "\", \"protection\": \"dpapi-current-user\", \"data\": \"AAAA\" }");

            Assert.Contains("Import key", Assert.Throws<InvalidDataException>(() => AuthorKeyStore.Load(data)).Message);
        }

        // ---- an export with no passphrase (for a password manager)

        [Fact]
        public void UnprotectedExport_RoundTripsWithNoPassphrase_IncludingTheSteamLinkAndHandovers()
        {
            AuthorKey oldKey = AuthorKey.Generate("Mordachai");
            AuthorKey next = AuthorKey.Generate("Mordachai", SteamA).TakingOverFrom(oldKey, DateTime.UtcNow);
            string file = next.ExportUnprotected();

            Assert.False(AuthorKey.NeedsPassphrase(file));
            AuthorKey back = AuthorKey.Import(file, null);
            Assert.Equal(next.KeyId, back.KeyId);
            Assert.Equal(SteamA, back.SteamId);
            Assert.Single(back.Successions);
            string folder = MakeMod();
            ModSignature.Sign(folder, back, Uid, "Mordachai", "1.0.0", When);
            Assert.Equal(SignatureStatus.Valid, ModSignature.Verify(folder).Status);
        }

        [Fact]
        public void UnprotectedExport_HoldsThePrivateKeyAsItIs_AndAProtectedOneNeverDoes()
        {
            Assert.Contains(Key.PrivateKey, Key.ExportUnprotected());
            Assert.DoesNotContain(Key.PrivateKey, Key.ExportEncrypted("correct horse battery"));
            Assert.True(AuthorKey.NeedsPassphrase(Key.ExportEncrypted("correct horse battery")));
            Assert.True(AuthorKey.NeedsPassphrase("not json"));
        }

        [Fact]
        public void UnprotectedExport_IsRefusedWhenItsPartsDoNotBelongTogether()
        {
            AuthorKey other = AuthorKey.Generate("Other");
            JsonNode file = JsonNode.Parse(Key.ExportUnprotected());
            file["privateKey"] = other.PrivateKey;
            Assert.Contains("public key", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), null)).Message);

            file = JsonNode.Parse(Key.ExportUnprotected());
            file["privateKey"] = Convert.ToBase64String(new byte[10]);
            Assert.Contains("damaged", Assert.Throws<InvalidDataException>(() => AuthorKey.Import(file.ToJsonString(), null)).Message);
        }
    }
}
