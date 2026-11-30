# Mod author signing (opt-in)

An author can sign what they publish, with a key they make and keep themselves. A player's launcher can then say, before it asks "do you trust this code?", that the files are exactly what the holder of one particular key published, and notice when a mod stops being signed by that key. Supersedes item 5 of [mod-catalog.md](mod-catalog.md). Written 2026-11-30; the launcher side is built (see "State"), the catalog side is not.

## Goals and non-goals

- **Opt-in.** Nothing changes for an author who does not turn it on, and an unsigned mod stays fully valid everywhere. A signature only ever *adds* information. Missing signatures are never an error, never a warning, never a reason to refuse.
- **The author owns the key.** The launcher makes it, the author exports it (to move machines, to back it up) and imports it. No server of ours holds anything, nothing is registered anywhere.
- **What a signature proves:** these exact files, for this `uid`, `author` and `version`, were signed by whoever holds the private half of key K. Combined with "the player trusted key K before", that is authorship.
- **What it does not prove:** that K belongs to the person the name says. Anyone can make a key and write "Mordachai" as the author. The launcher closes most of that gap by remembering which key it first saw for each author name (trust on first use, below); it cannot close it for a player's very first mod from an author.
- Not a malware scanner, not a replacement for the trust question; it feeds it.

## The one algorithm

**ES256: ECDSA on curve NIST P-256 with SHA-256, signature as the 64-byte `r || s` form (IEEE P1363), public key as base64 SubjectPublicKeyInfo (DER).** Every key and signature file names it in `alg`.

Why this and nothing else:
- It is in .NET's own library on Windows and Linux (no dependency, MIT constraint kept), and a Python `cryptography` call verifies it (the catalog's Action), and so does every JWT library.
- Ed25519 is nicer but .NET's BCL has no implementation; it would mean vendoring a crypto library for a feature most authors will not use.
- **Fixed, not flexible, on purpose.** A verifier that accepts "whatever `alg` the file says" can be talked into the weakest one. The launcher accepts exactly the allow-list in `SigningAlgorithms` (today: `ES256`); anything else is an *invalid* signature, never "unsigned". A second algorithm later means a launcher release that learns it, and signatures made before keep verifying.
- Keys are P-256 only (a key on another curve is refused on import and on verify). RSA, DSA, SHA-1 and MD5 are refused.

## Keys

- One **author key** per launcher user, kept in `<data root>/AuthorKey/author-key.json` (the roaming settings folder, because it cannot be fetched again; with `--data-root` it moves with the rest). Contents: format, `alg`, the author name given at creation (a label only), `keyId`, `publicKey`, `privateKey` (PKCS#8, base64). It is stored unencrypted, like an SSH key without a passphrase, protected by the OS account (mode 600 on Linux); asking for a passphrase at every publish would only make authors turn signing off.
- **`keyId`** = the first 16 bytes of SHA-256 of the public key's DER, lower-case hex (32 characters). People see it as the **fingerprint**, in groups of four (`3f2a 91bc ...`).
- **Create** (Settings, Mod signing): makes the key. If a key already exists it asks first and says the old one is lost unless it was exported.
- **Export** (`.dw2key` file): a JSON file holding format, `alg`, author label, `keyId`, `publicKey` and the private key **encrypted with a passphrase the author types** (PKCS#8 PBES2: AES-256-CBC, PBKDF2 with HMAC-SHA-256, 600,000 iterations). A passphrase is required (at least 8 characters, no other rule; shorter is refused with a message, not padded). The public key alone can be copied from Settings for anyone who wants to check by hand.
- **Import**: asks for the file and the passphrase, decrypts, checks that the public key and `keyId` in the file match the private key, and then replaces the current key (asking first when there is one). A wrong passphrase or a damaged file is reported as exactly that.
- **Lost key:** nothing can be recovered. A new key is a new identity: players who trusted the old one are asked again (this is the "downgrade/different key" case below), and the catalog needs the owner's approval to accept the new key for an existing `uid`.

## What is signed

A mod folder's files at the moment a release or upload is made, as one **signature file**, `dw2modlauncher.sig.json`, in the mod's root (next to `mod.json`; the game reads only `mod.json`, so it ignores it, as it does `dw2modlauncher.json`).

```json
{
  "format": "dw2ml-signature",
  "version": 1,
  "alg": "ES256",
  "keyId": "3f2a91bc...",
  "publicKey": "<base64 SubjectPublicKeyInfo>",
  "uid": "<the mod's uid>",
  "author": "Mordachai",
  "modVersion": "1.2.3",
  "signedUtc": "2026-11-30T12:00:00Z",
  "files": { "mod.json": "<sha256 hex>", "Foo.dll": "<sha256 hex>", ... },
  "signature": "<base64, 64 bytes>"
}
```

The signature is over this exact UTF-8 text (LF line ends, no trailing spaces), rebuilt by the verifier from the fields above, never from the JSON bytes (so JSON formatting never matters):

```
DW2ML-SIGNATURE-1
alg ES256
key <keyId>
uid <uid>
author <author>
version <modVersion>
signed <signedUtc>
file <sha256 hex> <relative path with />     (one line per file, ordinal path order)
```

- **The files:** every file the publish sends (`PublishedState.ContentFiles`) except the signature file itself, `changelog.txt` (it is stamped *after* an upload, and nothing runs it) and the hook manifest (already metadata). Hashes are of the raw bytes: no line-ending or JSON tolerance, a signature is strict.
- `author`, `version` and file paths may not contain control characters (they are line-based); signing refuses such a mod, naming it.
- **One signature per upload, made at that moment.** `mod.json` gets its `workshopId` after the Steam upload, so the Steam upload and the GitHub release see different bytes. The launcher signs just before each: before the Steam upload, and again before the GitHub release (and after the id write for a Steam-only publish). Each copy is valid for what it holds. A re-sign that would change nothing (same files, version, key, author, uid) keeps the existing file, so a republish does not look like "changed files" to the release check.
- **Verification** (`ModSignature.Verify(folder)`) returns one of:
  - **Unsigned**: no signature file.
  - **Valid**: the signature checks and every listed file is present with the listed hash, and no other publishable file is present.
  - **Altered**: the signature checks but files differ (listed: changed, missing, extra). The mod was edited after signing.
  - **Invalid**: the file is unreadable or malformed, names an unsupported `alg` or a key not on P-256, `keyId` does not match the public key, or the signature does not verify.
- Hashing every file of a mod costs time, so verification runs when it matters (before an install is finished, when a Workshop mod is enabled and asked about, on demand), never on every scan. A scan may read the signature file's *claim* (key and author) without hashing, which is cheap and shown as unverified.

## Publishing (opt-in)

- Setting **Sign my mods when I publish** (`LauncherSettings.SignMods`, default off) in Settings, Mod signing.
- On with no key: publish stops before anything is sent and says to create or import one in Settings. Never signs with some other key, never publishes unsigned instead.
- Off, but the mod folder holds a signature file: publish stops and says so (a stale signature would ship as "Altered", and a signature that is someone else's would ship under their name). The author deletes the file or turns signing on; the launcher never deletes it.
- The signed `author` is the one stamped into `dw2modlauncher.json` for this publish.
- The GitHub manifest (`<tag>.manifest.json`) gains `signedBy: { alg, keyId, publicKey }` when the folder is signed. Catalog index entries carry the same as `signedBy`, optional.

## Installing and trust

- **Catalog install** (`CatalogInstaller.VerifySignature`, after unpacking, before anything in the mods folder changes): when the entry lists `signedBy`, the unpacked mod must verify as **Valid** with that exact key, uid, author and version, else the install is refused naming what differs. When the entry lists none, a signature file that is Altered or Invalid still refuses (a release that carries a broken signature is not what its author published); Valid or absent is accepted.
- **The trust question** (`TrustDialog`) shows a line under the author for a signed mod: *Signed by {Author}, key {fingerprint}* (from the index before a catalog download, checked again after; from the folder for a Workshop mod, verified when the dialog is built). An unsigned mod gets no line and no warning (opt-in).
- **Trust records pin the key.** `TrustedCatalogMod` gains `KeyId`. A record made for a signed mod carries it; later releases must be signed by the same key to count as trusted. **A mod that was signed and no longer is, or is signed by another key, is a new question**, and the dialog says which (orange, naming old and new key). A record with no `KeyId` (the mod was unsigned when trusted) keeps trusting the mod as before, so adopting signing never re-asks anyone.
- **Author names are remembered** (`LauncherSettings.KnownSigners`: author name, key): the first time a player says Yes to a signed mod, the key is recorded for that author name. When another signed mod claims the *same author name* with a *different key*, the dialog warns in orange: earlier mods by {Author} were signed with key X, this one with key Y. This is what makes "signed by Mordachai" mean something after the first mod, since anyone can write a name. Removing a mod's trust does not forget the author's key; the Trusted mods window can.
- Steam Workshop code mods: the same line and key pin, using the local folder. A Workshop mod whose trust record holds a key and whose files now name another key (or none) is asked again at the startup/Refresh scan, as a mod moved to another source is for the catalog.

## The catalog side (not built)

`build-index.py` keeps `signedBy` from the manifest into the index entry, and pins each `uid` to the key that first signed it, alongside the existing pin to the repo: a later release of that `uid` that is unsigned or signed by another key is refused and reported unless `pointers.json` `approved` names the new key (the same approval line that moves repos). Verifying the signature in the Action (download the zip, check with Python's `cryptography`) is a hardening on top: a forged `signedBy` is already caught by the launcher on download, so the first version of the pin can compare the claimed `keyId` only. The launcher's own check covers a compromised catalog.

## Order of work

1. Core: `SigningAlgorithms`, `AuthorKey` (+ store, export, import), `SigningStatement`, `ModSignature` (sign, verify, read claim) with tests. **Built.**
2. Settings, Mod signing section: switch, create, export, import, copy fingerprint. **Built.**
3. Publish: sign before each upload; the stop conditions above; manifest `signedBy`. **Built.**
4. Catalog entry `signedBy`, installer verification. **Built.**
5. Trust: dialog line, `KeyId` on records, known signers, downgrade/different-key questions, Steam. **Built.**
6. Catalog repo: pass `signedBy` through, pin `uid` to key. **Not built.**
7. Mod list / details: show a signed mark and the signer for installed mods (claim cheaply, verified on demand). **Not built.**

## Open questions

- Several keys (a team publishing under one name from two machines uses one exported key today; a shared studio key is the same thing).
- Revocation: a leaked key cannot be revoked. A new key plus the catalog owner's approval is the whole story for now; a published revocation list is possible later.
- Whether the catalog should show a "signed" badge in Browse (it can, from `signedBy`, unverified until downloaded).
