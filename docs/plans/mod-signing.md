# Mod author signing (opt-in)

An author can sign what they publish with a key they make and keep. Before asking "do you trust this code?", a player's launcher can say the files are exactly what the holder of one key published, and notice when a mod stops being signed by that key or when a key contradicts what Steam or the player already knows. Replaces item 5 of [mod-catalog.md](mod-catalog.md). Last updated 2026-11-30.

**State:** the launcher side is built and tested (1017 tests). The catalog Action half (`build-index.py` in the catalog repo) is written and cross-checked against launcher-made manifests but has **not run on the live catalog**. Nothing has been seen in the running UI yet (Settings section, trust dialog lines, Known authors tab, export choice).

## Principles

- **Opt-in, additive.** An unsigned mod is fully valid everywhere and never warned about. A signature only adds information. A signature that *is* there must hold, or the install/release is refused.
- **The author owns the key.** No server of ours holds or registers anything. There is no central register of who owns a name, so a signature proves "the same key signed these files", never "this key is that person". The launcher narrows the gap with trust on first use, Steam, and the catalog's first-claim pins (below).
- **One algorithm, fixed on purpose.** ES256: ECDSA on P-256 with SHA-256, 64-byte `r || s` signatures, public key as base64 SubjectPublicKeyInfo. In .NET's BCL on Windows and Linux and in Python `cryptography` (Ed25519 is not in the BCL). `SigningAlgorithms` is the allow-list; any other `alg`, any other curve, is **Invalid**, never "unsigned". A second algorithm means a launcher release that learns it.
- **No new trust from names.** An author name in a signature is only a claim. "Own mods" are never exempted by author name (any mod could copy it); mods made with Create Mod are trusted at creation instead.

## Keys (`AuthorKey`, `AuthorKeyStore`)

- One key per launcher user, `<data root>/AuthorKey/author-key.json` (roaming folder; moves with `--data-root`). `keyId` = first 16 bytes of SHA-256 of the public key DER, lower-case hex (32 chars); people see the **fingerprint** in groups of four. The author name given at creation is a label only.
- **At rest:** Windows encrypts the whole record with **DPAPI for the current user** (`ProtectedData`, no prompt; the one added dependency, Microsoft, MIT). A copied file (backup, sync, other user) is useless; a program running as the same user can still decrypt it. Linux: plain text, mode 600 (every desktop's keyring differs). A plain file is protected the first time it loads on Windows. A key Windows cannot unlock is an error pointing to **Import key...**, never "no key"; creating a key tells the author to export it at once.
- **Export** (`.dw2key`): passphrase-protected (PKCS#8 PBES2, AES-256-CBC, PBKDF2-SHA-256, 600,000 iterations; passphrase at least 8 characters, typed twice, hidden) or, by explicit choice, **no passphrase** (`"protection": "none"`, the private key as is, for a password manager; the status line says to delete the file). Import reads either kind (`AuthorKey.NeedsPassphrase`), checks the public key and key id match the private key, and asks before replacing a key. Exports carry the Steam link and key handovers.
- **Steam link.** A key made with Steam on is linked to the account logged in here (SteamID64 from Steam's `config/loginusers.vdf`, no network); a key made without gets **Link to Steam** later. One-way: a linked key refuses another account (`WithSteamId`). The link is an attribute of the key, not part of its identity.
- **Lost key:** unrecoverable. Players who trusted it are asked about a new one unless the old key handed over (below) or the catalog owner approved the move.

## What is signed (`ModSignature`)

`dw2modlauncher.sig.json` in the mod root (the game ignores it). Fields: `format` `dw2ml-signature`, `version` 1, `alg`, `keyId`, `publicKey`, `uid`, `author`, optional `steamId`, `modVersion`, `signedUtc`, `files` (path to SHA-256 hex), `signature`, optional `successions`. The signature is over this text, rebuilt by the verifier (never the JSON bytes), LF line ends:

```
DW2ML-SIGNATURE-1
alg ES256
key <keyId>
uid <uid>
author <author>
steam <steamId>        (only when the key is linked)
version <modVersion>
signed <signedUtc>
file <sha256 hex> <path with />      (one per file, ordinal path order, UTF-16 code unit order)
```

- **Files:** everything `PublishedState.ContentFiles` sends except the signature file, `changelog.txt` (stamped after an upload) and the hook manifest. Raw-byte hashes, no line-ending or JSON tolerance. Author, version and paths may not hold control characters.
- **One signature per upload, made at that moment** (`MainViewModel.SignForPublish`): before the Steam upload and again at the start of the GitHub release, because `mod.json` gets its `workshopId` between them. `EnsureSigned` keeps a signature that would not change (same files, version, key, author, uid, steam id, handovers), so a republish is not "changed files".
- **`Verify`** returns Unsigned, Valid, Altered (signature holds, files differ: `≠` changed, `-` missing, `+` extra) or Invalid. `ReadClaim` reads the claim without hashing (cheap, `Checked == false`, shown as unverified). Hashing every file is slow: verify when it matters (install, enabling a mod, the startup check for mods whose trust holds a key), never on every scan.
- **Publishing:** `LauncherSettings.SignMods` (default off). On with no usable key: publish stops, naming Settings. Off while the folder holds a signature: publish stops (it would ship stale or under someone else's name); the launcher never deletes it. `ReleasePackager` refuses a folder whose signature is Altered/Invalid and adds `signedBy` (`alg`, `keyId`, `publicKey`, `steamId`, `successions`) plus the whole `signature` to the manifest, so the catalog verifies without downloading a zip (which would add a public download).

## Trust (`CatalogTrust`, `KnownSigners`, `TrustSignerText`)

- **The question shows** *Signed by {Author}, key {fingerprint}* (green) for a signed mod: from the index before a catalog download (checked again after), from the folder for local/Workshop mods. Unsigned: no line, no warning.
- **Records pin the key.** `TrustedCatalogMod.KeyId`: a signed mod's later releases must carry the same key. Signed-then-unsigned or another key is a new question (orange) naming both keys. A record without a key trusts as before (adopting signing re-asks nobody).
- **Known signers** (`LauncherSettings.KnownSigners`: author, key, optional Steam account), recorded on the player's own Yes: another key under a remembered author name is an orange clash, and the green line is not shown. The Trusted mods window's **Known authors** tab lists them; unticking forgets one (trust already given stays).
- **Steam account checks (red alerts):** a Workshop mod whose signature names account X but whose item's real creator (`ModInfo.WorkshopCreator`) is Y; an account the player knows under key K1 named by K2; a key that now names another account. A signed non-Workshop mod naming an account is shown as a claim only ("cannot check"). A Steam ID is public, so it proves something only where Steam supplies the other half.
- **Installer:** `CatalogInstaller.VerifySignature` (before the mods folder is touched): a listed signature must be Valid with that key, uid, author, steam id and version; an unlisted one may be absent or Valid but never Altered/Invalid.

## Key succession (`KeySuccession`)

A key hands over to another by a statement the **old key signs** (`DW2ML-SUCCESSION-1 / alg / from / to / author / signed`; carries the old public key, verifies alone). Settings offers it whenever a usable key is replaced (create or import); statements chain (K0 to K1 to K2) and travel in the key file/export, in every signature (`successions`, outside the signed statement) and in `signedBy.successions`.

- A launcher that meets a signature or catalog entry with verified handovers back to a key it holds trust under **moves** the trust records and known authors to the new key (`FollowKeySuccession`, called wherever trust is decided; status line and log). Unverifiable or misdirected statements are ignored and logged.
- It adds no power to a thief (a leaked K1 can sign releases as K1 anyway) and cannot help a lost key.
- **Lost key:** the catalog owner's `pointers.json` `keySuccessors` counts in the catalog as a handover for all pins and is published in the index. A launcher only mentions it in the question and **still asks** (a compromised catalog must not move trust).

## Catalog side (catalog repo `build-index.py`, README)

Verifies each signature (rebuilds the statement exactly as the launcher does, ES256 via `cryptography`, installed by the workflow). A claim of a key without its signature is rejected. Pins, which **refuse** (log, keep the mod's last listing): a **uid stays with its key**; an **author name belongs to its first key** (oldest claim first; unsigned mods are not covered, so nothing published before signing is delisted); a **Steam account belongs to the first key naming it**, and a key may not change accounts. A verified handover, or a `keySuccessors` entry, lets the new key take the pins over. Approvals in `pointers.json`: `approvedKeys` (uid), `approvedAuthors` (name), `approvedSteamIds` (account), `keySuccessors`. The index keeps `signedBy` (with verified `successions`), not the signature.

## Description token

`{authorkey}` in `description.bbcode` is filled with the key's fingerprint at publish (`DescriptionTokens`; an error with no key; read lazily). For a Steam page that says which key is yours.

## Durable gotchas

- **The signed statement exists in two places** (`ModSignature.Statement`, `KeySuccession.Statement` in C#; `statement()`, `succession_statement()` in `build-index.py`). There is no automated cross-language test. After any change to either, dump a manifest from a throwaway C# test (sign a folder with non-ASCII and mixed-case file names, `ReleasePackager.Package`) and run the Python verifier on it; that is how it was checked.
- A running launcher from this repo blocks `scripts/build.py`; verify into `temp/scratch-out` / `temp/scratch-avalonia` instead, never close it.
- New UI keys are English-only (translation pass later). `ModSigningTests` covers most of this; the Windows DPAPI tests return early off Windows and the Linux plain-file tests return early on Windows, so each runs on its own OS (CI has Ubuntu).

## Open

- Not seen in the running UI yet; the catalog Action has not run live; Linux paths untested on Linux.
- Catalog cross-check of a claimed Steam account against the Workshop item named in the manifest (its creator).
- Mod list / details: a signed mark and signer for installed mods (`ReadClaim`, verified on demand). The Trusted mods window could show each record's key.
- Several keys per author (today: one exported key moved between machines). No revocation of a leaked key beyond the owner's approvals. GitLab pointers cannot carry a signature. A "signed" badge in Browse.
